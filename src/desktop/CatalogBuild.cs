using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Linq;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Globalization;
using System.Web.Script.Serialization;

namespace OccultOUC
{
    internal static class CatalogBuild
    {
        [System.Runtime.InteropServices.DllImport("OccultPhotometry.dll", CharSet = System.Runtime.InteropServices.CharSet.Ansi, ExactSpelling = true)]
        static extern int catalog_double(string field, out double value);
        internal static string Hash(string path)
        {
            using (var f = File.OpenRead(path))
            using (var h = SHA256.Create())
                return BitConverter.ToString(h.ComputeHash(f)).Replace("-", "").ToLowerInvariant();
        }

        static string Part(string line, int a, int n)
        {
            return a >= line.Length ? "" : line.Substring(a, Math.Min(n, line.Length - a)).Trim();
        }

        static short Hundredths(string text)
        {
            double v;
            return double.TryParse(text, NumberStyles.Float, FieldImage.Inv, out v) && Stats.Finite(v) ? checked((short)Math.Round(100 * v)) : short.MinValue;
        }

        static byte[] Code(string s)
        {
            var b = new byte[7];
            Encoding.ASCII.GetBytes(s).CopyTo(b, 0);
            return b;
        }

        static void HG(BinaryWriter writer, string line)
        {
            writer.Write(Code(Part(line, 0, 7)));
            short h = Hundredths(Part(line, 8, 5));
            writer.Write(h == 9999 ? short.MinValue : h);
            writer.Write(Hundredths(Part(line, 14, 5)));
        }

        static int Base36(char c)
        {
            int n = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ".IndexOf(char.ToUpperInvariant(c));
            if (n < 0)
                throw new FormatException();
            return n;
        }

        static bool Orbit(string line, out byte[] row)
        {
            row = null;
            try
            {
                var p = Part(line, 20, 5);
                if (p.Length != 5)
                    return false;
                var epoch = new DateTime(Base36(p[0]) * 100 + int.Parse(p.Substring(1, 2)), Base36(p[3]), Base36(p[4]));
                using (var ms = new MemoryStream(47))
                using (var w = new BinaryWriter(ms))
                {
                    Func<int, int, double> num = (start, n) =>
                    {
                        double v;
                        if (catalog_double(Part(line, start, n), out v) != 0)
                            throw new FormatException();
                        return v;
                    };
                    w.Write(Code(Part(line, 0, 7)));
                    w.Write((int)(epoch - new DateTime(2000, 1, 1)).TotalDays);
                    foreach (int start in new[]
                    {
                        26,
                        37,
                        48,
                        59
                    }

                    )
                        w.Write(checked((int)Math.Round(num(start, 9) * 1e5)));
                    w.Write(checked((int)Math.Round(num(70, 9) * 1e7)));
                    w.Write(num(92, 11));
                    w.Write(num(80, 11));
                    row = ms.ToArray();
                    return true;
                }
            }
            catch (FormatException)
            {
                return false;
            }
            catch (ArgumentException)
            {
                return false;
            }
            catch (OverflowException)
            {
                return false;
            }
        }

        internal static void Zlib(Stream dest, byte[] raw, bool compact=false)
        {
            dest.WriteByte(0x78);
            dest.WriteByte(1);
            using (var deflate = new DeflateStream(dest, compact?CompressionLevel.Optimal:CompressionLevel.Fastest, true))
                deflate.Write(raw, 0, raw.Length);
            uint a = 1, b = 0;
            foreach (byte v in raw)
            {
                a = (a + v) % 65521;
                b = (b + a) % 65521;
            }

            uint check = (b << 16) | a;
            for (int i = 3; i >= 0; i--)
                dest.WriteByte((byte)(check >> (8 * i)));
        }

        static void WriteTile(Stream db, uint[] index, int k, ushort[] values)
        {
            var packed = new byte[values.Length * sizeof(ushort)];
            Buffer.BlockCopy(values, 0, packed, 0, packed.Length);
            long pos = db.Position;
            Zlib(db, packed);
            index[k] = checked((uint)pos);
            index[k + 1] = checked((uint)(db.Position - pos));
            index[k + 2] = (uint)(values.Length / 3);
        }

