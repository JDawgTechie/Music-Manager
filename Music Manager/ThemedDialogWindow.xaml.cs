using System.Windows;
using System.Windows.Media;
using System.Windows.Shell;

namespace MusicManager;

public partial class ThemedDialogWindow : Window
{
    private ThemedDialogWindow(string title, string message)
    {
        InitializeComponent();
        Title = title;
        DialogTitleText.Text = title;
        MessageText.Text = message;
    }

    public static void ShowMessage(Window owner, string title, string message, bool dark)
    {
        ThemedDialogWindow dialog = new(title, message) { Owner = owner };
        ThemeService.PrepareForShow(dialog, dark);
        dialog.ShowDialog();
    }

    internal static void ShowLicenses(Window owner, string message, WindowSettings settings)
    {
        ThemedDialogWindow dialog = new("Third-party licenses", message) { Owner = owner };
        dialog.EnableLicenseWindowResizing();
        settings.RestoreLicensesWindow(dialog);
        dialog.Closing += (_, _) => settings.SaveLicensesWindow(dialog);
        ThemeService.PrepareForShow(dialog, settings.Dark);
        dialog.ShowDialog();
    }

    private void EnableLicenseWindowResizing()
    {
        ResizeMode = ResizeMode.CanResize;
        SizeToContent = SizeToContent.Manual;
        MinWidth = 400;
        MinHeight = 240;
        Width = 680;
        Height = 520;
        BodyRow.Height = new GridLength(1, GridUnitType.Star);
        MessageRow.Height = new GridLength(1, GridUnitType.Star);
        MessageViewer.MaxHeight = double.PositiveInfinity;
        ResizeCorners.Visibility = Visibility.Visible;

        WindowChrome chrome = (WindowChrome)WindowChrome.GetWindowChrome(this).Clone();
        chrome.ResizeBorderThickness = new Thickness(6);
        WindowChrome.SetWindowChrome(this, chrome);
        WindowFrame.SizeChanged -= WindowFrameSizeChanged;
        WindowChromeService.Attach(this, WindowFrame);
    }

    public static bool ConfirmRemoval(Window owner, string message, bool dark)
    {
        ThemedDialogWindow dialog = new("Remove Album Art", message) { Owner = owner };
        dialog.AcceptButton.Content = "Remove";
        dialog.AcceptButton.IsDefault = false;
        dialog.AcceptButton.IsCancel = false;
        dialog.CancelButton.Visibility = Visibility.Visible;
        dialog.CancelButton.IsDefault = true;
        ThemeService.PrepareForShow(dialog, dark);
        return dialog.ShowDialog() == true;
    }

    private void AcceptClicked(object sender, RoutedEventArgs e) => DialogResult = true;

    private void WindowFrameSizeChanged(object sender, SizeChangedEventArgs e)
    {
        WindowFrame.Clip = new RectangleGeometry(new Rect(0, 0, WindowFrame.ActualWidth, WindowFrame.ActualHeight), 18, 18);
    }
}
