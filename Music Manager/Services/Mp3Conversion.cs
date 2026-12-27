using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using MediaFile = TagLib.File;

namespace MusicManager;

internal enum Mp3Mode { Variable, Constant, Average }

internal sealed class Mp3Options(Mp3Mode mode, double quality, int workers, string toolFolder, string probeFolder)
{
    public static readonly int[] ConstantRates = [8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160, 192, 224, 256, 320];
    public Mp3Mode Mode { get; } = mode;
    public double Quality { get; } = quality;
    public int Workers { get; } = workers;
    public string ToolFolder { get; } = toolFolder;
    public string ProbeFolder { get; } = probeFolder;
}

internal sealed class Mp3Result(string source, string destination, string issue)
{
    public string Source { get; } = source;
    public string Destination { get; } = destination;
    public string Issue { get; } = issue;
}

internal sealed class Mp3Conversion
{
    private readonly Mp3Options options;
    private readonly string ffmpeg;
    private readonly string ffprobe;

    public Mp3Conversion(Mp3Options options)
    {
        this.options = options;
        string folder = FfmpegTools.ResolveFolder(options.ToolFolder);
        if (folder == null)
            throw new FileNotFoundException("FFmpeg was not found beside Music Manager or on PATH. Choose a Tools Download Folder in Settings, then select Install Tools.");
        ffmpeg = Path.Combine(folder, FfmpegTools.EncoderName);
        string probe = FfmpegTools.ResolveFolder(options.ProbeFolder, FfmpegTools.ProbeName, folder);
        if (probe == null) throw new FileNotFoundException("ffprobe was not found. Use Install Tools in Settings.");
        ffprobe = Path.Combine(probe, FfmpegTools.ProbeName);
        if (!File.Exists(ffmpeg) || !File.Exists(ffprobe))
            throw new FileNotFoundException("FFmpeg and ffprobe are required. Check their folders or use Install Tools in Settings.");
    }