        static void ReadVizier(string raw, Stream db, uint[] index)
        {
            var tiles = new List<ushort>[180 * 360];
            bool header = false;
            int lineNumber = 0;
            foreach (string line in File.ReadLines(raw))
            {
                lineNumber++;
                if (line.StartsWith("#INFO", StringComparison.OrdinalIgnoreCase) &&
                    Regex.IsMatch(line, @"\b(ERROR|OVERFLOW)\b", RegexOptions.IgnoreCase))
                    throw new InvalidDataException("VizieR 导出不完整：" + line);
                if (string.IsNullOrWhiteSpace(line) || line.StartsWith("#"))
                    continue;
                var fields = line.Split('\t');
                if (!header)
                {
                    if (line.TrimEnd() != "RAJ2000\tDEJ2000\tVmag")
                        throw new InvalidDataException("APASS TSV 表头应为 RAJ2000、DEJ2000、Vmag（用制表符分隔）");
                    header = true;
                    continue;
                }
                if (line.TrimEnd() == "deg\tdeg\tmag" || (fields.Length == 3 && fields.All(f => f.Trim().Length > 0 && f.Trim().All(c => c == '-'))))
                    continue;

                double ra, dec, mag = double.NaN;
                if (fields.Length != 3 ||
                    !double.TryParse(fields[0], NumberStyles.Float, CultureInfo.InvariantCulture, out ra) || !Stats.Finite(ra) || ra < 0 || ra > 360 ||
                    !double.TryParse(fields[1], NumberStyles.Float, CultureInfo.InvariantCulture, out dec) || !Stats.Finite(dec) || dec < -90 || dec > 90 ||
                    (!string.IsNullOrWhiteSpace(fields[2]) && !double.TryParse(fields[2], NumberStyles.Float, CultureInfo.InvariantCulture, out mag)))
                    throw new InvalidDataException("无效 APASS TSV 记录，行号：" + lineNumber);
                if (ra == 360) ra = 0;
                int r = (int)Math.Floor(ra), d = Math.Min(89, (int)Math.Floor(dec));
                int tile = (d + 90) * 360 + r;
                if (tiles[tile] == null) tiles[tile] = new List<ushort>();
                tiles[tile].Add((ushort)Math.Round((ra - r) * 65535));
                tiles[tile].Add((ushort)Math.Round((dec - d) * 65535));
                tiles[tile].Add(mag >= 4 && mag <= 28 ? (ushort)Math.Round(mag * 100) : ushort.MaxValue);
            }
            for (int t = 0; t < tiles.Length; t++)
                if (tiles[t] != null) WriteTile(db, index, t * 3, tiles[t].ToArray());
        }

        static void ReadLegacyZip(string raw, Stream db, uint[] index)
        {
            using (var zip = ZipFile.OpenRead(raw))
            {
                var match = new Regex(@"^de_([NS])(\d{3})/ra_(\d{3})$");
                foreach (var file in zip.Entries)
                {
                    var m = match.Match(file.FullName);
                    if (!m.Success || file.Length == 0)
                        continue;
                    int zone = int.Parse(m.Groups[2].Value);
                    if (m.Groups[1].Value == "S")
                        zone = -zone - 1;
                    int r = int.Parse(m.Groups[3].Value);
                    if (zone < -90 || zone >= 90 || r >= 360 || file.Length % 22 != 0)
                        throw new InvalidDataException("无效 APASS 星区：" + file.FullName);
                    int k = ((zone + 90) * 360 + r) * 3, n = checked((int)(file.Length / 22));
                    if (index[k + 1] != 0)
                        throw new InvalidDataException("重复星区");
                    using (var br = new BinaryReader(file.Open()))
                    {
                        byte[] input = br.ReadBytes(checked(n * 22));
                        if (input.Length != n * 22)
                            throw new EndOfStreamException();
                        var values = new ushort[n * 3];
                        for (int j = 0; j < n; j++)
                        {
                            double ra = (BitConverter.ToInt32(input, j * 22 + 16) - 54713) * 1e-6, dec = (BitConverter.ToInt32(input, j * 22 + 4) - 78331) * 1e-6, mag = (BitConverter.ToUInt16(input, j * 22 + 2) - 5293) * .001;
                            values[3 * j] = (ushort)Math.Min(65535, Math.Max(0, Math.Round((ra - r) * 65535)));
                            values[3 * j + 1] = (ushort)Math.Min(65535, Math.Max(0, Math.Round((dec - zone) * 65535)));
                            values[3 * j + 2] = mag >= 4 && mag <= 28 ? (ushort)Math.Round(mag * 100) : ushort.MaxValue;
                        }

                        WriteTile(db, index, k, values);
                    }
                }
            }
        }

        public static void Build(string raw, string mpc, string output)
        {
            if (Directory.Exists(output))
                throw new IOException("请为星库选择新的目录");
            string tmp = output + "." + Guid.NewGuid().ToString("N") + ".partial";
            Directory.CreateDirectory(tmp);
            try
            {
                BuildFiles(raw, mpc, tmp);
                Directory.Move(tmp, output);
            }
            finally
            {
                if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
            }
        }

