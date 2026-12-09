using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Web.Script.Serialization;

namespace OccultOUC
{
    internal sealed class Apertures
    {
        public double[] Flux, Error, Snr;
        public byte[] Flags;
        public double[] Diagnostics;
        public static readonly string[] Labels =
        {
            "OK",
            "NO_SKY",
            "SATURATED",
            "TIMESTAMP_MASK",
            "EDGE",
            "NO_COMPARISON",
            "NO_TARGET_BASELINE",
            "ONE_COMPARISON"
        };
        public Apertures(FieldImage f, double[] xy, double r, double? gain, double dx = 0, double dy = 0, bool ignoreSaturation = false, long[] bad=null)
        {
            int n = xy.Length / 2;
            Flux = new double[n];
            Error = new double[n];
            Flags = new byte[n];
            Snr = new double[n];
            if (n == 0)
                return;
            var sites=xy;
            if (dx != 0 || dy != 0)
            {
                xy = (double[])xy.Clone();
                for (int i = 0; i < n; i++)
                {
                    xy[i * 2] += dx;
                    xy[i * 2 + 1] += dy;
                }
            }

            if(bad!=null) {
                Diagnostics=new double[n*RoiEvidence.Stride];
                Stats.Check(Kernels.measure_apertures_v2(f.Pixels,f.Width,f.Height,xy,(UIntPtr)(uint)n,r,gain??0,
                    f.Saturation(),f.Cards.ContainsKey("GPS_SEQ")?1:0,Flux,Error,Flags,bad,bad.Length,sites,n,dx,dy,Diagnostics));
            } else Stats.Check(Kernels.measure_apertures(f.Pixels, f.Width, f.Height, xy, (UIntPtr)(uint)n, r, gain ?? 0, ignoreSaturation ? double.PositiveInfinity : f.Saturation(), f.Cards.ContainsKey("GPS_SEQ") ? 1 : 0, Flux, Error, Flags));
            for (int i = 0; i < n; i++)
                Snr[i] = Error[i] > 0 ? Flux[i] / Error[i] : double.NaN;
        }
    }

    internal sealed class SequenceField
    {
        public double[] XY, Sites, Baselines;
        public long[] Bad=RoiEvidence.Empty;
        public PlateSolution Plate;
        public int Target = -1, Detected, Width, Height;
        public int[] Comparisons = new int[0];
        public string Method = "unidentified", Note = "", Pointing = "";
        public string TargetDiagnostic;
        internal const double MinimumTargetSnr = 5;
        public string EffectiveQuery, ObjectNote;
        public List<FieldObject> Objects = new List<FieldObject>();
        public static bool Supported(double x, double y, Coverage coverage, int w, int h, double minimum, int r)
        {
            if (coverage == null)
                return true;
            int cx = (int)Math.Round(x), cy = (int)Math.Round(y);
            if (cx < r || cy < r || cx + r >= w || cy + r >= h)
                return false;
            for (int j = cy - r; j <= cy + r; j++)
                for (int i = cx - r; i <= cx + r; i++)
                    if (coverage[j * w + i] < minimum)
                        return false;
            return true;
        }

        public static Dictionary<string, object> Wcs(PlateSolution s)
        {
            if (s == null)
                return null;
            return new Dictionary<string, object>
            {
                {"catalog",s.CatalogName},
                {"catalog_epoch",s.GaiaG==null?(double?)null:2016.0},
                {
                    "origin",
                    new[]
                    {
                        s.Ra,
                        s.Dec
                    }
                },
                {
                    "reference_pixel_zero_based",
                    new[]
                    {
                        s.Cx,
                        s.Cy
                    }
                },
                {
                    "pixel_to_tangent_arcsec",
                    Enumerable.Range(0, 3).Select(i => new[] { s.Mat[2 * i], s.Mat[2 * i + 1] }).ToArray()
                }
            };
        }

