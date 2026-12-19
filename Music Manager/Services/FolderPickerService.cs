using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace MusicManager
{
    public static class FolderPickerService
    {
        private const int Canceled = unchecked((int)0x800704C7);

        public static string Show(Window owner, string title, string initialFolder)
        {
            IFileDialog dialog = (IFileDialog)new FileOpenDialog();
            IShellItem initialItem = null;
            IShellItem resultItem = null;
            try
            {
                dialog.SetTitle(title);
                dialog.SetOkButtonLabel("Select Folder");
                dialog.SetOptions(FileOpenOptions.PickFolders | FileOpenOptions.ForceFileSystem | FileOpenOptions.PathMustExist | FileOpenOptions.NoChangeDirectory);
                if (!string.IsNullOrWhiteSpace(initialFolder) && Directory.Exists(initialFolder))
                {
                    Guid shellItemId = typeof(IShellItem).GUID;
                    SHCreateItemFromParsingName(initialFolder, IntPtr.Zero, ref shellItemId, out initialItem);
                    dialog.SetFolder(initialItem);
                }
                int result = dialog.Show(owner == null ? IntPtr.Zero : new WindowInteropHelper(owner).Handle);
                if (result == Canceled) return null;
                Marshal.ThrowExceptionForHR(result);
                dialog.GetResult(out resultItem);
                IntPtr displayName;
                resultItem.GetDisplayName(ShellDisplayName.FileSystemPath, out displayName);
                try { return Marshal.PtrToStringUni(displayName); }
                finally { Marshal.FreeCoTaskMem(displayName); }
            }
            finally
            {
                if (resultItem != null) Marshal.FinalReleaseComObject(resultItem);
                if (initialItem != null) Marshal.FinalReleaseComObject(initialItem);
                Marshal.FinalReleaseComObject(dialog);
            }
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
        private static extern void SHCreateItemFromParsingName(string path, IntPtr bindingContext, ref Guid shellItemId, out IShellItem shellItem);

        [ComImport, Guid("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7")]
        private class FileOpenDialog { }

        [ComImport, Guid("42F85136-DB7E-439C-85F1-E4075D135FC8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IFileDialog
        {
            [PreserveSig] int Show(IntPtr parent);
            void SetFileTypes(uint fileTypeCount, IntPtr filterSpecifications);
            void SetFileTypeIndex(uint fileType);
            void GetFileTypeIndex(out uint fileType);
            void Advise(IntPtr events, out uint cookie);
            void Unadvise(uint cookie);
            void SetOptions(FileOpenOptions options);
            void GetOptions(out FileOpenOptions options);
            void SetDefaultFolder(IShellItem shellItem);
            void SetFolder(IShellItem shellItem);
            void GetFolder(out IShellItem shellItem);
            void GetCurrentSelection(out IShellItem shellItem);
            void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string name);
            void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string name);
            void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
            void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string text);
            void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string label);
            void GetResult(out IShellItem shellItem);
            void AddPlace(IShellItem shellItem, int alignment);
            void SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)] string extension);
            void Close(int result);
            void SetClientGuid(ref Guid guid);
            void ClearClientData();
            void SetFilter(IntPtr filter);
        }

        [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItem
        {
            void BindToHandler(IntPtr bindingContext, ref Guid handlerId, ref Guid interfaceId, out IntPtr interfacePointer);
            void GetParent(out IShellItem shellItem);
            void GetDisplayName(ShellDisplayName displayName, out IntPtr name);
            void GetAttributes(uint attributeMask, out uint attributes);
            void Compare(IShellItem shellItem, uint hint, out int order);
        }

        [Flags]
        private enum FileOpenOptions : uint { PickFolders = 0x20, ForceFileSystem = 0x40, NoChangeDirectory = 0x8, PathMustExist = 0x800 }
        private enum ShellDisplayName : uint { FileSystemPath = 0x80058000 }
    }
}
