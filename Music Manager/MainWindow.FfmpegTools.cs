using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Navigation;
using Ellipse = System.Windows.Shapes.Ellipse;

namespace MusicManager;

public partial class MainWindow
{
    private bool updatingFfmpegTools;
    private bool ffmpegToolsNeedAttention;
    private int ffmpegCheckGeneration;

    private bool TryGetFfmpegFolders(string value, string probeValue, out string folder, out string probeFolder)
    {
        folder = probeFolder = null;
        try
        {
            folder = FfmpegTools.ResolveFolder(value);
            probeFolder = FfmpegTools.ResolveFolder(probeValue, FfmpegTools.ProbeName, folder);
            ConversionToolsError.Text = "";
            ConversionToolsError.Visibility = Visibility.Collapsed;
            return true;
        }
        catch (Exception error) when (FfmpegTools.IsUpdateError(error))
        {
            ConversionToolsError.Text = error.Message;
            ConversionToolsError.Visibility = Visibility.Visible;
            return false;
        }
    }

    private async void ConversionTools_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (IsLoaded && !configuringConversion && !updatingFfmpegTools)
        {
            FfmpegUpdateStatus.Text = "";
            await CheckFfmpegToolsAsync(ConversionToolsInput.Text, ConversionProbeInput.Text, debounce: true);
        }
    }

    private async Task CheckFfmpegToolsAsync(string value, string probeValue, bool debounce = false)
    {
        if (updatingFfmpegTools) return;
        int generation = ++ffmpegCheckGeneration;
        bool valid = TryGetFfmpegFolders(value, probeValue, out string folder, out string probeFolder);
        bool needsInstall = folder == null || probeFolder == null || !File.Exists(Path.Combine(folder, FfmpegTools.EncoderName))
            || !File.Exists(Path.Combine(probeFolder, FfmpegTools.ProbeName));
        UpdateFfmpegToolsButton.IsEnabled = valid && Environment.Is64BitOperatingSystem;
        UpdateFfmpegToolsButton.Content = needsInstall ? "Install Tools" : "Update Tools";
        FfmpegInstallCredit.Visibility = needsInstall && UpdateFfmpegToolsButton.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
        if (debounce) await Task.Delay(450);
        if (generation != ffmpegCheckGeneration) return;
        if (!valid)
        {
            SetToolRows(null, null, null, "Choose a valid folder");
            return;
        }
        SetDetectedToolFolders(folder, probeFolder);
        Task<string> encoder = FfmpegTools.ReadVersionAsync(folder, FfmpegTools.EncoderName);
        Task<string> probe = FfmpegTools.ReadVersionAsync(probeFolder, FfmpegTools.ProbeName);
        Task<FfmpegTools.Release> latestTask = TryReadLatestFfmpegAsync();
        await Task.WhenAll(encoder, probe);
        if (generation != ffmpegCheckGeneration) return;
        SetToolRows(encoder.Result, probe.Result, null);
        FfmpegTools.Release latest = await latestTask;
        if (generation != ffmpegCheckGeneration) return;
        SetToolRows(encoder.Result, probe.Result, latest?.Version);
    }

    private void SetDetectedToolFolders(string folder, string probeFolder)
    {
        configuringConversion = true;
        try
        {
            if (folder != null && !ConversionToolsInput.IsKeyboardFocusWithin && string.IsNullOrWhiteSpace(ConversionToolsInput.Text))
                ConversionToolsInput.Text = folder;
            if (probeFolder != null && !ConversionProbeInput.IsKeyboardFocusWithin && string.IsNullOrWhiteSpace(ConversionProbeInput.Text))
                ConversionProbeInput.Text = probeFolder;
        }
        finally { configuringConversion = false; }
    }

    private static async Task<FfmpegTools.Release> TryReadLatestFfmpegAsync()
    {
        try { return await FfmpegTools.ReadLatestAsync(); }
        catch (Exception error) when (FfmpegTools.IsUpdateError(error)) { return null; }
    }

    private void SetToolRows(string encoder, string probe, string latest, string activity = null)
    {
        ShowToolRow(FfmpegInstalled, FfmpegLatest, FfmpegStatus, FfmpegLed, encoder, latest, activity);
        ShowToolRow(FfprobeInstalled, FfprobeLatest, FfprobeStatus, FfprobeLed, probe, latest, activity);
        if (activity == null)
        {
            ffmpegToolsNeedAttention = encoder == null || probe == null ||
                (Environment.Is64BitOperatingSystem &&
                 (FfmpegTools.Compare(encoder, latest) < 0 || FfmpegTools.Compare(probe, latest) < 0));
            RefreshToolAttentionBadge();
        }
    }

    private static void ShowToolRow(TextBlock installedText, TextBlock latestText, TextBlock statusText, Ellipse led,
        string installed, string latest, string activity)
    {
        int? comparison = FfmpegTools.Compare(installed, latest);
        installedText.Text = FfmpegTools.DisplayVersion(installed) ?? (activity == null ? "Not installed" : "—");
        latestText.Text = latest ?? "—";
        statusText.Text = activity ?? (comparison switch
        {
            < 0 => "Update available",
            0 => "Up to date",
            > 0 => "Newer than stable",
            _ when installed == null => "Not installed",
            _ when installed == "Unknown" => "Version unreadable",
            _ when latest == null => "Couldn't check latest version",
            _ => "Version comparison unavailable"
        });
        led.Tag = activity != null ? null : installed == null || installed == "Unknown" || comparison < 0 ? "Attention" : "Ready";
    }

    private void RefreshToolAttentionBadge()
    {
        bool settingsOpen = SettingsView.Visibility == Visibility.Visible;
        bool showBadge = ffmpegToolsNeedAttention && !settingsOpen;
        SettingsUpdateLed.Visibility = showBadge ? Visibility.Visible : Visibility.Collapsed;
        string label = settingsOpen ? "Back" : showBadge ? "Settings · FFmpeg tools need attention" : "Settings";
        SettingsButton.ToolTip = label;
        AutomationProperties.SetName(SettingsButton, label);
    }

    private void FfmpegLink_RequestNavigate(object sender, RequestNavigateEventArgs e)
    {
        e.Handled = true;
        try
        {
            using Process browser = Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Win32Exception error)
        {
            FfmpegUpdateStatus.Text = error.Message;
        }
    }

    private async void UpdateFfmpegTools_Click(object sender, RoutedEventArgs e)
    {
        if (updatingFfmpegTools || operation != null || !Environment.Is64BitOperatingSystem ||
            !TryGetFfmpegFolders(ConversionToolsInput.Text, ConversionProbeInput.Text, out string folder, out string probeFolder)) return;
        folder ??= AppDomain.CurrentDomain.BaseDirectory;
        probeFolder ??= AppDomain.CurrentDomain.BaseDirectory;
        ++ffmpegCheckGeneration;
        updatingFfmpegTools = true;
        ConversionToolsInput.Text = folder;
        ConversionProbeInput.Text = probeFolder;
        SaveConversionToolsFolder();
        UpdateFfmpegToolsButton.IsEnabled = false;
        BrowseConversionToolsButton.IsEnabled = false;
        BrowseConversionProbeButton.IsEnabled = false;
        ConversionToolsInput.IsReadOnly = true;
        ConversionProbeInput.IsReadOnly = true;
        SettingsButton.IsEnabled = false;
        FfmpegUpdateStatus.Text = "Checking for the latest release…";
        try
        {
            FfmpegTools.Release release = await FfmpegTools.ReadLatestAsync();
            var (installed, pathError) = await FfmpegTools.InstallAsync(folder, probeFolder, release,
                status => Dispatcher.BeginInvoke(new Action(() => FfmpegUpdateStatus.Text = status)));
            FfmpegUpdateStatus.Text = pathError != null ? "Tools installed, but your PATH couldn't be updated. " + pathError
                : installed ? "Tools installed and added to your PATH" : "Tools are up to date";
        }
        catch (Win32Exception error) when (error.NativeErrorCode == 1223)
        {
            FfmpegUpdateStatus.Text = "Administrator approval canceled";
        }
        catch (Exception error) when (FfmpegTools.IsUpdateError(error))
        {
            FfmpegUpdateStatus.Text = error is OperationCanceledException ? "The FFmpeg download timed out" : error.Message;
        }
        finally
        {
            updatingFfmpegTools = false;
            BrowseConversionToolsButton.IsEnabled = true;
            BrowseConversionProbeButton.IsEnabled = true;
            ConversionToolsInput.IsReadOnly = false;
            ConversionProbeInput.IsReadOnly = false;
            SettingsButton.IsEnabled = operation == null;
            await CheckFfmpegToolsAsync(ConversionToolsInput.Text, ConversionProbeInput.Text);
        }
    }
}
