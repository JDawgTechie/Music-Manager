using System.Globalization;
using System.IO;
using MediaFile = TagLib.File;

namespace MusicManager;

internal sealed class MusicTagField(string key, string label, Func<MediaFile, string> read,
    Action<MediaFile, string> write, Func<string, bool> validate = null)
{
    public string Key { get; } = key;
    public string Label { get; } = label;
    public string Read(MediaFile file) => read(file) ?? "";
    public void Write(MediaFile file, string value) => write(file, value);
    public bool IsValid(string value) => value.Length == 0 || validate == null || validate(value);
}

internal static class MusicTags
{
    private static readonly TagLib.ByteVector EncodedByFrame = TagLib.ByteVector.FromString("TENC", TagLib.StringType.Latin1);
    private static readonly TagLib.ByteVector EncodedByAtom = TagLib.ByteVector.FromString("©enc", TagLib.StringType.Latin1);

    private const int DefaultFieldCount = 9;
    private static readonly MusicTagField[] Fields =
    [
        new("Artist", "Artist", file => Join(file.Tag.Performers), (file, value) => file.Tag.Performers = Split(value)),
        new("Title", "Title", file => file.Tag.Title, (file, value) => file.Tag.Title = value),
        new("Album", "Album", ReadAlbum, WriteAlbum),
        new("Track", "Track", file => NumberPair(file.Tag.Track, file.Tag.TrackCount), (file, value) => WriteNumber(file, value, false), IsNumberPair),
        new("Year", "Year", file => Number(file.Tag.Year), (file, value) => file.Tag.Year = ParseNumber(value), IsNumber),
        new("Genre", "Genre", file => Join(file.Tag.Genres), (file, value) => file.Tag.Genres = Split(value)),
        new("Disc", "Disc", file => NumberPair(file.Tag.Disc, file.Tag.DiscCount), (file, value) => WriteNumber(file, value, true), IsNumberPair),
        new("AlbumArtist", "Album Artist", file => Join(file.Tag.AlbumArtists), (file, value) => file.Tag.AlbumArtists = Split(value)),
        new("Composer", "Composer", file => Join(file.Tag.Composers), (file, value) => file.Tag.Composers = Split(value)),
        new("Comment", "Comment", file => file.Tag.Comment, (file, value) => file.Tag.Comment = value),
        new("EncodedBy", "Encoded By", ReadEncodedBy, WriteEncodedBy),
        new("ISRC", "ISRC", file => file.Tag.ISRC, (file, value) => file.Tag.ISRC = value)
    ];

    public static IEnumerable<MusicTagField> DefaultFields => Fields.Take(DefaultFieldCount);

    public static IEnumerable<MusicTagField> AvailableFields(bool supportsId3) =>
        Fields.Skip(DefaultFieldCount).Concat(supportsId3 ? Id3Fields.Available : []);

    public static MusicTagField GetField(string key) =>
        Fields.FirstOrDefault(field => field.Key == key) ?? Id3Fields.FromKey(key);

    public static IReadOnlyDictionary<string, string> Read(MediaFile file)
    {
        var values = Fields.ToDictionary(field => field.Key, field => field.Read(file));
        foreach (MusicTagField field in Id3Fields.Existing(file))
        {
            string value = field.Read(file);
            if (value.Length > 0) values[field.Key] = value;
        }
        return values;
    }

    public static IReadOnlyDictionary<string, string> Empty { get; } = Fields.ToDictionary(field => field.Key, _ => "");

    public static IReadOnlyDictionary<string, string> Write(string path, (MusicTagField Field, string Value)[] changes,
        CancellationToken token, ArtOptions artOptions, ArtworkChange artwork)
    {
        IReadOnlyDictionary<string, string> result = null;
        AudioArtwork.EditFile(path, token, original =>
        {
            var before = Read(original);
            var pending = changes.Where(change => !Matches(change.Field.Key, change.Value, change.Field.Read(original))).ToArray();
            var artEdit = artwork == null ? default : AudioArtwork.PrepareCover(original, artOptions, artwork.Bytes, artwork.RemovesArtwork, true);
            if (pending.Length == 0 && artEdit.Apply == null)
            {
                result = before;
                return default;
            }
            byte[][] pictures = artEdit.Verify == null ? original.Tag.Pictures.Select(picture => picture.Data.Data).ToArray() : null;
            bool hadLegacyTag = (original.TagTypesOnDisk & TagLib.TagTypes.Id3v1) != 0;
            Dictionary<string, string> expected = before.ToDictionary(item => item.Key, item => item.Value);
            return (staged =>
            {
                if (pending.Length > 0) Id3Fields.PrepareMp3Write(staged);
                foreach (var (field, value) in pending)
                {
                    field.Write(staged, value);
                    string written = field.Read(staged);
                    if (!Matches(field.Key, value, written))
                        throw new InvalidDataException($"This file could not store the requested {field.Label}.");
                    expected[field.Key] = written;
                }
                artEdit.Apply?.Invoke(staged);
            },
            verified =>
            {
                if (pending.Length > 0 && verified is TagLib.Mpeg.AudioFile &&
                    ((verified.TagTypesOnDisk & TagLib.TagTypes.Id3v1) != 0) != hadLegacyTag)
                    throw new InvalidDataException("The saved ID3v1 tag status could not be verified.");
                var actual = Read(verified);
                foreach (string key in expected.Keys.Union(actual.Keys))
                {
                    expected.TryGetValue(key, out string saved);
                    actual.TryGetValue(key, out string reopened);
                    if ((saved ?? "") != (reopened ?? ""))
                        throw new InvalidDataException($"The saved {GetField(key).Label} could not be verified.");
                }
                if (artEdit.Verify != null) artEdit.Verify(verified);
                else
                {
                    TagLib.IPicture[] writtenPictures = verified.Tag.Pictures;
                    if (writtenPictures.Length != pictures.Length ||
                        !writtenPictures.Zip(pictures, (picture, bytes) => picture.Data.Data.SequenceEqual(bytes)).All(equal => equal))
                        throw new InvalidDataException("The embedded album art changed during the edit.");
                }
                result = actual;
            });
        });
        return result;
    }

