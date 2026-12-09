using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml.Linq;

namespace OccultOUC
{
    internal static class FeedbackWorkbook
    {
        static readonly XNamespace Sheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        const string Template = "OccultOUC.FeedbackTemplate.xlsx";

        // Only the data cells in the supplied form change. In particular, its
        // styles, validation lists and merged cells stay in the Excel package.
        public static string Save(string path, IDictionary<string, object> values, bool keepExisting=false)
        {
            if (!string.Equals(Path.GetExtension(path), ".xlsx", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("反馈表请保存为 .xlsx 文件。");
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try {
                using (var source = typeof(FeedbackWorkbook).Assembly.GetManifestResourceStream(Template))
                using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None)) {
                    if (source == null) throw new InvalidDataException("程序缺少内置反馈表模板。");
                    source.CopyTo(file);
                    file.Position = 0;
                    using (var zip = new ZipArchive(file, ZipArchiveMode.Update)) {
                        var entry = zip.GetEntry("xl/worksheets/sheet1.xml");
                        XDocument page;
                        using (var stream = entry.Open()) page = XDocument.Load(stream);
                        var cells = page.Descendants(Sheet + "c").ToDictionary(c => (string)c.Attribute("r"));
                        foreach (var field in values) {
                            if (field.Value == null || Equals(field.Value, "")) continue;
                            XElement cell;
                            if (!cells.TryGetValue(field.Key, out cell))
                                throw new InvalidDataException("反馈表模板缺少单元格 " + field.Key);
                            cell.RemoveNodes();
                            string text = field.Value as string;
                            if (text != null) {
                                if (text.Length > 32767) throw new ArgumentException("单元格 " + field.Key + " 的内容过长。");
                                cell.SetAttributeValue("t", "inlineStr");
                                cell.Add(new XElement(Sheet + "is", new XElement(Sheet + "t",
                                    new XAttribute(XNamespace.Xml + "space", "preserve"), text)));
                                FitNote(cell, field.Key, text);
                            } else {
                                cell.SetAttributeValue("t", null);
                                double number = field.Value is DateTime
                                    ? ((DateTime)field.Value - new DateTime(1899, 12, 30)).TotalDays
                                    : Convert.ToDouble(field.Value, CultureInfo.InvariantCulture);
                                if (!Stats.Finite(number)) throw new ArgumentException("单元格 " + field.Key + " 需要有效数值。");
                                cell.Add(new XElement(Sheet + "v", number.ToString("R", CultureInfo.InvariantCulture)));
                            }
                        }
                        using (var stream = entry.Open()) {
                            stream.SetLength(0);
                            page.Save(stream, SaveOptions.DisableFormatting);
                        }
                    }
                }
                if (keepExisting) {
                    string target=path;
                    for (int copy=2;;copy++) {
                        if (!File.Exists(target)) {
                            try { File.Move(temp,target); return target; }
                            catch (IOException) { if (!File.Exists(target)) throw; }
                        }
                        target=Path.Combine(Path.GetDirectoryName(path),Path.GetFileNameWithoutExtension(path)+" ("+copy+").xlsx");
                    }
                }
                Products.Replace(temp, path);
                return path;
            } finally {
                if (File.Exists(temp)) File.Delete(temp);
            }
        }

        static void FitNote(XElement cell, string address, string text)
        {
            int width;
            switch (address) {
                case "J26": width=13; break;
                case "L55": case "L56": width=22; break;
                case "G58": width=90; break;
                case "B61": width=160; break;
                default: return;
            }
            int lines=text.Split('\n').Sum(line=>Math.Max(1,(line.Sum(c=>c>255?2:1)+width-1)/width));
            if (lines<=1) return;
            var row=cell.Parent;
            double height=Math.Min(409,lines*16.0+3);
            if (height>((double?)row.Attribute("ht") ?? 18)) {
                row.SetAttributeValue("ht",height); row.SetAttributeValue("customHeight",1);
            }
        }
    }
}
