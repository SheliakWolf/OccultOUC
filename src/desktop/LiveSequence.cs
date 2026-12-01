using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Web.Script.Serialization;

namespace OccultOUC
{
    internal sealed class LiveSequence : IDisposable
    {
        const string StackColumns = "window,start_UTC,end_UTC,span_s,summed_exposure_s,frames,aligned,stars,matches,astrometry,image,group,new_frames,new_aligned,rolling_seconds";
        const string CurveColumns = "window,file,mid_UTC,exposure_s,registration,score,dx_px,dy_px,target_ADU,target_noise_ADU,relative_flux,quality,photometry_basis_window,comparison_ensemble,target_aperture_error_relative,comparison_count,time_source";
        readonly SortedSet<string> timeSources = new SortedSet<string>(StringComparer.Ordinal);
        readonly Dictionary<string, object> q, summary = new Dictionary<string, object>();
        readonly string dir, data, stacks, curve, stackCsv;
        readonly Action<EngineEvent> receive;
        readonly RunProgress progress;
        readonly RollingStack stack;
        readonly TempIndex pending = new TempIndex();
        readonly PreviewWorker preview;
        readonly double r, update, max, limit;
        readonly double? gain;
        readonly Stopwatch clock = Stopwatch.StartNew();
        LightHistory history = new LightHistory();
        readonly RecentLight recent;
        long frames, aligned, measured, differential, excluded;
        int number, basis, solved, good, bad, stableGroup;
        double? stableSeconds;
        PlateSolution previous, anchor;
        SequenceField active, lastField;
        StackImage lastProduct;
        Dictionary<string, object> lastFacts;
        FieldImage raw;
        Exposure lastRaw;
        double[] autoTarget;
        bool guidesUpdated;
        float[] reread;
        double lastInput;
        public LiveSequence(Dictionary<string, object> request, string catalog, Action<EngineEvent> send, bool show, RunProgress progress = null)
        {
            q = request;
            data = catalog;
            receive = send;
            this.progress = progress ?? new RunProgress(send);
            if (show) recent = new RecentLight();
            max = (double)q["stack_seconds"];
            update = (double)q["update_seconds"];
            r = (double)q["r"];
            gain = (double? )q["gain"];
            limit = Math.Min(max > 0 ? max : double.PositiveInfinity, (double? )q["max_exposure"] ?? double.PositiveInfinity);
            dir = Products.Folder((string)q["dest"], OfflinePixels ? "Pixel" : "Live");
            stacks = Path.Combine(dir, "stacks");
            Directory.CreateDirectory(stacks);
            curve = Path.Combine(dir, "lightcurve.csv");
            stackCsv = Path.Combine(dir, "stacks.csv");
            File.WriteAllText(curve, CurveColumns + Environment.NewLine, Products.CsvEncoding);
            File.WriteAllText(stackCsv, StackColumns + Environment.NewLine, Products.CsvEncoding);
            stack = new RollingStack(q);
            stack.ProbeForPlate = stack.LimitPlateExposure = q["target_pixel"] == null;
            pending.Run("CREATE TABLE early(n INTEGER,mid REAL,path TEXT,ex REAL,x REAL,y REAL,status TEXT,score REAL,clock TEXT)");
            pending.Run("CREATE INDEX batches ON early(n,mid)");
            if (show || (q.ContainsKey("save_view") && (bool)q["save_view"]))
                preview = new PreviewWorker(data, (string)q["q"], send);
        }

        bool OfflinePixels { get { return q.ContainsKey("offline_pixel") && (bool)q["offline_pixel"]; } }

        void Log(string s)
        {
            receive(new EngineEvent { kind = "log", text = s });
        }

        public void Dispose()
        {
            if (preview != null)
                preview.Finish();
            stack.Dispose();
            pending.Dispose();
        }

        static string Cell(double v)
        {
            return SingleFrame.Value(v, 6);
        }

