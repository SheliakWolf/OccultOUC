using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Text;

namespace OccultOUC
{
    internal sealed class Coverage
    {
        internal int[] Small;
        internal long[] Large;
        public Coverage(int n, bool wide)
        {
            if (wide)
                Large = new long[n];
            else
                Small = new int[n];
        }

        public long this[int i]
        {
            get
            {
                return Small != null ? Small[i] : Large[i];
            }
        }

        public int Length
        {
            get
            {
                return Small != null ? Small.Length : Large.Length;
            }
        }

        public long Max()
        {
            return Small != null ? (long)Small.Max() : Large.Max();
        }
    }

    internal sealed class StackImage
    {
        public FieldImage Image;
        public Coverage Coverage;
        public List<Exposure> Rows;
        public int Group;
        public long Count, Accepted;
        public double Start, End, Exposure, Mid, Rolling;
        public static void Fits(string path, StackImage s, PlateSolution plate)
        {
            int w = s.Image.Width, h = s.Image.Height;
            var primary = new Dictionary<string, object>
            {
                {
                    "SIMPLE",
                    true
                },
                {
                    "BITPIX",
                    -32
                },
                {
                    "NAXIS",
                    2
                },
                {
                    "NAXIS1",
                    w
                },
                {
                    "NAXIS2",
                    h
                },
                {
                    "EXTEND",
                    true
                },
                {
                    "BUNIT",
                    "ADU"
                },
                {
                    "COMBINE",
                    "MEAN"
                },
                {
                    "NCOMBINE",
                    s.Accepted
                },
                {
                    "EXPTIME",
                    Math.Round(s.Exposure, 8)
                },
                {
                    "DATE-BEG",
                    FieldImage.Utc(s.Start)
                },
                {
                    "DATE-END",
                    FieldImage.Utc(s.End)
                },
                {
                    "TIMESYS",
                    "UTC"
                },
                {
                    "DATE-AVG",
                    FieldImage.Utc(s.Mid)
                }
            };
            if (s.Rolling > 0)
                primary["ROLLSECS"] = s.Rolling;
            if (plate != null)
            {
                var cp = plate.Pixel(plate.Ra, plate.Dec);
                primary["CTYPE1"] = "RA---TAN";
                primary["CTYPE2"] = "DEC--TAN";
                primary["RADESYS"] = "ICRS";
                primary["CRVAL1"] = plate.Ra;
                primary["CRVAL2"] = plate.Dec;
                primary["CRPIX1"] = cp[0] + 1;
                primary["CRPIX2"] = cp[1] + 1;
                for (int i = 0; i < 2; i++)
                    for (int j = 0; j < 2; j++)
                        primary["CD" + (i + 1) + "_" + (j + 1)] = plate.Mat[2 * j + i] / 3600;
            }

            var ext = new Dictionary<string, object>
            {
                {
                    "XTENSION",
                    "IMAGE"
                },
                {
                    "BITPIX",
                    s.Coverage.Small != null ? 32 : 64
                },
                {
                    "NAXIS",
                    2
                },
                {
                    "NAXIS1",
                    w
                },
                {
                    "NAXIS2",
                    h
                },
                {
                    "PCOUNT",
                    0
                },
                {
                    "GCOUNT",
                    1
                },
                {
                    "EXTNAME",
                    "COVERAGE"
                }
            };
            string tmp = path + ".tmp";
            using (var file = File.Create(tmp))
            {
                foreach (var hdr in new[]
                {
                    primary,
                    ext
                }

                )
                {
                    var cards = new StringBuilder();
                    foreach (var kv in hdr)
                    {
                        object v = kv.Value;
                        string str = v is string ? "'" + v + "'" : v is bool ? ((bool)v ? "T" : "F") : v is double ? ((double)v).ToString("G16", FieldImage.Inv) : Convert.ToString(v, FieldImage.Inv);
                        cards.Append((kv.Key.PadRight(8) + "= " + str.PadLeft(20)).PadRight(80));
                    }

                    cards.Append("END".PadRight(80));
                    var header = Encoding.ASCII.GetBytes(cards.ToString().PadRight(((cards.Length + 2879) / 2880) * 2880));
                    file.Write(header, 0, header.Length);
                    int bytes = hdr == primary || s.Coverage.Small != null ? 4 : 8;
                    var buf = new byte[65536];
                    for (int offset = 0; offset < s.Coverage.Length;)
                    {
                        int n = Math.Min(buf.Length / bytes, s.Coverage.Length - offset);
                        Array input = hdr == primary ? (Array)s.Image.Pixels : (s.Coverage.Small != null ? (Array)s.Coverage.Small : s.Coverage.Large);
                        Buffer.BlockCopy(input, checked(offset * bytes), buf, 0, n * bytes);
                        for (int i = 0; i < n; i++)
                        {
                            int j = i * bytes;
                            for (int k = 0; k < bytes / 2; k++)
                            {
                                byte b = buf[j + k];
                                buf[j + k] = buf[j + bytes - 1 - k];
                                buf[j + bytes - 1 - k] = b;
                            }

                            if (hdr == primary && s.Coverage[offset + i] == 0)
                            {
                                buf[j] = 0x7f;
                                buf[j + 1] = 0xc0;
                                buf[j + 2] = buf[j + 3] = 0;
                            }
                        }

                        file.Write(buf, 0, n * bytes);
                        offset += n;
                    }

                    int pad = (int)((2880 - (long)w * h * bytes % 2880) % 2880);
                    file.Write(new byte[pad], 0, pad);
                }
            }

            Products.Replace(tmp, path);
        }
    }

