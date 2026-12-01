using System;
using System.Linq;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.IO;

namespace OccultOUC
{
    internal static partial class Kernels
    {
        [DllImport(Photo)]
        internal static extern int guide_impulse(double sigma, int pad, [Out] float[] result);
        [DllImport(Photo)]
        internal static extern int guide_maps(float[] frame, int w, int h, int minY, double[] guides, float[] weights, int n, int cx, int cy, int radius, int pad, double sigma, float norm, int target, double tx, double ty, [Out] double[] combined, [Out] double[] maps);
        [DllImport(Photo)]
        internal static extern int guide_peak(double[] field, int w, int h, [Out] double[] result);
        [DllImport(Photo)]
        internal static extern int match_guides(double[] combined, double[] maps, float[] weights, double[] guides, long[] ids, int n, double[] xy, UIntPtr sites, int radius, double[] evidence, int pooled, [Out] double[] result);
        [DllImport(Photo)]
        internal static extern int global_offset(double[] xy, int n, double[] guides, int m, [Out] double[] result);
        [DllImport(Photo)]
        internal static extern int measure_target_frame(float[] frame, int w, int h, double[] xy, double[] baseline, int n, double dx, double dy, double radius, double gain, double saturation, int overlay, [Out] double[] values);
        [DllImport(Photo)]
        internal static extern int measure_target_frame_ex(float[] frame, int w, int h, double[] xy, double[] baseline, int n, double dx, double dy, double radius, double gain, double saturation, int overlay, [Out] double[] values, [Out] double[] common);
        [DllImport(Photo)]
        internal static extern int segment_flux(double[] flux, int count, double sigma, double penalty, [Out] int[] ends);
        [DllImport(Photo)]
        internal static extern int shift_add(float[] img, [In, Out] double[] total, int w, int h, int x0, int x1, int y0, int y1, int ix, int iy, double fx, double fy);
        [DllImport(Photo)]
        internal static extern int shift_subtract(float[] img, [In, Out] double[] total, int w, int h, int x0, int x1, int y0, int y1, int ix, int iy, double fx, double fy);
        [DllImport(Photo)]
        internal static extern int finish_stack32(double[] total, int[] corners, int w, int h, [Out] int[] coverage, [Out] float[] mean);
        [DllImport(Photo)]
        internal static extern int finish_stack64(double[] total, long[] corners, int w, int h, [Out] long[] coverage, [Out] float[] mean);
        [DllImport(Photo)]
        internal static extern int fit_contacts(double[] seconds, double[] exposures, double[] flux, UIntPtr count, double duration, double cadence, [Out] double[] result);
        [DllImport(Photo)]
        internal static extern int reference_translate(float[] image, int w, int h, double dx, double dy, [Out] float[] result);
        [DllImport(Photo)]
        internal static extern int reference_median(float[] tile, int count, int pixels, [Out] float[] result);
    }

    internal static class Stats
    {
        public static bool Finite(double x)
        {
            return !double.IsNaN(x) && !double.IsInfinity(x);
        }

        public static double Median(IEnumerable<double> x)
        {
            var a = x.Where(Finite).OrderBy(v => v).ToArray();
            return a.Length == 0 ? double.NaN : (a[(a.Length - 1) / 2] + a[a.Length / 2]) * .5;
        }

        public static double Mad(IEnumerable<double> v)
        {
            double m = Median(v);
            return 1.4826 * Median(v.Select(x => Math.Abs(x - m)));
        }

        public static double Dist(double x, double y)
        {
            return Math.Sqrt(x * x + y * y);
        }

        public static double[] Sites(double[] xy, IEnumerable<int> which)
        {
            return which.SelectMany(i => new[] { xy[2 * i], xy[2 * i + 1] }).ToArray();
        }

        public static int Nearest(double[] xy, double x, double y)
        {
            double best = double.PositiveInfinity;
            int k = -1;
            for (int i = 0; i < xy.Length / 2; i++)
            {
                double d = Dist(xy[2 * i] - x, xy[2 * i + 1] - y);
                if (d < best)
                {
                    best = d;
                    k = i;
                }
            }

            return k;
        }

        public static void Check(int code)
        {
            if (code < 0)
                throw new InvalidDataException("原生计算失败，状态码 " + code);
        }
    }

    internal sealed class Alignment
    {
        public double X, Y, Score;
        public string Status;
        public bool Good
        {
            get
            {
                return Status != "TRACK_LOST" && Status != "NO_GUIDES" && Status != "READ_ERROR";
            }
        }

        public static Alignment Lost(string status)
        {
            return new Alignment
            {
                Status = status,
                X = double.NaN,
                Y = double.NaN
            };
        }
    }