        void State(string state)
        {
            summary["state"] = state;
            summary["windows"] = number;
            summary["frames"] = frames;
            summary["aligned"] = aligned;
            summary["target_measurements"] = measured;
            summary["curve_status"] = progress.Curve;
            summary["differential_measurements"] = differential;
            summary["solved_windows"] = solved;
            summary["excluded_exposures"] = excluded;
            summary["rolling_seconds"] = stack.Rolling;
            summary["elapsed_seconds"] = Math.Round(clock.Elapsed.TotalSeconds, 3);
            Products.Json(Path.Combine(dir, "result.json"), summary);
        }

        public string Run(CancellationToken stop)
        {
            bool replay = q.ContainsKey("replay") && (bool)q["replay"];
            string src = (string)q["source"];
            summary["source"] = Path.GetFullPath(src);
            summary["mode"] = OfflinePixels ? "offline_pixel" : replay ? "replay" : "watch";
            summary["backend"] = "C++";
            summary["stack_seconds"] = max;
            summary["update_seconds"] = update;
            summary["radius_px"] = r;
            summary["plate_recovery_limit_exposure_s"] = PlateRecovery.MaxExposure;
            summary["target_pixel"] = q["target_pixel"];
            summary["guide_pixel"] = q["guide_pixel"];
            summary["started_utc"] = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.ffffffZ");
            State("running");
            receive(new EngineEvent { kind = "output", text = dir });
            try
            {
                ExposureScan.Run(src, replay, q.ContainsKey("idle_stop") ? (double? )q["idle_stop"] : null, stop, (row, f) =>
                {
                    if (row.Seconds > limit)
                    {
                        excluded++;
                        if (frames == 0 && lastRaw == null) progress.Explain("当前曝光均超过设置的曝光上限，没有可测数据。");
                        return;
                    }

                    timeSources.Add(row.Clock);
                    lastInput = clock.Elapsed.TotalSeconds;
                    if (stack.NeedFinalProbe(row.Seconds) || (stack.ProbeForPlate && !stack.RecoveringPlate && stack.ExceedsGroupLength(row)))
                        Publish(stack.Flush());
                    // An ordinary long exposure may already solve on its own.
                    // The recovery allowance applies when more frames must be added.
                    if (stack.ProbeForPlate && !stack.RecoveringPlate && row.Seconds > PlateRecovery.MaxExposure &&
                        SequenceField.FitStack(f, null, 1, q, data, null).Plate != null)
                        stack.LimitPlateExposure = false;
                    var finished = stack.Add(row, f);
                    Publish(finished);
                    raw = f;
                    lastRaw = row;
                    if (active != null && row.Align.Good)
                    {
                        active.Measure(f, row.Align, r, gain, row);
                        row.Basis = basis;
                    }
                    if (active != null)
                        progress.Measure(row.Mid, row.Flux, row.Relative, row.Align.Good ? row.Quality : row.Align.Status, active.TargetReferenceSnr);
                    else if (!row.Align.Good && lastProduct == null)
                        progress.Explain(row.GuideDetections == 0 ? "当前帧未识别到可测星点。" : "当前帧未识别到可用于配准的导星。");
                    else if (lastProduct == null)
                        progress.Explain("正在积累首组曝光，等待检星和目标定位。");
                    if (recent != null && active != null)
                    {
                        recent.Put(new LightPoint(row));
                        SendCurve(false);
                    }
                    if (stack.FullPlateBudget)
                    {
                        Publish(stack.Flush());
                        if (stack.FullPlateBudget)
                            throw new PlateExposureLimitException(stack.Integrated, 0);
                    }
                }, () =>
                {
                    SendCurve(false);
                    double refresh = stack.ProbeForPlate ? Math.Min(update, PlateRecovery.ProbeSeconds) : update;
                    if (clock.Elapsed.TotalSeconds - lastInput >= Math.Min(refresh, max > 0 ? max : double.PositiveInfinity))
                        Publish(stack.Flush());
                }, Log, null, progress);
                Publish(stack.Flush());
                if (stack.RecoveringPlate)
                {
                    summary["plate_recovery_status"] = stop.IsCancellationRequested ? "stopped" : replay ? "input_exhausted" : "idle_stop";
                    summary["plate_recovery_exposure_s"] = stack.Integrated;
                    Log(string.Format(FieldImage.Inv, "扫描已结束，已叠加 {0:0.######} 秒曝光，尚未定位。", stack.Integrated));
                }
                progress.Stage("正在保存最终叠加结果");
                SaveFinalStack();
                if (preview != null)
                {
                    preview.Finish();
                    Views.Export(dir, preview.Last);
                    summary["preview_timing"] = new
                    {
                        updates = number,
                        catalog_full_scans = preview.FullScans
                    };
                }

                FinishReport("completed", stop.IsCancellationRequested ? "已手动结束扫描" : OfflinePixels ? "已完成离线像素测光" : replay ? "已完成回放" : "已按空闲时限结束扫描");
                return dir;
            }
            catch (PlateExposureLimitException limitError)
            {
                summary["plate_recovery_status"] = "exposure_limit";
                summary["plate_recovery_exposure_s"] = limitError.Integrated;
                progress.Stage("正在保存已有结果");
                SaveFinalStack();
                if (preview != null) { preview.Finish(); Views.Export(dir, preview.Last); }
                FinishReport("plate_timeout", limitError.Message.TrimEnd('。'));
                Log(limitError.Message);
                throw;
            }
            catch
            {
                State("failed");
                throw;
            }
        }

