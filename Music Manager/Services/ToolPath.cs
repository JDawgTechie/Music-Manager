using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security;
using System.Threading;
using Microsoft.Win32;

namespace ToolInstallation
{
    internal static class ToolPath
    {
        private const string PathVariable = "PATH";
        private const string EnvironmentKey = "Environment";

        public static IEnumerable<string> SearchDirectories()
        {
            string processPath = Environment.GetEnvironmentVariable(PathVariable);
            string userPath = Environment.GetEnvironmentVariable(PathVariable, EnvironmentVariableTarget.User);
            return ReadDirectories(processPath).Concat(ReadDirectories(userPath)).Distinct(StringComparer.OrdinalIgnoreCase);
        }

        public static void Register(params string[] folders)
        {
            if (folders.Length == 0) return;

            bool changed;
            using (var mutex = new Mutex(false, @"Local\MediaToolUserPath"))
            {
                bool acquired;
                try { acquired = mutex.WaitOne(TimeSpan.FromSeconds(5)); }
                catch (AbandonedMutexException) { acquired = true; }
                if (!acquired) throw new IOException("Another installer is updating PATH. Try Update Tools again.");

                try
                {
                    using (RegistryKey environment = Registry.CurrentUser.CreateSubKey(EnvironmentKey))
                    {
                        if (environment == null) throw new IOException("Windows did not open the user environment settings.");
                        string current = environment.GetValue(PathVariable, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                        string updated = AppendDirectories(current, folders);
                        changed = !string.Equals(current, updated, StringComparison.Ordinal);
                        if (changed)
                        {
                            RegistryValueKind kind = current == null ? RegistryValueKind.ExpandString : environment.GetValueKind(PathVariable);
                            environment.SetValue(PathVariable, updated, kind);
                        }
                    }
                }
                finally { mutex.ReleaseMutex(); }
            }

            string processPath = Environment.GetEnvironmentVariable(PathVariable);
            Environment.SetEnvironmentVariable(PathVariable, AppendDirectories(processPath, folders));
            if (changed) SendMessageTimeout(new IntPtr(0xffff), 0x001a, IntPtr.Zero, EnvironmentKey, 0x0002, 1000, out _);
        }

        public static bool IsRegistrationError(Exception error) =>
            error is IOException || error is UnauthorizedAccessException || error is SecurityException || error is ArgumentException;

        private static string AppendDirectories(string path, IEnumerable<string> folders)
        {
            var known = new HashSet<string>(ReadDirectories(path), StringComparer.OrdinalIgnoreCase);
            var additions = new List<string>();
            foreach (string folder in folders)
            {
                if (folder.IndexOf(Path.PathSeparator) >= 0)
                    throw new ArgumentException("A tool folder containing a semicolon cannot be added to PATH.");
                if (known.Add(NormalizeDirectory(folder))) additions.Add(folder);
            }

            if (additions.Count == 0) return path;
            string suffix = string.Join(Path.PathSeparator.ToString(), additions);
            if (string.IsNullOrEmpty(path)) return suffix;
            return path.EndsWith(Path.PathSeparator.ToString(), StringComparison.Ordinal) ? path + suffix : path + Path.PathSeparator + suffix;
        }

        private static IEnumerable<string> ReadDirectories(string path) =>
            (path ?? string.Empty).Split(Path.PathSeparator)
                .Select(part => NormalizeDirectory(Environment.ExpandEnvironmentVariables(part.Trim().Trim('"'))))
                .Where(part => part.Length > 0);

        private static string NormalizeDirectory(string directory)
        {
            directory = directory.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
            return directory.Length == 3 && directory[1] == ':' ? directory : directory.TrimEnd(Path.DirectorySeparatorChar);
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr wParam, string lParam,
            uint flags, uint timeout, out IntPtr result);
    }
}