    internal sealed class Tracker
    {
        readonly int w, h, minY, pad;
        readonly double[] all, guides, target;
        readonly long[] ids;
        readonly float[] weights;
        readonly double sigma;
        readonly float norm;
        readonly Queue<Evidence> history = new Queue<Evidence>();
        int failures;
        bool acquiring = true;
        public double X, Y;
        public bool HasGuides
        {
            get
            {
                return ids.Length > 0;
            }
        }

        public bool Overlaps(double[] point)
        {
            return Enumerable.Range(0, ids.Length).Any(i => Stats.Dist(guides[2 * i] - point[0], guides[2 * i + 1] - point[1]) <= 14 || Stats.Dist(all[2 * ids[i]] - point[0], all[2 * ids[i] + 1] - point[1]) <= 14);
        }

        sealed class Evidence
        {
            public int X, Y, Side;
            public double[] Map;
        }

        public Tracker(FieldImage f, double[] sites, double[] excluded, int only = -1)
        {
            w = f.Width;
            h = f.Height;
            minY = f.Cards.ContainsKey("GPS_SEQ") ? 20 : 0;
            all = sites;
            target = excluded;
            var clean = new List<int>();
            var clipped = new List<int>();
            var widths = new double[sites.Length / 2];
            var fluxes = new float[widths.Length];
            for (int i = 0; i < widths.Length && clean.Count < 16; i++)
            {
                if (only >= 0 && only != i)
                    continue;
                double x = sites[2 * i], y = sites[2 * i + 1];
                int cx = (int)Math.Round(x), cy = (int)Math.Round(y);
                if (cx < 6 || cx + 6 >= w || cy < minY + 6 || cy + 6 >= h || (target != null && Stats.Dist(x - target[0], y - target[1]) <= 14))
                    continue;
                var border = new List<double>(40);
                float peak = float.NegativeInfinity;
                for (int j = -5; j <= 5; j++)
                    for (int k = -5; k <= 5; k++)
                    {
                        float v = f.Pixels[(cy + j) * w + cx + k];
                        peak = Math.Max(v, peak);
                        if (Math.Abs(j) == 5 || Math.Abs(k) == 5)
                            border.Add(v);
                    }

                float sky = (float)Stats.Median(border);
                int plateau = 0;
                double moment = 0;
                var stamp = new float[121];
                for (int j = -5; j <= 5; j++)
                    for (int k = -5; k <= 5; k++)
                    {
                        double dx = cx + k - x, dy = cy + j - y, rr = dx * dx + dy * dy;
                        if (rr > 20)
                            continue;
                        float v = f.Pixels[(cy + j) * w + cx + k];
                        if (v == peak)
                            plateau++;
                        float signal = Math.Max(0f, v - sky);
                        stamp[(j + 5) * 11 + k + 5] = signal;
                        moment += rr * signal;
                    }

                var lane = new float[8];
                int z = 0;
                for (; z + 8 <= stamp.Length; z += 8)
                    for (int t = 0; t < 8; t++)
                        lane[t] += stamp[z + t];
                float sum = ((lane[0] + lane[1]) + (lane[2] + lane[3])) + ((lane[4] + lane[5]) + (lane[6] + lane[7]));
                for (; z < stamp.Length; z++)
                    sum += stamp[z];
                if (!(sum > 0) || !Stats.Finite(sum))
                    continue;
                var list = plateau >= 3 ? clipped : clean;
                if (list.Any(k => Stats.Dist(sites[2 * k] - x, sites[2 * k + 1] - y) < 12))
                    continue;
                list.Add(i);
                widths[i] = Math.Sqrt(moment / (2 * sum));
                fluxes[i] = (float)sum;
            }

            if (clean.Count < 4)
                foreach (int i in clipped)
                {
                    if (clean.All(j => Stats.Dist(sites[2 * i] - sites[2 * j], sites[2 * i + 1] - sites[2 * j + 1]) >= 12))
                        clean.Add(i);
                    if (clean.Count == 16)
                        break;
                }

            ids = clean.Select(i => (long)i).ToArray();
            guides = Stats.Sites(all, clean);
            weights = clean.Select(i => (float)Math.Sqrt(fluxes[i])).ToArray();
            sigma = clean.Count == 0 ? 1.2 : Math.Min(2, Math.Max(.9, Stats.Median(clean.Select(i => widths[i]))));
            pad = (int)Math.Ceiling(6 * sigma) + 2;
            var impulse = new float[(2 * pad + 1) * (2 * pad + 1)];
            Stats.Check(Kernels.guide_impulse(sigma, pad, impulse));
            norm = (float)Math.Sqrt(impulse.Sum(v => (double)(v * v)));
            if (HasGuides)
            {
                double[] maps;
                Maps(f, 0, 0, 4, out maps);
                var map = new double[81];
                var peak = new double[4];
                for (int i = 0; i < ids.Length; i++)
                {
                    Array.Copy(maps, i * 81, map, 0, 81);
                    Stats.Check(Kernels.guide_peak(map, 9, 9, peak));
                    if (peak[3] != 0 && peak[2] >= 6 && Stats.Dist(peak[0] - 4, peak[1] - 4) <= 2.5)
                    {
                        guides[2 * i] += peak[0] - 4;
                        guides[2 * i + 1] += peak[1] - 4;
                    }
                }
            }
        }