        public void Locate(FieldImage f, string data, double? ra, double? dec, double? scale, PlateSolution prior, bool live, string query,
            RegionalSearch region,bool allowWide)
        {
            if (prior != null && prior.Cx == (f.Width - 1) * .5 && prior.Cy == (f.Height - 1) * .5)
            {
                var seeded = f.WithPixels(f.Pixels);
                var cp = prior.Pixel(prior.Ra, prior.Dec);
                seeded.Cards["CTYPE1"] = "RA---TAN";
                seeded.Cards["CTYPE2"] = "DEC--TAN";
                Action<string, double> val = (k, v) => seeded.Cards[k] = v.ToString("R", FieldImage.Inv);
                val("CRPIX1", cp[0] + 1);
                val("CRPIX2", cp[1] + 1);
                val("CRVAL1", prior.Ra);
                val("CRVAL2", prior.Dec);
                for (int i = 0; i < 2; i++)
                    for (int j = 0; j < 2; j++)
                        val("CD" + (i + 1) + "_" + (j + 1), prior.Mat[2 * j + i] / 3600);
                try
                {
                    Plate = PlateSolution.Fit(seeded, XY, data, prior.Ra, prior.Dec, scale ?? prior.Scale,query,region,false);
                    Pointing = "PRIOR_STACK_WCS";
                    Plate.SeedOrigin = prior.SeedOrigin;
                    Plate.InferredScale = prior.InferredScale;
                    Plate.HeaderScaleHint = prior.HeaderScaleHint;
                    return;
                }
                catch (PlateEvidenceException)
                {
                }
            }

            bool wcs = f.Card("CTYPE1").Contains("RA");
            try
            {
                Plate = PlateSolution.Fit(f, XY, data, ra, dec, scale, query,region,allowWide);
                Pointing = Plate.SeedOrigin;
            }
            catch (Exception e)
            {
                if (!(e is PlateEvidenceException) && !(e is InvalidDataException)) throw;
                if (!live)
                    throw;
                Note = e.Message;
                NeedsMoreStars = e is PlateEvidenceException;
                if (ra.HasValue || !wcs)
                    return;
                var telescope = f.WithPixels(f.Pixels);
                telescope.Cards.Remove("CTYPE1");
                try
                {
                    Plate = PlateSolution.Fit(telescope, XY, data, null, null, scale, query,region,false);
                    Pointing = Plate.SeedOrigin;
                    Note = "";
                }
                catch (PlateEvidenceException weak)
                {
                    NeedsMoreStars = true;
                    Note = weak.Message;
                }
                catch (InvalidDataException invalid)
                {
                    if (!(e is PlateEvidenceException)) Note = invalid.Message;
                }
            }
        }

        public void Identify(FieldImage f, string data, string query, double[] point, double[] epochs, bool live)
        {
            query = (query ?? "").Trim();
            bool skip = point != null && (live || query == "");
            if (Plate!=null && !skip) query=EffectiveQuery=OrbitCatalog.ResolveTarget(data,f,Plate,query,out ObjectNote);
            var candidates = new List<int>();
            if (Plate != null && !skip && query!=null && (!live || query != ""))
            {
                try
                {
                    Objects = OrbitCatalog.Find(data, f, Plate, query == "*" ? "" : query, epochs);
                }
                catch (InvalidDataException e)
                {
                    Note = e.Message;
                }

                foreach (var body in Objects)
                {
                    var distances = new List<Nearby>();
                    for (int i = 0; i < XY.Length / 2; i++)
                    {
                        double x = XY[2 * i], y = XY[2 * i + 1], best = Stats.Dist(body.pixel[0][0] - x, body.pixel[0][1] - y);
                        for (int j = 1; j < body.pixel.Length; j++)
                        {
                            var p = body.pixel[j - 1];
                            double dx = body.pixel[j][0] - p[0], dy = body.pixel[j][1] - p[1];
                            double t = Math.Min(1, Math.Max(0, ((x - p[0]) * dx + (y - p[1]) * dy) / Math.Max(1e-20, dx * dx + dy * dy)));
                            best = Math.Min(best, Stats.Dist(p[0] + dx * t - x, p[1] + dy * t - y));
                        }

                        distances.Add(new Nearby { star = i + 1, sep_arcsec = best * Plate.Scale });
                    }

                    body.nearby = distances.OrderBy(o => o.sep_arcsec).Take(3).ToArray();
                    double tol = Math.Max(3, Math.Max(Plate.Scale * 3, Plate.Rms * 4));
                    if (body.nearby.Length >= 2 && body.nearby[0].sep_arcsec < tol && body.nearby[1].sep_arcsec > Math.Max(tol, body.nearby[0].sep_arcsec + 2))
                        candidates.Add(body.nearby[0].star - 1);
                }
            }

            if (point != null)
            {
                if (!(point[0] >= 0 && point[0] < f.Width && point[1] >= 0 && point[1] < f.Height))
                    throw new ArgumentException("目标坐标超出图像");
                int i = Stats.Nearest(XY, point[0], point[1]);
                if (i < 0 || Stats.Dist(XY[2 * i] - point[0], XY[2 * i + 1] - point[1]) > 1)
                {
                    i = XY.Length / 2;
                    Array.Resize(ref XY, XY.Length + 2);
                    if (Plate != null)
                    {
                        Array.Resize(ref Plate.Mag, i + 1);
                        Plate.Mag[i] = double.NaN;
                        if(Plate.GaiaG!=null) {Array.Resize(ref Plate.GaiaG,i+1);Plate.GaiaG[i]=double.NaN;}
                        Array.Resize(ref Plate.Match, i + 1);
                        Plate.Match[i] = -1;
                    }
                }

                XY[2 * i] = point[0];
                XY[2 * i + 1] = point[1];
                Target = i;
                Method = "manual_pixel";
            }
            else if (candidates.Count == 1)
            {
                Target = candidates[0];
                Method = "trajectory";
            }
        }

