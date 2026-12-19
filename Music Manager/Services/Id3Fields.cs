using System.Globalization;
using TagLib.Id3v2;
using MediaFile = TagLib.File;

namespace MusicManager;

internal static class Id3Fields
{
    private const string CustomPrefix = "TXXX:";
    private const string RatingPrefix = "POPM:";
    private const string RatingOwner = "music-manager@local.invalid";

    private static readonly MusicTagField[] StandardFields =
    [
        Text("TSOA", "Album Sort"),
        Text("TSOP", "Artist Sort"),
        Text("TBPM", "Beats Per Minute", IsUnsigned),
        Text("TPE3", "Conductor"),
        Text("TIT1", "Content Group"),
        Text("TCOP", "Copyright"),
        Text("TDEN", "Encoding Time", IsTimestamp),
        Text("TSSE", "Encoding Software"),
        Text("TFLT", "File Type"),
        Text("TKEY", "Initial Key"),
        Text("TLAN", "Language"),
        Text("TEXT", "Lyricist"),
        Text("TMED", "Media Type"),
        Text("TMOO", "Mood"),
        Text("TOAL", "Original Album"),
        Text("TOPE", "Original Artist"),
        Text("TOFN", "Original Filename"),
        Text("TOLY", "Original Lyricist"),
        Text("TDOR", "Original Release Time", IsTimestamp),
        Text("TOWN", "Owner"),
        Text("TDLY", "Playlist Delay (ms)", IsUnsigned),
        Text("TPRO", "Produced Notice"),
        Text("TPUB", "Publisher (Label)"),
        Text("TRSO", "Radio Station Owner"),
        Text("TRSN", "Radio Station Name"),
        Text("TDRL", "Release Time", IsTimestamp),
        Text("TPE4", "Remixed By"),
        Text("TSST", "Set Subtitle"),
        Text("TIT3", "Subtitle"),
        Text("TDTG", "Tagging Time", IsTimestamp),
        Text("TSOT", "Title Sort"),
        Link("WOAF", "Audio File Website"),
        Link("WOAR", "Artist Website"),
        Link("WCOM", "Commercial Information Website"),
        Link("WCOP", "Copyright Website"),
        Link("WOAS", "Audio Source Website"),
        Link("WORS", "Radio Station Website"),
        Link("WPAY", "Payment Website"),
        Link("WPUB", "Publisher Website"),
        new("USLT", "Lyrics", file => ReadTag(file)?.Lyrics, (file, value) => WriteTag(file).Lyrics = value)
    ];

    private static readonly Dictionary<string, MusicTagField> ByKey = StandardFields.ToDictionary(field => field.Key);

    public static IEnumerable<MusicTagField> Available => StandardFields.Append(Rating(RatingOwner));

    public static bool CanEdit(string path) =>
        string.Equals(System.IO.Path.GetExtension(path), ".mp3", StringComparison.OrdinalIgnoreCase);

    public static IEnumerable<MusicTagField> Existing(MediaFile file)
    {
        if (ReadTag(file) is not Tag tag) yield break;
        foreach (Frame frame in tag.GetFrames())
        {
            MusicTagField field = frame switch
            {
                UserTextInformationFrame custom when !string.IsNullOrEmpty(custom.Description) => Custom(custom.Description),
                PopularimeterFrame rating => Rating(rating.User),
                _ => FromKey(frame.FrameId.ToString())
            };
            if (field != null) yield return field;
        }
    }

    public static MusicTagField FromKey(string key)
    {
        if (key.StartsWith(CustomPrefix, StringComparison.Ordinal)) return Custom(key.Substring(CustomPrefix.Length));
        if (key.StartsWith(RatingPrefix, StringComparison.Ordinal)) return Rating(key.Substring(RatingPrefix.Length));
        return ByKey.TryGetValue(key, out MusicTagField field) ? field : null;
    }