        public void Reset()
        {
            history.Clear();
            failures = 0;
            acquiring = true;
        }

        double[] Maps(FieldImage f, int cx, int cy, int radius, out double[] maps)
        {
            int cells = (2 * radius + 1) * (2 * radius + 1);
            var combined = new double[cells];
            maps = new double[cells * ids.Length];
            Stats.Check(Kernels.guide_maps(f.Pixels, w, h, minY, guides, weights, ids.Length, cx, cy, radius, pad, sigma, norm, target == null ? 0 : 1, target == null ? 0 : target[0], target == null ? 0 : target[1], combined, maps));
            return combined;
        }

        Alignment Search(FieldImage f, int cx, int cy, int r, out Evidence evidence)
        {
            double[] maps;
            double[] combined = Maps(f, cx, cy, r, out maps);
            int side = 2 * r + 1;
            evidence = new Evidence
            {
                X = cx - r,
                Y = cy - r,
                Side = side,
                Map = combined
            };
            var result = new double[3];
            int code = Kernels.match_guides(combined, maps, weights, guides, ids, ids.Length, all, (UIntPtr)(uint)(all.Length / 2), r, combined, 0, result);
            if (code == 0 && history.Count != 0)
            {
                var pooled = (double[])combined.Clone();
                var count = Enumerable.Repeat(1, pooled.Length).ToArray();
                foreach (var old in history)
                {
                    int dx = old.X - evidence.X, dy = old.Y - evidence.Y;
                    for (int y = Math.Max(0, dy); y < Math.Min(side, dy + old.Side); y++)
                        for (int x = Math.Max(0, dx); x < Math.Min(side, dx + old.Side); x++)
                        {
                            pooled[y * side + x] += old.Map[(y - dy) * old.Side + x - dx];
                            count[y * side + x]++;
                        }
                }

                for (int i = 0; i < pooled.Length; i++)
                    pooled[i] /= Math.Sqrt(count[i]);
                code = Kernels.match_guides(combined, maps, weights, guides, ids, ids.Length, all, (UIntPtr)(uint)(all.Length / 2), r, pooled, 1, result);
            }

            Stats.Check(code);
            return new Alignment
            {
                X = result[0] + cx - r,
                Y = result[1] + cy - r,
                Score = result[2],
                Status = new[]
                {
                    "TRACK_LOST",
                    "GUIDES",
                    "ONE_GUIDE",
                    "GUIDE_STACK"
                }[code]
            };
        }

        public Alignment Track(FieldImage f)
        {
            if (f.Width != w || f.Height != h)
                throw new InvalidDataException("参考与观测图尺寸不同");
            if (!HasGuides)
                return Alignment.Lost("NO_GUIDES");
            int cx = (int)Math.Round(X), cy = (int)Math.Round(Y);
            Evidence e, other = null;
            var a = Search(f, cx, cy, 6, out e);
            if (!a.Good && (acquiring || failures % 3 == 2))
            {
                var wide = Search(f, cx, cy, 20, out other);
                if (wide.Good)
                {
                    a = wide;
                    e = other;
                }
            }

            bool verify = a.Status == "ONE_GUIDE" && (acquiring || failures > 0);
            if (verify || (!a.Good && (acquiring || failures % 12 == 11)))
            {
                double[] src = f.Sources();
                var pts = Stats.Sites(src, Enumerable.Range(0, src.Length / 2).Where(i => src[2 * i + 1] >= minY + 4).Take(48));
                var offset = new double[2];
                int found = Kernels.global_offset(pts, pts.Length / 2, guides, ids.Length, offset);
                Stats.Check(found);
                var global = found == 0 ? null : Search(f, (int)Math.Round(offset[0]), (int)Math.Round(offset[1]), 6, out other);
                if (global != null && global.Status == "GUIDES")
                {
                    a = global;
                    e = other;
                    a.Status = "GLOBAL_GUIDES";
                    history.Clear();
                }
                else if (verify && pts.Length >= 8)
                    a.Status = "TRACK_LOST";
            }

            if (history.Count == 5)
                history.Dequeue();
            history.Enqueue(e);
            acquiring = false;
            if (a.Good)
            {
                X = a.X;
                Y = a.Y;
                failures = 0;
            }
            else
            {
                a.X = a.Y = double.NaN;
                failures++;
            }

            return a;
        }
    }
}
