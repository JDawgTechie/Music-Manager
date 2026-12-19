using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32;

namespace MusicManager;

internal enum ExplorerRegistrationState { Unregistered, Current, NeedsUpdate }

internal static class ExplorerRegistration
{
    private const string ClassId = "A60E0435-2F2C-4CBE-9FA9-A97EBA1436B1";
    private const string PreviousClass = @"CLSID\{88A67A46-E1C2-42D4-89E4-4F8430E69429}";
    private const string MenuName = "Music Manager";
    private const string Verb = @"*\shell\MusicManager";
    private const string Server = @"CLSID\{" + ClassId + "}";
    private const string Classes = @"Software\Classes";
    private static readonly Lazy<(string Path, byte[] Bytes)> Helper = new(ReadHelper);

    private static string Executable => typeof(App).Assembly.Location;
    private static string AppliesTo => string.Join(" OR ", AudioArtwork.AudioExtensions
        .OrderBy(extension => extension, StringComparer.Ordinal)
        .Select(extension => $"System.FileExtension:=\"{extension}\""));

    public static ExplorerRegistrationState GetState()
    {
        using RegistryKey classes = Registry.CurrentUser.OpenSubKey(Classes);
        return GetState(classes, Executable, Helper.Value.Path);
    }

    private static ExplorerRegistrationState GetState(RegistryKey classes, string executable, string helperPath)
    {
        using RegistryKey verb = classes?.OpenSubKey(Verb);
        using RegistryKey server = classes?.OpenSubKey(Server);
        if (verb == null && server == null) return ExplorerRegistrationState.Unregistered;
        using RegistryKey command = verb?.OpenSubKey("command");
        using RegistryKey inProcess = server?.OpenSubKey("InprocServer32");
        bool current = Matches(server, "MusicManagerExecutable", executable, StringComparison.OrdinalIgnoreCase) &&
            Matches(inProcess, "", helperPath, StringComparison.OrdinalIgnoreCase) &&
            Matches(inProcess, "ThreadingModel", "Apartment") && File.Exists(helperPath) &&
            Matches(command, "DelegateExecute", $"{{{ClassId}}}", StringComparison.OrdinalIgnoreCase) &&
            Matches(verb, "Icon", Icon(executable), StringComparison.OrdinalIgnoreCase) &&
            Matches(verb, "MUIVerb", MenuName) && Matches(verb, "MultiSelectModel", "Player") &&
            Matches(verb, "AppliesTo", AppliesTo);
        return current ? ExplorerRegistrationState.Current : ExplorerRegistrationState.NeedsUpdate;
    }

    public static void Register()
    {
        var (path, bytes) = Helper.Value;
        InstallHelper(path, bytes);
        using RegistryKey classes = Registry.CurrentUser.CreateSubKey(Classes);
        WriteRegistration(classes, Executable, path);
        NotifyExplorer();
    }

    public static void Unregister()
    {
        using RegistryKey classes = Registry.CurrentUser.OpenSubKey(Classes, writable: true);
        if (classes == null) return;
        RemoveRegistration(classes);
        NotifyExplorer();
    }

    private static void RemoveRegistration(RegistryKey classes)
    {
        classes.DeleteSubKeyTree(Verb, throwOnMissingSubKey: false);
        classes.DeleteSubKeyTree(Server, throwOnMissingSubKey: false);
        classes.DeleteSubKeyTree(PreviousClass, throwOnMissingSubKey: false);
    }

    private static void WriteRegistration(RegistryKey classes, string executable, string helperPath)
    {
        using (RegistryKey server = classes.CreateSubKey(Server))
        {
            server.SetValue("MusicManagerExecutable", executable);
            using RegistryKey inProcess = server.CreateSubKey("InprocServer32");
            inProcess.SetValue("", helperPath);
            inProcess.SetValue("ThreadingModel", "Apartment");
        }
        using RegistryKey verb = classes.CreateSubKey(Verb);
        verb.SetValue("MUIVerb", MenuName);
        verb.SetValue("Icon", Icon(executable));
        verb.SetValue("MultiSelectModel", "Player");
        verb.SetValue("AppliesTo", AppliesTo);
        using RegistryKey command = verb.CreateSubKey("command");
        command.SetValue("", "");
        command.SetValue("DelegateExecute", $"{{{ClassId}}}");
        classes.DeleteSubKeyTree(PreviousClass, throwOnMissingSubKey: false);
    }

    private static (string Path, byte[] Bytes) ReadHelper()
    {
        string architecture = RuntimeInformation.OSArchitecture switch
        {
            Architecture.X86 => "x86",
            Architecture.X64 => "x64",
            Architecture.Arm64 => "arm64",
            _ => throw new NotSupportedException("Explorer integration is unavailable on this architecture")
        };
        using Stream bundled = typeof(App).Assembly.GetManifestResourceStream($"MusicManager.Explorer.{architecture}.dll.gz")
            ?? throw new FileNotFoundException("The Explorer helper is missing");
        using var uncompressed = new GZipStream(bundled, CompressionMode.Decompress);
        using MemoryStream buffer = new();
        uncompressed.CopyTo(buffer);
        byte[] bytes = buffer.ToArray();
        using SHA256 sha = SHA256.Create();
        string version = BitConverter.ToString(sha.ComputeHash(bytes), 0, 8).Replace("-", "");
        string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Music Manager", "Explorer", $"MusicManager-{architecture}-{version}.dll");
        return (path, bytes);
    }

    private static void InstallHelper(string path, byte[] bytes)
    {
        if (File.Exists(path) && File.ReadAllBytes(path).SequenceEqual(bytes)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temporary, bytes);
            if (File.Exists(path)) File.Replace(temporary, path, null);
            else File.Move(temporary, path);
        }
        finally { File.Delete(temporary); }
    }

    private static string Icon(string executable) => $"\"{executable}\",0";

    private static bool Matches(RegistryKey key, string name, string expected, StringComparison comparison = StringComparison.Ordinal) =>
        string.Equals(key?.GetValue(name) as string, expected, comparison);

    private static void NotifyExplorer()
    {
        const uint associationChanged = 0x08000000;
        SHChangeNotify(associationChanged, 0, IntPtr.Zero, IntPtr.Zero);
    }

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(uint eventId, uint flags, IntPtr item1, IntPtr item2);
}