    public async Task<Mp3Result> ConvertAsync(string source, Action<double> progress, CancellationToken token)
    {
        bool replaceSource = Path.GetExtension(source).Equals(".mp3", StringComparison.OrdinalIgnoreCase);
        string destination = replaceSource ? source : Path.ChangeExtension(source, ".mp3");
        string temporary = Path.Combine(Path.GetDirectoryName(source), $".music-manager-{Guid.NewGuid():N}.mp3");
        bool published = false;
        try
        {
            token.ThrowIfCancellationRequested();
            if (!replaceSource && File.Exists(destination))
                throw new IOException("An MP3 with this name already exists.");
            FileInfo original = new(source);
            if ((original.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Conversion requires a regular audio file.");
            using FileStream sourceStream = File.Open(source, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            long length = sourceStream.Length;
            DateTime modified = original.LastWriteTimeUtc;
            AudioInfo input = await ProbeAsync(source, token).ConfigureAwait(false);
            if (input.Streams != 1)
                throw new InvalidDataException("Conversion requires exactly one audio stream.");
            string[] audio = ["-map", "0:a:0", "-vn", "-sn", "-dn", "-threads:a", "1"];
            if (input.Channels > 2) audio = [.. audio, "-ac", "2"];
            await RunFfmpegAsync(["-i", source, .. audio, .. EncodingArguments(input.SampleRate),
                "-map_metadata", "0", "-map_metadata", "0:s:a:0", "-id3v2_version", "4", temporary],
                input.Duration, fraction => progress(fraction * 0.9), token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            progress(0.9);
            CopyMetadata(source, temporary);
            AudioInfo output = await ProbeAsync(temporary, token).ConfigureAwait(false);
            if (output.Codec != "mp3" || output.Streams != 1) throw new InvalidDataException("The output is not a playable MP3.");
            VerifyDuration(input.Duration, output.Duration);
            await RunFfmpegAsync(["-i", temporary, "-map", "0:a:0", "-threads:a", "1", "-f", "null", "NUL"],
                input.Duration, fraction => progress(0.9 + 0.09 * fraction), token).ConfigureAwait(false);

            token.ThrowIfCancellationRequested();
            original.Refresh();
            if (!original.Exists || original.Length != length || original.LastWriteTimeUtc != modified)
                throw new IOException("The source changed while it was being converted.");
            if (replaceSource)
            {
                File.Replace(temporary, source, null);
            }
            else
            {
                File.Move(temporary, destination);
                published = true;
                File.Delete(source);
            }
            return new(source, destination, null);
        }
        catch (Exception error) when (AudioArtwork.IsFileError(error) || error is Win32Exception or InvalidDataException)
        {
            return new(source, published ? destination : null, published
                ? $"MP3 saved, but the source could not be removed. {error.Message}" : error.Message);
        }
        finally { DeleteTemporary(temporary); }
    }

    private static void CopyMetadata(string source, string output)
    {
        using MediaFile original = MediaFile.Create(source, TagLib.ReadStyle.None);
        using MediaFile encoded = MediaFile.Create(output, TagLib.ReadStyle.None);
        var id3 = (TagLib.Id3v2.Tag)encoded.GetTag(TagLib.TagTypes.Id3v2, true);
        original.Tag.CopyTo(id3, false);
        var originalId3 = original.GetTag(TagLib.TagTypes.Id3v2) as TagLib.Id3v2.Tag;
        if (originalId3 != null)
        {
            id3.Version = originalId3.Version;
            originalId3.CopyTo(id3, true);
        }
        TagLib.IPicture[] expected = original.Tag.Pictures;
        id3.Pictures = expected;
        TagLib.Id3v1.Tag originalLegacy = (original.TagTypesOnDisk & TagLib.TagTypes.Id3v1) != 0
            ? original.GetTag(TagLib.TagTypes.Id3v1) as TagLib.Id3v1.Tag : null;
        if (originalLegacy != null)
            originalLegacy.CopyTo(encoded.GetTag(TagLib.TagTypes.Id3v1, true), true);
        else
            encoded.RemoveTags(TagLib.TagTypes.Id3v1);
        encoded.Save();

        using MediaFile verified = MediaFile.Create(output, TagLib.ReadStyle.None);
        TagLib.IPicture[] actual = verified.Tag.Pictures;
        if (actual.Length != expected.Length || !actual.Zip(expected, (a, b) =>
            a.Type == b.Type && a.Description == b.Description && a.Data.Equals(b.Data)).All(matches => matches))
            throw new InvalidDataException("The transferred artwork could not be verified.");
        if (verified.GetTag(TagLib.TagTypes.Id3v2) is not TagLib.Id3v2.Tag savedId3)
            throw new InvalidDataException("The transferred ID3 tags could not be verified.");
        Dictionary<string, int> savedFrames = FrameCounts(savedId3, savedId3.Version);
        if (!ContainsFrames(savedFrames, id3, savedId3.Version) ||
            (originalId3 != null && !ContainsFrames(savedFrames, originalId3, savedId3.Version)))
            throw new InvalidDataException("The transferred ID3 tags could not be verified.");
        if (originalLegacy != null && (verified.GetTag(TagLib.TagTypes.Id3v1) is not TagLib.Id3v1.Tag savedLegacy ||
            !originalLegacy.Render().Equals(savedLegacy.Render())))
            throw new InvalidDataException("The transferred ID3v1 tag could not be verified.");
    }

    private static bool ContainsFrames(Dictionary<string, int> savedFrames, TagLib.Id3v2.Tag expected, byte version) =>
        FrameCounts(expected, version).All(pair => savedFrames.TryGetValue(pair.Key, out int count) && count >= pair.Value);

    private static Dictionary<string, int> FrameCounts(TagLib.Id3v2.Tag tag, byte version) =>
        tag.GetFrames().Where(frame => frame is not TagLib.Id3v2.AttachmentFrame)
            .Select(frame => frame.Clone().Render(version))
            .Where(data => data.Count > 0)
            .GroupBy(data => Convert.ToBase64String(data.Data)).ToDictionary(group => group.Key, group => group.Count());

    private string[] EncodingArguments(int sampleRate)
    {
        if (options.Mode == Mp3Mode.Variable) return ["-c:a", "libmp3lame", "-q:a", Value(), "-compression_level", "0"];
        int rate = (int)options.Quality;
        int[] supported = [8000, 11025, 12000, 16000, 22050, 24000, 32000, 44100, 48000];
        sampleRate = supported.OrderBy(value => Math.Abs(value - sampleRate)).First();
        if (rate < 32 || (options.Mode == Mp3Mode.Constant && rate == 144)) sampleRate = 24000;
        else if (rate > 160 || (options.Mode == Mp3Mode.Constant && rate >= 32 && sampleRate < 32000))
            sampleRate = sampleRate == 48000 ? 48000 : 44100;
        return ["-c:a", "libmp3lame", "-compression_level", "0", "-abr", options.Mode == Mp3Mode.Average ? "1" : "0",
            "-b:a", Value() + "k", "-ar", sampleRate.ToString(CultureInfo.InvariantCulture)];
    }

    private string Value() => options.Quality.ToString("0.#", CultureInfo.InvariantCulture);

    private sealed class AudioInfo(double duration, int streams, string codec, int sampleRate, int channels)
    {
        public double Duration { get; } = duration;
        public int Streams { get; } = streams;
        public string Codec { get; } = codec;
        public int SampleRate { get; } = sampleRate;
        public int Channels { get; } = channels;
    }

    private async Task<AudioInfo> ProbeAsync(string path, CancellationToken token)
    {
        double duration = 0;
        string codec = null;
        int streams = 0, rate = 0, channels = 0;
        await RunAsync(ffprobe, ["-v", "error", "-select_streams", "a", "-show_entries",
            "format=duration:stream=codec_name,sample_rate,channels", "-of", "default=noprint_wrappers=1", path],
            line =>
            {
                if (line.StartsWith("duration=")) double.TryParse(line.Substring(9), NumberStyles.Float, CultureInfo.InvariantCulture, out duration);
                else if (line.StartsWith("codec_name=")) { codec = line.Substring(11); streams++; }
                else if (line.StartsWith("sample_rate=")) int.TryParse(line.Substring(12), out rate);
                else if (line.StartsWith("channels=")) int.TryParse(line.Substring(9), out channels);
            }, token).ConfigureAwait(false);
        if (streams == 0 || duration <= 0 || rate <= 0 || channels <= 0)
            throw new InvalidDataException("Could not verify the audio stream and its duration.");
        return new(duration, streams, codec, rate, channels);
    }

    private Task RunFfmpegAsync(string[] args, double duration, Action<double> progress, CancellationToken token) =>
        RunAsync(ffmpeg, ["-hide_banner", "-nostdin", "-v", "error", "-xerror", "-n",
            "-progress", "pipe:1", "-threads", "1", "-filter_threads", "1", .. args], line =>
            {
                if (progress != null && duration > 0 && line.StartsWith("out_time_us=") &&
                    long.TryParse(line.Substring(12), NumberStyles.Integer, CultureInfo.InvariantCulture, out long time))
                    progress(Math.Max(0, Math.Min(1, time / (1_000_000 * duration))));
            }, token);

    private static async Task RunAsync(string executable, string[] args, Action<string> output, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using Process process = Process.Start(new ProcessStartInfo(executable, string.Join(" ", args.Select(Quote)))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        });
        using CancellationTokenRegistration registration = token.Register(() =>
        {
            try { process.Kill(); }
            catch (Exception error) when (error is InvalidOperationException or Win32Exception) { }
        });
        string lastError = null;
        await Task.WhenAll(ReadLinesAsync(process.StandardOutput, output), ReadLinesAsync(process.StandardError, line =>
        {
            if (!string.IsNullOrWhiteSpace(line)) lastError = line.Trim();
        })).ConfigureAwait(false);
        process.WaitForExit();
        token.ThrowIfCancellationRequested();
        if (process.ExitCode != 0)
            throw new InvalidDataException($"{Path.GetFileNameWithoutExtension(executable)}: {lastError ?? $"exit code {process.ExitCode}"}");
    }

    private static async Task ReadLinesAsync(StreamReader reader, Action<string> read)
    {
        string line;
        while ((line = await reader.ReadLineAsync().ConfigureAwait(false)) != null) read?.Invoke(line);
    }

    private static string Quote(string value) => "\"" +
        Regex.Replace(value, "(\\\\*)\"|(\\\\+)$", match =>
            new string('\\', match.Length * 2 - (match.Value.EndsWith("\"") ? 1 : 0)) +
            (match.Value.EndsWith("\"") ? "\"" : "")) + "\"";

    private static void VerifyDuration(double input, double output)
    {
        if (Math.Abs(input - output) > 0.35)
            throw new InvalidDataException("The output duration does not match the source.");
    }

    private static void DeleteTemporary(string path)
    {
        try { File.Delete(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}