        public bool NeedsMoreStars;
        public bool FaintExtraction;
        public double TargetReferenceSnr = double.NaN;

        // A diagnostic aperture at the predicted position never establishes target identity.
        public void InspectPrediction(FieldImage frame, double radius, Coverage coverage, long accepted)
        {
            if (Target >= 0 || Plate == null || Objects.Count != 1 || frame.Pixels == null) return;
            var body = Objects[0];
            double tolerance = Math.Max(3, Math.Max(3 * Plate.Scale, 4 * Plate.Rms));
            if (body.nearby.Length > 0 && body.nearby[0].sep_arcsec < tolerance) {
                TargetDiagnostic = "目标轨迹附近有候选星点，现有位置精度无法唯一确定目标。";
                return;
            }
            var track = body.pixel;
            if (track.Length == 0 || track.Any(p => p[0]<0 || p[1]<0 || p[0]>=frame.Width || p[1]>=frame.Height)) return;
            var a = track[(track.Length-1)/2]; var b = track[track.Length/2];
            var position = new[]{(a[0]+b[0])/2, (a[1]+b[1])/2};
            if (!Supported(position[0],position[1],coverage,frame.Width,frame.Height,.9*accepted,(int)Math.Ceiling(3*radius))) return;
            var aperture = new Apertures(frame, position, radius, null);
            if (aperture.Flags[0] != 0) TargetDiagnostic = "目标预测位置无法测光：" + RunProgress.Failure(Apertures.Labels[aperture.Flags[0]]);
            else if (Stats.Finite(aperture.Snr[0]) && aperture.Snr[0] < MinimumTargetSnr)
                TargetDiagnostic = "预测位置附近未检出可测星点，孔径 S/N " + aperture.Snr[0].ToString("0.0",FieldImage.Inv) + "，目标可能过暗。";
        }

        public static SequenceField FitStack(FieldImage f, Coverage coverage, long accepted, Dictionary<string, object> q, string data, PlateSolution prior,bool allowWide=true)
        {
            var normal = FitSources(f, coverage, accepted, q, data, prior, false);
            if (normal.Plate != null || !normal.NeedsMoreStars) return normal;
            var faint = FitSources(f, coverage, accepted, q, data, prior, true);
            // Try the small cone with both extractions before paying for a regional search.
            if(allowWide && faint.Plate==null && (normal.Detected>=5 || faint.Detected>=5)) {
                string target=RegionalSearch.Target(f,(string)q["q"]);
                if(target.Length>0) {
                    // Start with the clean detections. Let deeper peaks contribute on
                    // later attempts, or immediately when the clean set is too small.
                    var search=RegionalSearch.For(q);
                    var merged=new List<double>(normal.XY);
                    if(normal.Detected<5 || search.WideAttempts>0) {
                        for(int i=0;i<faint.XY.Length;i+=2) {
                            int j=Stats.Nearest(normal.XY,faint.XY[i],faint.XY[i+1]);
                            if(j>=0 && Stats.Dist(normal.XY[2*j]-faint.XY[i],normal.XY[2*j+1]-faint.XY[i+1])<2) continue;
                            merged.Add(faint.XY[i]);merged.Add(faint.XY[i+1]);
                        }
                    }
                    try {
                        var hint=search.Orbit(data,f,target);
                        faint.XY=merged.ToArray();
                        faint.FaintExtraction=merged.Count>normal.XY.Length;
                        faint.Plate=search.Search(f,faint.XY,data,hint[0],hint[1],(double?)q["scale"]??PlateSolution.HeaderScale(f),"MPCORB_EPHEMERIS",true,
                            q["scale"]==null && !f.HasSkyWcs && f.SequenceWcs==null);
                        if(faint.Plate!=null) {faint.Pointing=faint.Plate.SeedOrigin;faint.Note="";faint.NeedsMoreStars=false;}
                    }
                    catch(InvalidDataException invalid) {normal.Note=invalid.Message;}
                }
            }
            // The deeper search produces more noise peaks. Require a tight independent
            // catalog fit before using any of them as a field or photometry reference.
            var plate = faint.Plate;
            if (plate == null || plate.Rms > .85 * plate.Scale ||
                plate.Match.Count(i => i >= 0) < (faint.Pointing == "PRIOR_STACK_WCS" || plate.PatternVerified || plate.GuidedVerified ? 5 : 6) ||
                (!plate.GuidedVerified && plate.Match.Take(10).Count(i => i >= 0) < 3)) return normal;
            // Unconfirmed low-threshold peaks should not become comparison stars or occultation targets.
            var keep = Enumerable.Range(0, plate.Match.Length).Where(i =>
            {
                if (plate.Match[i] >= 0) return true;
                int j = Stats.Nearest(normal.XY, faint.XY[2*i], faint.XY[2*i+1]);
                return j >= 0 && Stats.Dist(normal.XY[2*j]-faint.XY[2*i], normal.XY[2*j+1]-faint.XY[2*i+1]) <= 1.5;
            }).ToArray();
            faint.XY = Stats.Sites(faint.XY, keep);
            plate.Match = keep.Select(i => plate.Match[i]).ToArray();
            plate.Mag = keep.Select(i => plate.Mag[i]).ToArray();
            if(plate.GaiaG!=null)plate.GaiaG=keep.Select(i=>plate.GaiaG[i]).ToArray();
            faint.Detected = keep.Length;
            return faint;
        }