    internal sealed class Accumulator
    {
        public int Group;
        public long Count, Accepted;
        public double Start = double.PositiveInfinity, End = double.NegativeInfinity, Seconds;
        public List<Exposure> Batch = new List<Exposure>();
        double epoch, weighted;
        double[] sum;
        int[] corners;
        long[] wide;
        public Accumulator(int group)
        {
            Group = group;
        }

        public void Update(Exposure row, FieldImage f, bool add)
        {
            int sign = add ? 1 : -1;
            if (add)
            {
                Start = Math.Min(Start, row.Start);
                End = Math.Max(End, row.End);
                Batch.Add(row);
            }

            Count += sign;
            if (!row.Align.Good)
                return;
            int w = f.Width, h = f.Height;
            if (sum == null)
            {
                sum = new double[checked(w * h)];
                corners = new int[checked((w + 1) * (h + 1))];
            }

            if (add && Accepted >= int.MaxValue && wide == null)
            {
                wide = Array.ConvertAll(corners, v => (long)v);
                corners = null;
            }

            if (Accepted == 0)
                epoch = row.Mid;
            Accepted = checked(Accepted + sign);
            Seconds += sign * row.Seconds;
            weighted += sign * row.Seconds * (row.Mid - epoch);
            int ix = (int)Math.Floor(row.Align.X), iy = (int)Math.Floor(row.Align.Y);
            double fx = row.Align.X - ix, fy = row.Align.Y - iy;
            int x0 = Math.Max(0, -ix), x1 = Math.Min(w, w - ix - (fx > 0 ? 1 : 0)), y0 = Math.Max(0, (f.Cards.ContainsKey("GPS_SEQ") ? 20 : 0) - iy), y1 = Math.Min(h, h - iy - (fy > 0 ? 1 : 0));
            if (x1 > x0 && y1 > y0)
            {
                int code = add ? Kernels.shift_add(f.Pixels, sum, w, h, x0, x1, y0, y1, ix, iy, fx, fy) : Kernels.shift_subtract(f.Pixels, sum, w, h, x0, x1, y0, y1, ix, iy, fx, fy);
                Stats.Check(code);
                if (wide == null)
                {
                    corners[y0 * (w + 1) + x0] += sign;
                    corners[y1 * (w + 1) + x0] -= sign;
                    corners[y0 * (w + 1) + x1] -= sign;
                    corners[y1 * (w + 1) + x1] += sign;
                }
                else
                {
                    wide[y0 * (w + 1) + x0] += sign;
                    wide[y1 * (w + 1) + x0] -= sign;
                    wide[y0 * (w + 1) + x1] -= sign;
                    wide[y1 * (w + 1) + x1] += sign;
                }
            }

            if (Accepted == 0)
            {
                Seconds = weighted = 0;
                Array.Clear(sum, 0, sum.Length);
            }
        }

