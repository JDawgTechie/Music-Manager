using System.ComponentModel;
using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Microsoft.Win32;

namespace MusicManager;

public partial class TagEditorWindow : Window
{
    private const string MixedValue = "<different>";
    private readonly ObservableCollection<FieldEntry> entries;
    private readonly ArtOptions artOptions;
    private readonly bool supportsId3;

    internal TagEditorWindow(Window owner, MusicTrack[] tracks, ArtOptions artOptions)
    {
        InitializeComponent();
        Owner = owner;
        WindowChromeService.Attach(this, Frame);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        this.artOptions = artOptions;
        supportsId3 = tracks.All(track => Id3Fields.CanEdit(track.Path));
        var defaults = MusicTags.DefaultFields.ToArray();
        var defaultKeys = new HashSet<string>(defaults.Select(field => field.Key));
        var populated = tracks.SelectMany(track => track.Tags.Where(item => item.Value.Length > 0).Select(item => item.Key))
            .Distinct().Where(key => !defaultKeys.Contains(key)).Select(MusicTags.GetField)
            .Where(field => field != null).OrderBy(field => field.Label, StringComparer.CurrentCultureIgnoreCase);
        entries = new ObservableCollection<FieldEntry>(defaults.Concat(populated).Select(field =>
        {
            string[] values = tracks.Select(track => track.Tags.TryGetValue(field.Key, out string value) ? value : "")
                .Distinct(StringComparer.Ordinal).Take(2).ToArray();
            return new FieldEntry(field, values.Length == 1 ? values[0] : MixedValue);
        }));
        SelectionText.Text = tracks.Length == 1 ? tracks[0].FileName : $"{tracks.Length:N0} files selected";
        MixedHint.Visibility = entries.Any(entry => entry.Original == MixedValue) ? Visibility.Visible : Visibility.Collapsed;
        FieldsList.ItemsSource = entries;
        bool hasArtwork = tracks.Any(track => track.HasArtwork);
        bool differentArtwork = tracks.Select(track => track.ArtworkKey).Distinct().Skip(1).Any();
        ClearArtworkButton.Visibility = hasArtwork ? Visibility.Visible : Visibility.Collapsed;
        ArtworkPreview.Source = differentArtwork ? null : tracks[0].Thumbnail;
        ArtworkStatus.Text = differentArtwork ? "Different artwork" :
            tracks[0].ArtworkDetails?.DisplayText ?? (hasArtwork ? "Unreadable artwork" : "No album art");
    }

    internal (MusicTagField Field, string Value)[] Changes { get; private set; } = [];
    internal ArtworkChange PendingArtwork { get; private set; }

    private void ClearAll_Click(object sender, RoutedEventArgs e)
    {
        foreach (FieldEntry entry in entries) entry.Text = "";
        ErrorText.Text = "";
    }

    private void AddField_Click(object sender, RoutedEventArgs e)
    {
        var shown = new HashSet<string>(entries.Select(entry => entry.Field.Key));
        bool hasRating = shown.Any(key => key.StartsWith("POPM:", StringComparison.Ordinal));
        var available = MusicTags.AvailableFields(supportsId3)
            .Where(field => !shown.Contains(field.Key) &&
                !(hasRating && field.Key.StartsWith("POPM:", StringComparison.Ordinal)))
            .OrderBy(field => field.Label, StringComparer.CurrentCultureIgnoreCase).ToArray();
        var picker = new TagFieldPickerWindow(this, available);
        if (picker.ShowDialog() != true) return;
        FieldEntry[] added = picker.SelectedFields.Select(field => new FieldEntry(field, "")).ToArray();
        foreach (FieldEntry entry in added) entries.Add(entry);
        FieldsList.UpdateLayout();
        if (FieldsList.ItemContainerGenerator.ContainerFromItem(added[0]) is FrameworkElement item)
        {
            item.BringIntoView();
            item.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        }
    }