        static SequenceField FitSources(FieldImage f, Coverage coverage, long accepted, Dictionary<string, object> q,
            string data, PlateSolution prior, bool faint)
        {
            var field = new SequenceField
            {
                FaintExtraction = faint,
                Width = f.Width,
                Height = f.Height
            };
            var xy = f.Sources(faint);
            var sites = Enumerable.Range(0, xy.Length / 2).Where(i => Supported(xy[2 * i], xy[2 * i + 1], coverage, f.Width, f.Height, .9 * accepted, 3));
            // SEP sorts by flux. Bound the additional aperture and matching work on crowded sensors.
            xy = Stats.Sites(xy, faint ? sites.Take(256) : sites);
            var core = new Apertures(f, xy, 3, null, 0, 0, true);
            field.XY = Stats.Sites(xy, Enumerable.Range(0, xy.Length / 2).Where(i => core.Flags[i] == 0 && core.Flux[i] >= 5 * core.Error[i]));
            field.Detected = field.XY.Length / 2;
            if (field.Detected >= 5)
                field.Locate(f, data, (double? )q["ra"], (double? )q["dec"], (double? )q["scale"], prior, true, (string)q["q"],RegionalSearch.For(q),false);
            else
            {
                field.NeedsMoreStars = true;
                field.Note = "独立匹配可用星点不足 5 颗";
            }
            return field;
        }

        public static SequenceField Stack(FieldImage f, Coverage coverage, long accepted, double start, double end, Dictionary<string, object> q, string data, double[] point, PlateSolution prior,bool allowWide=true)
        {
            var field = FitStack(f, coverage, accepted, q, data, prior,allowWide);
            double radius = (double)q["r"];
            field.Identify(f, data, (string)q["q"], point, new[] { start, end }, true);
            if (field.Target < 0) {
                field.InspectPrediction(f,radius,coverage,accepted);
                return field;
            }
            var xy = field.XY;
            int target = field.Target, n = xy.Length / 2;
            var a = new Apertures(f, xy, radius, null);
            var valid = Enumerable.Range(0, n).Select(i => a.Flags[i] == 0 && Supported(xy[2 * i], xy[2 * i + 1], coverage, f.Width, f.Height, .9 * accepted, (int)Math.Ceiling(3 * radius))).ToArray();
            if (valid[target]) field.TargetReferenceSnr = a.Snr[target];
            double threshold = Math.Max(7, 3 * Math.Sqrt(coverage.Max()));
            var eligible = Enumerable.Range(0, n).Where(i => valid[i] && a.Snr[i] >= threshold && Enumerable.Range(0, n).All(j => j == i || Stats.Dist(xy[2 * i] - xy[2 * j], xy[2 * i + 1] - xy[2 * j + 1]) > 2 * radius) && i != target);
            field.Comparisons = eligible.OrderByDescending(i => a.Snr[i]).Take(8).ToArray();
            int[] ids = new[]
            {
                target
            }.Concat(field.Comparisons).ToArray();
            field.Bad=RoiEvidence.Map(q);
            field.Sites = Stats.Sites(xy, ids);
            field.Baselines = ids.Select(i => valid[i] && (i != target || a.Snr[i] >= MinimumTargetSnr) ? a.Flux[i] : double.NaN).ToArray();
            return field;
        }