        public StackImage Finish(FieldImage header, double rolling)
        {
            if (Batch.Count == 0)
                return null;
            var s = new StackImage
            {
                Start = Start,
                End = End,
                Accepted = Accepted,
                Count = Count,
                Group = Group,
                Rows = Batch,
                Exposure = Seconds,
                Rolling = rolling,
                Mid = Accepted == 0 ? double.NaN : epoch + weighted / Seconds
            };
            Batch = new List<Exposure>();
            s.Image = header.WithPixels(null);
            if (Accepted > 0)
            {
                s.Coverage = new Coverage(sum.Length, wide != null);
                s.Image.Pixels = new float[sum.Length];
                Stats.Check(wide == null ? Kernels.finish_stack32(sum, corners, header.Width, header.Height, s.Coverage.Small, s.Image.Pixels) : Kernels.finish_stack64(sum, wide, header.Width, header.Height, s.Coverage.Large, s.Image.Pixels));
                s.Image.Midpoint = s.Mid;
            }

            return s;
        }
    }

    internal sealed class RollingStack : IDisposable
    {
        readonly double max, update;
        readonly double[] guide;
        double[] target;
        FieldImage grid, anchor;
        Tracker tracker;
        readonly Queue<double> cadence = new Queue<double>();
        readonly TempIndex history;
        Accumulator window = new Accumulator(1);
        Exposure last;
        float[] scratch;
        public double Rolling;
        public bool RecoveringPlate;
        public bool ProbeForPlate;
        public bool LimitPlateExposure;
        public double Integrated { get { return window.Seconds; } }
        public bool FullPlateBudget { get { return LimitPlateExposure && Integrated >= PlateRecovery.MaxExposure - PlateRecovery.Epsilon; } }
        public bool NeedFinalProbe(double next)
        {
            return LimitPlateExposure && window.Accepted > 0 && Integrated + next > PlateRecovery.MaxExposure + PlateRecovery.Epsilon;
        }
        public bool ExceedsGroupLength(Exposure row)
        {
            return max > 0 && window.Count > 0 &&
                (Math.Max(window.End, row.End) - Math.Min(window.Start, row.Start) > max || Integrated + row.Seconds > max + 1e-12);
        }
        public string GridPath { get; private set; }
        public int Group
        {
            get
            {
                return window.Group;
            }
        }

        public RollingStack(Dictionary<string, object> q, bool keepRollingHistory = true)
        {
            max = (double)q["stack_seconds"];
            update = (double)q["update_seconds"];
            target = (double[])q["target_pixel"];
            guide = (double[])q["guide_pixel"];
            if (max == 0 && keepRollingHistory)
            {
                history = new TempIndex();
                history.Run("CREATE TABLE past(mid REAL PRIMARY KEY,lo REAL,path TEXT,ex REAL,x REAL,y REAL,status TEXT,score REAL,bytes INTEGER,stamp INTEGER)");
                history.Run("CREATE INDEX by_start ON past(lo)");
            }
        }

        public void Dispose()
        {
            if (history != null)
                history.Dispose();
        }

        Tracker Make(FieldImage f, Coverage coverage, long count, Exposure row = null)
        {
            var xy = f.Sources();
            bool overlay = f.Cards.ContainsKey("GPS_SEQ");
            xy = Stats.Sites(xy, Enumerable.Range(0, xy.Length / 2).Where(i => (!overlay || xy[2 * i + 1] >= 26) && SequenceField.Supported(xy[2 * i], xy[2 * i + 1], coverage, f.Width, f.Height, .9 * count, 0)));
            if (row != null) row.GuideDetections = xy.Length / 2;
            if (xy.Length == 0)
                return null;
            int only = -1;
            if (guide != null)
            {
                only = Stats.Nearest(xy, guide[0], guide[1]);
                if (Stats.Dist(xy[2 * only] - guide[0], xy[2 * only + 1] - guide[1]) > 5)
                    return null;
            }

            if (target != null)
                xy = xy.Concat(target).ToArray();
            var t = new Tracker(f, xy, target, only);
            return t.HasGuides ? t : null;
        }

