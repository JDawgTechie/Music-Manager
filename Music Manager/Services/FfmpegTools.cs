using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;
using ToolInstallation;

namespace MusicManager;

internal static class FfmpegTools
{
    public const string EncoderName = "ffmpeg.exe";
    public const string ProbeName = "ffprobe.exe";
    public const string ElevatedArgument = "--update-ffmpeg-tools";
    private const string ReleaseApi = "https://api.github.com/repos/GyanD/codexffmpeg/releases/latest";
    private const string ReleaseDownloads = "https://github.com/GyanD/codexffmpeg/releases/download/";
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(12) };
    private static readonly Regex ReservedFolder = new(@"^(CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|(?:COM|LPT)[1-9¹²³])$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal sealed class Release(string version, string fileName, string sha256)
    {
        public string Version { get; } = version;
        public string FileName { get; } = fileName;
        public string Sha256 { get; } = sha256;
    }

    [DataContract]
    private sealed class GitHubRelease
    {
        [DataMember(Name = "tag_name")]
        public string Tag { get; set; }
        [DataMember(Name = "assets")]
        public GitHubAsset[] Assets { get; set; }
    }

    [DataContract]
    private sealed class GitHubAsset
    {
        [DataMember(Name = "name")]
        public string Name { get; set; }
        [DataMember(Name = "digest")]
        public string Digest { get; set; }
    }

    public static string ResolveFolder(string value, string tool = EncoderName, string preferredFolder = null)
    {
        if (!string.IsNullOrWhiteSpace(value)) return ConfiguredFolder(value);
        if (preferredFolder != null && File.Exists(Path.Combine(preferredFolder, tool)))
            return preferredFolder;
        string appFolder = AppDomain.CurrentDomain.BaseDirectory;
        if (File.Exists(Path.Combine(appFolder, tool))) return FinalFolderPath(appFolder);
        foreach (string directory in ToolPath.SearchDirectories())
        {
            if (!IsAbsolute(directory)) continue;
            string executable = Path.Combine(directory, tool);
            if (!File.Exists(executable)) continue;
            return Path.GetDirectoryName(FinalFilePath(executable));
        }
        return null;
    }

    private static string ConfiguredFolder(string value)
    {
        string path = value.Trim().Trim('"').Replace('/', '\\');
        bool absolute = IsAbsolute(path);
        bool unc = path.StartsWith(@"\\", StringComparison.Ordinal);
        string components = (absolute ? path.Substring(unc ? 2 : 3) : path).TrimEnd('\\');
        string[] parts = components.Split('\\');
        if ((!absolute && (parts.Length != 1 || components.Length == 0)) || (unc && parts.Length < 2) ||
            (components.Length > 0 && parts.Any(part => !IsFolderName(part))))
            throw new ArgumentException("Enter a folder name or a full folder path.");
        string folder = Path.GetFullPath(absolute ? path : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, parts[0]));
        if (File.Exists(folder)) throw new ArgumentException("Choose a folder for FFmpeg and ffprobe.");
        return Directory.Exists(folder) ? FinalFolderPath(folder) : folder;
    }

    private static bool IsAbsolute(string value) => value.StartsWith(@"\\", StringComparison.Ordinal) ||
        (value.Length >= 3 && char.IsLetter(value[0]) && value[1] == ':' && (value[2] == '\\' || value[2] == '/'));

    private static bool IsFolderName(string part) => part.Length > 0 && part.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 &&
        !part.EndsWith(".", StringComparison.Ordinal) && !part.EndsWith(" ", StringComparison.Ordinal) &&
        !ReservedFolder.IsMatch(part.Split('.')[0]);

    private static string FinalFilePath(string path)
    {
        using FileStream stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return ReadFinalPath(stream.SafeFileHandle, path);
    }

    private static string FinalFolderPath(string path)
    {
        const uint backupSemantics = 0x02000000;
        using SafeFileHandle directory = CreateFile(path, 0, 7, IntPtr.Zero, 3, backupSemantics, IntPtr.Zero);
        return directory.IsInvalid ? path : ReadFinalPath(directory, path);
    }

    private static string ReadFinalPath(SafeFileHandle handle, string fallback)
    {
        StringBuilder result = new(32768);
        uint length = GetFinalPathNameByHandle(handle, result, (uint)result.Capacity, 0);
        if (length == 0 || length >= result.Capacity) return fallback;
        string actual = result.ToString();
        if (actual.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) return @"\\" + actual.Substring(8);
        return actual.StartsWith(@"\\?\", StringComparison.Ordinal) ? actual.Substring(4) : actual;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security,
        uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle file, StringBuilder path, uint length, uint flags);

    public static async Task<Release> ReadLatestAsync()
    {
        using HttpRequestMessage request = new(HttpMethod.Get, ReleaseApi);
        request.Headers.UserAgent.ParseAdd("Music-Manager/1.0");
        using HttpResponseMessage response = await Client.SendAsync(request).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        using Stream data = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
        var release = (GitHubRelease)new DataContractJsonSerializer(typeof(GitHubRelease)).ReadObject(data);
        if (!Regex.IsMatch(release?.Tag ?? "", @"^\d+\.\d+(?:\.\d+)?$"))
            throw new InvalidDataException("The FFmpeg release did not report a stable version.");
        string fileName = $"ffmpeg-{release.Tag}-full_build.zip";
        GitHubAsset archive = release.Assets?.FirstOrDefault(asset => asset.Name == fileName);
        if (!Regex.IsMatch(archive?.Digest ?? "", @"^sha256:[a-fA-F0-9]{64}$"))
            throw new InvalidDataException("The Windows FFmpeg release did not provide a ZIP with a SHA-256 checksum.");
        return new(release.Tag, fileName, archive.Digest.Substring(7));
    }

    public static Task<string> ReadVersionAsync(string folder, string name) =>
        Task.Run(() => ReadVersion(folder, name));

    private static string ReadVersion(string folder, string name)
    {
        if (folder == null) return null;
        string path = Path.Combine(folder, name);
        if (!File.Exists(path)) return null;
        try
        {
            using Process process = Process.Start(new ProcessStartInfo(path, "-version")
            {
                WorkingDirectory = folder,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true
            });
            Task<string> output = process.StandardOutput.ReadToEndAsync();
            if (!process.WaitForExit(5000))
            {
                process.Kill();
                return "Unknown";
            }
            if (process.ExitCode != 0) return "Unknown";
            string prefix = Path.GetFileNameWithoutExtension(name);
            return Regex.Match(output.GetAwaiter().GetResult(), $@"^{prefix} version (?<version>\S+)").Groups["version"].Value
                is { Length: > 0 } version ? version : "Unknown";
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return "Unknown";
        }
    }

    public static int? Compare(string installed, string latest)
    {
        if (!Version.TryParse(DisplayVersion(installed), out Version version) ||
            !Version.TryParse(latest, out Version target)) return null;
        return Normalize(version).CompareTo(Normalize(target));
    }

    public static string DisplayVersion(string installed)
    {
        Match current = Regex.Match(installed ?? "", @"^n?(?<version>\d+\.\d+(?:\.\d+)?)(?=-|$)");
        return current.Success ? current.Groups["version"].Value : installed;
    }

    private static Version Normalize(Version version) => new(version.Major, version.Minor, Math.Max(0, version.Build));

    public static bool IsUpdateError(Exception error) =>
        error is HttpRequestException or OperationCanceledException or SerializationException or Win32Exception
            or ArgumentException or NotSupportedException or UnauthorizedAccessException or IOException or InvalidDataException;

    public static async Task<(bool Installed, string PathError)> InstallAsync(string encoderFolder, string probeFolder, Release release, Action<string> status)
    {
        var tools = new[]
        {
            (Name: EncoderName, Folder: ConfiguredFolder(encoderFolder)),
            (Name: ProbeName, Folder: ConfiguredFolder(probeFolder))
        };
        string[] versions = await Task.WhenAll(tools.Select(tool => ReadVersionAsync(tool.Folder, tool.Name))).ConfigureAwait(false);
        var pending = tools.Where((tool, index) => !(Compare(versions[index], release.Version) >= 0)).ToArray();
        string pathError = null;
        foreach (var group in pending.GroupBy(tool => tool.Folder, StringComparer.OrdinalIgnoreCase))
        {
            string[] names = group.Select(tool => tool.Name).ToArray();
            try
            {
                await InstallReleaseAsync(group.Key, release, names, status).ConfigureAwait(false);
            }
            catch (UnauthorizedAccessException)
            {
                status?.Invoke("Waiting for administrator approval…");
                int exitCode = await RunElevatedAsync(group.Key, names.Contains(EncoderName), names.Contains(ProbeName)).ConfigureAwait(false);
                if (exitCode != 0) throw new IOException("The administrator update failed.");
            }
            try { ToolPath.Register(group.Key); }
            catch (Exception error) when (ToolPath.IsRegistrationError(error))
            {
                if (pathError == null) pathError = error.Message;
            }
        }
        return (pending.Length > 0, pathError);
    }

    private static async Task InstallReleaseAsync(string folder, Release release, string[] needed, Action<string> status = null)
    {
        if (!Environment.Is64BitOperatingSystem)
            throw new PlatformNotSupportedException("The FFmpeg update package requires 64-bit Windows.");
        string[] tools = [EncoderName, ProbeName];
        Directory.CreateDirectory(folder);
        string staging = Path.Combine(folder, ".MusicManager-ffmpeg-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            status?.Invoke($"Downloading FFmpeg {release.Version}…");
            string package = Path.Combine(staging, "release.zip");
            await DownloadAsync(release, package).ConfigureAwait(false);
            status?.Invoke("Verifying and installing the tools…");
            await Task.Run(() =>
            {
                using (ZipArchive archive = ZipFile.OpenRead(package))
                {
                    foreach (string name in tools)
                    {
                        string entryPath = $"ffmpeg-{release.Version}-full_build/bin/{name}";
                        ZipArchiveEntry entry = archive.GetEntry(entryPath) ??
                            throw new InvalidDataException($"The FFmpeg package did not contain {name}.");
                        entry.ExtractToFile(Path.Combine(staging, name));
                    }
                }
                InstallPair(folder, staging, needed);
            }).ConfigureAwait(false);
        }
        finally
        {
            DeleteIfPresent(Path.Combine(staging, "release.zip"));
            foreach (string name in tools) DeleteIfPresent(Path.Combine(staging, name));
            try { Directory.Delete(staging); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    private static async Task DownloadAsync(Release release, string package)
    {
        using HttpClient download = new() { Timeout = TimeSpan.FromMinutes(10) };
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        string url = ReleaseDownloads + release.Version + "/" + release.FileName;
        using HttpResponseMessage response = await download.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        using Stream input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
        using var output = new FileStream(package, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920, useAsync: true);
        await input.CopyToAsync(output, 81920, timeout.Token).ConfigureAwait(false);
        output.Position = 0;
        using SHA256 hash = SHA256.Create();
        string actual = BitConverter.ToString(hash.ComputeHash(output)).Replace("-", "");
        if (!string.Equals(actual, release.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The FFmpeg download did not match the published SHA-256 checksum.");
    }

    private static void InstallPair(string folder, string staging, string[] needed)
    {
        using var installation = new FileStream(Path.Combine(folder, ".MusicManager-ffmpeg-update.lock"),
            FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
        var committed = new List<(string Target, string Backup)>();
        try
        {
            foreach (string name in needed)
            {
                string target = Path.Combine(folder, name);
                string staged = Path.Combine(staging, name);
                string backup = File.Exists(target) ? Path.Combine(staging, name + ".previous") : null;
                if (backup == null) File.Move(staged, target);
                else File.Replace(staged, target, backup, ignoreMetadataErrors: true);
                committed.Add((target, backup));
            }
        }
        catch
        {
            for (int index = committed.Count - 1; index >= 0; index--)
            {
                var (target, backup) = committed[index];
                if (backup == null) File.Delete(target);
                else File.Replace(backup, target, null, ignoreMetadataErrors: true);
            }
            throw;
        }

        foreach (var (_, backup) in committed)
            if (backup != null) DeleteIfPresent(backup);
    }

    public static Task<int> RunElevatedAsync(string folder, bool encoder, bool probe) => Task.Run(() =>
    {
        string selection = encoder && probe ? "both" : encoder ? "ffmpeg" : "ffprobe";
        string quotedFolder = folder.EndsWith("\\", StringComparison.Ordinal) ? folder + "\\" : folder;
        string arguments = $"{ElevatedArgument} \"{quotedFolder}\" {selection}";
        using Process process = Process.Start(new ProcessStartInfo(Assembly.GetExecutingAssembly().Location, arguments)
        {
            UseShellExecute = true,
            Verb = "runas"
        });
        process.WaitForExit();
        return process.ExitCode;
    });

    public static async Task InstallElevatedAsync(string folder, string selection)
    {
        if (!IsAbsolute(folder)) throw new ArgumentException("Choose a full FFmpeg folder path.");
        string[] needed = selection switch
        {
            "both" => [EncoderName, ProbeName],
            "ffmpeg" => [EncoderName],
            "ffprobe" => [ProbeName],
            _ => throw new ArgumentException("Choose which FFmpeg tools to update.")
        };
        Release release = await ReadLatestAsync().ConfigureAwait(false);
        await InstallReleaseAsync(ConfiguredFolder(folder), release, needed).ConfigureAwait(false);
    }

    private static void DeleteIfPresent(string path)
    {
        try { File.Delete(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}
