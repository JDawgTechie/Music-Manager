using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;
using MediaFile = TagLib.File;

namespace MusicManager;

internal static class AudioArtwork
{
    internal static readonly HashSet<string> AudioExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp3", ".flac", ".m4a", ".m4b", ".wav", ".aif", ".aiff", ".ogg", ".oga", ".opus",
        ".wma", ".ape", ".wv", ".dsf", ".mpc", ".aac"
    };

    internal static bool IsAudio(string path)
    {
        if (!AudioExtensions.Contains(Path.GetExtension(path))) return false;
        string name = Path.GetFileName(path);
        return !name.StartsWith(".album-art-", StringComparison.OrdinalIgnoreCase) &&
            !name.StartsWith(".music-manager-", StringComparison.OrdinalIgnoreCase);
    }

    public static List<string> CollectAudioPaths(string source, Action<string, Exception> recordIssue, CancellationToken token)
    {
        List<string> paths = new();
        Stack<string> pending = new();
        pending.Push(source);
        while (pending.Count > 0)
        {
            token.ThrowIfCancellationRequested();
            string folder = pending.Pop();
            try
            {
                foreach (string entry in Directory.EnumerateFileSystemEntries(folder))
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        FileAttributes attributes = File.GetAttributes(entry);
                        if ((attributes & FileAttributes.ReparsePoint) != 0) continue;
                        if ((attributes & FileAttributes.Directory) != 0) pending.Push(entry);
                        else if (IsAudio(entry)) paths.Add(entry);
                    }
                    catch (Exception error) when (IsFileError(error)) { recordIssue(entry, error); }
                }
            }
            catch (Exception error) when (IsFileError(error)) { recordIssue(folder, error); }
        }
        return paths;
    }

    public static bool IsFileError(Exception error) => error is IOException or UnauthorizedAccessException
        or InvalidOperationException or ArgumentException or NotSupportedException or FormatException or COMException
        or TagLib.CorruptFileException or TagLib.UnsupportedFormatException or System.Security.SecurityException;

    public static (MusicTrack Track, ArtRow Repair, ArtRow Missing) Inspect(string path, ArtOptions options,
        ConcurrentDictionary<string, Lazy<CoverPreview>> previews)
    {
        using MediaFile file = MediaFile.Create(path, TagLib.ReadStyle.None);
        if (file.PossiblyCorrupt) throw new InvalidDataException("This audio file was reported as damaged.");
        MusicTrack track = new(path);
        track.SetTags(MusicTags.Read(file));
        TagLib.IPicture cover = SelectCover(file.Tag.Pictures);
        if (cover == null) return (track, null, new ArtRow(track));
        byte[] bytes = cover.Data.Data;
        track.ArtworkKey = ArtworkImages.Fingerprint(bytes);
        if (!previews.TryGetValue(track.ArtworkKey, out Lazy<CoverPreview> preview))
            preview = previews.GetOrAdd(track.ArtworkKey, new Lazy<CoverPreview>(() => ReadPreview(bytes, options.Format)));
        CoverPreview artwork = preview.Value;
        var (width, height, format, matches, details, thumbnail, issue) = artwork.Value;
        track.ArtworkDetails = details;
        if (issue != null)
        {
            ArtRow unreadable = new(track, new ArtSpecification(null, "Unreadable image"),
                new ArtSpecification($"{options.Width} × {options.Height} max", options.FormatName));
            unreadable.SetStatus(issue);
            return (track, unreadable, null);
        }

        track.SetThumbnail(thumbnail);
        var target = options.Fit(width, height);
        bool dimensionsChanged = (width, height) != target;
        if (!dimensionsChanged && matches) return (track, null, null);
        ArtRow row = new(track, new ArtSpecification($"{width} × {height}", format),
            new ArtSpecification($"{target.Width} × {target.Height}", options.FormatName),
            dimensionsChanged, formatChanged: !matches);
        return (track, row, null);
    }

    internal readonly struct CoverPreview(int width, int height, string format, bool matches,
        ArtworkDetails details, BitmapSource thumbnail, string issue)
    {
        public (int Width, int Height, string Format, bool Matches, ArtworkDetails Details, BitmapSource Thumbnail, string Issue)
            Value { get; } = (width, height, format, matches, details, thumbnail, issue);
    }

    private static CoverPreview ReadPreview(byte[] bytes, ArtFormat targetFormat)
    {
        ArtworkDetails details = null;
        try
        {
            var (width, height, format, matches, orientation) = ArtworkImages.Describe(bytes, targetFormat);
            details = new ArtworkDetails(width, height, format, bytes.Length);
            return new CoverPreview(width, height, format, matches, details, ArtworkImages.Thumbnail(bytes, orientation), null);
        }
        catch (Exception error) when (IsFileError(error))
        {
            return new CoverPreview(0, 0, null, false, details, null, error.Message);
        }
    }

    public static (string ArtworkKey, ArtworkDetails Details) WriteCover(string path, ArtOptions options, byte[] addedArt, CancellationToken token,
        bool remove = false, bool replaceExisting = false)
    {
        string artworkKey = null;
        ArtworkDetails details = null;
        EditFile(path, token, original =>
        {
            var edit = PrepareCover(original, options, addedArt, remove, replaceExisting);
            artworkKey = edit.ArtworkKey;
            details = edit.Details;
            return (edit.Apply, edit.Verify);
        });
        return (artworkKey, details);
    }

    internal static (Action<MediaFile> Apply, Action<MediaFile> Verify, string ArtworkKey, ArtworkDetails Details) PrepareCover(
        MediaFile original, ArtOptions options, byte[] addedArt, bool remove, bool replaceExisting)
    {
        TagLib.IPicture[] pictures = original.Tag.Pictures;
        TagLib.IPicture cover = SelectCover(pictures);
        string artworkKey = null;
        ArtworkDetails details = null;
        TagLib.IPicture[] updated;
        if (remove)
        {
            updated = pictures.Where(picture => !IsEmbedded(picture)).ToArray();
            if (updated.Length == pictures.Length) return default;
        }
        else
        {
            if (addedArt != null && cover != null && !replaceExisting)
                throw new IOException("This file already has artwork. Rescan to refresh the list.");
            if (addedArt == null && cover == null) throw new IOException("The original artwork is missing. Rescan to refresh the list.");
            byte[] originalArt = cover?.Data.Data;
            byte[] data = addedArt ?? ArtworkImages.Normalize(originalArt, options);
            artworkKey = ArtworkImages.Fingerprint(data);
            var (width, height, format, matches, orientation) = ArtworkImages.Describe(data, options.Format);
            if (!matches || width > options.Width || height > options.Height || orientation != 1)
                throw new InvalidDataException("The saved album art did not match the selected size and format.");
            details = new ArtworkDetails(width, height, format, data.Length);
            if (ReferenceEquals(data, originalArt)) return (null, null, artworkKey, details);
            TagLib.Picture replacement = new(new TagLib.ByteVector(data))
            {
                MimeType = options.Format == ArtFormat.Jpeg ? "image/jpeg" : "image/png",
                Type = cover?.Type ?? TagLib.PictureType.FrontCover,
                Description = cover?.Description ?? ""
            };
            int position = cover == null ? pictures.Length : Array.IndexOf(pictures, cover);
            updated = cover == null ? pictures.Concat(new[] { replacement }).ToArray() : pictures.ToArray();
            updated[position] = replacement;
        }
        return (staged => staged.Tag.Pictures = updated, verified =>
        {
            TagLib.IPicture[] written = verified.Tag.Pictures;
            if (written.Length != updated.Length ||
                !written.Zip(updated, (actual, expected) => actual.Data.Data.SequenceEqual(expected.Data.Data)).All(equal => equal))
                throw new InvalidDataException("The saved artwork did not match the requested change.");
        }, artworkKey, details);
    }

    internal static void EditFile(string path, CancellationToken token,
        Func<MediaFile, (Action<MediaFile> Apply, Action<MediaFile> Verify)> prepare)
    {
        string temporaryPath = Path.Combine(Path.GetDirectoryName(path), $".music-manager-{Guid.NewGuid():N}{Path.GetExtension(path)}");
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("This audio file is a link. Select the original file's folder.");
            using FileStream original = new(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            var stamp = (original.Length, File.GetLastWriteTimeUtc(path));
            (Action<MediaFile> Apply, Action<MediaFile> Verify) edit;
            using (MediaFile file = MediaFile.Create(path, TagLib.ReadStyle.None))
            {
                if (file.PossiblyCorrupt) throw new InvalidDataException("This audio file was reported as damaged.");
                edit = prepare(file);
            }
            if (edit.Apply == null) return;

            token.ThrowIfCancellationRequested();
            File.Copy(path, temporaryPath);
            using (MediaFile file = MediaFile.Create(temporaryPath, TagLib.ReadStyle.None))
            {
                edit.Apply(file);
                file.Save();
            }
            using (MediaFile verified = MediaFile.Create(temporaryPath, TagLib.ReadStyle.Average))
            {
                if (verified.PossiblyCorrupt || verified.Properties == null ||
                    (verified.Properties.MediaTypes & TagLib.MediaTypes.Audio) == 0)
                    throw new InvalidDataException("Could not verify the audio in the edited file.");
                edit.Verify(verified);
            }
            token.ThrowIfCancellationRequested();
            FileInfo candidate = new(path);
            if ((candidate.Length, candidate.LastWriteTimeUtc) != stamp)
                throw new IOException("This audio file changed during the edit. Rescan before retrying.");
            File.Replace(temporaryPath, path, null);
        }
        finally
        {
            try { File.Delete(temporaryPath); }
            catch (Exception error) when (IsFileError(error)) { }
        }
    }

    private static TagLib.IPicture SelectCover(TagLib.IPicture[] pictures)
    {
        TagLib.IPicture firstEmbedded = null;
        foreach (TagLib.IPicture picture in pictures)
        {
            if (!IsEmbedded(picture)) continue;
            if (picture.Type == TagLib.PictureType.FrontCover) return picture;
            firstEmbedded ??= picture;
        }
        return firstEmbedded;
    }

    private static bool IsEmbedded(TagLib.IPicture picture) => picture.MimeType != "-->" && picture.Data.Count > 0;
}