        // An external reference establishes a pixel grid, not a science exposure.
        // It may have been recorded before or after the science sequence.
        public void SeedReference(string path, FieldImage reference)
        {
            tracker = Make(reference, null, 0);
            grid = reference.WithPixels(null);
            if (tracker != null) { anchor = grid; GridPath = path; }
        }

        public SerVideo Video;
        void Record(Exposure row)
        {
            if (history == null)
                return;
            var fi = Video==null?new FileInfo(row.Path):null;
            history.Run("INSERT INTO past VALUES(?,?,?,?,?,?,?,?,?,?)", row.Mid, row.Start, row.Path, row.Seconds, row.Align.X, row.Align.Y, row.Align.Status, row.Align.Score, fi==null?Video.Length:fi.Length, fi==null?Video.Stamp:fi.LastWriteTimeUtc.Ticks);
        }

        void Trim()
        {
            if (Rolling == 0 || window.Count == 0)
                return;
            double cutoff = window.End - Rolling - Math.Max(1e-7, Math.Abs(window.End) * 2.3e-16);
            if (window.Start >= cutoff)
                return;
            while (true)
            {
                var old = history.Fetch("SELECT mid,path,ex,x,y,status,score,bytes,stamp FROM past WHERE lo<? ORDER BY lo LIMIT 64", cutoff);
                foreach (var v in old)
                {
                    string path = (string)v[1];
                    var a = new Alignment
                    {
                        X = v[3] == null ? double.NaN : (double)v[3],
                        Y = v[4] == null ? double.NaN : (double)v[4],
                        Score = (double)v[6],
                        Status = (string)v[5]
                    };
                    var fi = Video==null?new FileInfo(path):null;
                    FieldImage f = grid;
                    if (a.Good)
                    {
                        if (fi!=null && (!fi.Exists || fi.Length != (long)v[7] || fi.LastWriteTimeUtc.Ticks != (long)v[8]))
                            throw new IOException("无法移除已改变的旧曝光：" + path);
                        f = Video==null?FieldImage.Read(path, false, scratch):Video.Read(Video.Index(path));
                        scratch = f.Pixels;
                        GeometryAndTime(f, (double)v[0], (double)v[2]);
                        if(fi!=null)fi.Refresh();
                        if (fi!=null && (fi.Length != (long)v[7] || fi.LastWriteTimeUtc.Ticks != (long)v[8]))
                            throw new IOException("读取旧曝光时文件改变：" + path);
                    }

                    var r = new Exposure(path, f)
                    {
                        Mid = (double)v[0],
                        Seconds = (double)v[2],
                        Align = a
                    };
                    window.Update(r, f, false);
                    history.Run("DELETE FROM past WHERE mid=?", r.Mid);
                }

                if (old.Count < 64)
                    break;
            }

            object first = history.Fetch("SELECT min(lo) FROM past")[0][0];
            window.Start = first == null ? double.PositiveInfinity : (double)first;
        }

        void GeometryAndTime(FieldImage f, double mid, double seconds)
        {
            OfflineSequence.Geometry(grid, f, true);
            if (Math.Abs(f.Midpoint - mid) > 1e-6 || f.Number("EXPTIME") != seconds)
                throw new IOException("原始曝光已改变");
        }

        public StackImage Flush()
        {
            return window.Finish(anchor ?? grid, Rolling);
        }

        void NewGroup()
        {
            window = new Accumulator(window.Group + 1);
            Rolling = 0;
            if (history != null)
                history.Run("DELETE FROM past");
        }

