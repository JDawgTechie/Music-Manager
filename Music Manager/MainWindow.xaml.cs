using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace MusicManager;

public partial class MainWindow : Window
{
    private static readonly int WorkerLimit = Math.Max(1, (int)(Environment.ProcessorCount * 0.8));
    private static readonly Regex LicenseListItem = new(@"^(?:\d+[.)]|\([a-z0-9]+\)|[a-z]\)|[*-])\s", RegexOptions.CultureInvariant);

    private readonly WindowSettings settings;
    private readonly List<string> explorerPaths;
    private readonly ObservableCollection<ArtRow> repairs = [];
    private readonly ObservableCollection<ArtRow> missing = [];
    private readonly List<MusicTrack> music = [];
    private readonly List<MusicColumn> musicColumns = [];
    private readonly List<string> scanIssues = [];
    private readonly ICollectionView missingView;
    private readonly DispatcherTimer artworkDragLeaveTimer;
    private readonly DispatcherTimer musicDeselectTimer;
    private readonly RowDefinition[] panes;
    private double[] dragStartingHeights;
    private double dragStartY;
    private CancellationTokenSource operation;
    private bool closeAfterOperation;
    private bool settingsNeedRescan;
    private bool configuringConversion;
    private MusicTrack renamingTrack;
    private string renameStatus;
    private IArtworkDropRow artworkDragTarget;
    private IArtworkDropRow[] artworkDropRows = [];

    [DllImport("user32.dll")]
    private static extern uint GetDoubleClickTime();