        void SendCurve(bool force)
        {
            var points = recent == null ? null : recent.TakeUpdate(clock.ElapsedMilliseconds, force);
            if (points != null) receive(new EngineEvent { kind = "curve", light = points });
        }

        void FinishReport(string state, string reason)
        {
            if (recent != null && (solved > 0 || active != null)) SendCurve(true);
            progress.Stage("正在分析光变并生成报告");
            State("saving_report");
            summary["time_sources"] = timeSources.ToArray();
            var region=RegionalSearch.For(q);
            summary["wide_search_count"]=region.WideAttempts;
            summary["wide_search_seconds"]=Math.Round(region.WideSeconds,3);
            if (active != null)
            {
                summary["comparison_count"] = active.Comparisons.Length;
                summary["active_basis_window"] = basis;
            }
            var events=CurveAnalysis.Scan(CurveAnalysis.Read(curve));
            summary["events"]=events.Select(e=>e.Json()).ToArray();
            summary["event"]=CurveAnalysis.Primary(events);
            summary["smoothing"]=LightSmoother.Description;
            summary["event_analysis"]=CurveAnalysis.Description;
            LiveReport.Save(dir, history, summary, summary.ContainsKey("resolved_query")?(string)summary["resolved_query"]:(string)q["q"], reason,events);
            summary["report"] = "report.html";
            State(state);
            Log("图文报告已保存：" + Path.Combine(dir, "report.html"));
        }

        SequenceField Locate(StackImage s, double[] point,bool allowWide=true)
        {
            if (s.Accepted == 0)
                return null;
            // A user-specified pixel already identifies the aperture. Retain local
            // calibration, but do not repeatedly search a 10-degree orbital cone.
            var f = SequenceField.Stack(s.Image, s.Coverage, s.Accepted, s.Start, s.End, q, data, point, previous,allowWide && q["target_pixel"] == null);
            if (f.Plate != null)
                previous = f.Plate;
            return f;
        }

