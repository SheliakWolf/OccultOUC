using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Text;

namespace OccultOUC
{
    internal static class OfflineSequence
    {
        internal static bool IsFits(string path)
        {
            string ext = Path.GetExtension(path);
            return ext.Equals(".fit", StringComparison.OrdinalIgnoreCase) || ext.Equals(".fts", StringComparison.OrdinalIgnoreCase) || ext.Equals(".fits", StringComparison.OrdinalIgnoreCase);
        }

        internal static void Geometry(FieldImage reference, FieldImage f, bool live)
        {
            if (reference.Width != f.Width || reference.Height != f.Height || new[]
            {
                "XBINNING",
                "YBINNING"
            }.Any(k => (live || reference.Cards.ContainsKey(k) && f.Cards.ContainsKey(k)) && reference.Number(k, 1) != f.Number(k, 1)) || (live && (reference.Cards.ContainsKey("GPS_SEQ") != f.Cards.ContainsKey("GPS_SEQ") || new[]
            {
                "XORGSUBF",
                "YORGSUBF"
            }.Any(k => reference.Card(k) != f.Card(k)))))
                throw new InvalidDataException("序列中图像尺寸、分箱或裁剪区域不一致");
        }

        static bool ReferenceOffset(FieldImage f, double[] guides, ref double dx, ref double dy)
        {
            var offsets = new List<double[]>();
            for (int i = 0; i < guides.Length; i += 2)
            {
                int x = (int)Math.Round(guides[i] + dx), y = (int)Math.Round(guides[i + 1] + dy);
                if (x < 5 || y < 5 || x + 5 >= f.Width || y + 5 >= f.Height)
                    continue;
                var edge = new List<double>();
                for (int j = -5; j <= 5; j++)
                {
                    edge.Add(f.Pixels[(y - 5) * f.Width + x + j]);
                    edge.Add(f.Pixels[(y + 5) * f.Width + x + j]);
                    edge.Add(f.Pixels[(y + j) * f.Width + x - 5]);
                    edge.Add(f.Pixels[(y + j) * f.Width + x + 5]);
                }

                float floor = (float)Stats.Median(edge);
                var cols = new float[11];
                var rows = new float[11];
                double sum = 0;
                for (int j = -5; j <= 5; j++)
                    for (int k = -5; k <= 5; k++)
                    {
                        float b = Math.Max(0, f.Pixels[(y + j) * f.Width + x + k] - floor);
                        sum += b;
                        cols[k + 5] += b;
                        rows[j + 5] += b;
                    }

                if (sum > 0)
                    offsets.Add(new[] { x + cols.Select((v, k) => (k - 5) * (double)v).Sum() / sum - guides[i], y + rows.Select((v, k) => (k - 5) * (double)v).Sum() / sum - guides[i + 1] });
            }

            if (offsets.Count >= 3)
            {
                double mx = Stats.Median(offsets.Select(a => a[0])), my = Stats.Median(offsets.Select(a => a[1]));
                var good = offsets.Where(a => Stats.Dist(a[0] - mx, a[1] - my) < 1.3).ToArray();
                if (good.Length >= Math.Max(3, offsets.Count * .46) && Stats.Dist(mx - dx, my - dy) < 4)
                {
                    dx = Stats.Median(good.Select(a => a[0]));
                    dy = Stats.Median(good.Select(a => a[1]));
                    return true;
                }
            }

            var xy = f.Sources();
            offsets.Clear();
            for (int i = 0; i < Math.Min(72, xy.Length); i += 2)
                for (int j = 0; j < guides.Length; j += 2)
                    offsets.Add(new[] { xy[i] - guides[j], xy[i + 1] - guides[j + 1] });
            var bins = offsets.GroupBy(v => Tuple.Create(Math.Round(v[0] / 3) * 3, Math.Round(v[1] / 3) * 3)).OrderByDescending(b => b.Count()).Take(6);
            foreach (var b in bins)
            {
                var good = offsets.Where(v => Stats.Dist(v[0] - b.Key.Item1, v[1] - b.Key.Item2) < 2.5).ToArray();
                if (good.Length >= Math.Max(4, guides.Length * .175))
                {
                    dx = Stats.Median(good.Select(a => a[0]));
                    dy = Stats.Median(good.Select(a => a[1]));
                    return true;
                }
            }

            return false;
        }