        static void BuildFiles(string raw, string mpc, string tmp)
        {
            var index = new uint[180 * 360 * 3];
            bool legacy = string.Equals(Path.GetExtension(raw), ".zip", StringComparison.OrdinalIgnoreCase);
            using (var db = File.Create(Path.Combine(tmp, "sky.bin")))
            {
                if (legacy) ReadLegacyZip(raw, db, index);
                else ReadVizier(raw, db, index);
            }
            var counts = index.Where((value, k) => k % 3 == 2 && value != 0).ToArray();
            if (counts.Length == 0) throw new InvalidDataException("APASS 输入中没有恒星记录");
            int orbits = 0, skip = 0;
            using (var npy = new BinaryWriter(File.Create(Path.Combine(tmp, "sky-index.npy"))))
            {
                string repr = "{'descr': '<u4', 'fortran_order': False, 'shape': (180, 360, 3), }";
                string header = repr.PadRight(117) + '\n';
                npy.Write(new byte[] { 147, 78, 85, 77, 80, 89, 1, 0 });
                npy.Write((ushort)header.Length);
                npy.Write(Encoding.ASCII.GetBytes(header));
                foreach (uint v in index)
                    npy.Write(v);
            }

            using (var sr = new StreamReader(mpc, Encoding.GetEncoding(28591)))
            using (var orb = new BinaryWriter(File.Create(Path.Combine(tmp, "orbits.bin"))))
            using (var hg = new BinaryWriter(File.Create(Path.Combine(tmp, "orbit-hg.bin"))))
            using (var gz = new GZipStream(File.Create(Path.Combine(tmp, "names.tsv.gz")), CompressionMode.Compress))
            using (var names = new StreamWriter(gz, Products.Utf8))
            {
                string line;
                using (var notice = new StreamWriter(Path.Combine(tmp, "MPC-notice.txt"), false, Products.Utf8))
                {
                    while ((line = sr.ReadLine()) != null)
                    {
                        notice.WriteLine(line);
                        if (line.StartsWith("----------"))
                            break;
                    }

                    if (line == null)
                        throw new InvalidDataException("MPCORB 缺少数据分隔行");
                }

                while ((line = sr.ReadLine()) != null)
                {
                    if (string.IsNullOrWhiteSpace(line))
                        continue;
                    byte[] record;
                    if (!Orbit(line, out record))
                    {
                        skip++;
                        continue;
                    }

                    orb.Write(record);
                    HG(hg, line);
                    names.WriteLine(Part(line, 166, 28) + "\t" + Part(line, 107, 9) + "\t" + Part(line, 150, 10));
                    orbits++;
                }
            }

            var hashes = Directory.GetFiles(tmp).ToDictionary(p => Path.GetFileName(p), Hash);
            Products.Json(Path.Combine(tmp, "manifest.json"), new {
                stars = counts.Sum(n => (long)n), orbits = orbits, skipped_orbits = skip, apass_tiles = counts.Length,
                apass_input_format = legacy ? "legacy-22-byte-zip" : "VizieR II/336/apass9 TSV",
                mpc_sha256 = Hash(mpc), apass_copy_sha256 = Hash(raw),
                created = DateTime.Today.ToString("yyyy-MM-dd"), V_offset_mmag = legacy ? (int?)5293 : null,
                encoding = "1", files_sha256 = hashes
            });
        }

        public static void BuildHG(string mpc, string data)
        {
            var manifest = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(Path.Combine(data, "manifest.json")));
            if (!string.Equals((string)manifest["mpc_sha256"], Hash(mpc), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("MPCORB 来源与星库快照不一致");
            string dest = Path.Combine(data, "orbit-hg.bin"), tmp = dest + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var sr = new StreamReader(mpc, Encoding.GetEncoding(28591)))
                using (var db = new BinaryReader(File.OpenRead(Path.Combine(data, "orbits.bin"))))
                using (var hg = new BinaryWriter(File.Create(tmp)))
                {
                    string line;
                    while ((line = sr.ReadLine()) != null && !line.StartsWith("----------"))
                    {
                    }

                    while ((line = sr.ReadLine()) != null)
                    {
                        if (string.IsNullOrWhiteSpace(line))
                            continue;
                        byte[] row;
                        if (!Orbit(line, out row))
                            continue;
                        if (!db.ReadBytes(47).SequenceEqual(row))
                            throw new InvalidDataException("轨道记录与星库顺序不一致");
                        HG(hg, line);
                    }

                    if (db.BaseStream.Position != db.BaseStream.Length)
                        throw new InvalidDataException("轨道记录数不一致");
                }

                Products.Replace(tmp, dest);
            }
            finally
            {
                if (File.Exists(tmp))
                    File.Delete(tmp);
            }
        }
    }
}