        void Observe(StackImage s, SequenceField f)
        {
            if (max > 0)
                return;
            if (s.Group != stableGroup)
            {
                stableGroup = s.Group;
                stableSeconds = null;
                good = bad = 0;
                anchor = null;
            }

            var p = f == null ? null : f.Plate;
            bool valid = p != null && p.Match.Count(i => i >= 0) >= 5 && p.Rms <= 1.3 * p.Scale && s.Rows.Count(v => v.Align.Good) >= .8 * s.Rows.Count;
            bool agrees = valid;
            if (valid && anchor != null)
            {
                var xs = new[]
                {
                    0.0,
                    s.Image.Width - 1.0,
                    anchor.Cx
                };
                var ys = new[]
                {
                    0.0,
                    s.Image.Height - 1.0,
                    anchor.Cy
                };
                for (int i = 0; i < 5; i++)
                {
                    double x = i == 4 ? xs[2] : xs[i % 2], y = i == 4 ? ys[2] : ys[i / 2];
                    var sky = anchor.World(x, y);
                    var pix = p.Pixel(sky[0], sky[1]);
                    if (Stats.Dist(pix[0] - x, pix[1] - y) > 1.5)
                        agrees = false;
                }
            }

            if (stableSeconds.HasValue)
            {
                if (agrees)
                {
                    bad = 0;
                    anchor = p;
                }
                else if (++bad >= 2)
                {
                    stableSeconds = null;
                    anchor = null;
                    bad = good = 0;
                    stack.Rolling = 0;
                    Log("连续两次定位未通过稳定性检查，继续累积");
                }

                return;
            }

            if (!agrees)
            {
                anchor = null;
                good = 0;
            }

            if (valid)
            {
                good++;
                anchor = p;
            }

            if (good == 3)
            {
                if (stack.Lock(s))
                {
                    stableSeconds = stack.Rolling;
                    summary["sliding_start_update"] = number;
                    if (!summary.ContainsKey("first_sliding_update"))
                    {
                        summary["first_sliding_update"] = number;
                        summary["first_sliding_seconds"] = stack.Rolling;
                    }

                    Log("开始滑动叠加，窗口 " + Cell(stack.Rolling) + " 秒");
                }
                else
                {
                    good = bad = 0;
                    anchor = null;
                }
            }
        }

        string Name(int n, string ext)
        {
            return Path.Combine(stacks, n.ToString("D6") + ext);
        }

        Dictionary<string, object> Facts(StackImage s, SequenceField f)
        {
            var p = f == null ? null : f.Plate;
            return new Dictionary<string, object>
            {
                {
                    "detected_stars",
                    f == null ? 0 : f.Detected
                },
                {
                    "coordinates_px",
                    f == null ? new double[0][] : Enumerable.Range(0, f.XY.Length / 2).Select(i => new[] { f.XY[2 * i], f.XY[2 * i + 1] }).ToArray()
                },
                {
                    "coordinates_j2000_deg",
                    p == null ? null : Enumerable.Range(0, f.XY.Length / 2).Select(i => p.World(f.XY[2 * i], f.XY[2 * i + 1])).ToArray()
                },
                {
                    "apass_matched_ids",
                    p == null || p.GaiaG!=null ? new int[0] : Enumerable.Range(0, p.Match.Length).Where(i => p.Match[i] >= 0).Select(i => i + 1).ToArray()
                },
                {
                    "apass_v",
                    p == null ? null : p.Mag.Select(Products.Number).ToArray()
                },
                {"catalog",p==null?null:p.CatalogName},
                {"catalog_matched_ids",p==null?new int[0]:Enumerable.Range(0,p.Match.Length).Where(i=>p.Match[i]>=0).Select(i=>i+1).ToArray()},
                {"gaia_g",p==null || p.GaiaG==null?null:p.GaiaG.Select(Products.Number).ToArray()},
                {
                    "target",
                    f == null || f.Target < 0 ? (int? )null : f.Target + 1
                },
                {
                    "target_method",
                    f == null ? "unidentified" : f.Method
                },
                {
                    "comparisons",
                    f == null ? new int[0] : f.Comparisons.Select(i => i + 1).ToArray()
                },
                {
                    "comparison_flux_adu",
                    f == null || f.Baselines == null ? new double? [0] : f.Baselines.Skip(1).Select(Products.Number).ToArray()
                },
                {
                    "target_reference_flux_adu",
                    f == null || f.Target < 0 ? null : Products.Number(f.Baselines[0])
                },
                {
                    "astrometry",
                    f == null ? "NO_GUIDES" : p == null ? "PIXEL_ONLY" : p.CatalogName
                },
                {
                    "pointing_source",
                    p == null ? null : f.Pointing
                },
                {
                    "matches",
                    p == null ? 0 : p.Match.Count(i => i >= 0)
                },
                {
                    "rms_arcsec",
                    p == null ? null : (double? )p.Rms
                },
                {
                    "wcs",
                    SequenceField.Wcs(p)
                },
                {
                    "seed_origin",
                    p == null || f.Pointing != "PRIOR_STACK_WCS" ? null : p.SeedOrigin
                },
                {
                    "note",
                    f == null ? "无可用导星" : f.Note
                },
                {
                    "window",
                    number
                },
                {
                    "group",
                    s.Group
                },
                {
                    "frames",
                    s.Count
                },
                {
                    "rolling_seconds",
                    s.Rolling
                },
                {
                    "guide_aligned_mid_utc",
                    s.Accepted == 0 ? null : FieldImage.Utc(s.Mid)
                },
                {
                    "product_scope",
                    s.Rolling > 0 ? "sliding" : "accumulated"
                },
                {
                    "photometry_basis_window",
                    basis == 0 ? (int? )null : basis
                },
                {
                    "image",
                    ""
                }
            };
        }