        public void Measure(FieldImage f, Alignment a, double radius, double? gain, Exposure row)
        {
            if (Width != 0 && (f.Width != Width || f.Height != Height))
                throw new IOException("原始曝光尺寸与测光网格不一致");
            var v = new double[3];
            var common = new double[3];
            row.CenterX=Sites[0]+a.X;row.CenterY=Sites[1]+a.Y;row.Radius=radius;
            row.Diagnostics=new double[Baselines.Length*RoiEvidence.Stride];
            int status = Kernels.measure_target_frame_v2(f.Pixels, f.Width, f.Height, Sites, Baselines, Baselines.Length, a.X, a.Y, radius, gain ?? 0, f.Saturation(), f.Cards.ContainsKey("GPS_SEQ") ? 1 : 0, v, common,Bad,Bad.Length,XY,XY.Length/2,row.Diagnostics);
            Stats.Check(status);
            row.Flux = v[0];
            row.Noise = v[1];
            row.Relative = v[2];
            row.Common = common[0]; row.RelativeError = common[1]; row.Comparisons = (int)common[2];
            row.Quality = Apertures.Labels[status];
        }
    }

    internal sealed class Exposure
    {
        public SerVideo Video;
        public SerFrame SerFrame;
        public string Path, Clock, Sequence, Quality;
        public double CenterX=double.NaN,CenterY=double.NaN,Radius;
        public const string InspectionColumns=",target_x_px,target_y_px,radius_px";
        public string InspectionCsv(){return ","+SingleFrame.Csv(Products.Number(CenterX),Products.Number(CenterY),Radius>0?(double?)Radius:null);}
        public double Mid, Seconds, Flux = double.NaN, Noise = double.NaN, Relative = double.NaN;
        public double Common = double.NaN, RelativeError = double.NaN;
        public int Comparisons;
        public Alignment Align;
        public int Basis;
        public int GuideDetections = -1;
        public double[] Diagnostics;
        public long ReadableTicks, MeasuredTicks;
        public double Start
        {
            get
            {
                return Mid - Seconds / 2;
            }
        }

        public double End
        {
            get
            {
                return Mid + Seconds / 2;
            }
        }

        public Exposure(string path, FieldImage f)
        {
            Path = path;
            SerFrame=f.SerFrame;
            Mid = f.Midpoint;
            Seconds = f.Number("EXPTIME");
            Clock = f.Clock;
            Sequence = f.Card("GPS_SEQ");
        }

        public FieldImage Read(float[] buffer = null)
        {
            var f = Video==null ? FieldImage.Read(Path, false, buffer) : Video.Read(Video.Index(Path));
            if (Math.Abs(f.Midpoint - Mid) > 1e-6 || f.Number("EXPTIME") != Seconds && !(double.IsNaN(Seconds) && double.IsNaN(f.Number("EXPTIME"))))
                throw new InvalidDataException("原始曝光已改变：" + Path);
            return f;
        }
    }

    internal static class Products
    {
        public static readonly System.Text.Encoding Utf8 = new System.Text.UTF8Encoding(false), CsvEncoding = new System.Text.UTF8Encoding(true);
        public static void Json(string path, object value)
        {
            var json = new JavaScriptSerializer
            {
                MaxJsonLength = int.MaxValue
            };
            string temp = path + ".tmp";
            File.WriteAllText(temp, json.Serialize(value), Utf8);
            Replace(temp, path);
        }

        [System.Runtime.InteropServices.DllImport("kernel32", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
        static extern bool MoveFileEx(string from, string to, int flags);
        public static void Replace(string temp, string path)
        {
            for (int attempt = 0;; attempt++)
            {
                if (MoveFileEx(temp, path, 1))
                    return;
                int error = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
                if (attempt >= 10 || (error != 32 && error != 33 && error != 5))
                    throw new IOException("无法发布 " + path, new System.ComponentModel.Win32Exception(error));
                System.Threading.Thread.Sleep(Math.Min(100, 5 * (attempt + 1)));
            }
        }

        public static string Folder(string dest, string prefix)
        {
            return System.IO.Path.Combine(dest, prefix + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss_ffffff") + "_" + Guid.NewGuid().ToString("N").Substring(0, 6));
        }

        public static double? Number(double v)
        {
            return Stats.Finite(v) ? (double? )v : null;
        }
    }
}