    private void FieldGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged || sender is not UniformGrid grid) return;
        int columns = Math.Max(2, (int)(e.NewSize.Width / 270));
        if (grid.Columns != columns) grid.Columns = columns;
    }

    private void ClearArtwork_Click(object sender, RoutedEventArgs e)
    {
        PendingArtwork = new ArtworkChange(null, null, null);
        ArtworkPreview.Source = null;
        ArtworkStatus.Text = "Artwork will be removed on Save.";
        ClearArtworkButton.Visibility = Visibility.Collapsed;
    }

    private async void AddArtwork_Click(object sender, RoutedEventArgs e)
    {
        OpenFileDialog picker = new()
        {
            Title = "Choose Album Art",
            Filter = "Image files|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.tif;*.tiff;*.webp|All files|*.*"
        };
        if (picker.ShowDialog(this) == true) await LoadArtworkAsync(picker.FileName);
    }

    private void Artwork_DragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        e.Effects = AddArtworkButton.IsEnabled && (e.AllowedEffects & DragDropEffects.Copy) != 0 &&
            ArtworkImages.DropImagePath(e.Data) != null ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void Artwork_Drop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        e.Handled = true;
        if (AddArtworkButton.IsEnabled && (e.AllowedEffects & DragDropEffects.Copy) != 0 &&
            ArtworkImages.DropImagePath(e.Data) is string imagePath)
            await LoadArtworkAsync(imagePath);
    }

    private async Task LoadArtworkAsync(string imagePath)
    {
        SaveButton.IsEnabled = AddArtworkButton.IsEnabled = ClearArtworkButton.IsEnabled = false;
        try
        {
            PendingArtwork = await Task.Run(() =>
            {
                byte[] bytes = ArtworkImages.Normalize(File.ReadAllBytes(imagePath), artOptions);
                var (width, height, format, _, _) = ArtworkImages.Describe(bytes, artOptions.Format);
                return new ArtworkChange(bytes, ArtworkImages.Thumbnail(bytes), new ArtworkDetails(width, height, format, bytes.Length));
            });
            ArtworkPreview.Source = PendingArtwork.Thumbnail;
            ArtworkStatus.Text = PendingArtwork.Details.DisplayText + "\nNew artwork will be applied on Save";
            ClearArtworkButton.Visibility = Visibility.Visible;
            ErrorText.Text = "";
        }
        catch (Exception error) when (AudioArtwork.IsFileError(error))
        {
            ErrorText.Text = $"Could not open the image. {error.Message}";
        }
        finally { SaveButton.IsEnabled = AddArtworkButton.IsEnabled = ClearArtworkButton.IsEnabled = true; }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var changes = entries.Where(entry => entry.Text != entry.Original && entry.Text != MixedValue)
            .Select(entry => (entry.Field, Value: entry.Text.Trim())).ToArray();
        foreach (var (field, value) in changes)
        {
            if (field.IsValid(value)) continue;
            ErrorText.Text = field.Key switch
            {
                "Year" => "Enter a whole number for Year.",
                "Track" or "Disc" => $"Enter a whole number for {field.Label}, or a number and total such as 2/12.",
                _ when field.Key.StartsWith("POPM:", StringComparison.Ordinal) => "Enter a rating from 0 to 255.",
                _ => $"Enter a valid value for {field.Label}."
            };
            return;
        }
        Changes = changes;
        DialogResult = true;
    }

    private void Input_Focused(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is TextBox { Text: MixedValue } input) input.SelectAll();
    }

    private void ClearField_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { TemplatedParent: TextBox input })
        {
            input.SetCurrentValue(TextBox.TextProperty, "");
            input.Focus();
        }
    }

    private sealed class FieldEntry(MusicTagField field, string original) : INotifyPropertyChanged
    {
        public MusicTagField Field { get; } = field;
        public string Label => Field.Label;
        public string Original { get; } = original;
        private string text = original;
        public event PropertyChangedEventHandler PropertyChanged;
        public string Text
        {
            get => text;
            set
            {
                if (value == text) return;
                text = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Text)));
            }
        }
    }
}