        void SaveFinalStack()
        {
            if (lastProduct == null || lastField == null || lastProduct.Accepted < 2) return;
            string image = "stacks/" + number.ToString("D6") + ".fits";
            StackImage.Fits(Name(number, ".fits"), lastProduct, lastField.Plate);
            if (preview == null) Views.Png(Name(number, ".png"), new[] { StackPanel(lastProduct, lastField) });
            lastFacts["image"] = summary["last_archived_image"] = image;
            Products.Json(Name(number, ".json"), lastFacts);
            string temp = stackCsv + ".tmp";
            using (var reader = new StreamReader(stackCsv))
            using (var writer = new StreamWriter(temp, false, Products.CsvEncoding))
            {
                string previous = reader.ReadLine(), line;
                while ((line = reader.ReadLine()) != null) {
                    writer.WriteLine(previous);
                    previous = line;
                }
                writer.WriteLine(StackRow(number, lastProduct, lastFacts));
            }
            Products.Replace(temp, stackCsv);
        }

        SkyPanel StackPanel(StackImage s, SequenceField field)
        {
            SkyPanel p;
            if (field == null)
                p = Empty();
            else
            {
                var a = new Apertures(s.Image, field.XY, r, gain * s.Accepted);
                p = Views.Stars(s.Image, field, a, s.Coverage, s.Accepted, 0, 0, false, true, r);
                Views.Thumb(s.Image, p, s.Coverage);
            }

            p.name = s.Rolling > 0 ? "滚动叠加 · " + s.Rolling.ToString("0.##") + " s" : "累计叠加";
            p.meta.start_utc = FieldImage.Utc(s.Start);
            p.meta.end_utc = FieldImage.Utc(s.End);
            p.meta.mid_utc = s.Accepted > 0 ? FieldImage.Utc(s.Mid) : null;
            p.meta.rolling_seconds = s.Rolling;
            p.meta.accepted = s.Accepted;
            p.meta.frames = s.Count;
            p.meta.summed_exposure_s = s.Exposure;
            p.meta.gain_e_per_adu = gain;
            return p;
        }

        static SkyPanel Empty()
        {
            return new SkyPanel
            {
                meta = new FrameMeta(),
                stars = new Measurement[0],
                asteroids = new Measurement[0]
            };
        }

        void Offer(StackImage s, SequenceField field)
        {
            var row = s.Rows.Last();
            FieldImage f = lastRaw != null && lastRaw.Path == row.Path ? raw : null;
            bool common = f != null && row.Align.Good && field != null;
            var rp = Empty();
            if (f != null)
            {
                var sf = common ? field : new SequenceField
                {
                    XY = f.Sources()
                };
                double dx = common ? row.Align.X : 0, dy = common ? row.Align.Y : 0;
                rp = Views.Stars(f, sf, new Apertures(f, sf.XY, r, gain, dx, dy), null, 1, dx, dy, !common, true, r);
                Views.Thumb(f, rp, null);
            }

            rp.name = "单帧";
            rp.meta.file = Path.GetFileName(row.Path);
            rp.meta.common_grid = common;
            rp.meta.mid_utc = FieldImage.Utc(row.Mid);
            rp.meta.exposure_s = row.Seconds;
            rp.meta.registration = row.Align.Status;
            rp.meta.dx_px = Products.Number(row.Align.X);
            rp.meta.dy_px = Products.Number(row.Align.Y);
            rp.meta.gain_e_per_adu = gain;
            var sp = StackPanel(s, field);
            var p = field == null ? null : field.Plate;
            preview.Offer(new PreviewWorker.Job { View = new EngineEvent { kind = "view", number = number, panels = new[] { rp, sp }, text = p == null ? "等待可靠天球定位" : "正在计算视场星历" }, Raw = f == null ? null : f.WithPixels(null), Stack = s.Image.WithPixels(null), Plate = p, Mid = s.Mid, Common = common, DX = row.Align.X, DY = row.Align.Y });
        }

