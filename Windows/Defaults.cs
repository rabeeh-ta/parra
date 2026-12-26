using Microsoft.Win32;

/// Parra's saved settings, kept in the person's part of the registry.
static class Defaults {
    private const string Path = @"Software\Parra";

    public static string Text(string name) => Read(name) as string;
    public static bool Flag(string name) => Read(name) is int value && value != 0;
    public static string[] List(string name) => Read(name) as string[] ?? new string[0];

    public static void Set(string name, string value) => Write(name, value, RegistryValueKind.String);
    public static void Set(string name, bool value) => Write(name, value ? 1 : 0, RegistryValueKind.DWord);
    public static void Set(string name, string[] value) => Write(name, value, RegistryValueKind.MultiString);

    public static void Remove(string name) {
        using var key = Registry.CurrentUser.OpenSubKey(Path, true);
        key?.DeleteValue(name, false);
    }

    public static void RemoveAll() => Registry.CurrentUser.DeleteSubKeyTree(Path, false);

    private static object Read(string name) {
        using var key = Registry.CurrentUser.OpenSubKey(Path);
        return key?.GetValue(name);
    }

    private static void Write(string name, object value, RegistryValueKind kind) {
        using var key = Registry.CurrentUser.CreateSubKey(Path);
        key.SetValue(name, value, kind);
    }
}
