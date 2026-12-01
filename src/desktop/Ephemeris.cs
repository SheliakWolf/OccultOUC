using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace OccultOUC
{
    internal static partial class Kernels
    {
        [DllImport(Photo)]
        internal static extern int screen_orbits(byte[] records, UIntPtr count, double tt, double[] observer, double[] center, double radius, double interval, [Out] byte[] flags);
    }

    internal sealed class Ephemeris
    {
        readonly string data, query;
        readonly List<Search> cache = new List<Search>();
        public int FullScans;
        sealed class Orbit
        {
            public byte[] Row;
            public string Name, Code;
            public double? H, G;
            public double[] Relative, Sun;
        }

        sealed class Search
        {
            public double Bucket, Radius;
            public double[] Center, Site;
            public FieldImage Observer;
            public List<Orbit> Orbits = new List<Orbit>();
            public int Failed;
            public bool HasHG, MissingTarget;
        }

        public string Status { get; private set; }

        public Ephemeris(string data, string query)
        {
            this.data = data;
            this.query = query ?? "";
        }

        static double[] Site(FieldImage f)
        {
            return new[]
            {
                f.Number("GPS_LAT", f.Number("OBSLAT")),
                f.Number("GPS_LONG", f.Number("OBSLONG")),
                f.Number("GPS_ALT", 0)
            };
        }

        internal static double Observer(FieldImage f, double t, double[] pos)
        {
            var site = Site(f);
            double tt;
            if (Kernels.observer_position(t, site[0], site[1], site[2], out tt, pos) != 0)
                throw new InvalidDataException("无效观测时刻");
            return tt;
        }

        public static void Positions(byte[] row, double[] times, FieldImage f, out double[] relative, out double[] sun)
        {
            int n = times.Length;
            double epoch = BitConverter.ToInt32(row, 7) + 2451544.5;
            var tt = new double[n];
            var obs = new double[3 * n];
            var tmp = new double[3];
            for (int i = 0; i < n; i++)
            {
                tt[i] = Observer(f, times[i], tmp);
                tmp.CopyTo(obs, 3 * i);
            }

            var pos = new double[3];
            var vel = new double[3];
            Kernels.orbit_states(row, (UIntPtr)1, new[] { epoch }, (UIntPtr)1, pos, vel);
            var initial = pos.Concat(vel).ToArray();
            pos = new double[n * 3];
            vel = new double[n * 3];
            Kernels.orbit_states(row, (UIntPtr)1, tt, (UIntPtr)(uint)n, pos, vel);
            var light = new double[n];
            for (int i = 0; i < n; i++)
            {
                double sum = 0;
                for (int j = 3 * i; j < 3 * i + 3; j++)
                {
                    double v = pos[j] - obs[j];
                    sum += v * v;
                }

                light[i] = Math.Sqrt(sum) * .00577551833;
            }

            relative = new double[3 * n];
            sun = new double[3 * n];
            if (Kernels.perturbed_positions(epoch, initial, tt, obs, light, n, relative, sun) != 0)
                throw new InvalidDataException("轨道积分超出适用范围或未收敛");
        }

        internal static double[] World(double[] p, int i)
        {
            return new[]
            {
                (Math.Atan2(p[i + 1], p[i]) / PlateSolution.Rad + 360) % 360,
                Math.Atan2(p[i + 2], Stats.Dist(p[i], p[i + 1])) / PlateSolution.Rad
            };
        }

        static double[] Unit(double[] sky)
        {
            double r = sky[0] * PlateSolution.Rad, d = sky[1] * PlateSolution.Rad;
            return new[]
            {
                Math.Cos(d) * Math.Cos(r),
                Math.Cos(d) * Math.Sin(r),
                Math.Sin(d)
            };
        }

        static double Dot(double[] a, double[] b)
        {
            return a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
        }

        static double Angle(double[] a, double[] b)
        {
            return Math.Acos(Math.Max(-1, Math.Min(1, Dot(a, b))));
        }

        Search Scan(FieldImage f, double bucket, double[] center, double radius)
        {
            var s = new Search
            {
                Bucket = bucket,
                Radius = radius,
                Center = center,
                Site = Site(f),
                Observer = f.WithPixels(null)
            };
            var times = Enumerable.Range(0, 21).Select(i => bucket * 600 + i * 30).ToArray();
            var obs = new double[3];
            double tt = Observer(f, times[10], obs);
            string key = OrbitCatalog.Packed(query);
            var selected = new SortedDictionary<int, byte[]>();
            using (var file = new BinaryReader(File.OpenRead(Path.Combine(data, "orbits.bin"))))
            {
                const int batch = 16384;
                var bytes = new byte[batch * 47];
                var flags = new byte[batch];
                int total = checked((int)(file.BaseStream.Length / 47));
                if (file.BaseStream.Length % 47 != 0)
                    throw new InvalidDataException("星库记录不完整");
                for (int first = 0; first < total; first += batch)
                {
                    int n = Math.Min(batch, total - first);
                    if (file.Read(bytes, 0, n * 47) != n * 47)
                        throw new EndOfStreamException();
                    Stats.Check(Kernels.screen_orbits(bytes, (UIntPtr)(uint)n, tt, obs, center, radius, 600, flags));
                    for (int i = 0; i < n; i++)
                        if (flags[i] == 2 || (key.Length > 0 && bytes[i * 47] == key[0] && OrbitCatalog.Designation(bytes, i * 47) == key))
                        {
                            var row = new byte[47];
                            Buffer.BlockCopy(bytes, i * 47, row, 0, 47);
                            selected[first + i] = row;
                        }
                }

                string hgPath = Path.Combine(data, "orbit-hg.bin");
                using (var hg = File.Exists(hgPath) && new FileInfo(hgPath).Length == (long)total * 11 ? new BinaryReader(File.OpenRead(hgPath)) : null)
                {
                    s.HasHG = hg != null;
                    int k = 0, lastCandidate = selected.Count == 0 ? -1 : selected.Last().Key;
                    bool named = query.Length > 0 && query != "*" && !selected.Values.Any(row => OrbitCatalog.Designation(row, 0) == key);
                    foreach (string name in OrbitCatalog.Names(data))
                    {
                        byte[] row;
                        bool wanted = selected.TryGetValue(k, out row);
                        if (named && (name.Equals(query, StringComparison.OrdinalIgnoreCase) || System.Text.RegularExpressions.Regex.Replace(name, @"^\(\d+\)\s*", "").Equals(query, StringComparison.OrdinalIgnoreCase)))
                        {
                            named = false;
                            if (!wanted)
                            {
                                file.BaseStream.Position = (long)k * 47;
                                row = file.ReadBytes(47);
                                wanted = true;
                            }
                        }

                        if (wanted)
                        {
                            var item = new Orbit
                            {
                                Row = row,
                                Name = name,
                                Code = OrbitCatalog.Designation(row, 0)
                            };
                            if (hg != null)
                            {
                                hg.BaseStream.Position = (long)k * 11;
                                var h = hg.ReadBytes(11);
                                if (h.Length == 11 && OrbitCatalog.Designation(h, 0) == item.Code)
                                {
                                    short H = BitConverter.ToInt16(h, 7), G = BitConverter.ToInt16(h, 9);
                                    if (H != short.MinValue)
                                        item.H = H / 100.0;
                                    if (G != short.MinValue)
                                        item.G = G / 100.0;
                                }
                            }

                            try
                            {
                                Positions(row, times, f, out item.Relative, out item.Sun);
                                s.Orbits.Add(item);
                            }
                            catch (InvalidDataException)
                            {
                                s.Failed++;
                            }
                        }

                        if (!named && k >= lastCandidate)
                            break;
                        k++;
                    }

                    s.MissingTarget = named;
                }
            }

            FullScans++;
            if (cache.Count == 4)
                cache.RemoveAt(0);
            cache.Add(s);
            return s;
        }

        public Measurement[] At(FieldImage f, PlateSolution p, double time, double dx, double dy)
        {
            if (p == null)
                return new Measurement[0];
            double bucket = Math.Floor(time / 600);
            var center = Unit(p.World(f.Width * .5 - dx, f.Height * .5 - dy));
            double r = new[]
            {
                0,
                f.Width
            }.Max(x => new[] { 0, f.Height }.Max(y => Angle(center, Unit(p.World(x - dx, y - dy)))));
            var site = Site(f);
            var s = cache.LastOrDefault(a => a.Bucket == bucket && (a.Site.SequenceEqual(site) || Stats.Dist(Stats.Dist((a.Site[0] - site[0]) * 111320, Math.IEEERemainder(a.Site[1] - site[1], 360) * 111320 * Math.Cos(site[0] * PlateSolution.Rad)), a.Site[2] - site[2]) <= 50) && Angle(a.Center, center) + r <= a.Radius) ?? Scan(f, bucket, center, r + .08 * PlateSolution.Rad);
            Status = (s.HasHG ? "" : " · 缺少 H/G 星等表") + (s.Failed == 0 ? "" : " · " + s.Failed + " 条候选轨道积分失败") + (s.MissingTarget ? " · 指定目标未在星库中找到" : "");
            double u = (time - bucket * 600) / 30;
            int index = Math.Min(19, (int)u);
            double frac = u - index;
            var corr = new double[3];
            if (!site.SequenceEqual(s.Site))
            {
                var old = new double[3];
                var cur = new double[3];
                Observer(s.Observer, time, old);
                Observer(f, time, cur);
                for (int j = 0; j < 3; j++)
                    corr[j] = old[j] - cur[j];
            }

            var list = new List<Measurement>();
            foreach (var a in s.Orbits)
            {
                var rel = new double[3];
                var sun = new double[3];
                for (int j = 0; j < 3; j++)
                {
                    int k = 3 * index + j;
                    rel[j] = a.Relative[k] + frac * (a.Relative[k + 3] - a.Relative[k]) + corr[j];
                    sun[j] = a.Sun[k] + frac * (a.Sun[k + 3] - a.Sun[k]);
                }

                if (Dot(rel, rel) < .005 * .005)
                    Positions(a.Row, new[] { time }, f, out rel, out sun);
                if (Dot(rel, center) <= 0)
                    continue;
                var sky = World(rel, 0);
                var xy = p.Pixel(sky[0], sky[1]);
                xy[0] += dx;
                xy[1] += dy;
                if (xy[0] < 0 || xy[1] < 0 || xy[0] >= f.Width || xy[1] >= f.Height)
                    continue;
                double dist = Math.Sqrt(Dot(rel, rel) * Dot(sun, sun));
                double tan = Math.Tan(Math.Acos(Math.Max(-1, Math.Min(1, Dot(rel, sun) / dist))) / 2);
                double? phase = (1 - a.G) * Math.Exp(-3.33 * Math.Pow(tan, .63)) + a.G * Math.Exp(-1.87 * Math.Pow(tan, 1.22));
                list.Add(new Measurement { name = a.Name, code = a.Code, ra_deg = sky[0], dec_deg = sky[1], x_px = xy[0], y_px = xy[1], predicted_v = phase > 0 ? a.H + 5 * Math.Log10(dist) - 2.5 * Math.Log10(phase.Value) : null, epoch_utc = FieldImage.Utc(time), h = a.H, g = a.G, orbit_age_days = Math.Round(time / 86400 + 2440587.5 - (BitConverter.ToInt32(a.Row, 7) + 2451544.5), 2) });
            }

            return list.ToArray();
        }
    }
}