        void WriteRows(int n, List<Exposure> list, StreamWriter writer)
        {
            foreach (var row in list)
            {
                var a = row.Align;
                string quality = a.Good ? "NO_TARGET" : "TRACK_LOST";
                if (a.Good && active != null)
                {
                    if (row.Basis != basis)
                    {
                        try
                        {
                            var f = row.Read(reread);
                            reread = f.Pixels;
                            active.Measure(f, a, r, gain, row);
                            row.Basis = basis;
                        }
                        catch (IOException)
                        {
                            row.Flux = row.Noise = row.Relative = double.NaN;
                            row.Common=row.RelativeError=double.NaN;row.Comparisons=0;
                            row.Quality = "READ_ERROR";
                        }
                    }

                    quality = row.Quality;
                }

                if (Stats.Finite(row.Flux))
                    measured++;
                if (Stats.Finite(row.Relative))
                    differential++;
                if (active != null)
                    progress.Measure(row.Mid, row.Flux, row.Relative, quality, active.TargetReferenceSnr);
                var point = new LightPoint(row);
                history.Add(point);
                if (recent != null && active != null) recent.Put(point);
                writer.WriteLine(SingleFrame.Csv(n, Path.GetFileName(row.Path), FieldImage.Utc(row.Mid), row.Seconds, a.Status, Cell(a.Score), Cell(a.X), Cell(a.Y), Cell(row.Flux), Cell(row.Noise), Cell(row.Relative), quality, basis == 0 ? "" : basis.ToString(),Cell(row.Common),Cell(row.RelativeError),row.Comparisons,row.Clock));
            }
        }

        string StackRow(int n, StackImage s, Dictionary<string, object> f)
        {
            return SingleFrame.Csv(n, FieldImage.Utc(s.Start), FieldImage.Utc(s.End), Cell(s.End - s.Start), Cell(s.Exposure), s.Count, s.Accepted, f["detected_stars"], f["matches"], f["astrometry"], f["image"], s.Group, s.Rows.Count, s.Rows.Count(row => row.Align.Good), Cell(s.Rolling));
        }

        void Backfill(bool overlap)
        {
            Log("已识别目标，回测先前的原始曝光");
            State("backfilling");
            measured = differential = 0;
            history = new LightHistory();
            long earlyAligned = 0;
            using (var writer = new StreamWriter(curve + ".tmp", false, Products.CsvEncoding))
            using (var stackWriter = new StreamWriter(stackCsv + ".tmp", false, Products.CsvEncoding))
            {
                writer.WriteLine(CurveColumns);
                stackWriter.WriteLine(StackColumns);
                using (var original = new StreamReader(stackCsv))
                {
                    original.ReadLine();
                    for (int n = 1; n < number; n++)
                    {
                        progress.Stage("正在回测先前曝光（按窗口）", n - 1, number - 1);
                        string stackLine = original.ReadLine();
                        var saved = pending.Fetch("SELECT path,mid,ex,x,y,status,score,clock FROM early WHERE n=? ORDER BY mid", n);
                        if (saved.Count == 0)
                            continue;
                        var batch = saved.Select(v => new Exposure((string)v[0], lastProduct == null ? raw : lastProduct.Image) { Mid = (double)v[1], Seconds = (double)v[2], Clock = (string)v[7], Align = new Alignment { X = v[3] == null ? double.NaN : (double)v[3], Y = v[4] == null ? double.NaN : (double)v[4], Status = (string)v[5], Score = (double)v[6] } }).ToList();
                        var facts = new JavaScriptSerializer
                        {
                            MaxJsonLength = int.MaxValue
                        }.Deserialize<Dictionary<string, object>>(File.ReadAllText(Name(n, ".json")));
                        if (overlap)
                        {
                            var rebuilt = stack.Retrack(new StackImage { Rows = batch, Group = Convert.ToInt32(facts["group"]) });
                            var field = Locate(rebuilt, autoTarget,false);
                            if (field != null)
                                field.Method = "trajectory_propagated";
                            bool wasSolved = (string)facts["astrometry"] == "APASS" || (string)facts["astrometry"] == "GAIA_EDR3";
                            facts = Facts(rebuilt, field);
                            facts["window"] = n;
                            facts["product_scope"] = "retracked_batch";
                            solved += (field != null && field.Plate != null ? 1 : 0) - (wasSolved ? 1 : 0);
                            stackLine = StackRow(n, rebuilt, facts);
                        }

                        facts["photometry_basis_window"] = basis;
                        facts["recovered_target_px"] = autoTarget;
                        Products.Json(Name(n, ".json"), facts);
                        earlyAligned += batch.Count(v => v.Align.Good);
                        stackWriter.WriteLine(stackLine);
                        WriteRows(n, batch, writer);
                    }
                }
            }

            Products.Replace(curve + ".tmp", curve);
            Products.Replace(stackCsv + ".tmp", stackCsv);
            aligned = earlyAligned;
            pending.Run("DELETE FROM early");
            summary["backfilled_target_frames"] = measured;
        }

