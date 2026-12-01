using System;
using System.IO;
using System.Web.Script.Serialization;

namespace OccultOUC
{
    internal sealed class DesktopPreferences
    {
        public string SourceDirectory { get; set; }
        public string OutputDirectory { get; set; }
        public string ReferenceDirectory { get; set; }
        public int Theme { get; set; }
        public int Brightness { get; set; }
        public DesktopPreferences() { Brightness = 100; }

        internal static string DefaultPath {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OccultOUC", "settings.json"); }
        }
        internal static string DirectoryOf(string path)
        {
            if (Directory.Exists(path)) return Path.GetFullPath(path);
            return File.Exists(path) ? Path.GetDirectoryName(Path.GetFullPath(path)) : "";
        }
        internal static DesktopPreferences Load(string path)
        {
            try {
                var saved = new JavaScriptSerializer().Deserialize<DesktopPreferences>(File.ReadAllText(path));
                if (saved != null) {
                    if (saved.Theme < 0 || saved.Theme > 2) saved.Theme = 0;
                    saved.Brightness = Math.Max(24, Math.Min(160, saved.Brightness));
                    return saved;
                }
            } catch (IOException) { } catch (UnauthorizedAccessException) { }
              catch (ArgumentException) { } catch (InvalidOperationException) { }
            return new DesktopPreferences();
        }
        internal void Save(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try {
                File.WriteAllText(temp, new JavaScriptSerializer().Serialize(this), Products.Utf8);
                Products.Replace(temp, path);
            } finally { if (File.Exists(temp)) File.Delete(temp); }
        }
    }
}