        static FieldImage Reference(List<Exposure> rows, Dictionary<string, object> q, string data, FieldImage sequenceWcs, out int count)
        {
            string dest = (string)q["dest"];
            var first = rows[0].Read();
            first.UseSequenceWcs(sequenceWcs);
            double[] sources = first.Sources();
            if (sources.Length < 10)
                throw new PlateEvidenceException("参考帧内的定位星点不足");
            // If the normal median reference would exceed the recovery allowance,
            // establish that the first exposure can solve before constructing it.
            if (rows.Take(32).Sum(row => row.Seconds) > PlateRecovery.MaxExposure + PlateRecovery.Epsilon)
                PlateSolution.Fit(first, sources, data, (double?)q["ra"], (double?)q["dec"], (double?)q["scale"], (string)q["q"],RegionalSearch.For(q));
            double[] xy = sources.Take(36).ToArray();
            int pixels = first.Pixels.Length, tile = Math.Min(32768, pixels);
            bool spill = (long)pixels * 4 * Math.Min(32, rows.Count) > 96L * 1024 * 1024;
            Directory.CreateDirectory(dest);
            string scratch = Path.Combine(dest, ".reference-" + Guid.NewGuid().ToString("N") + ".tmp");
            using (var disk = spill ? new FileStream(scratch, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 65536, FileOptions.DeleteOnClose) : null)
            {
                var frames = new List<float[]>();
                var bytes = new byte[tile * 4];
                int accepted = 0;
                Action<float[]> store = a =>
                {
                    if (disk == null)
                        frames.Add(a);
                    else
                        for (int p = 0; p < pixels; p += tile)
                        {
                            int n = Math.Min(tile, pixels - p) * 4;
                            Buffer.BlockCopy(a, p * 4, bytes, 0, n);
                            disk.Write(bytes, 0, n);
                        }

                    accepted++;
                };
                store(first.Pixels);
                double dx = 0, dy = 0;
                float[] buffer = null, aligned = null;
                foreach (var row in rows.Skip(1).Take(31))
                {
                    var f = row.Read(buffer);
                    buffer = f.Pixels;
                    Geometry(first, f, false);
                    if (!ReferenceOffset(f, xy, ref dx, ref dy))
                        continue;
                    if (!spill || aligned == null)
                        aligned = new float[pixels];
                    Stats.Check(Kernels.reference_translate(buffer, f.Width, f.Height, dx, dy, aligned));
                    store(aligned);
                }

                count = accepted;
                if (count == 1)
                    return first;
                var result = new float[pixels];
                var block = new float[count * tile];
                var median = new float[tile];
                for (int p = 0; p < pixels; p += tile)
                {
                    int n = Math.Min(tile, pixels - p);
                    for (int k = 0; k < count; k++)
                    {
                        if (disk == null)
                            Array.Copy(frames[k], p, block, k * n, n);
                        else
                        {
                            disk.Position = ((long)k * pixels + p) * 4;
                            int done = 0;
                            while (done < n * 4)
                            {
                                int read = disk.Read(bytes, done, n * 4 - done);
                                if (read == 0)
                                    throw new EndOfStreamException();
                                done += read;
                            }

                            Buffer.BlockCopy(bytes, 0, block, 4 * k * n, n * 4);
                        }
                    }

                    Stats.Check(Kernels.reference_median(block, count, n, median));
                    Array.Copy(median, 0, result, p, n);
                }

                return first.WithPixels(result);
            }
        }

