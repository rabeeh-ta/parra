using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Threading;
using Microsoft.Win32;

/// Windows doesn't ask before a desktop app listens. Two switches in its settings decide.
static class MicrophoneAccess {
    public const string Settings = "ms-settings:privacy-microphone";
    private const string Consent = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone";

    /// Whether every switch that covers Parra is on: this PC's, the person's, and the one for desktop apps.
    public static bool IsGranted =>
        IsOn(Registry.LocalMachine, Consent) && IsOn(Registry.CurrentUser, Consent) && IsOn(Registry.CurrentUser, Consent + @"\NonPackaged")
            // Windows also keeps an entry for each desktop app, named after its path.
            && IsOn(Registry.CurrentUser, Consent + @"\NonPackaged\" + Assembly.GetExecutingAssembly().Location.Replace('\\', '#'));

    private static bool IsOn(RegistryKey root, string path) {
        using var key = root.OpenSubKey(path);
        return key?.GetValue("Value") as string != "Deny";
    }
}

/// Records from the default microphone, which Windows converts to 16 kHz mono PCM16.
sealed class Microphone {
    private const int BufferCount = 8;
    /// 25 ms of audio, so the waveform moves smoothly.
    private const int BufferBytes = 800;

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct Format {
        public short Tag, Channels;
        public int SampleRate, BytesPerSecond;
        public short BlockAlign, BitsPerSample, ExtraSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Header {
        public IntPtr Data;
        public int Length, Recorded;
        public IntPtr User;
        public int Flags, Loops;
        public IntPtr Next, Reserved;
    }

    [DllImport("winmm.dll")]
    private static extern int waveInOpen(out IntPtr device, int id, ref Format format, IntPtr callback, IntPtr instance, int flags);
    [DllImport("winmm.dll")]
    private static extern int waveInPrepareHeader(IntPtr device, IntPtr header, int size);
    [DllImport("winmm.dll")]
    private static extern int waveInUnprepareHeader(IntPtr device, IntPtr header, int size);
    [DllImport("winmm.dll")]
    private static extern int waveInAddBuffer(IntPtr device, IntPtr header, int size);
    [DllImport("winmm.dll")]
    private static extern int waveInStart(IntPtr device);
    [DllImport("winmm.dll")]
    private static extern int waveInReset(IntPtr device);
    [DllImport("winmm.dll")]
    private static extern int waveInClose(IntPtr device);

    private static readonly int HeaderSize = Marshal.SizeOf(typeof(Header));

    // Each recording opens the microphone and closes it again on stop. An open one keeps Bluetooth
    // headsets in low-quality call mode, muffling all other audio until Parra quits.
    private ManualResetEvent stopping;

    /// Calls back on this thread with each chunk of audio and how loud it is, from 0 to 1.
    public void Start(Action<byte[], double> onChunk) {
        Stop();
        var format = new Format {
            Tag = 1, Channels = 1, SampleRate = 16_000, BytesPerSecond = 32_000, BlockAlign = 2, BitsPerSample = 16
        };
        var ready = new AutoResetEvent(false);
        if (waveInOpen(out var device, -1, ref format, ready.SafeWaitHandle.DangerousGetHandle(), IntPtr.Zero, 0x50000) != 0) {
            throw new VoiceFailure("Microphone unavailable");
        }
        var headers = new Queue<IntPtr>();
        for (var index = 0; index < BufferCount; index++) {
            var header = Marshal.AllocHGlobal(HeaderSize + BufferBytes);
            Marshal.StructureToPtr(new Header { Data = header + HeaderSize, Length = BufferBytes }, header, false);
            waveInPrepareHeader(device, header, HeaderSize);
            waveInAddBuffer(device, header, HeaderSize);
            headers.Enqueue(header);
        }
        var stop = new ManualResetEvent(false);
        var main = Dispatcher.CurrentDispatcher;
        var started = waveInStart(device) == 0;
        new Thread(() => {
            while (started && WaitHandle.WaitAny(new WaitHandle[] { stop, ready }) == 1) {
                // Windows fills the buffers in the order it got them.
                while ((Marshal.PtrToStructure<Header>(headers.Peek()).Flags & 1) != 0) {
                    var header = headers.Dequeue();
                    var chunk = new byte[Marshal.PtrToStructure<Header>(header).Recorded];
                    Marshal.Copy(header + HeaderSize, chunk, 0, chunk.Length);
                    waveInAddBuffer(device, header, HeaderSize);
                    headers.Enqueue(header);
                    if (chunk.Length > 0) main.BeginInvoke(onChunk, chunk, Level(chunk));
                }
            }
            waveInReset(device);
            foreach (var header in headers) {
                waveInUnprepareHeader(device, header, HeaderSize);
                Marshal.FreeHGlobal(header);
            }
            waveInClose(device);
            ready.Dispose();
        }) { IsBackground = true, Name = "Parra microphone" }.Start();
        if (!started) throw new VoiceFailure("Microphone unavailable");
        stopping = stop;
    }

    public void Stop() {
        stopping?.Set();
        stopping = null;
    }

    private static double Level(byte[] chunk) {
        var squares = 0.0;
        for (var index = 0; index + 1 < chunk.Length; index += 2) {
            var sample = BitConverter.ToInt16(chunk, index) / 32_768.0;
            squares += sample * sample;
        }
        return Math.Min(1, Math.Sqrt(squares / (chunk.Length / 2)) * 7);
    }
}
