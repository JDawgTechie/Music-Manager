using System.ComponentModel;
using System.IO;
using System.Windows.Data;
using System.Windows.Media.Imaging;

namespace MusicManager;

internal interface IArtworkDropRow
{
    MusicTrack Track { get; }
    void SetDropTarget(bool active);
}

internal sealed class MusicTrack(string path) : INotifyPropertyChanged, IArtworkDropRow
{
    MusicTrack IArtworkDropRow.Track => this;
    public string Path { get; private set; } = path;
    public string FileName => System.IO.Path.GetFileName(Path);
    public string FileExtension => System.IO.Path.GetExtension(Path);
    public bool IsRenaming { get; private set; }
    public IReadOnlyDictionary<string, string> Tags { get; private set; } = MusicTags.Empty;
    public string this[string key] => Tags.TryGetValue(key, out string value) ? value : "";
    public string Album => this["Album"];
    public BitmapSource Thumbnail { get; private set; }
    public bool IsDropTarget { get; private set; }
    internal string ArtworkKey { get; set; }
    internal ArtworkDetails ArtworkDetails { get; set; }
    internal bool HasArtwork => ArtworkKey != null;
    public string Status { get; private set; }
    public event PropertyChangedEventHandler PropertyChanged;

    public void SetRenaming(bool value)
    {
        IsRenaming = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsRenaming)));
    }

    public bool Rename(string stem)
    {
        if (string.IsNullOrWhiteSpace(stem) || stem is "." or ".." ||
            stem.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0)
            throw new ArgumentException("Enter a valid file name");

        string destination = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Path), stem + FileExtension);
        if (string.Equals(Path, destination, StringComparison.Ordinal)) return false;
        File.Move(Path, destination);
        Path = destination;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Path)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(FileName)));
        return true;
    }

    public void SetTags(IReadOnlyDictionary<string, string> tags)
    {
        Tags = tags;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Tags)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(Binding.IndexerName));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Album)));
    }

    public void SetThumbnail(BitmapSource thumbnail)
    {
        Thumbnail = thumbnail;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Thumbnail)));
    }

    public void SetDropTarget(bool active)
    {
        IsDropTarget = active;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsDropTarget)));
    }

    public void SetStatus(string status)
    {
        Status = status;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Status)));
    }
}
