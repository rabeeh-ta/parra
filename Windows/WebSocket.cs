using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;

/// One WebSocket connection through WinHTTP, which follows the system's proxy and TLS settings.
/// .NET Framework has a client of its own, but it refuses to send a User-Agent.
sealed class WebSocket {
    private const int BinaryMessage = 0, BinaryFragment = 1, TextMessage = 2, TextFragment = 3, CloseFrame = 4;
    private const int NormalClosure = 1000, GoingAway = 1001;

    private readonly object handles = new object();
    private readonly Task opened;
    private IntPtr session, connection, request, socket;
    private bool closed;

    /// Whether the service ended the connection the way it should.
    public bool ClosedNormally { get; private set; }

    /// Starts connecting. Send and Receive wait until the connection is up.
    public WebSocket(Uri url, int timeout, params (string name, string value)[] headers) {
        opened = Task.Run(() => Open(url, timeout, headers));
        // Send and Receive report a failure to connect, unless nobody is listening any more.
        opened.ContinueWith(task => task.Exception, TaskContinuationOptions.OnlyOnFaulted);
    }

    public Task Send(string text) => Send(Encoding.UTF8.GetBytes(text), TextMessage);
    public Task Send(byte[] data) => Send(data, BinaryMessage);

    private async Task Send(byte[] data, int kind) {
        await opened;
        await Task.Run(() => Check(WinHttpWebSocketSend(socket, kind, data, data.Length)));
    }

    /// The next whole message, as text. Throws once the connection has closed.
    public async Task<string> Receive() {
        await opened;
        return await Task.Run(() => {
            var message = new MemoryStream();
            var buffer = new byte[16_384];
            while (true) {
                Check(WinHttpWebSocketReceive(socket, buffer, buffer.Length, out var count, out var kind));
                if (kind == CloseFrame) {
                    ClosedNormally = WinHttpWebSocketQueryCloseStatus(socket, out var status, null, 0, out _) == 0 && status == NormalClosure;
                    throw new IOException("The connection was closed");
                }
                message.Write(buffer, 0, count);
                if (kind is BinaryMessage or TextMessage) return Encoding.UTF8.GetString(message.ToArray());
            }
        });
    }

    /// Says goodbye and hangs up, which also ends any Send or Receive still waiting.
    public void Close(bool finished = false) => Task.Run(() => {
        lock (handles) {
            if (closed) return;
            closed = true;
            if (socket != IntPtr.Zero) WinHttpWebSocketShutdown(socket, (ushort)(finished ? NormalClosure : GoingAway), IntPtr.Zero, 0);
            foreach (var handle in new[] { socket, request, connection, session }) {
                if (handle != IntPtr.Zero) WinHttpCloseHandle(handle);
            }
        }
    });

    private void Open(Uri url, int timeout, (string name, string value)[] headers) {
        var secure = url.Scheme == "wss";
        Keep(ref session, WinHttpOpen(null, 4, null, null, 0));
        WinHttpSetTimeouts(session, timeout, timeout, timeout, timeout);
        Keep(ref connection, WinHttpConnect(session, url.Host, (ushort)(url.IsDefaultPort ? secure ? 443 : 80 : url.Port), 0));
        Keep(ref request, WinHttpOpenRequest(connection, "GET", url.PathAndQuery, null, null, IntPtr.Zero, secure ? 0x00800000u : 0));
        Check(WinHttpSetOption(request, 114, IntPtr.Zero, 0));
        foreach (var (name, value) in headers) Check(WinHttpAddRequestHeaders(request, name + ": " + value, -1, 0x20000000));
        Check(WinHttpSendRequest(request, IntPtr.Zero, 0, IntPtr.Zero, 0, 0, UIntPtr.Zero));
        Check(WinHttpReceiveResponse(request, IntPtr.Zero));
        int status = 0, size = sizeof(int);
        Check(WinHttpQueryHeaders(request, 19 | 0x20000000, null, ref status, ref size, IntPtr.Zero));
        if (status != 101) throw new IOException("HTTP " + status);
        Keep(ref socket, WinHttpWebSocketCompleteUpgrade(request, UIntPtr.Zero));
        // The timeout is for connecting. A person can talk for a while before the service answers.
        var forever = -1;
        WinHttpSetOption(socket, 6, ref forever, sizeof(int));
    }

    /// Keeps a new handle for Close, or drops it when Close has already been called.
    private void Keep(ref IntPtr place, IntPtr handle) {
        if (handle == IntPtr.Zero) throw new Win32Exception();
        lock (handles) {
            if (!closed) { place = handle; return; }
        }
        WinHttpCloseHandle(handle);
        throw new IOException("Cancelled");
    }

    private static void Check(bool succeeded) { if (!succeeded) throw new Win32Exception(); }
    private static void Check(int error) { if (error != 0) throw new Win32Exception(error); }

    [DllImport("winhttp.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr WinHttpOpen(string agent, uint access, string proxy, string bypass, uint flags);
    [DllImport("winhttp.dll", SetLastError = true)]
    private static extern bool WinHttpSetTimeouts(IntPtr handle, int resolve, int connect, int send, int receive);
    [DllImport("winhttp.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr WinHttpConnect(IntPtr session, string host, ushort port, uint reserved);
    [DllImport("winhttp.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr WinHttpOpenRequest(IntPtr connection, string verb, string path, string version, string referrer, IntPtr types, uint flags);
    [DllImport("winhttp.dll", SetLastError = true)]
    private static extern bool WinHttpSetOption(IntPtr handle, uint option, IntPtr value, int length);
    [DllImport("winhttp.dll", SetLastError = true)]
    private static extern bool WinHttpSetOption(IntPtr handle, uint option, ref int value, int length);
    [DllImport("winhttp.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool WinHttpAddRequestHeaders(IntPtr request, string headers, int length, uint flags);
    [DllImport("winhttp.dll", SetLastError = true)]
    private static extern bool WinHttpSendRequest(IntPtr request, IntPtr headers, int headersLength, IntPtr body, int bodyLength, int total, UIntPtr context);
    [DllImport("winhttp.dll", SetLastError = true)]
    private static extern bool WinHttpReceiveResponse(IntPtr request, IntPtr reserved);
    [DllImport("winhttp.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool WinHttpQueryHeaders(IntPtr request, uint level, string name, ref int value, ref int length, IntPtr index);
    [DllImport("winhttp.dll", SetLastError = true)]
    private static extern IntPtr WinHttpWebSocketCompleteUpgrade(IntPtr request, UIntPtr context);
    [DllImport("winhttp.dll")]
    private static extern int WinHttpWebSocketSend(IntPtr socket, int kind, byte[] data, int length);
    [DllImport("winhttp.dll")]
    private static extern int WinHttpWebSocketReceive(IntPtr socket, byte[] buffer, int length, out int read, out int kind);
    [DllImport("winhttp.dll")]
    private static extern int WinHttpWebSocketShutdown(IntPtr socket, ushort status, IntPtr reason, int length);
    [DllImport("winhttp.dll")]
    private static extern int WinHttpWebSocketQueryCloseStatus(IntPtr socket, out ushort status, byte[] reason, int length, out int read);
    [DllImport("winhttp.dll")]
    private static extern bool WinHttpCloseHandle(IntPtr handle);
}