        static int[] Differential(List<Exposure> rows, double[][] flux, double[][] err, SequenceField field, double radius, double[] ens, double[] relative, double[] unc)
        {
            int target = field.Target, n = field.XY.Length / 2;
            var indices = Enumerable.Range(0, rows.Count).ToArray();
            int usable = flux.Count(a => a.Any(Stats.Finite));
            if (usable == 0)
                return new int[0];
            var baseline = new double[n];
            var good = new List<int>();
            for (int i = 0; i < n; i++)
            {
                baseline[i] = Stats.Median(flux.Select(a => a[i]));
                if (i == target || Stats.Dist(field.XY[2 * i] - field.XY[2 * target], field.XY[2 * i + 1] - field.XY[2 * target + 1]) <= 2 * radius || !(baseline[i] > 0))
                    continue;
                if (flux.Count(a => Stats.Finite(a[i])) > .9 * usable && Stats.Median(indices.Select(j => flux[j][i] / err[j][i])) >= 3)
                    good.Add(i);
            }

            if (good.Count < 2)
                return new int[0];
            var trans = indices.Select(j => Stats.Median(good.Select(i => flux[j][i] / baseline[i]))).ToArray();
            var refs = good.OrderBy(i => Stats.Mad(indices.Select(j => trans[j] > 0 ? flux[j][i] / baseline[i] / trans[j] : double.NaN))).Take(8).ToArray();
            foreach (int j in indices)
            {
                var vals = refs.Select(i => flux[j][i] / baseline[i]).Where(Stats.Finite).ToArray();
                double level = Stats.Median(vals);
                if (vals.Length >= Math.Max(2, (refs.Length + 1) / 2) && level > 0)
                {
                    ens[j] = level;
                    relative[j] = flux[j][target] / level;
                }
            }

            double bl = Stats.Median(relative);
            if (!(bl > 0))
            {
                for (int j = 0; j < rows.Count; j++)
                    ens[j] = relative[j] = double.NaN;
                return new int[0];
            }

            foreach (int j in indices)
            {
                relative[j] /= bl;
                unc[j] = err[j][target] / (ens[j] * bl);
            }

            return refs;
        }

