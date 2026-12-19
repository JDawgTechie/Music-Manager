using System.ComponentModel;
using System.Windows.Media.Imaging;

namespace MusicManager;

internal enum ArtFormat { Jpeg, Png }

internal readonly struct ArtOptions
{
    public const int DefaultSize = 800;
    public const int MaximumSize = 8192;

    public ArtOptions(int width, int height, ArtFormat format)
    {
        Width = width;
        Height = height;
        Format = format;
    }

    public int Width { get; }
    public int Height { get; }
    public ArtFormat Format { get; }
    public string FormatName => Format == ArtFormat.Jpeg ? "Baseline JPEG" : "PNG";
    public static bool IsValidSize(int value) => value >= 1 && value <= MaximumSize;

    public (int Width, int Height) Fit(int width, int height)
    {
        double scale = Math.Min(1, Math.Min((double)Width / width, (double)Height / height));
        return (Math.Max(1, (int)Math.Round(width * scale)), Math.Max(1, (int)Math.Round(height * scale)));
    }
}

internal sealed class ArtSpecification(string dimensions, string format)
{
    public string Dimensions { get; } = dimensions;
    public string Format { get; } = format;
    public string DisplayText => string.IsNullOrEmpty(Dimensions) ? Format : $"{Dimensions} · {Format}";
}

internal sealed class ArtworkDetails(int width, int height, string format, int byteCount)
{
    public string DisplayText
    {
        get
        {
            string size = byteCount < 1024 ? $"{byteCount:N0} B" : $"{byteCount / 1024d:N0} KB";
            string imageFormat = format is "Baseline JPEG" or "Non-baseline JPEG" ? "JPEG" : format;
            return $"{width} x {height} pixels\n{size}   ({imageFormat})";
        }
    }
}

internal sealed class ArtworkChange(byte[] bytes, BitmapSource thumbnail, ArtworkDetails details)
{
    public byte[] Bytes { get; } = bytes;
    public BitmapSource Thumbnail { get; } = thumbnail;
    public ArtworkDetails Details { get; } = details;
    public bool RemovesArtwork => Bytes == null;
}

internal sealed class ArtRow : INotifyPropertyChanged, IArtworkDropRow
{
    public ArtRow(MusicTrack track, ArtSpecification current = null, ArtSpecification target = null,
        bool dimensionsChanged = false, bool formatChanged = false)
    {
        Track = track;
        CurrentArt = current;
        TargetArt = target;
        DimensionsChanged = dimensionsChanged;
        FormatChanged = formatChanged;
        track.PropertyChanged += TrackChanged;
    }

    internal MusicTrack Track { get; }
    MusicTrack IArtworkDropRow.Track => Track;
    public string Path => Track.Path;
    public string FileName => Track.FileName;
    public string Album => Track.Album;
    public ArtSpecification CurrentArt { get; }
    public ArtSpecification TargetArt { get; }
    public string Current => CurrentArt?.DisplayText;
    public string Target => TargetArt?.DisplayText;
    public bool DimensionsChanged { get; }
    public bool FormatChanged { get; }
    public BitmapSource Thumbnail => Track.Thumbnail;
    public string Status { get; private set; }
    public bool Added { get; private set; }
    public bool IsDropTarget { get; private set; }
    internal ArtRow[] RemovalRows { get; private set; } = [];
    internal bool RemovalBetweenRows { get; private set; }
    public int RemovalCount => RemovalRows.Length;
    public string RemovalHint => RemovalCount == 1 ? "Remove album art from this file" : $"Remove album art from {RemovalCount:N0} files";

    public event PropertyChangedEventHandler PropertyChanged;

    private void TrackChanged(object sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MusicTrack.Album) or nameof(MusicTrack.Thumbnail) or nameof(MusicTrack.Path) or nameof(MusicTrack.FileName))
            PropertyChanged?.Invoke(this, e);
    }
    internal void StopTracking() => Track.PropertyChanged -= TrackChanged;

    public void SetDropTarget(bool value)
    {
        IsDropTarget = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsDropTarget)));
    }

    public void SetRemovalRows(ArtRow[] rows, bool betweenRows = false)
    {
        RemovalBetweenRows = betweenRows;
        if (RemovalCount == rows.Length && RemovalRows.SequenceEqual(rows)) return;
        RemovalRows = rows;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RemovalCount)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RemovalHint)));
    }

    public void SetArtwork(BitmapSource thumbnail, string status)
    {
        Track.SetThumbnail(thumbnail);
        Added = thumbnail != null;
        SetStatus(status);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Added)));
    }

    public void SetStatus(string status)
    {
        Status = status;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Status)));
    }
}