        bool ConfirmPlate(StackImage s,SequenceField field)
        {
            if(field==null || field.Plate==null) return false;
            var p=field.Plate;
            if(!summary.ContainsKey("first_solve_exposure_s")) {
                summary["first_solve_frames"]=s.Accepted;
                summary["first_solve_exposure_s"]=s.Exposure;
                summary["first_solve_matches"]=p.Match.Count(i=>i>=0);
                summary["first_solve_catalog"]=p.CatalogName;
                if(p.GaiaG!=null)summary["catalog_note"]="Gaia EDR3 精简星表：G≤16.5，赤纬≥−55°；坐标历元 J2016.0，本地数据不含自行，未作逐星历元传播。G 星等与 APASS V 分开，未用 G 冒充 V。";
                summary["first_solve_rms_arcsec"]=p.Rms;
                summary["first_solve_pointing_source"]=p.SeedOrigin;
                summary["first_solve_scale_arcsec_px"]=p.Scale;
                if(p.PatternVerified) summary["first_solve_search_radius_deg"]=p.SearchRadius;
                summary["scale_searched"]=p.InferredScale;
                if(p.ScaleNote.Length>0) {
                    summary["scale_note"]=p.ScaleNote;
                    summary["header_scale_arcsec_px"]=p.HeaderScaleHint;
                    Log(p.ScaleNote);
                }
            }
            if(stack.RecoveringPlate) {
                summary["plate_recovery_status"]="solved";
                summary["plate_recovery_exposure_s"]=s.Exposure;
                Log(string.Format(FieldImage.Inv,"补叠解析成功：{0} 帧，累计曝光 {1:0.######} 秒。",s.Accepted,s.Exposure));
            }
            stack.ProbeForPlate=stack.RecoveringPlate=stack.LimitPlateExposure=false;
            return true;
        }

