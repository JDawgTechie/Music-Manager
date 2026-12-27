using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Windows;
using System.Xml;

namespace MusicManager;

[DataContract]
internal sealed class WindowSettings
{
    private static readonly string SettingsRoot = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    private static readonly string FilePath = Path.Combine(SettingsRoot, "Music Manager", "settings.json");
    private static readonly DataContractJsonSerializer Serializer = new(typeof(WindowSettings));

    [DataMember]
    public bool Dark { get; set; }
    [DataMember]
    public double Left { get; set; }
    [DataMember]
    public double Top { get; set; }
    [DataMember]
    public double Width { get; set; }
    [DataMember]
    public double Height { get; set; }
    [DataMember]
    public bool Maximized { get; set; }
    [DataMember(EmitDefaultValue = false)]
    public string SourceFolder { get; set; }
    [DataMember]
    public int ArtWidth { get; set; }
    [DataMember]
    public int ArtHeight { get; set; }
    [DataMember]
    public ArtFormat Format { get; set; }
    [DataMember]
    public double RepairPaneShare { get; set; }
    [DataMember]
    public double ArtworkPaneShare { get; set; }
    [DataMember(EmitDefaultValue = false)]
    public Rect? TagEditorBounds { get; set; }
    [DataMember(EmitDefaultValue = false)]
    public Rect? LicensesWindowBounds { get; set; }
    [DataMember(EmitDefaultValue = false)]
    public Rect? ConversionWindowBounds { get; set; }
    [DataMember(EmitDefaultValue = false)]
    public bool ConversionWindowMaximized { get; set; }
    [DataMember]
    public Mp3Mode ConversionMode { get; set; }
    [DataMember]
    public double VbrQuality { get; set; }
    [DataMember]
    public int CbrRate { get; set; }
    [DataMember]
    public int AbrRate { get; set; }
    [DataMember]
    public int ConversionWorkers { get; set; }
    [DataMember(EmitDefaultValue = false)]
    public string ConversionToolFolder { get; set; }
    public string ConversionProbeFolder { get; set; }

    public WindowSettings() => SetDefaults();

    public ArtOptions Art => new(
        ArtOptions.IsValidSize(ArtWidth) ? ArtWidth : ArtOptions.DefaultSize,
        ArtOptions.IsValidSize(ArtHeight) ? ArtHeight : ArtOptions.DefaultSize,
        Format == ArtFormat.Png ? ArtFormat.Png : ArtFormat.Jpeg);

    public Mp3Options Conversion => new(ConversionMode, ConversionMode switch
    {
        Mp3Mode.Variable => IsFinite(VbrQuality) ? Math.Max(0, Math.Min(9, Math.Round(VbrQuality * 2) / 2)) : 2,
        Mp3Mode.Average => Math.Max(8, Math.Min(320, AbrRate)),
        _ => Mp3Options.ConstantRates.Contains(CbrRate) ? CbrRate : 320
    }, Math.Max(1, Math.Min(Environment.ProcessorCount, ConversionWorkers)), ConversionToolFolder, ConversionProbeFolder);

    public static WindowSettings Load()
    {
        try
        {
            string path = File.Exists(FilePath) ? FilePath : Path.Combine(SettingsRoot, "Album Art Manager", "settings.json");
            using FileStream stream = File.OpenRead(path);
            return Serializer.ReadObject(stream) as WindowSettings ?? new();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SerializationException or XmlException)
        {
            return new();
        }
    }

    public void Restore(Window window)
    {
        if (!RestorePlacement(window, Left, Top, Width, Height)) return;
        if (Maximized) window.WindowState = WindowState.Maximized;
    }

    public void RestoreTagEditor(Window window) => RestorePlacement(window, TagEditorBounds);

    public void RestoreLicensesWindow(Window window) => RestorePlacement(window, LicensesWindowBounds);

    public void RestoreConversionWindow(Window window)
    {
        if (RestorePlacement(window, ConversionWindowBounds) && ConversionWindowMaximized)
            window.WindowState = WindowState.Maximized;
    }

    private static bool RestorePlacement(Window window, Rect? placement) =>
        placement is Rect bounds && !bounds.IsEmpty && RestorePlacement(window, bounds.Left, bounds.Top, bounds.Width, bounds.Height);

    private static bool RestorePlacement(Window window, double left, double top, double width, double height)
    {
        if (!IsFinite(width) || !IsFinite(height) || width <= 0 || height <= 0) return false;
        window.Width = Math.Max(width, window.MinWidth);
        window.Height = Math.Max(height, window.MinHeight);
        Rect desktop = new(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        if (IsFinite(left) && IsFinite(top))
        {
            Rect visible = Rect.Intersect(desktop, new Rect(left, top, window.Width, window.Height));
            if (!visible.IsEmpty && visible.Width >= 80 && visible.Height >= 80)
            {
                window.WindowStartupLocation = WindowStartupLocation.Manual;
                window.Left = left;
                window.Top = top;
            }
        }
        return true;
    }

    public void Save(Window window)
    {
        Rect bounds = window.RestoreBounds;
        if (!bounds.IsEmpty)
        {
            Left = bounds.Left;
            Top = bounds.Top;
            Width = bounds.Width;
            Height = bounds.Height;
            Maximized = window.WindowState == WindowState.Maximized;
        }
        SaveToDisk();
    }

    public void SaveTagEditor(Window window)
    {
        if (!TryGetDialogBounds(window, out Rect bounds)) return;
        TagEditorBounds = bounds;
        SaveToDisk();
    }

    public void SaveLicensesWindow(Window window)
    {
        if (!TryGetDialogBounds(window, out Rect bounds)) return;
        LicensesWindowBounds = bounds;
        SaveToDisk();
    }

    public void SaveConversionWindow(Window window)
    {
        if (!TryGetDialogBounds(window, out Rect bounds)) return;
        ConversionWindowBounds = bounds;
        ConversionWindowMaximized = window.WindowState == WindowState.Maximized;
        SaveToDisk();
    }

    private static bool TryGetDialogBounds(Window window, out Rect bounds)
    {
        bounds = window.RestoreBounds;
        return !bounds.IsEmpty && bounds.Width > 0 && bounds.Height > 0;
    }

    private void SaveToDisk()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
            string temporaryPath = FilePath + ".tmp";
            using (FileStream stream = File.Create(temporaryPath)) Serializer.WriteObject(stream, this);
            if (File.Exists(FilePath)) File.Replace(temporaryPath, FilePath, null);
            else File.Move(temporaryPath, FilePath);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
    }

    [OnDeserializing]
    private void ReadDefaults(StreamingContext context) => SetDefaults();

    private void SetDefaults()
    {
        Dark = true;
        ArtWidth = ArtHeight = ArtOptions.DefaultSize;
        RepairPaneShare = 0.5;
        ArtworkPaneShare = 0.55;
        ConversionMode = Mp3Mode.Constant;
        VbrQuality = 2;
        CbrRate = AbrRate = 320;
        ConversionWorkers = Environment.ProcessorCount;
    }

    private static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
}
