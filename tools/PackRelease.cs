using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Runtime.InteropServices;

internal static class PackRelease
{
    static readonly HashSet<string> LegacyExtensions = new HashSet<string>(new[] { ".py", ".pyc", ".pyo", ".pyd", ".pyw", ".whl", ".pyz", ".spec" }, StringComparer.OrdinalIgnoreCase);
    static IEnumerable<string> Files(string dir)
    {
        foreach (string path in Directory.EnumerateFileSystemEntries(dir))
        {
            var attrs = File.GetAttributes(path);
            if ((attrs & FileAttributes.ReparsePoint) != 0)
                throw new IOException("发布目录中含有链接：" + path);
            if ((attrs & FileAttributes.Directory) != 0)
            {
                foreach (var child in Files(path))
                    yield return child;
            }
            else
                yield return path;
        }
    }

    static byte[] Digest(Stream stream)
    {
        using (var sha = SHA256.Create())
            return sha.ComputeHash(stream);
    }

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool MoveFileEx(string from, string to, int flags);
    static int Main(string[] args)
    {
        string candidate = null;
        try
        {
            string root = Path.GetFullPath(args[0]).TrimEnd(Path.DirectorySeparatorChar), outFile = Path.GetFullPath(args[1]);
            foreach(string executable in new[]{"OccultOUC.exe","OccultDesktop.exe"}) {
                var application=System.Reflection.Assembly.LoadFile(Path.Combine(root,executable));
                int count=OccultOUC.NativeRuntime.Verify(root,application);
                Console.WriteLine(executable+": verified "+count+" native entry points");
            }
            candidate = outFile + "." + Guid.NewGuid().ToString("N") + ".partial";
            var inventory = new SortedDictionary<string, string>(StringComparer.Ordinal);
            var launchers = new[] { "OccultOUC.exe", "OccultDesktop.exe", "OccultAstro.dll", "OccultPhotometry.dll",
                "LICENSE", "README.md", "使用说明.txt", "性能对照.txt", "notices/scipy-DOP853.txt", "notices/Gaia-EDR3.txt" };
            var trees = new[] { "data", "sample", "src/desktop", "src/native" };
            foreach (var file in launchers.Select(name => Path.GetFullPath(Path.Combine(root, name)))
                .Concat(trees.SelectMany(dir => Files(Path.Combine(root, dir)))))
            {
                string relative = file.Substring(root.Length + 1).Replace('\\', '/');
                if (LegacyExtensions.Contains(Path.GetExtension(file)) || relative.StartsWith("_internal/") || relative.StartsWith("src/__pycache__/") || Path.GetFileName(file).StartsWith("python", StringComparison.OrdinalIgnoreCase) || Path.GetFileName(file).Equals("OccultEngine.exe", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("发现未退役的 Python 运行文件：" + relative);
                inventory["OccultOUC/" + relative] = file;
            }
            foreach(string group in new[]{"tests","tools"}){
                string folder=Path.Combine(Environment.CurrentDirectory,group);
                if(!Directory.Exists(folder))continue;
                foreach(string file in Directory.GetFiles(folder)){
                    string ext=Path.GetExtension(file);
                    if(ext==".cs" || ext==".cmd") inventory["OccultOUC/"+group+"/"+Path.GetFileName(file)]=file;
                }
            }

            string example = args.Length > 2 ? args[2] : Directory.Exists(Path.Combine(root, "example-report"))
                ? Path.Combine(root, "example-report") : Path.Combine(Path.GetDirectoryName(root), "示例结果");
            if (Directory.Exists(example))
                foreach (var file in Directory.GetFiles(example))
                    inventory["OccultOUC/example-report/" + Path.GetFileName(file)] = file;
            foreach (var required in new[]
            {
                "OccultOUC.exe",
                "OccultDesktop.exe",
                "OccultAstro.dll",
                "OccultPhotometry.dll",
                "src/desktop/build.cmd",
                "src/native/build.cmd",
                "data/sky.bin",
                "data/orbits.bin",
                "data/manifest.json"
            }

            )
                if (!inventory.ContainsKey("OccultOUC/" + required))
                    throw new FileNotFoundException(required);
            using (var z = ZipFile.Open(candidate, ZipArchiveMode.Create))
            {
                foreach (var kv in inventory)
                    z.CreateEntryFromFile(kv.Value, kv.Key, CompressionLevel.Optimal);
            }

            using (var z = ZipFile.OpenRead(candidate))
            {
                if (z.Entries.Count != inventory.Count)
                    throw new InvalidDataException("文件数不一致");
                foreach (var file in z.Entries)
                    using (var a = file.Open())
                    using (var b = File.OpenRead(inventory[file.FullName]))
                    {
                        if (file.Length != b.Length || !Digest(a).SequenceEqual(Digest(b)))
                            throw new InvalidDataException(file.FullName + " 校验失败");
                    }
            }

            if (!MoveFileEx(candidate, outFile, 1))
                throw new IOException("无法替换发行包", new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()));
            Console.WriteLine("Verified " + inventory.Count + " files, " + new FileInfo(outFile).Length + " bytes: " + outFile);
            return 0;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine(e.Message);
            return 1;
        }
        finally
        {
            if (candidate != null && File.Exists(candidate))
                File.Delete(candidate);
        }
    }
}