    private static string ReadAlbum(MediaFile file)
    {
        string album = file.Tag.Album;
        return string.IsNullOrEmpty(album) && file is TagLib.Riff.File &&
            file.GetTag(TagLib.TagTypes.RiffInfo) is TagLib.Riff.InfoTag info
            ? info.GetValuesAsStrings("IPRD").FirstOrDefault() : album;
    }

    private static void WriteAlbum(MediaFile file, string value)
    {
        file.Tag.Album = value;
        if (file is TagLib.Riff.File && file.GetTag(TagLib.TagTypes.RiffInfo) is TagLib.Riff.InfoTag info &&
            info.GetValuesAsStrings("IPRD").Length > 0)
            info.SetValue("IPRD", value);
    }

    private static TagLib.Tag EncodingTag(MediaFile file) =>
        file.GetTag(TagLib.TagTypes.Id3v2) ?? file.GetTag(TagLib.TagTypes.Xiph) ??
        file.GetTag(TagLib.TagTypes.Apple) ?? file.GetTag(TagLib.TagTypes.Asf) ?? file.GetTag(TagLib.TagTypes.Ape);

    private static string ReadEncodedBy(MediaFile file) => EncodingTag(file) switch
    {
        TagLib.Id3v2.Tag id3 => id3.GetTextAsString(EncodedByFrame),
        TagLib.Ogg.XiphComment xiph => xiph.GetFirstField("ENCODEDBY"),
        TagLib.Ogg.GroupedComment group => group.Comments.Select(comment => comment.GetFirstField("ENCODEDBY")).FirstOrDefault(value => !string.IsNullOrEmpty(value)),
        TagLib.Mpeg4.AppleTag apple => apple.GetText(EncodedByAtom)?.FirstOrDefault(),
        TagLib.Asf.Tag asf => asf.GetDescriptorString("WM/EncodedBy"),
        TagLib.Ape.Tag ape => ape.GetItem("Encoded By")?.ToString(),
        _ => ""
    };

    private static void WriteEncodedBy(MediaFile file, string value)
    {
        switch (EncodingTag(file))
        {
            case TagLib.Id3v2.Tag id3:
                if (value.Length == 0) id3.RemoveFrames(EncodedByFrame);
                else id3.SetTextFrame(EncodedByFrame, value);
                break;
            case TagLib.Ogg.XiphComment xiph: xiph.SetField("ENCODEDBY", value); break;
            case TagLib.Ogg.GroupedComment group:
                foreach (TagLib.Ogg.XiphComment comment in group.Comments) comment.SetField("ENCODEDBY", value);
                break;
            case TagLib.Mpeg4.AppleTag apple: apple.SetText(EncodedByAtom, value); break;
            case TagLib.Asf.Tag asf: asf.SetDescriptorString(value, "WM/EncodedBy"); break;
            case TagLib.Ape.Tag ape: ape.SetValue("Encoded By", value); break;
            default: throw new NotSupportedException("This file format does not support Encoded By.");
        }
    }

    private static string Join(string[] values) => string.Join("; ", values ?? []);
    private static string[] Split(string value) => value.Split(';').Select(item => item.Trim()).Where(item => item.Length > 0).ToArray();
    private static string Number(uint value) => value == 0 ? "" : value.ToString(CultureInfo.InvariantCulture);
    private static string NumberPair(uint value, uint total) => total == 0 ? Number(value) : $"{value}/{total}";
    private static bool IsNumber(string value) => uint.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out _);
    private static uint ParseNumber(string value) => value.Length == 0 ? 0 : uint.Parse(value, CultureInfo.InvariantCulture);
    private static bool IsNumberPair(string value)
    {
        string[] parts = value.Split('/');
        return parts.Length <= 2 && parts.All(part => IsNumber(part.Trim()));
    }

    private static void WriteNumber(MediaFile file, string value, bool disc)
    {
        string[] parts = value.Split('/');
        uint number = ParseNumber(parts[0].Trim());
        if (disc)
        {
            file.Tag.Disc = number;
            if (parts.Length == 2 || value.Length == 0) file.Tag.DiscCount = parts.Length == 2 ? ParseNumber(parts[1].Trim()) : 0;
        }
        else
        {
            file.Tag.Track = number;
            if (parts.Length == 2 || value.Length == 0) file.Tag.TrackCount = parts.Length == 2 ? ParseNumber(parts[1].Trim()) : 0;
        }
    }

    private static bool Matches(string key, string value, string written)
    {
        if (key is "Artist" or "AlbumArtist" or "Genre" or "Composer") return Join(Split(value)) == written;
        if (key == "Year") return Number(ParseNumber(value)) == written;
        if ((key is "Track" or "Disc") && value.Length > 0)
        {
            string[] parts = value.Split('/');
            string[] actual = written.Split('/');
            return ParseNumber(parts[0].Trim()) == ParseNumber(actual[0]) &&
                (parts.Length == 1 || ParseNumber(parts[1].Trim()) == (actual.Length == 2 ? ParseNumber(actual[1]) : 0));
        }
        return value == written;
    }
}