        public StackImage Add(Exposure row, FieldImage f)
        {
            if (grid == null)
                grid = f.WithPixels(null);
            else
                OfflineSequence.Geometry(grid, f, true);
            bool gap = false;
            if (last != null)
            {
                double delta = row.Mid - last.Mid;
                if (delta <= 0)
                    throw new InvalidDataException("曝光中点未递增");
                double a, b;
                gap = cadence.Count > 0 && delta > 2.5 * Stats.Median(cadence) || double.TryParse(row.Sequence, out a) && double.TryParse(last.Sequence, out b) && a != b + 1;
                if (gap)
                {
                    cadence.Clear();
                    if (tracker != null)
                        tracker.Reset();
                }
                else
                {
                    if (cadence.Count == 17)
                        cadence.Dequeue();
                    cadence.Enqueue(delta);
                }
            }

            StackImage complete = null;
            if ((gap && !ProbeForPlate) || (!RecoveringPlate && ExceedsGroupLength(row)) || (Rolling > 0 && row.Seconds > Rolling + 5e-7))
            {
                complete = Flush();
                NewGroup();
            }
            else if (window.Batch.Count > 0 && (window.Batch.Count >= 4096 || row.End - window.Batch[0].Start > (ProbeForPlate ? Math.Min(update, PlateRecovery.ProbeSeconds) : update)))
                complete = Flush();
            if (tracker == null && anchor == null)
            {
                var proposed = Make(f, null, 0, row);
                row.Align = proposed == null ? Alignment.Lost("NO_GUIDES") : proposed.Track(f);
                if (row.Align.Good)
                {
                    tracker = proposed;
                    tracker.X = tracker.Y = 0;
                    anchor = f.WithPixels(null);
                    GridPath = row.Path;
                    row.Align.Status = "ANCHOR";
                    row.Align.X = row.Align.Y = 0;
                }
                else
                    row.Align = Alignment.Lost("NO_GUIDES");
            }
            else
                row.Align = tracker == null ? Alignment.Lost("NO_GUIDES") : tracker.Track(f);
            // Charge only accepted whole exposures. A lost frame cannot exhaust
            // the allowance, and no over-budget pixels can enter a recovery fit.
            if (LimitPlateExposure && row.Align.Good &&
                Integrated + row.Seconds > PlateRecovery.MaxExposure + PlateRecovery.Epsilon)
                throw new PlateExposureLimitException(Integrated, row.Seconds);
            if (row.Align.Good && anchor != null && anchor.SequenceWcs == null && f.Cards.ContainsKey("CRVAL1"))
                anchor.UseSequenceWcs(f,row.Align.X,row.Align.Y);
            window.Update(row, f, true);
            Record(row);
            Trim();
            last = row;
            return complete;
        }

        public bool Lock(StackImage s)
        {
            if (max != 0 || s.Group != Group || s.Accepted == 0 || s.End <= s.Start || last.Seconds > s.End - s.Start + 5e-7)
                return false;
            Rolling = s.End - s.Start;
            Trim();
            return true;
        }

        FieldImage guideReference;
        Coverage guideCoverage;
        long guideCount;
        public bool SetTarget(double[] point, StackImage s)
        {
            bool overlap = tracker != null && tracker.Overlaps(point);
            target = point;
            if (anchor == null)
                return false;
            guideReference = s.Image;
            guideCoverage = s.Coverage;
            guideCount = s.Accepted;
            var next = Make(guideReference, guideCoverage, guideCount);
            if (next != null && tracker != null)
            {
                next.X = tracker.X;
                next.Y = tracker.Y;
            }

            tracker = next;
            if (overlap)
            {
                var batch = window.Batch;
                NewGroup();
                Reprocess(batch, tracker, window, true);
            }

            return overlap;
        }

        void Reprocess(List<Exposure> batch, Tracker t, Accumulator acc, bool record)
        {
            if (t != null)
            {
                t.Reset();
                var first = batch.FirstOrDefault(a => a.Align.Good);
                t.X = first == null ? 0 : first.Align.X;
                t.Y = first == null ? 0 : first.Align.Y;
            }

            foreach (var row in batch)
            {
                FieldImage f = grid;
                try
                {
                    f = row.Read(scratch);
                    scratch = f.Pixels;
                    OfflineSequence.Geometry(grid, f, true);
                    row.Align = t == null ? Alignment.Lost("NO_GUIDES") : t.Track(f);
                }
                catch (IOException)
                {
                    row.Align = Alignment.Lost("READ_ERROR");
                }

                row.Basis = 0;
                acc.Update(row, f, true);
                if (record)
                    Record(row);
            }
        }

        public StackImage Retrack(StackImage s)
        {
            var a = new Accumulator(s.Group);
            Reprocess(s.Rows, Make(guideReference, guideCoverage, guideCount), a, false);
            return a.Finish(anchor, 0);
        }
    }
}