    internal MainWindow(WindowSettings settings, string[] explorerPaths = null)
    {
        this.settings = settings;
        this.explorerPaths = explorerPaths?.ToList();
        artworkDragLeaveTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(75) };
        artworkDragLeaveTimer.Tick += (_, _) =>
        {
            artworkDragLeaveTimer.Stop();
            PreviewArtworkDrop();
        };
        musicDeselectTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(GetDoubleClickTime())
        };
        musicDeselectTimer.Tick += (_, _) =>
        {
            musicDeselectTimer.Stop();
            MusicGrid.UnselectAll();
        };
        InitializeComponent();
        panes = [RepairPane, MissingPane, MusicPane];
        WindowChromeService.Attach(this, WindowFrame);
        settings.Restore(this);
        RestorePaneSizes();
        RepairGrid.ItemsSource = repairs;
        missingView = CollectionViewSource.GetDefaultView(missing);
        MissingGrid.ItemsSource = missingView;
        SortMissing(nameof(ArtRow.FileName), ListSortDirection.Ascending);
        MissingGrid.Columns[1].SortDirection = ListSortDirection.Ascending;
        musicColumns.Add(new MusicColumn(MusicFileColumn, track => track.FileName));
        foreach (MusicTagField field in MusicTags.DefaultFields)
            AddMusicTagColumn(field);
        AddMusicColumn("Status", nameof(MusicTrack.Status), track => track.Status);
        MusicGrid.ItemsSource = music;
        InitializeRemovalButtons(RepairGrid, RepairRemovalOverlay);
        InitializeRemovalButtons(MissingGrid, MissingRemovalOverlay);
        ThemeToggle.IsChecked = settings.Dark;
        ThemeLabel.Text = settings.Dark ? "Dark" : "Light";
        RefreshExplorerRegistration();
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        _ = CheckFfmpegToolsAsync(settings.ConversionToolFolder, settings.ConversionProbeFolder);
        await ScanAsync();
        if (explorerPaths == null || closeAfterOperation || !IsVisible) return;
        MusicTrack[] selected = music.Where(track => track.Status == null).ToArray();
        MusicGrid.SetSelection(selected);
    }

    private async void Scan_Click(object sender, RoutedEventArgs e) => await ScanAsync();

    private void RestorePaneSizes()
    {
        double artwork = settings.ArtworkPaneShare;
        double repair = settings.RepairPaneShare;
        if (!(artwork >= 0 && artwork <= 1 && repair >= 0 && repair <= 1)) return;
        RepairPane.Height = new GridLength(artwork * repair, GridUnitType.Star);
        MissingPane.Height = new GridLength(artwork * (1 - repair), GridUnitType.Star);
        MusicPane.Height = new GridLength(1 - artwork, GridUnitType.Star);
    }

    private double[] ReadPaneHeights() => panes.Select(pane => pane.ActualHeight).ToArray();

    private void PaneDivider_DragStarted(object sender, DragStartedEventArgs e)
    {
        dragStartingHeights = ReadPaneHeights();
        dragStartY = Mouse.GetPosition(Workspace).Y;
    }

    private void PaneDivider_DragDelta(object sender, DragDeltaEventArgs e)
    {
        if (dragStartingHeights == null) return;
        ResizePanes(sender == UpperPaneDivider ? 0 : 1, Mouse.GetPosition(Workspace).Y - dragStartY, dragStartingHeights);
    }

    private void PaneDivider_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (e.Canceled && dragStartingHeights != null) ApplyPaneHeights(dragStartingHeights);
        dragStartingHeights = null;
    }

    private void PaneDivider_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not Thumb divider) return;
        if (e.Key == Key.Escape && divider.IsDragging)
        {
            divider.CancelDrag();
            e.Handled = true;
        }
        else if (!divider.IsDragging && e.Key is Key.Up or Key.Down)
        {
            ResizePanes(divider == UpperPaneDivider ? 0 : 1, e.Key == Key.Up ? -10 : 10, ReadPaneHeights());
            e.Handled = true;
        }
    }

    private void ResizePanes(int divider, double distance, double[] startingHeights)
    {
        double[] heights = (double[])startingHeights.Clone();
        int direction = distance < 0 ? -1 : 1;
        int growing = direction > 0 ? divider : divider + 1;
        double remaining = Math.Abs(distance);
        for (int shrinking = growing + direction; shrinking >= 0 && shrinking < panes.Length && remaining > 0; shrinking += direction)
        {
            double available = Math.Max(0, heights[shrinking] - panes[shrinking].MinHeight);
            double taken = Math.Min(remaining, available);
            heights[shrinking] -= taken;
            heights[growing] += taken;
            remaining -= taken;
        }
        ApplyPaneHeights(heights);
    }

    private void ApplyPaneHeights(double[] heights)
    {
        for (int i = 0; i < panes.Length; i++)
            panes[i].Height = new GridLength(heights[i], GridUnitType.Star);
    }

    private MusicColumn AddMusicColumn(string title, string property, Func<MusicTrack, string> read, string extraTagKey = null)
    {
        DataGridTextColumn column = new()
        {
            Header = title,
            Binding = new Binding(property) { Mode = BindingMode.OneWay },
            SortMemberPath = property,
            MinWidth = 72,
            Width = new DataGridLength(72)
        };
        MusicGrid.Columns.Add(column);
        MusicColumn entry = new(column, read, extraTagKey);
        musicColumns.Add(entry);
        return entry;
    }

    private MusicColumn AddMusicTagColumn(MusicTagField field, bool extra = false)
    {
        string key = string.Concat(field.Key.Select(ch => "^[](),".Contains(ch) || char.IsWhiteSpace(ch) ? "^" + ch : ch.ToString()));
        return AddMusicColumn(field.Label, $"[{key}]", track => track[field.Key], extra ? field.Key : null);
    }

    private void RefreshMusicTagColumns()
    {
        HashSet<string> defaults = new(MusicTags.DefaultFields.Select(field => field.Key), StringComparer.Ordinal);
        var extraFields = music.SelectMany(track => track.Tags)
            .Where(tag => !string.IsNullOrEmpty(tag.Value) && !defaults.Contains(tag.Key))
            .Select(tag => tag.Key).Distinct(StringComparer.Ordinal)
            .Select(MusicTags.GetField).Where(field => field != null)
            .OrderBy(field => field.Label, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(field => field.Key, StringComparer.Ordinal)
            .ToArray();
        var needed = new HashSet<string>(extraFields.Select(field => field.Key), StringComparer.Ordinal);
        foreach (MusicColumn item in musicColumns.Where(item => item.ExtraTagKey != null && !needed.Contains(item.ExtraTagKey)).ToArray())
        {
            var sorts = CollectionViewSource.GetDefaultView(music).SortDescriptions;
            foreach (SortDescription sort in sorts.Where(sort => sort.PropertyName == item.Column.SortMemberPath).ToArray())
                sorts.Remove(sort);
            MusicGrid.Columns.Remove(item.Column);
            musicColumns.Remove(item);
        }

        var existing = musicColumns.Where(item => item.ExtraTagKey != null).ToDictionary(item => item.ExtraTagKey);
        int displayIndex = MusicFileColumn.DisplayIndex + 1 + defaults.Count;
        foreach (MusicTagField field in extraFields)
        {
            if (!existing.TryGetValue(field.Key, out MusicColumn column))
                column = AddMusicTagColumn(field, extra: true);
            column.Column.DisplayIndex = displayIndex++;
        }
    }

    private async Task SizeMusicColumnsAsync(DataGridColumn onlyColumn = null)
    {
        if (onlyColumn == null) RefreshMusicTagColumns();
        CultureInfo culture = MusicGrid.Language.GetEquivalentCulture();
        FlowDirection direction = MusicGrid.FlowDirection;
        double fontSize = MusicGrid.FontSize;
        double pixelsPerDip = VisualTreeHelper.GetDpi(MusicGrid).PixelsPerDip;
        TextFormattingMode mode = TextOptions.GetTextFormattingMode(MusicGrid);
        Typeface body = new(MusicGrid.FontFamily, MusicGrid.FontStyle, MusicGrid.FontWeight, MusicGrid.FontStretch);
        Typeface header = new(MusicGrid.FontFamily, MusicGrid.FontStyle, FontWeights.SemiBold, MusicGrid.FontStretch);
        var fitColumns = musicColumns.Where(item => onlyColumn == null || item.Column == onlyColumn).ToArray();
        var columns = fitColumns.Select(item => (Title: (string)item.Column.Header, Read: item.Read)).ToArray();

        double[] widths = await Task.Run(() =>
        {
            var measured = new Dictionary<string, double>(StringComparer.Ordinal);
            double TextWidth(string text, Typeface typeface) =>
                new FormattedText(text, culture, direction, typeface, fontSize, Brushes.Black, null, mode, pixelsPerDip)
                    .WidthIncludingTrailingWhitespace;

            return columns.Select(column =>
            {
                double width = TextWidth(column.Title, header) + 34;
                foreach (MusicTrack track in music)
                {
                    string value = column.Read(track);
                    if (string.IsNullOrEmpty(value)) continue;
                    if (!measured.TryGetValue(value, out double textWidth))
                    {
                        textWidth = TextWidth(value, body);
                        measured[value] = textWidth;
                    }
                    width = Math.Max(width, textWidth + 20);
                }
                return Math.Ceiling(width);
            }).ToArray();
        });

        for (int i = 0; i < fitColumns.Length; i++)
        {
            MusicColumn item = fitColumns[i];
            bool automatic = !item.Column.Width.IsAbsolute || item.Column.Width.Value == item.FitWidth;
            item.FitWidth = Math.Max(item.Column.MinWidth, widths[i]);
            if (automatic) item.Column.Width = new DataGridLength(item.FitWidth);
        }
    }

    private sealed class MusicColumn(DataGridColumn column, Func<MusicTrack, string> read, string extraTagKey = null)
    {
        public DataGridColumn Column { get; } = column;
        public Func<MusicTrack, string> Read { get; } = read;
        public string ExtraTagKey { get; } = extraTagKey;
        public double FitWidth { get; set; } = column.Width.Value;
    }

    private async Task ScanAsync()
    {
        if (operation != null) return;
        string source = string.IsNullOrWhiteSpace(settings.SourceFolder) ? AppDomain.CurrentDomain.BaseDirectory : settings.SourceFolder;
        SourceText.Text = explorerPaths == null ? source : $"{explorerPaths.Count:N0} files selected in File Explorer";
        repairs.Clear();
        missing.Clear();
        MusicGrid.ItemsSource = null;
        music.Clear();
        scanIssues.Clear();
        if (explorerPaths == null && !Directory.Exists(source))
        {
            StatusText.Text = "Source folder is unavailable. Choose a folder in Settings.";
            UpdateControls();
            return;
        }

        ArtOptions options = settings.Art;
        var previews = new ConcurrentDictionary<string, Lazy<AudioArtwork.CoverPreview>>(StringComparer.Ordinal);
        using CancellationTokenSource running = BeginOperation("Finding audio files");
        CancellationToken token = running.Token;
        var results = new ConcurrentQueue<(MusicTrack Track, ArtRow Repair, ArtRow Missing)>();
        var problems = new ConcurrentQueue<string>();
        int scanned = 0, issueCount = 0;
        int total = 0;

        void RecordIssue(string path, Exception error)
        {
            if (Interlocked.Increment(ref issueCount) <= 200)
                problems.Enqueue($"{path}{Environment.NewLine}{error.Message}");
        }

        void ShowResults(int limit)
        {
            for (int i = 0; i < limit && results.TryDequeue(out var result); i++)
            {
                music.Add(result.Track);
                if (result.Repair != null) repairs.Add(result.Repair);
                if (result.Missing != null) missing.Add(result.Missing);
            }
            UpdateControls();
        }

        var refresh = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(150) };
        refresh.Tick += (_, _) =>
        {
            ShowResults(256);
            StatusText.Text = $"Scanning audio files · {Volatile.Read(ref scanned):N0} of {total:N0}";
        };

        try
        {
            List<string> paths = explorerPaths ?? await Task.Run(() => AudioArtwork.CollectAudioPaths(source, RecordIssue, token));
            total = paths.Count;
            StatusText.Text = $"Scanning audio files · 0 of {total:N0}";
            refresh.Start();
            var parallel = new ParallelOptions
            {
                CancellationToken = token,
                MaxDegreeOfParallelism = WorkerLimit
            };
            await Task.Run(() =>
            {
                Parallel.ForEach(paths, parallel, path =>
                {
                    try
                    {
                        if (explorerPaths != null && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                            throw new IOException("This audio file is a link. Select the original file.");
                        results.Enqueue(AudioArtwork.Inspect(path, options, previews));
                    }
                    catch (Exception error) when (AudioArtwork.IsFileError(error))
                    {
                        RecordIssue(path, error);
                        MusicTrack track = new(path);
                        track.SetStatus(error.Message);
                        results.Enqueue((track, null, null));
                    }
                    finally { Interlocked.Increment(ref scanned); }
                });
            });
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            refresh.Stop();
            try
            {
                ShowResults(int.MaxValue);
                await SizeMusicColumnsAsync();
                MusicGrid.ItemsSource = music;
                scanIssues.AddRange(problems);
                if (issueCount > 200) scanIssues.Add($"Plus {issueCount - 200:N0} more scan issues.");
                string summary = token.IsCancellationRequested ? "Scan canceled" : "Scan complete";
                StatusText.Text = $"{summary} · {scanned:N0} audio files" + (issueCount == 0 ? "" : $" · {issueCount:N0} scan issues");
            }
            finally { EndOperation(); }
        }
    }

    private async void Fix_Click(object sender, RoutedEventArgs e)
    {
        if (operation != null || repairs.Count == 0) return;
        ArtRow[] selected = RepairGrid.SelectedItems.OfType<ArtRow>().ToArray();
        await WriteCoversAsync((selected.Length > 0 ? selected : repairs.ToArray()).Select(row => row.Track).ToArray());
    }

    private void InitializeRemovalButtons(DataGrid grid, Canvas overlay)
    {
        grid.SelectionChanged += (_, _) => RefreshRemovalButtons(grid, overlay);
        ((INotifyCollectionChanged)grid.Items).CollectionChanged += (_, _) => RefreshRemovalButtons(grid, overlay);
        overlay.LayoutUpdated += (_, _) => PositionRemovalButtons(grid, overlay);
    }

    private void RefreshRemovalButtons(DataGrid grid, Canvas overlay)
    {
        if (operation != null) return;
        bool CanRemove(ArtRow row) => grid == RepairGrid || row.Added;
        ArtRow[] rows = grid.Items.OfType<ArtRow>().ToArray();
        var selected = new HashSet<ArtRow>(grid.SelectedItems.OfType<ArtRow>());
        int index = 0;
        while (index < rows.Length)
        {
            ArtRow row = rows[index];
            if (!selected.Contains(row))
            {
                row.SetRemovalRows(CanRemove(row) ? [row] : []);
                index++;
                continue;
            }

            int start = index;
            List<ArtRow> group = new();
            while (index < rows.Length && selected.Contains(rows[index]))
            {
                if (CanRemove(rows[index])) group.Add(rows[index]);
                index++;
            }
            int center = (start + index - 1) / 2;
            ArtRow[] targets = group.ToArray();
            for (int i = start; i < index; i++)
                rows[i].SetRemovalRows(i == center ? targets : [], betweenRows: (index - start) % 2 == 0);
        }
        PositionRemovalButtons(grid, overlay);
    }

    private void PositionRemovalButtons(DataGrid grid, Canvas overlay)
    {
        if (FindRowsPresenter(grid) is not DataGridRowsPresenter presenter) return;
        var unused = overlay.Children.OfType<Button>().ToDictionary(button => (ArtRow)button.DataContext);
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(presenter); i++)
        {
            if (VisualTreeHelper.GetChild(presenter, i) is not DataGridRow { Item: ArtRow item, ActualHeight: > 0 } row ||
                item.RemovalCount == 0) continue;

            Point center = row.TranslatePoint(new Point(row.ActualWidth, item.RemovalBetweenRows ? row.ActualHeight : row.ActualHeight / 2), overlay);
            const double halfButtonHeight = 16;
            double top = center.Y - halfButtonHeight;
            if (top < grid.ColumnHeaderHeight || center.Y + halfButtonHeight > overlay.ActualHeight) continue;
            if (!unused.TryGetValue(item, out Button button))
            {
                button = new Button { Style = (Style)FindResource("RemoveArtButton"), DataContext = item };
                button.Click += RemoveAlbumArt_Click;
                overlay.Children.Add(button);
            }
            else unused.Remove(item);

            double left = center.X - button.Width - 14;
            if (Canvas.GetTop(button) != top) Canvas.SetTop(button, top);
            if (Canvas.GetLeft(button) != left) Canvas.SetLeft(button, left);
        }
        foreach (Button button in unused.Values) overlay.Children.Remove(button);
    }

    private static DataGridRowsPresenter FindRowsPresenter(DependencyObject parent)
    {
        if (parent is DataGridRowsPresenter presenter) return presenter;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            DataGridRowsPresenter match = FindRowsPresenter(VisualTreeHelper.GetChild(parent, i));
            if (match != null) return match;
        }
        return null;
    }

    private async void RemoveAlbumArt_Click(object sender, RoutedEventArgs e)
    {
        if (operation != null || sender is not Button { DataContext: ArtRow row }) return;
        ArtRow[] targets = row.RemovalRows;
        if (targets.Length == 0) return;
        string message = targets.Length == 1
            ? $"Remove the embedded album art from {targets[0].FileName}?"
            : $"Remove the embedded album art from {targets.Length:N0} files in this selection?";
        if (ThemedDialogWindow.ConfirmRemoval(this, message, settings.Dark))
            await WriteCoversAsync(targets.Select(target => target.Track).ToArray(), removing: true);
    }

    private void Artwork_DragOver(object sender, DragEventArgs e)
    {
        artworkDragLeaveTimer.Stop();
        DataGrid grid = (DataGrid)sender;
        IArtworkDropRow target = operation == null && ArtworkImages.DropImagePath(e.Data) != null ? DropTarget(grid, e) : null;
        PreviewArtworkDrop(grid, target);
        e.Effects = artworkDropRows.Length > 0 ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Artwork_DragLeave(object sender, DragEventArgs e)
    {
        if (artworkDragTarget != null) artworkDragLeaveTimer.Start();
    }

    private async void Artwork_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        artworkDragLeaveTimer.Stop();
        PreviewArtworkDrop();
        string image = ArtworkImages.DropImagePath(e.Data);
        if (operation != null || image == null) return;
        DataGrid grid = (DataGrid)sender;
        IArtworkDropRow[] rows = GetArtworkDropRows(grid, DropTarget(grid, e));
        if (rows.Length > 0)
            await WriteCoversAsync(rows.Select(row => row.Track).ToArray(), image, replaceAny: grid == MusicGrid);
    }

    private void PreviewArtworkDrop(DataGrid grid = null, IArtworkDropRow target = null)
    {
        if (ReferenceEquals(artworkDragTarget, target)) return;
        IArtworkDropRow[] nextRows = GetArtworkDropRows(grid, target);
        foreach (IArtworkDropRow row in artworkDropRows.Except(nextRows)) row.SetDropTarget(false);
        foreach (IArtworkDropRow row in nextRows.Except(artworkDropRows)) row.SetDropTarget(true);
        artworkDragTarget = target;
        artworkDropRows = nextRows;
    }

    private static IArtworkDropRow[] GetArtworkDropRows(DataGrid grid, IArtworkDropRow target)
    {
        if (target == null) return [];
        if (grid.SelectedItems.Contains(target))
            return grid.SelectedItems.OfType<IArtworkDropRow>().ToArray();
        return [target];
    }

    private static IArtworkDropRow DropTarget(DataGrid grid, DragEventArgs e) => e.OriginalSource is DependencyObject source &&
        ItemsControl.ContainerFromElement(grid, source) is DataGridRow row ? row.Item as IArtworkDropRow : null;

    private async Task WriteCoversAsync(MusicTrack[] tracks, string image = null, bool removing = false, bool replaceAny = false)
    {
        bool adding = image != null;
        bool replacing = adding && tracks.Any(track => track.HasArtwork);
        var artworkRows = repairs.Concat(missing).ToDictionary(row => row.Track);
        ArtOptions options = settings.Art;
        string activity = removing ? "Removing album art" : replacing ? "Updating album art" : adding ? "Adding album art" : "Fixing album art";
        using CancellationTokenSource running = BeginOperation(adding ? "Preparing album art" : activity);
        CancellationToken token = running.Token;
        int saved = 0, failed = 0;
        try
        {
            byte[] bytes = null;
            BitmapSource thumbnail = null;
            if (adding)
            {
                try
                {
                    (bytes, thumbnail) = await Task.Run(() =>
                    {
                        var normalized = ArtworkImages.Normalize(File.ReadAllBytes(image), options);
                        return (normalized, ArtworkImages.Thumbnail(normalized));
                    });
                }
                catch (Exception error) when (AudioArtwork.IsFileError(error))
                {
                    StatusText.Text = "Could not open the dropped image.";
                    if (!closeAfterOperation) ThemedDialogWindow.ShowMessage(this, "Could not open image", error.Message, settings.Dark);
                    return;
                }
            }
            int next = 0;
            async Task WriteNextAsync()
            {
                while (!token.IsCancellationRequested && next < tracks.Length)
                {
                    MusicTrack track = tracks[next++];
                    artworkRows.TryGetValue(track, out ArtRow row);
                    bool replaceExisting = adding && (replaceAny || row?.Added == true);
                    string status = removing ? "Removing" : adding ? (track.HasArtwork ? "Replacing" : "Adding") : "Fixing";
                    SetArtworkStatus(track, row, status);
                    try
                    {
                        var (artworkKey, details) = await Task.Run(() => AudioArtwork.WriteCover(track.Path, options, bytes, token, removing, replaceExisting), token);
                        if (removing || adding) ApplyArtworkResult(track, row, thumbnail, artworkKey, details);
                        else
                        {
                            if (row != null && repairs.Remove(row)) row.StopTracking();
                            track.ArtworkKey = artworkKey;
                            track.ArtworkDetails = details;
                            track.SetStatus("Fixed");
                        }
                        saved++;
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        SetArtworkStatus(track, row, "Canceled");
                        break;
                    }
                    catch (Exception error) when (AudioArtwork.IsFileError(error))
                    {
                        SetArtworkStatus(track, row, error.Message);
                        failed++;
                    }
                    StatusText.Text = $"{activity} · {saved + failed:N0} of {tracks.Length:N0}";
                }
            }

            StatusText.Text = $"{activity} · 0 of {tracks.Length:N0}";
            Task[] workers = new Task[Math.Min(WorkerLimit, tracks.Length)];
            for (int i = 0; i < workers.Length; i++) workers[i] = WriteNextAsync();
            await Task.WhenAll(workers);
            if ((adding || removing) && saved > 0) RefreshMissingOrder();
            string count = $"{saved:N0} {(removing ? "removed" : replacing ? "updated" : adding ? "added" : "fixed")}";
            StatusText.Text = (running.IsCancellationRequested ? "Canceled · " : "") + count +
                (failed == 0 ? "" : $" · {failed:N0} could not be saved");
        }
        finally { EndOperation(); }
    }

    private static void SetArtworkStatus(MusicTrack track, ArtRow row, string status)
    {
        track.SetStatus(status);
        row?.SetStatus(status);
    }

    private void ApplyArtworkResult(MusicTrack track, ArtRow row, BitmapSource thumbnail, string artworkKey, ArtworkDetails details)
    {
        string status = artworkKey == null ? "Removed" : track.HasArtwork ? "Replaced" : "Added";
        if (row != null && repairs.Remove(row))
        {
            row.StopTracking();
            row = null;
        }
        if (artworkKey == null)
        {
            if (row == null)
            {
                row = new ArtRow(track);
                missing.Add(row);
            }
            else MissingGrid.SelectedItems.Remove(row);
        }
        track.ArtworkKey = artworkKey;
        track.ArtworkDetails = details;
        if (row != null) row.SetArtwork(thumbnail, status);
        else track.SetThumbnail(thumbnail);
        track.SetStatus(status);
    }

    private void Missing_Sorting(object sender, DataGridSortingEventArgs e)
    {
        e.Handled = true;
        var direction = e.Column.SortDirection == ListSortDirection.Ascending ? ListSortDirection.Descending : ListSortDirection.Ascending;
        foreach (DataGridColumn column in MissingGrid.Columns) column.SortDirection = null;
        SortMissing(e.Column.SortMemberPath, direction);
        e.Column.SortDirection = direction;
    }

    private void SortMissing(string property, ListSortDirection direction)
    {
        using (missingView.DeferRefresh())
        {
            missingView.SortDescriptions.Clear();
            missingView.SortDescriptions.Add(new SortDescription(nameof(ArtRow.Added), ListSortDirection.Descending));
            missingView.SortDescriptions.Add(new SortDescription(property, direction));
            if (property != nameof(ArtRow.FileName)) missingView.SortDescriptions.Add(new SortDescription(nameof(ArtRow.FileName), ListSortDirection.Ascending));
        }
    }

    private void RefreshMissingOrder()
    {
        ArtRow[] selected = MissingGrid.SelectedItems.OfType<ArtRow>().ToArray();
        missingView.Refresh();
        MissingGrid.SetSelection(selected);
    }

    private CancellationTokenSource BeginOperation(string status)
    {
        EndFileRename();
        operation = new CancellationTokenSource();
        StatusText.Text = status;
        UpdateControls();
        return operation;
    }

    private void EndOperation()
    {
        operation = null;
        UpdateControls();
        RefreshRemovalButtons(RepairGrid, RepairRemovalOverlay);
        RefreshRemovalButtons(MissingGrid, MissingRemovalOverlay);
        if (closeAfterOperation) Close();
    }

    private void UpdateControls()
    {
        bool busy = operation != null;
        FixButton.IsEnabled = !busy && repairs.Count > 0;
        UpdateEditTagsButton();
        SettingsButton.IsEnabled = !busy;
        ScanButton.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;
        CancelButton.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        CancelButton.IsEnabled = busy && !operation.IsCancellationRequested;
        IssuesButton.Visibility = !busy && scanIssues.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        RepairEmpty.Text = busy ? "" : "No album art to fix";
        MissingEmpty.Text = busy ? "" : "No files without album art";
        RepairEmpty.Visibility = repairs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        MissingEmpty.Visibility = missing.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        MusicEmpty.Text = busy ? "" : "No music files found";
        MusicEmpty.Visibility = MusicGrid.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void MusicGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        musicDeselectTimer.Stop();
        if (renamingTrack != null && (MusicGrid.SelectedItems.Count != 1 || !MusicGrid.SelectedItems.Contains(renamingTrack)))
            EndFileRename();
        UpdateEditTagsButton();
    }

    private void UpdateEditTagsButton()
    {
        int count = MusicGrid.SelectedItems.Count;
        bool ready = operation == null && renamingTrack == null && count > 0;
        EditTagsButton.Content = count == 1 ? "Edit Tag" : "Edit Tags";
        EditTagsButton.IsEnabled = ready;
        ConvertButton.IsEnabled = ready;
    }

    private async void Convert_Click(object sender, RoutedEventArgs e)
    {
        if (operation != null || renamingTrack != null) return;
        var selected = new HashSet<string>(MusicGrid.SelectedItems.OfType<MusicTrack>().Select(track => track.Path),
            StringComparer.OrdinalIgnoreCase);
        string[] files = selected.ToArray();
        if (files.Length == 0) return;

        Mp3Options options = settings.Conversion;
        Mp3Conversion converter;
        try { converter = new Mp3Conversion(options); }
        catch (Exception error) when (AudioArtwork.IsFileError(error))
        {
            ThemedDialogWindow.ShowMessage(this, "Conversion tools", error.Message, settings.Dark);
            return;
        }

        using CancellationTokenSource cancel = BeginOperation("Converting to MP3");
        var dialog = new ConversionWindow(this, converter, files, options.Workers, cancel);
        settings.RestoreConversionWindow(dialog);
        dialog.Closing += (_, e) =>
        {
            if (!e.Cancel) settings.SaveConversionWindow(dialog);
        };
        try
        {
            ThemeService.PrepareForShow(dialog, settings.Dark);
            dialog.ShowDialog();
        }
        finally { EndOperation(); }
        if (closeAfterOperation) return;

        Mp3Result[] results = dialog.Results;
        Mp3Result[] published = results.Where(result => result.Destination != null).ToArray();
        if (published.Length > 0)
        {
            foreach (Mp3Result result in published)
            {
                int index = explorerPaths?.IndexOf(result.Source) ?? -1;
                if (result.Issue == null)
                {
                    selected.Remove(result.Source);
                    if (index >= 0) explorerPaths[index] = result.Destination;
                }
                else if (index >= 0)
                    explorerPaths.Add(result.Destination);
            }
            await ScanAsync();
            MusicGrid.SetSelection(music.Where(track => selected.Contains(track.Path)).ToArray());
        }

        string[] issues = results.Where(result => result.Issue != null)
            .Select(result => $"{Path.GetFileName(result.Source)}{Environment.NewLine}{result.Issue}").ToArray();
        scanIssues.AddRange(issues);
        IssuesButton.Content = issues.Length > 0 ? "View Issues" : "Scan Issues";
        IssuesButton.Visibility = scanIssues.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        StatusText.Text = (cancel.IsCancellationRequested ? "Canceled · " : "") + $"{published.Length:N0} MP3s saved" +
            (issues.Length == 0 ? "" : $" · {issues.Length:N0} with issues");
    }

    private void MusicGrid_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.F2 || Keyboard.Modifiers != ModifierKeys.None) return;
        e.Handled = true;
        if (operation != null || renamingTrack != null || MusicGrid.SelectedItems.Count != 1 ||
            MusicGrid.SelectedItem is not MusicTrack track) return;
        musicDeselectTimer.Stop();
        renameStatus = StatusText.Text;
        renamingTrack = track;
        track.SetRenaming(true);
        UpdateEditTagsButton();
        MusicGrid.ScrollIntoView(track, MusicFileColumn);
    }

    private void FileRename_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is not TextBox { DataContext: MusicTrack track } input || track != renamingTrack) return;
        input.Text = Path.GetFileNameWithoutExtension(track.FileName);
        input.Focus();
        input.SelectAll();
    }

    private void FileRename_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is TextBox { DataContext: MusicTrack track } && track == renamingTrack)
            EndFileRename();
    }

    private async void FileRename_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Escape) ||
            sender is not TextBox { DataContext: MusicTrack track } input || track != renamingTrack) return;
        e.Handled = true;
        if (e.Key == Key.Escape)
        {
            EndFileRename();
            MusicGrid.Focus();
            return;
        }

        string oldPath = track.Path;
        bool renamed;
        try { renamed = track.Rename(input.Text); }
        catch (Exception error) when (AudioArtwork.IsFileError(error))
        {
            StatusText.Text = $"Could not rename the file · {error.Message}";
            input.SelectAll();
            return;
        }
        EndFileRename();
        MusicGrid.Focus();
        if (!renamed) return;
        int explorerIndex = explorerPaths?.IndexOf(oldPath) ?? -1;
        if (explorerIndex >= 0) explorerPaths[explorerIndex] = track.Path;

        using CancellationTokenSource running = BeginOperation("Updating file name");
        try
        {
            await SizeMusicColumnsAsync(MusicFileColumn);
            CollectionViewSource.GetDefaultView(music).Refresh();
            MusicGrid.SetSelection([track]);
            MusicGrid.ScrollIntoView(track, MusicFileColumn);
            RefreshMissingOrder();
            StatusText.Text = $"Renamed to {track.FileName}";
        }
        finally { EndOperation(); }
    }

    private void EndFileRename()
    {
        if (renamingTrack == null) return;
        MusicTrack track = renamingTrack;
        renamingTrack = null;
        track.SetRenaming(false);
        StatusText.Text = renameStatus;
        UpdateEditTagsButton();
    }

    private async void EditTags_Click(object sender, RoutedEventArgs e) =>
        await EditTagsAsync(MusicGrid.SelectedItems.OfType<MusicTrack>().ToArray());

    private async void MusicPane_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        musicDeselectTimer.Stop();
        if (operation != null || e.ChangedButton != MouseButton.Left || Keyboard.Modifiers != ModifierKeys.None ||
            e.OriginalSource is not DependencyObject source) return;
        if (e.ClickCount == 2 && FitMusicColumnFromGrip(source))
        {
            e.Handled = true;
            return;
        }
        if (ItemsControl.ContainerFromElement(MusicGrid, source) is not DataGridRow { Item: MusicTrack track }) return;
        if (track == renamingTrack) return;

        if (e.ClickCount == 1 && MusicGrid.SelectedItems.Contains(track))
        {
            musicDeselectTimer.Start();
            e.Handled = true;
        }
        else if (e.ClickCount == 2)
        {
            e.Handled = true;
            if (!MusicGrid.SelectedItems.Contains(track)) MusicGrid.SetSelection([track]);
            MusicTrack[] tracks = MusicGrid.SelectedItems.OfType<MusicTrack>().ToArray();
            await EditTagsAsync(tracks);
        }
    }

    private bool FitMusicColumnFromGrip(DependencyObject hit)
    {
        while (hit is Visual && hit is not Thumb) hit = VisualTreeHelper.GetParent(hit);
        if (hit is not Thumb { TemplatedParent: DataGridColumnHeader header } grip) return false;
        DataGridColumn column = grip.Name == "PART_LeftHeaderGripper"
            ? MusicGrid.Columns.FirstOrDefault(item => item.DisplayIndex == header.DisplayIndex - 1)
            : header.Column;
        MusicColumn fit = musicColumns.FirstOrDefault(item => item.Column == column);
        if (fit == null) return false;
        column.Width = new DataGridLength(fit.FitWidth);
        return true;
    }

    private async Task EditTagsAsync(MusicTrack[] tracks)
    {
        if (operation != null || tracks.Length == 0) return;
        musicDeselectTimer.Stop();
        ArtOptions artOptions = settings.Art;
        TagEditorWindow dialog = new(this, tracks, artOptions);
        settings.RestoreTagEditor(dialog);
        dialog.Closing += (_, _) => settings.SaveTagEditor(dialog);
        ThemeService.PrepareForShow(dialog, settings.Dark);
        if (dialog.ShowDialog() != true) return;
        ArtworkChange artwork = dialog.PendingArtwork;
        if (dialog.Changes.Length == 0 && artwork == null) return;
        string artworkKey = artwork?.Bytes == null ? null : ArtworkImages.Fingerprint(artwork.Bytes);
        var artworkRows = repairs.Concat(missing).ToDictionary(row => row.Track);

        using CancellationTokenSource running = BeginOperation("Saving tags");
        CancellationToken token = running.Token;
        int next = 0, saved = 0, failed = 0;
        try
        {
            async Task SaveNextAsync()
            {
                while (!token.IsCancellationRequested && next < tracks.Length)
                {
                    MusicTrack track = tracks[next++];
                    track.SetStatus("Saving");
                    try
                    {
                        var tags = await Task.Run(() => MusicTags.Write(track.Path, dialog.Changes, token, artOptions, artwork), token);
                        track.SetTags(tags);
                        if (artwork != null && (!artwork.RemovesArtwork || track.HasArtwork))
                        {
                            artworkRows.TryGetValue(track, out ArtRow row);
                            ApplyArtworkResult(track, row, artwork.Thumbnail, artworkKey, artwork.Details);
                        }
                        else track.SetStatus("Saved");
                        saved++;
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        track.SetStatus("Canceled");
                        break;
                    }
                    catch (Exception error) when (AudioArtwork.IsFileError(error))
                    {
                        track.SetStatus(error.Message);
                        failed++;
                    }
                    StatusText.Text = $"Saving tags · {saved + failed:N0} of {tracks.Length:N0}";
                }
            }
            Task[] workers = new Task[Math.Min(WorkerLimit, tracks.Length)];
            for (int i = 0; i < workers.Length; i++) workers[i] = SaveNextAsync();
            await Task.WhenAll(workers);
            if (saved > 0)
            {
                MusicTrack[] selected = MusicGrid.SelectedItems.OfType<MusicTrack>().ToArray();
                await SizeMusicColumnsAsync();
                CollectionViewSource.GetDefaultView(music).Refresh();
                MusicGrid.SetSelection(selected);
                if (artwork != null || dialog.Changes.Any(change => change.Field.Key == "Album")) RefreshMissingOrder();
            }
            StatusText.Text = (token.IsCancellationRequested ? "Canceled · " : "") + $"{saved:N0} saved" +
                (failed == 0 ? "" : $" · {failed:N0} could not be saved");
        }
        finally { EndOperation(); }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        operation?.Cancel();
        CancelButton.IsEnabled = false;
    }

    private void Issues_Click(object sender, RoutedEventArgs e) =>
        ThemedDialogWindow.ShowMessage(this, "Scan issues", string.Join(Environment.NewLine + Environment.NewLine, scanIssues), settings.Dark);

    private async void Settings_Click(object sender, RoutedEventArgs e)
    {
        if (SettingsView.Visibility == Visibility.Visible)
        {
            SaveConversionToolsFolder();
            SaveSettingsEdits();
            ShowSettings(false);
            if (settingsNeedRescan)
            {
                settingsNeedRescan = false;
                await ScanAsync();
            }
        }
        else
        {
            SourceInput.Text = settings.SourceFolder ?? "";
            WidthInput.Text = settings.Art.Width.ToString(CultureInfo.InvariantCulture);
            HeightInput.Text = settings.Art.Height.ToString(CultureInfo.InvariantCulture);
            FormatInput.SelectedIndex = settings.Art.Format == ArtFormat.Png ? 1 : 0;
            LoadConversionSettings();
            SettingsError.Text = "";
            RefreshExplorerRegistration();
            ShowSettings(true);
            _ = CheckFfmpegToolsAsync(settings.ConversionToolFolder, settings.ConversionProbeFolder);
        }
    }

    private void RegisterExplorer_Click(object sender, RoutedEventArgs e)
    {
        bool unregister = false;
        try
        {
            unregister = ExplorerRegistration.GetState() == ExplorerRegistrationState.Current;
            if (unregister) ExplorerRegistration.Unregister();
            else ExplorerRegistration.Register();
            RefreshExplorerRegistration();
        }
        catch (Exception error) when (AudioArtwork.IsFileError(error))
        {
            string action = unregister ? "unregister" : "register";
            ExplorerRegistrationStatus.Text = $"Could not {action} Music Manager · {error.Message}";
        }
    }

    private void RefreshExplorerRegistration()
    {
        try
        {
            ExplorerRegistrationState state = ExplorerRegistration.GetState();
            ExplorerRegisterButton.Content = state switch
            {
                ExplorerRegistrationState.Current => "Unregister",
                ExplorerRegistrationState.NeedsUpdate => "Re-Register",
                _ => "Register"
            };
            ExplorerRegisterButton.IsEnabled = true;
            ExplorerRegistrationStatus.Text = state switch
            {
                ExplorerRegistrationState.Current => "Registered for this copy of Music Manager",
                ExplorerRegistrationState.NeedsUpdate => "Registration needs updating for this copy of Music Manager",
                _ => "Music Manager is not registered"
            };
        }
        catch (Exception error) when (AudioArtwork.IsFileError(error))
        {
            ExplorerRegisterButton.IsEnabled = true;
            ExplorerRegistrationStatus.Text = $"Could not check registration · {error.Message}";
        }
    }

    private void ShowSettings(bool show)
    {
        Workspace.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        SettingsView.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        SettingsGlyph.Text = show ? "\uE72B" : "\uE713";
        RefreshToolAttentionBadge();
        if (show) SourceInput.Focus();
        else ScanButton.Focus();
    }

    private void SettingsField_Edited(object sender, RoutedEventArgs e)
    {
        if (SettingsView?.Visibility == Visibility.Visible) SaveSettingsEdits();
    }

    private void Settings_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        SaveSettingsEdits();
    }

    private void SaveSettingsEdits()
    {
        SettingsError.Text = "";
        bool changed = false;
        string folder = SourceInput.Text.Trim().Trim('"');
        if (!string.Equals(folder, settings.SourceFolder ?? "", StringComparison.OrdinalIgnoreCase))
        {
            if (folder.Length == 0 || (Directory.Exists(folder) && Path.IsPathRooted(folder)))
            {
                settings.SourceFolder = folder.Length == 0 ? null : folder;
                changed = true;
            }
            else SettingsError.Text = "Choose an existing source folder.";
        }
        bool validWidth = int.TryParse(WidthInput.Text, out int width) && ArtOptions.IsValidSize(width);
        bool validHeight = int.TryParse(HeightInput.Text, out int height) && ArtOptions.IsValidSize(height);
        if ((!validWidth || !validHeight) && SettingsError.Text.Length == 0)
            SettingsError.Text = $"Enter width and height from 1 to {ArtOptions.MaximumSize:N0} pixels.";
        if (validWidth && width != settings.Art.Width)
        {
            settings.ArtWidth = width;
            changed = true;
        }
        if (validHeight && height != settings.Art.Height)
        {
            settings.ArtHeight = height;
            changed = true;
        }
        ArtFormat format = FormatInput.SelectedIndex == 1 ? ArtFormat.Png : ArtFormat.Jpeg;
        if (format != settings.Art.Format)
        {
            settings.Format = format;
            changed = true;
        }
        if (changed)
        {
            settingsNeedRescan = true;
            SaveSettings();
        }
    }

    private void LoadConversionSettings()
    {
        configuringConversion = true;
        ConversionModeInput.SelectedIndex = (int)settings.ConversionMode;
        ConversionWorkersInput.Maximum = Environment.ProcessorCount;
        ConversionWorkersInput.Value = settings.Conversion.Workers;
        ConversionToolsInput.Text = settings.ConversionToolFolder ?? "";
        ConversionProbeInput.Text = settings.ConversionProbeFolder ?? "";
        configuringConversion = false;
        ConfigureQualitySlider();
        UpdateConversionWorkersLabel();
    }

    private void ConfigureQualitySlider()
    {
        configuringConversion = true;
        Mp3Options options = settings.Conversion;
        Slider slider = ConversionQualityInput;
        bool constant = options.Mode == Mp3Mode.Constant;
        slider.Minimum = options.Mode == Mp3Mode.Average ? 8 : 0;
        slider.IsDirectionReversed = options.Mode == Mp3Mode.Variable;
        slider.TickFrequency = options.Mode == Mp3Mode.Variable ? 0.5 : 1;
        slider.Maximum = constant ? Mp3Options.ConstantRates.Length - 1 : options.Mode == Mp3Mode.Variable ? 9 : 320;
        slider.Value = constant ? Array.IndexOf(Mp3Options.ConstantRates, (int)options.Quality) : options.Quality;
        UpdateConversionQualityLabel();
        configuringConversion = false;
    }

    private void UpdateConversionQualityLabel()
    {
        Mp3Options options = settings.Conversion;
        ConversionQualityLabel.Content = options.Mode == Mp3Mode.Variable ? $"Quality -V {options.Quality:0.#}" :
            $"{options.Quality:0} kbps";
    }

    private void UpdateConversionWorkersLabel() =>
        ConversionWorkersLabel.Content = $"Parallel encoders · {settings.Conversion.Workers:N0} of {Environment.ProcessorCount:N0} logical processors";

    private void ConversionMode_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (configuringConversion || ConversionQualityInput == null || ConversionModeInput.SelectedIndex < 0) return;
        settings.ConversionMode = (Mp3Mode)ConversionModeInput.SelectedIndex;
        ConfigureQualitySlider();
        SaveSettings();
    }

    private void ConversionQuality_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (configuringConversion || ConversionQualityLabel == null || SettingsView?.Visibility != Visibility.Visible) return;
        switch (settings.ConversionMode)
        {
            case Mp3Mode.Variable: settings.VbrQuality = e.NewValue; break;
            case Mp3Mode.Constant: settings.CbrRate = Mp3Options.ConstantRates[(int)Math.Round(e.NewValue)]; break;
            case Mp3Mode.Average: settings.AbrRate = (int)e.NewValue; break;
        }
        UpdateConversionQualityLabel();
        SaveSettings();
    }

    private void ConversionWorkers_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (configuringConversion || ConversionWorkersLabel == null || SettingsView?.Visibility != Visibility.Visible) return;
        settings.ConversionWorkers = (int)e.NewValue;
        UpdateConversionWorkersLabel();
        SaveSettings();
    }

    private void ConversionTools_Edited(object sender, RoutedEventArgs e) => SaveConversionToolsFolder();

    private void SaveConversionToolsFolder()
    {
        string folder = ConversionToolsInput.Text.Trim().Trim('"');
        string probeFolder = ConversionProbeInput.Text.Trim().Trim('"');
        if (!TryGetFfmpegFolders(folder, probeFolder, out _, out _)) return;
        if (string.Equals(folder, settings.ConversionToolFolder ?? "", StringComparison.OrdinalIgnoreCase)
            && string.Equals(probeFolder, settings.ConversionProbeFolder ?? "", StringComparison.OrdinalIgnoreCase)) return;
        settings.ConversionToolFolder = folder.Length == 0 ? null : folder;
        settings.ConversionProbeFolder = probeFolder.Length == 0 ? null : probeFolder;
        SaveSettings();
    }

    private void ConversionTools_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        SaveConversionToolsFolder();
    }

    private void BrowseConversionTools_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            bool probe = ReferenceEquals(sender, BrowseConversionProbeButton);
            TextBox input = probe ? ConversionProbeInput : ConversionToolsInput;
            string folder = FolderPickerService.Show(this, probe ? "Choose the ffprobe folder" : "Choose the FFmpeg folder", input.Text);
            if (folder == null) return;
            input.Text = folder;
            SaveConversionToolsFolder();
        }
        catch (Exception error) when (AudioArtwork.IsFileError(error)) { SettingsError.Text = error.Message; }
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string selected = FolderPickerService.Show(this, "Choose the audio source folder", SourceInput.Text);
            if (selected != null)
            {
                SourceInput.Text = selected;
                SaveSettingsEdits();
            }
        }
        catch (Exception error) when (AudioArtwork.IsFileError(error)) { SettingsError.Text = error.Message; }
    }

    private void ClearFolder_Click(object sender, RoutedEventArgs e)
    {
        SourceInput.Clear();
        SaveSettingsEdits();
    }

    private void Theme_Changed(object sender, RoutedEventArgs e)
    {
        bool dark = ThemeToggle.IsChecked == true;
        if (dark == settings.Dark) return;
        settings.Dark = dark;
        ThemeService.Apply(dark);
        ThemeService.ApplyTitleBar(this, dark);
        ThemeLabel.Text = dark ? "Dark" : "Light";
        SaveSettings();
    }

    private void Licenses_Click(object sender, RoutedEventArgs e)
    {
        using StreamReader appLicense = new(typeof(App).Assembly.GetManifestResourceStream("MusicManager.LICENSE.txt"));
        using StreamReader notice = new(typeof(App).Assembly.GetManifestResourceStream("MusicManager.ThirdPartyNotices.txt"));
        using StreamReader license = new(typeof(App).Assembly.GetManifestResourceStream("MusicManager.TagLibSharp.LICENSE.txt"));
        using StreamReader explorerLicenses = new(typeof(App).Assembly.GetManifestResourceStream("MusicManager.Explorer.RuntimeLicenses.txt"));
        string text = string.Join(Environment.NewLine + Environment.NewLine, ReflowLicenseText(appLicense.ReadToEnd()), notice.ReadToEnd().TrimEnd(),
            ReflowLicenseText(license.ReadToEnd()), ReflowLicenseText(explorerLicenses.ReadToEnd()));
        ThemedDialogWindow.ShowLicenses(this, text, settings);
    }

    private static string ReflowLicenseText(string text)
    {
        var formatted = new StringBuilder(text.Length);
        bool paragraphBreak = false;
        bool followsStandaloneLine = false;
        using StringReader reader = new(text.Replace('\f', '\n'));
        while (reader.ReadLine() is string originalLine)
        {
            string line = originalLine.Trim();
            if (line.Length == 0)
            {
                paragraphBreak = true;
                continue;
            }

            bool standaloneLine = originalLine.StartsWith("\t\t", StringComparison.Ordinal) ||
                line.StartsWith("Copyright (", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("Version ", StringComparison.Ordinal) ||
                line.StartsWith("http://", StringComparison.Ordinal) || line.StartsWith("https://", StringComparison.Ordinal) ||
                line.StartsWith("====", StringComparison.Ordinal) || line.StartsWith("----", StringComparison.Ordinal) ||
                line.StartsWith("****", StringComparison.Ordinal) || line.StartsWith("*       *", StringComparison.Ordinal) ||
                line.StartsWith("<", StringComparison.Ordinal);

            if (formatted.Length > 0)
            {
                if (paragraphBreak) formatted.AppendLine().AppendLine();
                else if (standaloneLine || followsStandaloneLine || LicenseListItem.IsMatch(line)) formatted.AppendLine();
                else formatted.Append(' ');
            }

            formatted.Append(line);
            paragraphBreak = false;
            followsStandaloneLine = standaloneLine;
        }

        return formatted.ToString();
    }

    private void SaveSettings()
    {
        double artwork = RepairPane.Height.Value + MissingPane.Height.Value;
        double total = artwork + MusicPane.Height.Value;
        if (artwork > 0) settings.RepairPaneShare = RepairPane.Height.Value / artwork;
        if (total > 0) settings.ArtworkPaneShare = artwork / total;
        settings.Save(this);
    }

    private void Window_Closing(object sender, CancelEventArgs e)
    {
        if (updatingFfmpegTools)
        {
            e.Cancel = true;
            return;
        }
        if (operation != null)
        {
            e.Cancel = true;
            closeAfterOperation = true;
            operation.Cancel();
            return;
        }
        if (SettingsView.Visibility == Visibility.Visible)
        {
            SaveSettingsEdits();
            SaveConversionToolsFolder();
        }
        SaveSettings();
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);
    private void Maximize_Click(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
        else SystemCommands.MaximizeWindow(this);
    }
    private void Close_Click(object sender, RoutedEventArgs e) => SystemCommands.CloseWindow(this);
}