    private static MusicTagField Custom(string name) => new(CustomPrefix + name, $"{name} (Custom)",
        file => string.Join("; ", FindCustom(ReadTag(file), name)?.Text ?? []),
        (file, value) =>
        {
            Tag tag = WriteTag(file);
            UserTextInformationFrame frame = FindCustom(tag, name);
            if (value.Length == 0)
            {
                if (frame != null) tag.RemoveFrame(frame);
                return;
            }
            (frame ?? UserTextInformationFrame.Get(tag, name, true)).Text = [value];
        });

    public static void PrepareMp3Write(MediaFile file)
    {
        if (file is not TagLib.Mpeg.AudioFile) return;
        Tag tag = WriteTag(file);
        if ((file.TagTypesOnDisk & TagLib.TagTypes.Id3v1) != 0 &&
            file.GetTag(TagLib.TagTypes.Id3v1) is TagLib.Tag legacy)
            legacy.CopyTo(tag, false);
        else
            file.RemoveTags(TagLib.TagTypes.Id3v1);
        tag.Version = 4;
    }

    private static Tag ReadTag(MediaFile file) => file.GetTag(TagLib.TagTypes.Id3v2) as Tag;

    private static Tag WriteTag(MediaFile file) => file.GetTag(TagLib.TagTypes.Id3v2, true) as Tag ??
        throw new NotSupportedException("This file does not support ID3v2 fields.");

    private static UserTextInformationFrame FindCustom(Tag tag, string name) =>
        tag?.GetFrames<UserTextInformationFrame>().FirstOrDefault(frame =>
            string.Equals(frame.Description, name, StringComparison.Ordinal));

    private static MusicTagField Text(string id, string label, Func<string, bool> validate = null)
    {
        var frameId = new TagLib.ByteVector(System.Text.Encoding.ASCII.GetBytes(id));
        return new MusicTagField(id, label, file => ReadTag(file)?.GetTextAsString(frameId), (file, value) =>
        {
            Tag tag = WriteTag(file);
            if (value.Length == 0) tag.RemoveFrames(frameId);
            else tag.SetTextFrame(frameId, value);
        }, validate);
    }

    private static MusicTagField Link(string id, string label)
    {
        var frameId = new TagLib.ByteVector(System.Text.Encoding.ASCII.GetBytes(id));
        return new MusicTagField(id, label,
            file => ReadTag(file) is Tag tag ? UrlLinkFrame.Get(tag, frameId, false)?.Text.FirstOrDefault() : null,
            (file, value) =>
            {
                Tag tag = WriteTag(file);
                if (value.Length == 0) tag.RemoveFrames(frameId);
                else UrlLinkFrame.Get(tag, frameId, true).Text = [value];
            },
            value => Uri.TryCreate(value, UriKind.Absolute, out _) && value.All(character => character > ' ' && character <= '~'));
    }

    private static MusicTagField Rating(string owner) => new(RatingPrefix + owner,
        owner == RatingOwner || string.IsNullOrEmpty(owner) ? "Rating" : $"Rating ({owner})",
        file => ReadTag(file) is Tag tag
            ? PopularimeterFrame.Get(tag, owner, false)?.Rating.ToString(CultureInfo.InvariantCulture) : null,
        (file, value) =>
        {
            Tag tag = WriteTag(file);
            PopularimeterFrame frame = PopularimeterFrame.Get(tag, owner, value.Length > 0);
            if (value.Length > 0) frame.Rating = byte.Parse(value, CultureInfo.InvariantCulture);
            else if (frame != null) tag.RemoveFrame(frame);
        },
        value => byte.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out byte rating) &&
            rating.ToString(CultureInfo.InvariantCulture) == value);

    private static bool IsUnsigned(string value) => uint.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out _);

    private static bool IsTimestamp(string value) => DateTime.TryParseExact(value,
        ["yyyy", "yyyy-MM", "yyyy-MM-dd", "yyyy-MM-dd'T'HH", "yyyy-MM-dd'T'HH:mm", "yyyy-MM-dd'T'HH:mm:ss"],
        CultureInfo.InvariantCulture, DateTimeStyles.None, out _);
}
