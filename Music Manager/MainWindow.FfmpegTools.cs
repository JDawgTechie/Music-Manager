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

    private bool TryGetFfmpegFolder(string value, out string folder)
    {
        folder = null;
        try
        {
            folder = FfmpegTools.ResolveFolder(value);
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
            await CheckFfmpegToolsAsync(ConversionToolsInput.Text, debounce: true);
        }
    }

    private async Task CheckFfmpegToolsAsync(string value, bool debounce = false)
    {
        if (updatingFfmpegTools) return;
        int generation = ++ffmpegCheckGeneration;
        bool valid = TryGetFfmpegFolder(value, out string folder);
        bool needsInstall = folder != null && (!File.Exists(Path.Combine(folder, FfmpegTools.EncoderName))
            || !File.Exists(Path.Combine(folder, FfmpegTools.ProbeName)));
        UpdateFfmpegToolsButton.IsEnabled = valid && folder != null && Environment.Is64BitOperatingSystem;
        UpdateFfmpegToolsButton.Content = folder == null || needsInstall ? "Install Tools" : "Update Tools";
        FfmpegInstallCredit.Visibility = needsInstall && UpdateFfmpegToolsButton.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
        if (debounce) await Task.Delay(450);
        if (generation != ffmpegCheckGeneration) return;
        if (!valid)
        {
            SetToolRows(null, null, null, "Choose a valid folder");
            return;
        }
        SetToolRows(null, null, null, "Checking versions…");
        Task<string> encoder = FfmpegTools.ReadVersionAsync(folder, FfmpegTools.EncoderName);
        Task<string> probe = FfmpegTools.ReadVersionAsync(folder, FfmpegTools.ProbeName);
        FfmpegTools.Release latest = null;
        try { latest = await FfmpegTools.ReadLatestAsync(); }
        catch (Exception error) when (FfmpegTools.IsUpdateError(error)) { }
        await Task.WhenAll(encoder, probe);
        if (generation != ffmpegCheckGeneration) return;

        SetToolRows(encoder.Result, probe.Result, latest?.Version);
        if (folder == null)
            FfmpegUpdateStatus.Text = "Choose a folder to install FFmpeg and ffprobe";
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
        led.Tag = activity != null ? null : comparison >= 0 ? "Ready" : "Attention";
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
        if (updatingFfmpegTools || operation != null ||
            !TryGetFfmpegFolder(ConversionToolsInput.Text, out string folder) || folder == null) return;
        SaveConversionToolsFolder();
        ++ffmpegCheckGeneration;
        updatingFfmpegTools = true;
        UpdateFfmpegToolsButton.IsEnabled = false;
        BrowseConversionToolsButton.IsEnabled = false;
        ConversionToolsInput.IsReadOnly = true;
        SettingsButton.IsEnabled = false;
        FfmpegUpdateStatus.Text = "Checking for the latest release…";
        try
        {
            FfmpegTools.Release release = await FfmpegTools.ReadLatestAsync();
            try
            {
                bool changed = await FfmpegTools.InstallAsync(folder, release,
                    status => Dispatcher.BeginInvoke(new Action(() => FfmpegUpdateStatus.Text = status)));
                FfmpegUpdateStatus.Text = changed ? $"Installed tools in {folder}" : "Tools are up to date";
            }
            catch (UnauthorizedAccessException)
            {
                FfmpegUpdateStatus.Text = "Waiting for administrator approval…";
                var versions = await Task.WhenAll(FfmpegTools.ReadVersionAsync(folder, FfmpegTools.EncoderName),
                    FfmpegTools.ReadVersionAsync(folder, FfmpegTools.ProbeName));
                int exit = await FfmpegTools.RunElevatedAsync(folder, !(FfmpegTools.Compare(versions[0], release.Version) >= 0),
                    !(FfmpegTools.Compare(versions[1], release.Version) >= 0));
                FfmpegUpdateStatus.Text = exit == 0 ? $"Installed tools in {folder}" : "The administrator update failed";
            }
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
            ConversionToolsInput.IsReadOnly = false;
            SettingsButton.IsEnabled = operation == null;
            await CheckFfmpegToolsAsync(ConversionToolsInput.Text);
        }
    }
}