        void Publish(StackImage s)
        {
            if (s == null)
                return;
            number++;
            progress.Stage("正在检星并匹配星表 · 第 " + number + " 个窗口");
            var point = (double[])q["target_pixel"] ?? autoTarget;
            var field = Locate(s, point);
            // Record the acquisition stack before excluding a guide that turned
            // out to be the occultation target and retracking its shorter batch.
            bool confirmed=ConfirmPlate(s,field);
            if(field!=null && field.Plate!=null && field.EffectiveQuery!=null)
                summary["resolved_query"]=field.EffectiveQuery;
            if(field!=null && !string.IsNullOrEmpty(field.ObjectNote)) {
                object priorNote;
                if(!summary.TryGetValue("object_note",out priorNote) || !Equals(priorNote,field.ObjectNote)) Log(field.ObjectNote);
                summary["object_note"]=field.ObjectNote;
                summary["fits_object"]=s.Image.Card("OBJECT");
            }
            bool propagated = autoTarget != null, overlap = false;
            if (!guidesUpdated && field != null && field.Target >= 0)
            {
                var c = new[]
                {
                    field.XY[field.Target * 2],
                    field.XY[field.Target * 2 + 1]
                };
                if (q["target_pixel"] == null)
                {
                    autoTarget = c;
                    summary["target_identified_window"] = number;
                    summary["trajectory_target_px"] = c;
                    if (field.Plate != null)
                        summary["target_j2000_deg"] = field.Plate.World(c[0], c[1]);
                }

                overlap = stack.SetTarget(c, s);
                if (overlap)
                {
                    s = stack.Retrack(s);
                    field = Locate(s, c);
                    if(!confirmed) confirmed=ConfirmPlate(s,field);
                    propagated = q["target_pixel"] == null;
                }

                guidesUpdated = true;
            }

            if (propagated && field != null)
                field.Method = "trajectory_propagated";
            if (!confirmed && active == null && q["target_pixel"] == null && (field == null || field.NeedsMoreStars))
            {
                if (!stack.RecoveringPlate)
                    Log("尚未获得可靠星场匹配，继续配准叠加；只累计已对齐帧的曝光，最多 120 秒。");
                stack.ProbeForPlate = stack.RecoveringPlate = stack.LimitPlateExposure = true;
                summary["plate_recovery_status"] = "accumulating";
                summary["plate_recovery_exposure_s"] = s.Exposure;
            }
            if (!overlap)
                Observe(s, field);
            if (field != null && field.Target >= 0 && (active == null || (differential == 0 && field.Comparisons.Length > 0 && field.Baselines[0] > 0)))
            {
                active = field;
                basis = number;
            }
            if (active == null) progress.Explain(RunProgress.Unlocated(field, s));

            if (active != null && pending.Fetch("SELECT 1 FROM early LIMIT 1").Count > 0)
                Backfill(overlap);
            else if (active == null && q["target_pixel"] == null)
            {
                foreach (var e in s.Rows)
                    pending.Run("INSERT INTO early VALUES(?,?,?,?,?,?,?,?,?)", number, e.Mid, e.Path, e.Seconds, e.Align.X, e.Align.Y, e.Align.Status, e.Align.Score,e.Clock);
            }

            var facts = Facts(s, field);
            if (overlap)
                facts["product_scope"] = "retracked_batch";
            bool resolved = field != null && field.Plate != null;
            facts["source_extraction"] = field != null && field.FaintExtraction ? "faint" : "standard";
            if(resolved && field.Plate.PatternVerified) facts["pattern_search_radius_deg"]=field.Plate.SearchRadius;
            if (!resolved && field != null && !field.NeedsMoreStars && field.Note.Length > 0)
            {
                object last;
                if (!summary.TryGetValue("astrometry_note",out last) || !Equals(last,field.Note)) Log(field.Note);
                summary["astrometry_note"] = field.Note;
            }
            if (resolved) summary.Remove("astrometry_note");
            Products.Json(Name(number, ".json"), facts);
            using (var writer = new StreamWriter(curve, true, Products.Utf8))
                WriteRows(number, s.Rows, writer);
            using (var writer = new StreamWriter(stackCsv, true, Products.Utf8))
                writer.WriteLine(StackRow(number, s, facts));
            frames += s.Rows.Count;
            aligned += s.Rows.Count(v => v.Align.Good);
            if (resolved)
                solved++;
            if (resolved || active != null) SendCurve(number == 1 || solved == 1);
            lastProduct = s;
            lastFacts = facts;
            lastField = field;
            summary["latest_astrometry"] = facts["astrometry"];
            summary["last_frame_utc"] = FieldImage.Utc(s.Rows.Last().Mid);
            summary["latest_group"] = s.Group;
            summary["stacked_frames"] = s.Accepted;
            summary["stack_span_seconds"] = Math.Round(s.End - s.Start, 6);
            summary["stack_exposure_seconds"] = Math.Round(s.Exposure, 6);
            State("running");
            if (preview != null)
                Offer(s, field);
            Log("更新 " + number + "：已配准 " + s.Accepted + "/" + s.Count + " 帧，匹配 " + facts["matches"] + " 颗星。");
        }
    }
}
