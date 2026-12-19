using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;

namespace MusicManager;

public partial class App : Application
{
    private static readonly Lazy<Assembly> TagLibrary = new(LoadTagLibrary);

    static App()
    {
        AppDomain.CurrentDomain.AssemblyResolve += ResolveTagLibrary;
        ToolTipEventHandler suppressEmpty = SuppressEmptyToolTip;
        EventManager.RegisterClassHandler(typeof(UIElement), ToolTipService.ToolTipOpeningEvent, suppressEmpty);
        EventManager.RegisterClassHandler(typeof(ContentElement), ToolTipService.ToolTipOpeningEvent, suppressEmpty);
    }

    private static void SuppressEmptyToolTip(object sender, ToolTipEventArgs e)
    {
        object content = ToolTipService.GetToolTip((DependencyObject)sender);
        if (content is ToolTip toolTip) content = toolTip.Content;
        if (content == null || content is string text && string.IsNullOrWhiteSpace(text)) e.Handled = true;
    }

    private static Assembly ResolveTagLibrary(object sender, ResolveEventArgs e) =>
        new AssemblyName(e.Name).Name == "TagLibSharp" ? TagLibrary.Value : null;

    private static Assembly LoadTagLibrary()
    {
        string companion = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "TagLibSharp.dll");
        if (File.Exists(companion)) return Assembly.LoadFrom(companion);
        using Stream library = typeof(App).Assembly.GetManifestResourceStream("MusicManager.TagLibSharp.dll.gz");
        using var uncompressed = new GZipStream(library, CompressionMode.Decompress);
        using MemoryStream bytes = new();
        uncompressed.CopyTo(bytes);
        return Assembly.Load(bytes.ToArray());
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args.Length == 3 && e.Args[0] == FfmpegTools.ElevatedArgument)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            try
            {
                await FfmpegTools.InstallElevatedAsync(e.Args[1], e.Args[2]);
                Shutdown(0);
            }
            catch (Exception error) when (FfmpegTools.IsUpdateError(error)) { Shutdown(1); }
            return;
        }
        SmoothScrollService.Initialize();
        if (e.Args.Length == 2 && e.Args[0] == ExplorerSelection.Argument)
        {
            string[] paths;
            try { paths = ExplorerSelection.Read(e.Args[1]); }
            catch (Exception error) when (AudioArtwork.IsFileError(error))
            {
                OpenMainWindow([]);
                ThemedDialogWindow.ShowMessage(MainWindow, "Could Not Open Explorer Selection", error.Message,
                    WindowSettings.Load().Dark);
                return;
            }
            OpenMainWindow(paths);
            return;
        }
        if (e.Args.Any(arg => arg.Equals("-Embedding", StringComparison.OrdinalIgnoreCase) ||
                              arg.Equals("--explorer-server", StringComparison.OrdinalIgnoreCase)))
        {
            Shutdown();
            return;
        }
        OpenMainWindow();
    }

    private void OpenMainWindow(string[] explorerPaths = null)
    {
        WindowSettings settings = WindowSettings.Load();
        ThemeService.Apply(settings.Dark);
        MainWindow = new MainWindow(settings, explorerPaths);
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        ThemeService.PrepareForShow(MainWindow, settings.Dark);
        MainWindow.Show();
    }
}
