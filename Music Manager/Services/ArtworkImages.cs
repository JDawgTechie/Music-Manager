using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MusicManager;

internal static class ArtworkImages
{
    public static string DropImagePath(IDataObject data) =>
        data.GetDataPresent(DataFormats.FileDrop) && data.GetData(DataFormats.FileDrop) is string[] { Length: 1 } paths
            && File.Exists(paths[0]) ? paths[0] : null;

    public static string Fingerprint(byte[] data)
    {
        using SHA256 sha = SHA256.Create();
        return Convert.ToBase64String(sha.ComputeHash(data));
    }

    public static (int Width, int Height, string Format, bool Matches, ushort Orientation) Describe(byte[] data, ArtFormat target)
    {
        using MemoryStream stream = new(data, false);
        BitmapDecoder decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
        BitmapFrame frame = decoder.Frames[0];
        bool jpeg = decoder is JpegBitmapDecoder;
        bool baseline = jpeg && IsBaselineJpeg(data);
        string format = decoder switch
        {
            JpegBitmapDecoder => baseline ? "Baseline JPEG" : "Non-baseline JPEG",
            PngBitmapDecoder => "PNG",
            BmpBitmapDecoder => "BMP",
            GifBitmapDecoder => "GIF",
            TiffBitmapDecoder => "TIFF",
            _ => decoder.CodecInfo?.FriendlyName ?? "Image"
        };
        ushort orientation = decoder switch
        {
            JpegBitmapDecoder => ReadOrientation(frame, "/app1/ifd/{ushort=274}"),
            TiffBitmapDecoder => ReadOrientation(frame, "/ifd/{ushort=274}"),
            _ => 1
        };
        bool swapsAxes = orientation >= 5;
        return (swapsAxes ? frame.PixelHeight : frame.PixelWidth, swapsAxes ? frame.PixelWidth : frame.PixelHeight,
            format, target == ArtFormat.Jpeg ? baseline : decoder is PngBitmapDecoder, orientation);
    }

    public static BitmapSource Thumbnail(byte[] data, ushort orientation = 1)
    {
        BitmapSource bitmap = DecodeUpright(data, orientation, width: 112);
        bitmap.Freeze();
        return bitmap;
    }

    private static ushort ReadOrientation(BitmapFrame frame, string query)
    {
        try
        {
            if (frame.Metadata is BitmapMetadata metadata && metadata.GetQuery(query) is ushort value && value is >= 1 and <= 8)
                return value;
        }
        catch (Exception error) when (error is NotSupportedException or ArgumentException or COMException) { }
        return 1;
    }

    private static BitmapSource DecodeUpright(byte[] data, ushort orientation, int width = 0, int height = 0)
    {
        using MemoryStream source = new(data, false);
        BitmapImage bitmap = new();
        bitmap.BeginInit();
        bitmap.StreamSource = source;
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bool swapsAxes = orientation >= 5;
        bitmap.DecodePixelWidth = swapsAxes ? height : width;
        bitmap.DecodePixelHeight = swapsAxes ? width : height;
        bitmap.EndInit();

        Matrix transform = orientation switch
        {
            2 => new Matrix(-1, 0, 0, 1, 0, 0),
            3 => new Matrix(-1, 0, 0, -1, 0, 0),
            4 => new Matrix(1, 0, 0, -1, 0, 0),
            5 => new Matrix(0, 1, 1, 0, 0, 0),
            6 => new Matrix(0, 1, -1, 0, 0, 0),
            7 => new Matrix(0, -1, -1, 0, 0, 0),
            8 => new Matrix(0, -1, 1, 0, 0, 0),
            _ => Matrix.Identity
        };
        return transform.IsIdentity ? bitmap : new TransformedBitmap(bitmap, new MatrixTransform(transform));
    }

    public static byte[] Normalize(byte[] data, ArtOptions options)
    {
        var (width, height, _, matches, orientation) = Describe(data, options.Format);
        var target = options.Fit(width, height);
        bool resize = (width, height) != target;
        if (matches && !resize && orientation == 1) return data;

        BitmapSource bitmap = DecodeUpright(data, orientation,
            width: resize && width >= height ? target.Width : 0,
            height: resize && width < height ? target.Height : 0);

        DrawingVisual visual = new();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
        Rect area = new(0, 0, target.Width, target.Height);
        using (DrawingContext painter = visual.RenderOpen())
        {
            if (options.Format == ArtFormat.Jpeg) painter.DrawRectangle(Brushes.White, null, area);
            painter.DrawImage(bitmap, area);
        }
        RenderTargetBitmap result = new(target.Width, target.Height, 96, 96, PixelFormats.Pbgra32);
        result.Render(visual);
        BitmapEncoder encoder = options.Format == ArtFormat.Jpeg ? new JpegBitmapEncoder { QualityLevel = 92 } : new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(result));
        using MemoryStream output = new();
        encoder.Save(output);
        return output.ToArray();
    }

    private static bool IsBaselineJpeg(byte[] bytes)
    {
        if (bytes.Length < 4 || bytes[0] != 0xFF || bytes[1] != 0xD8) return false;
        int offset = 2;
        while (offset < bytes.Length && bytes[offset] == 0xFF)
        {
            while (offset < bytes.Length && bytes[offset] == 0xFF) offset++;
            if (offset >= bytes.Length) break;
            int marker = bytes[offset++];
            if (marker == 0xDA || marker == 0xD9 || offset + 1 >= bytes.Length) break;
            int length = (bytes[offset] << 8) | bytes[offset + 1];
            if (length < 2 || length > bytes.Length - offset) break;
            if (marker == 0xC0) return length >= 8;
            offset += length;
        }
        return false;
    }
}
