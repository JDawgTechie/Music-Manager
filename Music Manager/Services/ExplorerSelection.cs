using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace MusicManager;

internal static class ExplorerSelection
{
    internal const string Argument = "--explorer-selection";

    public static string[] Read(string value)
    {
        if (!long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long handleValue) ||
            handleValue <= 0 || (IntPtr.Size == 4 && handleValue > int.MaxValue))
            throw new InvalidDataException("Explorer did not pass a valid file selection");

        using SafeFileHandle handle = new(new IntPtr(handleValue), ownsHandle: true);
        const uint diskFile = 1;
        if (GetFileType(handle) != diskFile)
            throw new InvalidDataException("Explorer did not pass a readable file selection");

        using FileStream stream = new(handle, FileAccess.Read);
        using StreamReader reader = new(stream, Encoding.Unicode);
        List<string> paths = new();
        string path;
        while ((path = reader.ReadLine()) != null)
            if (Path.IsPathRooted(path) && AudioArtwork.IsAudio(path)) paths.Add(path);
        return paths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    [DllImport("kernel32.dll")]
    private static extern uint GetFileType(SafeFileHandle file);
}
