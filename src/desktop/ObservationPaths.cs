using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace OccultOUC
{
    internal static class ObservationPaths
    {
        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeFileHandle CreateFile(string path, uint access, FileShare share, IntPtr security,
            FileMode mode, uint flags, IntPtr template);
        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern uint GetFinalPathNameByHandle(SafeFileHandle handle, StringBuilder path, uint size, uint flags);

        // Resolve existing directory junctions as well as the parent of a new output directory.
        static string Physical(string path)
        {
            var directory = new DirectoryInfo(path);
            if (!directory.Exists && directory.Parent != null)
                return Path.Combine(Physical(directory.Parent.FullName), directory.Name);
            using (var handle = CreateFile(directory.FullName, 0, FileShare.ReadWrite | FileShare.Delete,
                IntPtr.Zero, FileMode.Open, 0x02000000, IntPtr.Zero)) {
                var name = new StringBuilder(32768);
                if (!handle.IsInvalid) {
                    uint length = GetFinalPathNameByHandle(handle, name, (uint)name.Capacity, 0);
                    if (length > 0 && length < name.Capacity) return name.ToString();
                }
                throw new IOException("无法确认目录位置：" + directory.FullName,
                    new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()));
            }
        }

        static bool Within(string path, string directory)
        {
            string prefix = directory.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return (path.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar).StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }

        public static void CheckOutput(string source, string destination)
        {
            string input = Path.GetFullPath(source);
            if (File.Exists(input)) input = Path.GetDirectoryName(input);
            string output = Path.GetFullPath(destination);
            if (Within(output, input) || (Directory.Exists(input) && Within(Physical(output), Physical(input))))
                throw new ArgumentException("观测目录只读，请选择观测目录以外的输出目录。");
        }
    }
}