        public static string Run(Dictionary<string, object> q, string data, Action<string> log,
            System.Threading.CancellationToken stop, bool recoverSingle = false, RunProgress progress = null, Action<LightPoint[]> chart = null, Action<string> curveFolder=null)
        {
            progress = progress ?? new RunProgress(null);
            progress.Stage("正在读取序列文件头");
            string source = (string)q["source"], external = (string)q["reference_path"];
            double r = (double)q["r"];
            var advice = new ApertureAdvice(r);
            double? gain = (double? )q["gain"], limit = (double? )q["max_exposure"];
            var paths = File.Exists(source) ? new[]
            {
                source
            }

            : Directory.EnumerateFiles(source).Where(IsFits);
            var rows = new List<Exposure>();
            FieldImage sequenceWcs = null;
            int excluded = 0, unknown = 0;
            foreach (string path in paths)
            {
                progress.Stage("正在读取序列文件头", rows.Count + excluded + unknown);
                if (external != null && string.Equals(Path.GetFullPath(path), Path.GetFullPath(external), StringComparison.OrdinalIgnoreCase))
                    continue;
                var header = FieldImage.Read(path, true);
                var row = new Exposure(path, header);
                if (limit.HasValue && !(row.Seconds > 0))
                {
                    unknown++;
                    continue;
                }

                if (limit.HasValue && row.Seconds > limit)
                {
                    excluded++;
                    continue;
                }

                rows.Add(row);
                if (sequenceWcs == null && header.HasSkyWcs) sequenceWcs = header;
            }

            if (rows.Count == 0) {
                string reason = excluded + unknown == 0 ? "目录中没有可测量的 FITS 曝光。" :
                    "曝光筛选后没有可测数据，超出上限 " + excluded + " 帧，曝光时间未知 " + unknown + " 帧。";
                progress.Explain(reason);
                throw new InvalidDataException(reason);
            }
            rows.Sort((a, b) => a.Mid.CompareTo(b.Mid));
            var dt = rows.Skip(1).Select((v, j) => v.Mid - rows[j].Mid).ToArray();
            if (dt.Any(d => d <= 0))
                throw new InvalidDataException("存在重复的曝光中点");
            double cadence = Stats.Median(dt);
            int count = 1;
            FieldImage reference = null;
            string refPath = external ?? rows[0].Path;
            SequenceField field = null;
            RecoveredReference recovered = null;
            if (!recoverSingle)
            {
                try
                {
                    progress.Stage("正在构建参考图并匹配星表");
                    progress.Explain("正在从参考图定位目标。");
                    reference = external == null ? Reference(rows, q, data, sequenceWcs, out count) : FieldImage.Read(external);
                    reference.UseSequenceWcs(sequenceWcs);
                    field = new SequenceField { XY = reference.Sources() };
                    field.Locate(reference, data, (double?)q["ra"], (double?)q["dec"], (double?)q["scale"], null, false, (string)q["q"],RegionalSearch.For(q),true);
                }
                catch (PlateEvidenceException) { field = null; }
            }
            if (field == null)
            {
                recovered = ReferenceRecovery.Acquire(rows, q, data, log, stop, sequenceWcs, progress);
                reference = recovered.Stack.Image;
                field = recovered.Field;
            }
            double[] epochs = rows.Count == 1 ? new[]
            {
                rows[0].Mid
            }

            : Enumerable.Range(0, 5).Select(i => rows[0].Mid + (rows.Last().Mid - rows[0].Mid) * i / 4).ToArray();
            var science = FieldImage.Read(rows[0].Path, true);
            var feedbackHeader = FeedbackObservation.Header(science);
            progress.Stage("正在用星历识别目标");
            field.Width = reference.Width; field.Height = reference.Height;
            field.Identify(science, data, (string)q["q"], recovered == null ? (double[])q["target_pixel"] : recovered.TargetPixel, epochs, false);
            if (field.Target < 0) {
                field.InspectPrediction(reference,r,recovered == null ? null : recovered.Stack.Coverage,recovered == null ? count : recovered.Stack.Accepted);
                progress.Explain(RunProgress.Unlocated(field));
            }
            if(!string.IsNullOrEmpty(field.ObjectNote)) log(field.ObjectNote);
            if(field.Plate.ScaleNote.Length>0) log(field.Plate.ScaleNote);
            var xy = field.XY;
            int n = xy.Length / 2, target = field.Target;
            var tracker = new Tracker(reference, xy, target < 0 ? null : new[] { xy[2 * target], xy[2 * target + 1] });
            string final = Products.Folder((string)q["dest"], "Occult"), dir = final + ".partial";
            Directory.CreateDirectory(dir);
            if (recovered != null && recovered.Stack.Accepted > 1)
            {
                refPath = Path.Combine(final, "reference-stack.fits");
                StackImage.Fits(Path.Combine(dir, "reference-stack.fits"), recovered.Stack, field.Plate);
            }
            else if (recovered != null) refPath = recovered.GridPath;
            double[][] flux = new double[rows.Count][], err = new double[rows.Count][];
            float[] buffer = null;
            Apertures referenceValues = external == null || recovered != null ? null : new Apertures(reference, xy, r, gain);
            string photometryFrame = referenceValues == null ? rows[0].Path : external;
            var recent = chart == null || target < 0 ? null : new RecentLight();
            var displayClock = System.Diagnostics.Stopwatch.StartNew();
            Prediction.SaveForRun(q,dir);
            string curveFile=Path.Combine(dir,"lightcurve.csv");
            using(var provisional=recent==null?null:new StreamWriter(curveFile,false,Products.CsvEncoding))
            using (var ap = new StreamWriter(Path.Combine(dir, "apertures.csv"), false, Products.CsvEncoding))
            using (var fr = new StreamWriter(Path.Combine(dir, "frames.csv"), false, Products.CsvEncoding))
            {
                if(provisional!=null){provisional.WriteLine("file,mid_UTC,exposure_s,target_ADU,aperture_noise_ADU,quality"+Exposure.InspectionColumns);
                    provisional.Flush();if(curveFolder!=null)curveFolder(dir);}
                ap.WriteLine("file,mid_UTC,star,x_px,y_px,net_ADU,noise_ADU,SNR,quality,"+RoiEvidence.HotColumns+",roi_v2");
                fr.WriteLine("file,mid_UTC,time_source,gps_sequence,exposure_s,dx_px,dy_px,tracking_OK,registration,registration_score");
                for (int j = 0; j < rows.Count; j++)
                {
                    progress.Stage("正在逐帧配准和测光", j, rows.Count);
                    var row = rows[j];
                    var f = row.Read(buffer);
                    buffer = f.Pixels;
                    Geometry(reference, f, false);
                    FeedbackObservation.AddGps(feedbackHeader, f);
                    if (j > 0 && dt[j - 1] > 1.5 * cadence)
                        tracker.Reset();
                    bool onGrid = recovered == null ? j == 0 && external == null :
                        string.Equals(row.Path, recovered.GridPath, StringComparison.OrdinalIgnoreCase);
                    var a = row.Align = onGrid ? new Alignment
                    {
                        Status = "REFERENCE_GRID",
                        Score = double.NaN
                    }

                    : tracker.Track(f);
                    var values = a.Good ? new Apertures(f, xy, r, gain, a.X, a.Y,false,RoiEvidence.Map(q)) : null;
                    if (target>=0 && a.Good && !advice.Recommended.HasValue)
                        advice.Sample(f,xy[2*target]+a.X,xy[2*target+1]+a.Y,0,row.Seconds,gain,progress);
                    if (referenceValues == null && values != null)
                    {
                        referenceValues = values;
                        photometryFrame = row.Path;
                    }
                    string utc = FieldImage.Utc(row.Mid), file = Path.GetFileName(row.Path);
                    if (target >= 0)
                    {
                        flux[j] = new double[n];
                        err[j] = new double[n];
                    }

                    for (int i = 0; i < n; i++)
                    {
                        bool ok = a.Good && values.Flags[i] == 0;
                        string flag = a.Good ? Apertures.Labels[values.Flags[i]] : "TRACK_LOST";
                        if (target >= 0)
                        {
                            flux[j][i] = ok ? values.Flux[i] : double.NaN;
                            err[j][i] = ok ? values.Error[i] : double.NaN;
                        }

                        if (i == target) {
                            row.Quality=flag;
                            if(a.Good){row.CenterX=xy[i*2]+a.X;row.CenterY=xy[i*2+1]+a.Y;row.Radius=r;}
                        }
                        ap.WriteLine(SingleFrame.Csv(file, utc, i + 1, SingleFrame.Value(xy[i * 2] + a.X, 2), SingleFrame.Value(xy[i * 2 + 1] + a.Y, 2), a.Good ? SingleFrame.Value(values.Flux[i], 2) : "", a.Good ? SingleFrame.Value(values.Error[i], 2) : "", a.Good ? SingleFrame.Value(values.Snr[i], 2) : "", flag)+","+RoiEvidence.HotCsv(values==null?null:values.Diagnostics,i)+","+(values==null?"":RoiEvidence.PackStar(values.Diagnostics,i)));
                    }

                    fr.WriteLine(SingleFrame.Csv(file, utc, row.Clock, row.Sequence, f.Card("EXPTIME"), SingleFrame.Value(a.X, 3), SingleFrame.Value(a.Y, 3), a.Good, a.Status, SingleFrame.Value(a.Score, 2)));
                    if (target >= 0) {
                        row.Flux = flux[j][target]; row.Noise = err[j][target];
                        progress.Measure(row.Mid, row.Flux, double.NaN, row.Quality, double.NaN, true);
                        if (recent != null) {
                            provisional.WriteLine(SingleFrame.Csv(file,utc,row.Seconds,Products.Number(row.Flux),Products.Number(row.Noise),row.Quality)+row.InspectionCsv());
                            recent.Put(new LightPoint(row));
                            var points = recent.TakeUpdate(displayClock.ElapsedMilliseconds);
                            if (points != null){provisional.Flush();chart(points);}
                        }
                    }
                    if (j % 150 == 149)
                        log("已测量 " + (j + 1) + "/" + rows.Count + " 帧");
                }
            }
            progress.Stage("正在逐帧配准和测光", rows.Count, rows.Count);

            if (referenceValues == null)
            {
                referenceValues = new Apertures(reference, xy, r, gain * recovered.Stack.Accepted);
                photometryFrame = refPath;
            }
            var panel = Views.Stars(reference, field, referenceValues, null, 1, 0, 0, false, false, r);
            using (var sw = new StreamWriter(Path.Combine(dir, "stars.csv"), false, Products.CsvEncoding))
            {
                sw.WriteLine("id,x,y,ra,dec,apass_V,estimated_V,SNR,flag,match,gaia_G");
                for (int i = 0; i < n; i++)
                {
                    var m = panel.stars[i];
                    sw.WriteLine(SingleFrame.Csv(i + 1, SingleFrame.Value(m.x_px, 2), SingleFrame.Value(m.y_px, 2), SingleFrame.Value(m.ra_deg.Value, 7), SingleFrame.Value(m.dec_deg.Value, 7), SingleFrame.Value(m.apass_v ?? double.NaN, 2), SingleFrame.Value(m.estimated_v ?? double.NaN, 2), SingleFrame.Value(m.snr ?? double.NaN, 2), m.quality, field.Plate.Match[i] >= 0,SingleFrame.Value(m.gaia_g??double.NaN,3)));
                }
            }

            int[] refs = new int[0];
            Dictionary<string, object> ev = null;
            var events=new List<CurveEvent>();
            double[] relative = null;
            if (target >= 0 && rows.Count > 1)
            {
                progress.Stage("正在计算差分光变");
                var ens = Enumerable.Repeat(double.NaN, rows.Count).ToArray();
                relative = (double[])ens.Clone();
                var unc = (double[])ens.Clone();
                refs = Differential(rows, flux, err, field, r, ens, relative, unc);
                int rawCount = flux.Count(a => Stats.Finite(a[target]));
                if (rawCount >= 2) progress.Explain(relative.Count(Stats.Finite) >= 2
                    ? "目标光变可用，已取得差分通量。" : "已取得目标净通量，缺少足够的有效比较星或可靠的差分基线。");
                for(int j=0;j<rows.Count;j++) {
                    rows[j].Relative=relative[j];
                    rows[j].Common=ens[j];rows[j].RelativeError=unc[j];
                    rows[j].Comparisons=refs.Count(i=>Stats.Finite(flux[j][i]));
                }
                if (chart != null) chart(rows.Skip(Math.Max(0, rows.Count-2048)).Select(row=>new LightPoint(row)).ToArray());
                using(var table=new StreamReader(Path.Combine(dir,"apertures.csv")))
                using (var sw = new StreamWriter(curveFile+".tmp", false, Products.CsvEncoding))
                {
                    table.ReadLine();
                    var slots=Enumerable.Repeat(-1,n).ToArray();
                    int[] selected=new[]{target}.Concat(refs).ToArray();
                    for(int i=0;i<selected.Length;i++)slots[selected[i]]=i;
                    sw.WriteLine("file,mid_UTC,JD_UTC,elapsed_s,target_ADU,aperture_noise_ADU,comparison_ensemble,relative_flux,target_aperture_error_relative,dx_px,dy_px,quality,registration,exposure_s,comparison_count,roi_v2,"+RoiEvidence.HotColumns+Exposure.InspectionColumns);
                    for (int j = 0; j < rows.Count; j++)
                    {
                        var row = rows[j];
                        var diag=Enumerable.Repeat(double.NaN,selected.Length*RoiEvidence.Stride).ToArray();
                        for(int i=0;i<n;i++) {
                            string line=table.ReadLine();
                            if(slots[i]<0)continue;
                            var d=RoiEvidence.Unpack(line.Substring(line.LastIndexOf(',')+1));
                            if(d!=null)Array.Copy(d,0,diag,slots[i]*RoiEvidence.Stride,RoiEvidence.Stride);
                        }
                        sw.WriteLine(SingleFrame.Csv(Path.GetFileName(row.Path), FieldImage.Utc(row.Mid), (row.Mid / 86400 + 2440587.5).ToString("F10", FieldImage.Inv), SingleFrame.Value(row.Mid - rows[0].Mid, 6), SingleFrame.Value(flux[j][target], 6), SingleFrame.Value(err[j][target], 6), SingleFrame.Value(ens[j], 6), SingleFrame.Value(relative[j], 6), SingleFrame.Value(unc[j], 6), SingleFrame.Value(row.Align.X, 3), SingleFrame.Value(row.Align.Y, 3), row.Quality == "OK" && !Stats.Finite(relative[j]) ? "NO_COMPARISON" : row.Quality, row.Align.Status,row.Seconds,row.Comparisons,RoiEvidence.Pack(diag))+","+RoiEvidence.HotCsv(diag,0)+row.InspectionCsv());
                    }
                }
                CurveFrameTable.Replace(curveFile+".tmp",curveFile);
                events=CurveAnalysis.Final(curveFile);
                ev=CurveAnalysis.Primary(events);
            }
            if (rows.Count == 1) progress.Explain("数据量不足，只有一帧科学曝光，至少需要两个时刻才能形成光变。");
            progress.Stage("正在保存测光结果和报告");

            if (external != null || recovered != null)
                SingleFrame.WriteWcs(Path.Combine(dir, "reference.wcs"), field.Plate);
            if (rows[0].Align.Good)
                SingleFrame.WriteWcs(Path.Combine(dir, "first-frame.wcs"), field.Plate, rows[0].Align.X, rows[0].Align.Y);
            var s = field.Plate;
            var sky = s.World(s.Cx, s.Cy);
            var analysis=progress.FinalContacts=ContactSummary.Analyze(dir,data,(string)q["q"],Prediction.ForRun(q),events);
            var info = new
            {
                contact_summary=analysis,
                source = source,
                frames = rows.Count,
                start = FieldImage.Utc(rows[0].Mid),
                end = FieldImage.Utc(rows.Last().Mid),
                nstack = recovered == null ? count : recovered.Stack.Accepted,
                plate_recovery_status = recovered == null ? "not_needed" : "solved",
                plate_recovery_exposure_s = recovered == null ? 0 : recovered.Stack.Exposure,
                plate_recovery_limit_exposure_s = PlateRecovery.MaxExposure,
                reference_grid_file = recovered == null ? refPath : recovered.GridPath,
                photometry_backend = "C++",hot_pixels=RoiEvidence.Settings(q),
                reference_file = refPath,
                reference_external = external != null,
                photometry_frame = photometryFrame,
                max_exposure_s = limit,
                excluded_long_exposures = excluded,
                excluded_unknown_exposures = unknown,
                target_method = field.Method,
                curve_status = progress.Curve,
                target_pixel = q["target_pixel"],
                shape = new[]
                {
                    reference.Height,
                    reference.Width
                },
                field = sky,
                rms = s.Rms,
                catalog = s.CatalogName,
                catalog_epoch = s.GaiaG==null?(double?)null:2016.0,
                pointing_source = s.SeedOrigin,
                scale_searched = s.InferredScale,
                pattern_search_radius_deg = s.PatternVerified ? (double?)s.SearchRadius : null,
                scale = s.Scale,
                header_scale_arcsec_px = s.HeaderScaleHint, scale_note = s.ScaleNote,
                matches = s.Match.Count(i => i >= 0),
                stars = n,
                target = target < 0 ? (int? )null : target + 1,
                target_j2000_deg = target < 0 ? null : s.World(field.XY[2 * target], field.XY[2 * target + 1]),
                objects = field.Objects,
                query = field.EffectiveQuery ?? q["q"],
                fits_object = science.Card("OBJECT"), object_note = field.ObjectNote,
                radius_px = r, aperture_recommendation = advice.Recommended, aperture_advice = advice.Description,
                feedback_header = feedbackHeader,
                trajectory_utc = epochs.Select(FieldImage.Utc).ToArray(),
                comparisons = refs.Select(i => i + 1).ToArray(),
                @event = ev,
                events = events.Select(e=>e.Json()).ToArray(), smoothing=LightSmoother.Description,event_analysis=CurveAnalysis.Description,
                solution = SequenceField.Wcs(s),
                observer_mode = (science.Cards.ContainsKey("GPS_LAT") || science.Cards.ContainsKey("OBSLAT")) && (science.Cards.ContainsKey("GPS_LONG") || science.Cards.ContainsKey("OBSLONG")) ? "topocentric" : "geocentric",
                gain = gain,
                aperture_px = r,
                zero_point = panel.meta.zero_point,
                time_sources = rows.Select(row => row.Clock).Distinct().ToArray(),
                failed_tracking = rows.Count(row => !row.Align.Good),
                gaps = dt.Count(v => v > 1.5 * cadence),
                orbit_note = field.Note
            };
            Products.Json(Path.Combine(dir, "result.json"), info);
            if ((bool)q["make_report"])
            {
                panel.meta.mid_utc = info.start;
                panel.asteroids = field.Objects.Select(o => new Measurement { name = o.name, code = o.code, x_px = o.pixel[o.pixel.Length / 2][0], y_px = o.pixel[o.pixel.Length / 2][1], ra_deg = o.world[o.world.Length / 2][0], dec_deg = o.world[o.world.Length / 2][1] }).ToArray();
                SingleReport.Save(dir, reference, panel, sky, s.Rms, info.matches, (field.ObjectNote+" "+field.Note+" "+s.ScaleNote).Trim(), gain, field.Objects);
                Views.AppendCurve(dir, rows, relative, events, refs,analysis);
            }

            CurveFrameTable.Publish(()=>Directory.Move(dir,final));
            return final;
        }
    }
}
