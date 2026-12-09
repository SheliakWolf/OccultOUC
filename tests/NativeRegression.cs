using System;
using System.IO;
using System.Text;
using System.Linq;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Drawing;
using System.Reflection;
using System.Windows.Forms;

namespace OccultOUC
{
    internal static class NativeRegression
    {
        static readonly JavaScriptSerializer Json = new JavaScriptSerializer
        {
            MaxJsonLength = int.MaxValue
        };
        static string root, work;
        static int checks;
        static void Assert(bool ok, string message)
        {
            if (!ok)
                throw new Exception(message);
            checks++;
        }

        static void Close(double a, double b, double tol, string msg)
        {
            Assert(Math.Abs(a - b) <= tol, msg + " (" + a + " / " + b + ")");
        }

        static Dictionary<string, object> Result(string dir)
        {
            for (int attempt = 0;; attempt++)
                try
                {
                    using (var input = new FileStream(Path.Combine(dir, "result.json"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var reader = new StreamReader(input))
                        return Json.Deserialize<Dictionary<string, object>>(reader.ReadToEnd());
                }
                catch (IOException)
                {
                    if (attempt >= 10)
                        throw;
                    Thread.Sleep(10);
                }
        }

        static string Dir(string name)
        {
            string p = Path.Combine(work, name);
            Directory.CreateDirectory(p);
            return p;
        }

        static string Run(string input, string output, string options, bool expectExposureLimit = false)
        {
            var si = new ProcessStartInfo(Path.Combine(root, "OccultOUC.exe"), Quote(input) + " " + Quote(output) + " " + options)
            {
                UseShellExecute = false,
                CreateNoWindow = true
            };
            si.EnvironmentVariables["PATH"] = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32");
            using (var p = Process.Start(si))
            {
                if (!p.WaitForExit(240000))
                {
                    p.Kill();
                    throw new TimeoutException(options);
                }

                if (expectExposureLimit)
                    Assert(p.ExitCode != 0 && File.ReadAllText(Path.Combine(output, "run-error.txt")).Contains("补叠上限"), "expected exposure limit");
                else if (p.ExitCode != 0)
                    throw new Exception(File.ReadAllText(Path.Combine(output, "run-error.txt")));
            }

            return Directory.GetDirectories(output).Single(p => !p.EndsWith(".partial"));
        }

        static string Quote(string p)
        {
            return "\"" + Path.GetFullPath(p) + "\"";
        }

        static double[] sites =
        {
            30,
            32,
            64,
            52,
            40,
            75,
            76,
            27,
            24,
            66
        };
        static FieldImage Make(int index, double dx = 0, double dy = 0, double target = 200, int stars = 5)
        {
            var f = new FieldImage
            {
                Width = 100,
                Height = 100,
                Pixels = new float[10000],
                Midpoint = 1780000000 + index * .025,
                Clock = "DATE-AVG"
            };
            f.Cards["EXPTIME"] = "0.02";
            f.Cards["BITPIX"] = "-32";
            var rng = new Random(index + 472);
            for (int y = 0; y < 100; y++)
                for (int x = 0; x < 100; x++)
                {
                    double v = 400 + 4 * (rng.NextDouble() - .5);
                    for (int j = 0; j < stars; j++)
                    {
                        double xx = x - sites[2 * j] - dx, yy = y - sites[2 * j + 1] - dy;
                        v += (j == 0 ? target : 190 - j * 18) * Math.Exp(-(xx * xx + yy * yy) / 4);
                    }

                    f.Pixels[y * 100 + x] = (float)v;
                }

            return f;
        }

        static byte[] Header(IEnumerable<KeyValuePair<string, string>> cards)
        {
            var s = string.Concat(cards.Select(k => (k.Key.PadRight(8) + "= " + k.Value.PadLeft(20)).PadRight(80))) + "END".PadRight(80);
            return Encoding.ASCII.GetBytes(s.PadRight(((s.Length + 2879) / 2880) * 2880));
        }

        static void Write(string path, FieldImage f)
        {
            var h = new Dictionary<string, string>(f.Cards)
            {
                {
                    "SIMPLE",
                    "T"
                },
                {
                    "NAXIS",
                    "2"
                },
                {
                    "NAXIS1",
                    f.Width.ToString()
                },
                {
                    "NAXIS2",
                    f.Height.ToString()
                },
                {
                    "DATE-AVG",
                    "'" + FieldImage.Utc(f.Midpoint) + "'"
                }
            };
            using (var s = File.Create(path))
            {
                var b = Header(h);
                s.Write(b, 0, b.Length);
                b = new byte[f.Pixels.Length * 4];
                Buffer.BlockCopy(f.Pixels, 0, b, 0, b.Length);
                for (int i = 0; i < b.Length; i += 4)
                    Array.Reverse(b, i, 4);
                s.Write(b, 0, b.Length);
                int pad = (2880 - b.Length % 2880) % 2880;
                s.Write(new byte[pad], 0, pad);
            }
        }

        static Dictionary<string, object> Args(string input, string dest)
        {
            return new Dictionary<string, object>
            {
                {
                    "source",
                    input
                },
                {
                    "dest",
                    dest
                },
                {
                    "q",
                    ""
                },
                {
                    "r",
                    4.0
                },
                {
                    "live",
                    true
                },
                {
                    "replay",
                    true
                },
                {
                    "make_report",
                    false
                },
                {
                    "save_view",
                    true
                },
                {
                    "reference_path",
                    null
                },
                {
                    "target_pixel",
                    new[]
                    {
                        30.0,
                        32.0
                    }
                },
                {
                    "guide_pixel",
                    null
                },
                {
                    "max_exposure",
                    null
                },
                {
                    "gain",
                    null
                },
                {
                    "ra",
                    null
                },
                {
                    "dec",
                    null
                },
                {
                    "scale",
                    null
                },
                {
                    "stack_seconds",
                    0.0
                },
                {
                    "update_seconds",
                    .15
                },
                {
                    "idle_stop",
                    null
                }
            };
        }

        static void TrackerAndStack()
        {
            string dir = Dir("generated");
            var anchor = Make(0);
            var t = new Tracker(anchor, sites, new[] { 30.0, 32.0 });
            var shifted = Make(1, 1.25, -.75, 0);
            var align = t.Track(shifted);
            Assert(align.Good, "guide lock while target is extinguished");
            Close(align.X, 1.25, .3, "guide dx");
            Close(align.Y, -.75, .3, "guide dy");
            Alignment slew = null;
            for (int i = 0; i < 12 && (slew == null || !slew.Good); i++)
                slew = t.Track(Make(2 + i, 16, -8, 0));
            Assert(slew.Good, "reacquire shifted field");
            Close(slew.X, 16, .7, "global x");
            for (int i = 0; i < 8; i++)
                Assert(!t.Track(Make(40 + i, 0, 0, 200, 1)).Good, "target cannot be sole evidence for lock");
            var rows = new List<Exposure>();
            var args = Args(dir, Dir("generated-results"));
            for (int i = 0; i < 36; i++)
            {
                var f = Make(i, .3 * Math.Sin(i * .1), .3 * Math.Cos(i * .1), i >= 10 && i < 15 ? 0 : 200);
                string p = Path.Combine(dir, i.ToString("D4") + ".fits");
                Write(p, f);
                rows.Add(new Exposure(p, f));
            }

            using (var stack = new RollingStack(args))
            {
                foreach (var row in rows.Take(8))
                {
                    var f = row.Read();
                    stack.Add(row, f);
                }

                var s = stack.Flush();
                Assert(s.Accepted == 8 && s.Coverage.Max() == 8, "coverage and accumulation");
                Assert(stack.Lock(s), "sliding locks");
                var old = (float[])s.Image.Pixels.Clone();
                foreach (var row in rows.Skip(8))
                {
                    stack.Add(row, row.Read());
                }

                var tail = stack.Flush();
                Assert(tail.Accepted <= 9 && tail.Accepted >= 7, "rolling count");
                Assert(s.Image.Pixels.SequenceEqual(old), "independent snapshot");
                var direct = new Accumulator(1);
                foreach (var row in rows.Where(v => v.Start >= tail.End - tail.Rolling - 5e-7))
                    direct.Update(row, row.Read(), true);
                var reference = direct.Finish(anchor, 0);
                Assert(tail.Coverage.Small.SequenceEqual(reference.Coverage.Small), "evicted coverage exact");
                Close(tail.Image.Pixels.Zip(reference.Image.Pixels, (x, y) => Math.Abs(x - y)).Max(), 0, 1e-4, "evicted pixels");
            }

            var output = Run(dir, (string)args["dest"], "--replay --target-pixel 30 32 --update-seconds 0.15 --save-view");
            var summary = Result(output);
            Assert((int)summary["frames"] == rows.Count && (int)summary["target_measurements"] == rows.Count, "pixel-only sequence");
            var curve = File.ReadAllLines(Path.Combine(output, "lightcurve.csv")).Skip(1).Select(l => l.Split(',')).ToArray();
            Assert(Stats.Median(curve.Skip(10).Take(5).Select(a => double.Parse(a[8], FieldImage.Inv))) < .2 * Stats.Median(curve.Take(9).Select(a => double.Parse(a[8], FieldImage.Inv))), "raw dip survives detection stack");
            Assert(File.Exists(Path.Combine(output, "live-view.png")) && File.Exists(Path.Combine(output, (string)summary["last_archived_image"])), "saved image and coverage FITS");
            var finite = Run(dir, Dir("finite"), "--replay --target-pixel 30 32 --stack-seconds 0.14 --update-seconds 0.06");
            Assert(File.ReadAllLines(Path.Combine(finite, "stacks.csv")).Skip(1).All(l => double.Parse(l.Split(',')[3], FieldImage.Inv) <= .140001), "finite shutter groups");
            using (var s = new RollingStack(args))
            {
                foreach (var row in rows.Take(6))
                    s.Add(row, row.Read());
                var snapshot = s.Flush();
                s.Lock(snapshot);
                string p = rows[0].Path;
                var bytes = File.ReadAllBytes(p);
                File.SetLastWriteTimeUtc(p, DateTime.UtcNow.AddMinutes(-1));
                bool rejected = false;
                try
                {
                    s.Add(rows[6], rows[6].Read());
                }
                catch (IOException)
                {
                    rejected = true;
                }

                Assert(rejected, "changed original cannot be evicted");
                File.WriteAllBytes(p, bytes);
            }

            var large = new Accumulator(1);
            var r0 = new Exposure(rows[0].Path, anchor)
            {
                Align = new Alignment
                {
                    Status = "GUIDES"
                }
            };
            large.Update(r0, anchor, true);
            large.Accepted = large.Count = int.MaxValue;
            large.Update(r0, anchor, true);
            var promoted = large.Finish(anchor, 0);
            Assert(promoted.Coverage.Large != null && promoted.Count == (long)int.MaxValue + 1, "64-bit coverage promotion");
        }

        static void Scanning()
        {
            string dir = Dir("writing");
            var a = Make(0);
            var b = Make(1);
            string old = Path.Combine(dir, "z.fits"), newer = Path.Combine(dir, "a.fits");
            Write(old, a);
            byte[] raw = File.ReadAllBytes(old);
            File.WriteAllBytes(old, raw.Take(2950).ToArray());
            Write(newer, b);
            var seen = new List<string>();
            var log = new List<string>();
            using (var stop = new CancellationTokenSource())
            {
                var started = new ManualResetEventSlim();
                var states = new List<string>();
                var queueProgress = new RunProgress(msg => states.Add(msg.diagnosis));
                var monitor = Task.Run(() => ExposureScan.Run(dir, false, null, stop.Token, (r, f) =>
                {
                    Assert(r.ReadableTicks>0 && r.ReadableTicks<=Stopwatch.GetTimestamp(),"readiness timestamp precedes dispatch");
                    lock (seen)
                        seen.Add(Path.GetFileName(r.Path));
                }, () => started.Set(), s =>
                {
                    lock (log)
                        log.Add(s);
                },null,queueProgress));
                Assert(started.Wait(4000), "watcher startup");
                Thread.Sleep(400);
                using (var writer = new FileStream(old, FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
                {
                    writer.SetLength(raw.Length);
                    Thread.Sleep(400);
                    lock (seen)
                        Assert(seen.Count == 0, "incomplete/preallocated older exposure held");
                    writer.Position = 0;
                    writer.Write(raw, 0, raw.Length);
                }

                Assert(SpinWait.SpinUntil(() =>
                {
                    lock (seen)
                        return seen.Count == 2;
                }, 5000), "closed files delivered");
                Write(Path.Combine(dir, "duplicate.fit"), b);
                var early = Make(0);
                early.Midpoint -= 1;
                Write(Path.Combine(dir, "late.fts"), early);
                Assert(SpinWait.SpinUntil(() =>
                {
                    lock (log)
                        return log.Any(s => s.Contains("晚到")) && log.Any(s => s.Contains("重复"));
                }, 5000), "late and duplicate rejected");
                Write(Path.Combine(dir, "final.fits"), Make(2));
                File.WriteAllBytes(Path.Combine(dir,"incomplete.fits"),raw.Take(2950).ToArray());
                stop.Cancel();
                Assert(monitor.Wait(3000), "scanner cancels");
                Assert(states.Any(s=>s.Contains("相机写入") && s.Contains("完整待处理")),
                    "watcher reports an incomplete older file alongside a complete queued file");
                Assert(seen.SequenceEqual(new[] { "z.fits", "a.fits", "final.fits" }), "stop drains the last complete exposure and skips partial writes");
            }

            var task = Task.Run(() => Run(Dir("empty"), Dir("empty-result"), "--live --idle-stop 0.3 --save-view"));
            Assert(task.Wait(5000) && (int)Result(task.Result)["frames"] == 0, "empty directory idle completion");
        }

        static void Scientific()
        {
            string sample = Directory.GetFiles(Path.Combine(root, "sample"), "*.fits").First();
            string output = Run(sample, Dir("single"), "--object 468861 --radius 6 --report");
            var single = Result(output);
            Assert((int)single["stars"] == 16 && (int)single["matches"] == 14, "single-frame APASS field");
            Close(Convert.ToDouble(single["rms"]), .43148518365, 1e-7, "single WCS RMS");
            var original = FieldImage.Read(sample);
            double[] xy = original.Sources();
            var oneFrame = Args(sample,Dir("single-chart"));
            oneFrame["live"]=false; oneFrame["replay"]=false; oneFrame["save_view"]=false;
            oneFrame["target_pixel"]=new[]{xy[2],xy[3]}; oneFrame["r"]=6.0;
            var singleEvents=new List<EngineEvent>();
            new EngineSession().Run(Path.Combine(root,"OccultOUC.exe"),oneFrame,singleEvents.Add,true);
            var point=singleEvents.Single(e=>e.kind=="curve").light.Single();
            string[] aperture=File.ReadLines(Path.Combine(output,"apertures.csv")).Skip(1).Select(line=>line.Split(',')).Single(c=>c[2]=="2");
            Close(point.Raw/point.Noise,double.Parse(aperture[7],FieldImage.Inv),.006,"single-frame target S/N agrees with aperture photometry");
            var plate = PlateSolution.Fit(original, xy, Path.Combine(root, "data"), null, null, null);
            var site = plate.World(120, 95);
            var px = plate.Pixel(site[0], site[1]);
            Close(px[0], 120, 1e-7, "inverse WCS x");
            Close(px[1], 95, 1e-7, "inverse WCS y");
            var incomplete = original.WithPixels(original.Pixels);
            foreach (string key in new[] { "RA", "DEC", "OBJCTRA", "OBJCTDEC", "CTYPE1", "FOCALLEN", "CDELT1", "CD1_1" }) incomplete.Cards.Remove(key);
            var recovered = PlateSolution.Fit(incomplete,xy,Path.Combine(root,"data"),null,null,null);
            Assert(recovered.SeedOrigin == "MPCORB_EPHEMERIS" && recovered.InferredScale && recovered.Match.Count(i=>i>=0)>=7,
                "known asteroid supplies a search center when both pointing and scale are absent");
            Close(recovered.Scale,plate.Scale,.005,"scale recovered independently of telescope metadata");
            foreach (var corner in new[] { new[] {0.0,0.0}, new[] {original.Width-1.0,original.Height-1.0} })
            {
                var world = plate.World(corner[0],corner[1]);
                var pixel = recovered.Pixel(world[0],world[1]);
                Assert(Stats.Dist(pixel[0]-corner[0],pixel[1]-corner[1])<1, "orbit-seeded solution agrees with conventional WCS");
            }
            incomplete.Cards.Remove("OBJECT");
            var explicitTarget = PlateSolution.Fit(incomplete,xy,Path.Combine(root,"data"),null,null,plate.Scale,"468861");
            Assert(explicitTarget.SeedOrigin == "MPCORB_EPHEMERIS" && !explicitTarget.InferredScale, "explicit object and scale honored");
            bool missing = false;
            try { PlateSolution.Fit(incomplete,xy,Path.Combine(root,"data"),null,null,null); }
            catch (InvalidDataException e) { missing=e.Message.Contains("指向"); }
            Assert(missing,"missing pointing and target produce an actionable error");
            var hinted = original.WithPixels(null);
            hinted.Cards["CTYPE1"]="RA---TAN"; hinted.Cards["CTYPE2"]="DEC--TAN";
            var middle=plate.World(plate.Cx,plate.Cy);
            hinted.Cards["CRVAL1"]=middle[0].ToString("R",FieldImage.Inv);
            hinted.Cards["CRVAL2"]=middle[1].ToString("R",FieldImage.Inv);
            incomplete.UseSequenceWcs(hinted);
            var borrowed=PlateSolution.Fit(incomplete,xy,Path.Combine(root,"data"),null,null,null);
            Assert(borrowed.SeedOrigin=="SEQUENCE_FRAME_WCS" && borrowed.Match.Count(i=>i>=0)>=7, "reuse a compatible WCS even without an object or focal length");
            Close(borrowed.Scale,plate.Scale,.005,"validate transferred pointing against reference pixels");
            var conflict=original.WithPixels(null);
            conflict.FileName="468861_00021 17_17_26Z.fits";
            conflict.Cards["OBJECT"]="44323";
            string note;
            Assert(OrbitCatalog.ResolveTarget(Path.Combine(root,"data"),conflict,plate,"",out note)=="468861" &&
                note.Contains("44323") && note.Contains("468861"),"verified field resolves conflicting capture prefix");
            Assert(OrbitCatalog.ResolveTarget(Path.Combine(root,"data"),conflict,plate,"44323",out note)=="44323","explicit object retains priority");
            Assert(OrbitCatalog.ResolveTarget(Path.Combine(root,"data"),conflict,null,"",out note)=="44323","filename alone cannot override OBJECT");
            Assert(OrbitCatalog.ResolveTarget(Path.Combine(root,"data"),conflict,plate,"*",out note)=="*","all-object request retains priority");
            var offField=new PlateSolution {Ra=120,Dec=-65,Cx=plate.Cx,Cy=plate.Cy};
            offField.Mat[0]=offField.Mat[3]=.8;
            Assert(OrbitCatalog.ResolveTarget(Path.Combine(root,"data"),conflict,offField,"",out note)==null &&
                note.Contains("填写"),"neither candidate on detector requires an explicit choice");
            Assert(File.Exists(Path.Combine(output, "annotated.png")) && File.Exists(Path.Combine(output, "report.html")), "report and images");
        }

        static void HeaderScaleRecovery()
        {
            var frame=FieldImage.Read(Directory.GetFiles(Path.Combine(root,"sample"),"*.fits").First());
            var xy=frame.Sources();string data=Path.Combine(root,"data");
            var truth=PlateSolution.Fit(frame,xy,data,null,null,null);
            foreach(double factor in new[]{.65,1.5}) {
                var bad=frame.WithPixels(null);
                foreach(string key in bad.Cards.Keys.Where(k=>k.StartsWith("CTYPE")||k.StartsWith("CRVAL")||k.StartsWith("CD")||k.StartsWith("CDELT")).ToArray())bad.Cards.Remove(key);
                bad.Cards["XPIXSZ"]="5.8";
                double nominal=truth.Scale*factor;
                bad.Cards["FOCALLEN"]=(206.264806*5.8/nominal).ToString("R",FieldImage.Inv);
                var recovered=PlateSolution.Fit(bad,xy,data,truth.Ra,truth.Dec,null,null,null,false);
                Console.WriteLine("Header scale recovery factor {0}: {1} matches, scale {2:F6}",factor,recovered.Match.Count(i=>i>=0),recovered.Scale);
                Assert(recovered.PatternVerified&&recovered.InferredScale&&recovered.HeaderScaleHint.HasValue&&recovered.ScaleNote.Length>0,
                    "incorrect optical scale is independently re-estimated, factor "+factor);
                Close(recovered.Scale,truth.Scale,.002,"recovered scale agrees with calibrated reference");
                var sky=truth.World(truth.Cx,truth.Cy);var pixel=recovered.Pixel(sky[0],sky[1]);
                Assert(Stats.Dist(pixel[0]-truth.Cx,pixel[1]-truth.Cy)<.25,"recovered field agrees with calibrated reference");
                bool rejected=false;
                try {PlateSolution.Fit(bad,xy,data,truth.Ra,truth.Dec,nominal,null,null,false);}catch(PlateEvidenceException){rejected=true;}
                Assert(rejected,"explicit scale remains a constraint");
                rejected=false;
                try {PlateSolution.Fit(bad,xy.Take(8).ToArray(),data,truth.Ra,truth.Dec,null,null,null,false);}catch(PlateEvidenceException){rejected=true;}
                Assert(rejected,"scale recovery still rejects four stars");
            }
        }

        static void GuidedFiveStars()
        {
            var xy=new double[]{36,40,318,54,257,232,54,181,172,108,130,32,110,67};
            const int w=360,h=270;
            const double scale=.92,ra=37,dec=47;
            var catalog=new List<double>();
            var seeds=new double[xy.Length];
            for(int i=0;i<xy.Length/2;i++) {
                double u=(xy[2*i]-(w-1)*.5)*scale,v=(xy[2*i+1]-(h-1)*.5)*scale;
                seeds[2*i]=u+4.1;seeds[2*i+1]=v-.7;
                if(i<5) {
                    var sky=PlateSolution.Sky(u,v,ra,dec);
                    catalog.AddRange(new[]{sky[0],sky[1],15.0+i*.2});
                }
            }
            int[] ids=new int[xy.Length/2];double rms;double[] mat=new double[6];
            int status=Kernels.refine_frame_wcs(xy,ids.Length,catalog.ToArray(),5,w,h,ra,dec,scale,seeds,mat,ids,out rms);
            Assert(status==0 && ids.Count(i=>i>=0)==5 && ids.Take(5).Distinct().Count()==5 && rms<.001,"five independent stars recover a slightly biased WCS");
            seeds[8]+=25;
            Assert(Kernels.refine_frame_wcs(xy,ids.Length,catalog.ToArray(),5,w,h,ra,dec,scale,seeds,mat,ids,out rms)>0,
                "four WCS-supported matches cannot verify a plate");
            var grid=Make(0);var raw=grid.WithPixels(null);
            raw.Cards["CTYPE1"]="RA---TAN-SIP";raw.Cards["CTYPE2"]="DEC--TAN-SIP";
            raw.Cards["CRVAL1"]="37";raw.Cards["CRVAL2"]="47";raw.Cards["CRPIX1"]="52";raw.Cards["CRPIX2"]="49";
            raw.Cards["CD1_1"]="-.00025";raw.Cards["CD2_2"]=".00025";
            raw.Cards["XPIXSZ"]="5.8";raw.Cards["FOCALLEN"]="1645";
            grid.UseSequenceWcs(raw,1.5,-2.5);
            Close(grid.SequenceWcs.Number("CRPIX1"),50.5,1e-8,"registered WCS X on stack grid");
            Close(grid.SequenceWcs.Number("CRPIX2"),51.5,1e-8,"registered WCS Y on stack grid");
            Close(raw.Number("CRPIX1"),52,1e-8,"original header remains immutable");
            Close(PlateSolution.HeaderScale(raw),.90,1e-8,"CD scale takes precedence over nominal focal length");
        }

        static void ExposureTimes()
        {
            string path = Path.Combine(Dir("exposure-times"), "header.fits");
            var cards = new Dictionary<string,string> {
                {"SIMPLE","T"}, {"BITPIX","8"}, {"NAXIS","2"}, {"NAXIS1","1"}, {"NAXIS2","1"},
                {"EXPTIME","0.025"}, {"DATE-AVG","'2026-11-11T12:00:05.000Z'"},
                {"GPS_ST","'2026-11-11T23:59:59.9900009Z'"}, {"GPS_ET","'2026-11-12T00:00:00.0150013Z'"},
                {"DATE-END","'2026-11-12T00:00:20Z'"}
            };
            Action<string,string> check = (expected,source) => {
                using (var file=File.Create(path)) {
                    byte[] header=Header(cards);
                    file.Write(header,0,header.Length);
                    file.WriteByte(0);
                }
                var f=FieldImage.Read(path,true);
                Assert(FieldImage.Utc(f.Midpoint)==expected && f.Clock==source,
                    source+" UTC: "+FieldImage.Utc(f.Midpoint)+" via "+f.Clock);
            };
            check("2026-11-12T00:00:00.002501Z","GPS shutter midpoint");
            cards.Remove("GPS_ET");
            cards["GPS_EXPU"]="24998";
            check("2026-11-12T00:00:00.002499Z","GPS_ST + exposure/2");
            cards["GPS_ET"]="'2026-11-12T00:00:00.0150013Z'"; cards["GPS_ST"]="'bad'";
            check("2026-11-12T00:00:00.002502Z","GPS_ET - exposure/2");
            cards["GPS_ST"]=cards["GPS_ET"]="'2026-11-12T00:00:00.0000000Z'";
            cards["DATE-AVG"]="'2026-11-12T00:00:00.0540419' / GPS:Mid Exposure";
            check("2026-11-12T00:00:00.054041Z","GPS DATE-AVG");
            cards["GPS_ST"]="'2026-11-11T23:59:59Z'";
            check("2026-11-12T00:00:00.054041Z","GPS DATE-AVG");
            cards["DATE-AVG"]="'2026-11-12T00:00:01Z' / System Clock";
            cards["DATE-OBS"]="'2026-11-12T00:00:00.100Z' / GPS:Start Exposure";
            cards["DATE-OB2"]="'2026-11-12T00:00:00.125Z' / GPS:End Exposure";
            check("2026-11-12T00:00:00.112500Z","GPS DATE-OBS/DATE-OB2 midpoint");
            cards["GPSSTAT"]="'Unlocked'";
            check("2026-11-12T00:00:01.000000Z","DATE-AVG (GPS unverified)");
            cards.Remove("GPSSTAT"); cards.Remove("DATE-OBS"); cards.Remove("DATE-OB2");
            cards["GPS_ST"]="'2026-11-12T00:00:01Z'";
            check("2026-11-12T00:00:01.000000Z","DATE-AVG");
            cards["DATE-AVG"]="'invalid'"; cards["JD_UTC"]="2451545.0";
            check("2000-01-01T12:00:00.000000Z","JD_UTC");
            cards["JD_UTC"]="NaN"; cards["DATE-OBS"]="'2026-11-12T00:00:00Z'";
            check("2026-11-12T00:00:00.012500Z","DATE-OBS + EXPTIME/2");
        }

        static void FitsAndNoise()
        {
            string dir = Dir("formats");
            foreach (int bits in new[]
            {
                8,
                16,
                32,
                64,
                -32,
                -64
            }

            )
            {
                var cards = new Dictionary<string, string>
                {
                    {
                        "SIMPLE",
                        "T"
                    },
                    {
                        "BITPIX",
                        bits.ToString()
                    },
                    {
                        "NAXIS",
                        "2"
                    },
                    {
                        "NAXIS1",
                        "3"
                    },
                    {
                        "NAXIS2",
                        "1"
                    },
                    {
                        "BSCALE",
                        "2.5D-1"
                    },
                    {
                        "BZERO",
                        "1.5"
                    },
                    {
                        "EXPTIME",
                        "0.02"
                    },
                    {
                        "DATE-AVG",
                        "'2026-11-09T11:51:34.9995955Z'"
                    },
                    {
                        "OBJECT",
                        "'O''Brien / A'"
                    }
                };
                string path = Path.Combine(dir, bits + ".fits");
                using (var f = File.Create(path))
                {
                    var hdr = Header(cards);
                    f.Write(hdr, 0, hdr.Length);
                    for (int j = 0; j < 3; j++)
                    {
                        byte[] raw = bits == 8 ? new[]
                        {
                            (byte)j
                        }

                        : bits == 16 ? BitConverter.GetBytes((short)j) : bits == 32 ? BitConverter.GetBytes(j) : bits == 64 ? BitConverter.GetBytes((long)j) : bits == -32 ? BitConverter.GetBytes((float)j) : BitConverter.GetBytes((double)j);
                        Array.Reverse(raw);
                        f.Write(raw, 0, raw.Length);
                    }
                }

                var frame = FieldImage.Read(path);
                Assert(frame.Pixels.SequenceEqual(new[] { 1.5f, 1.75f, 2f }), "scaled FITS " + bits);
                Assert(frame.Card("OBJECT") == "O'Brien / A" && FieldImage.Utc(frame.Midpoint) == "2026-11-09T11:51:34.999595Z", "FITS strings and timestamps " + bits);
                using (var f = File.OpenWrite(path))
                    f.SetLength(2881);
                bool rejected = false;
                try
                {
                    FieldImage.Read(path);
                }
                catch (InvalidDataException)
                {
                    rejected = true;
                }

                Assert(rejected, "truncated image " + bits);
            }

            var image = Make(11);
            var positions = new[]
            {
                30.0,
                32,
                64,
                52,
                1,
                1,
                25,
                26
            };
            var skyOnly = new Apertures(image, positions, 4, null);
            var withGain = new Apertures(image, positions, 4, 2);
            Close(withGain.Error[0] * withGain.Error[0] - skyOnly.Error[0] * skyOnly.Error[0], Math.Max(0, skyOnly.Flux[0]) / 2, .000001, "source photon noise variance");
            Assert(withGain.Flags[2] == 4, "edge aperture");
            image.Cards["GPS_SEQ"] = "1";
            image.Cards["SATURATE"] = "510";
            var flags = new Apertures(image, positions, 4, null);
            Assert(flags.Flags[1] == 2 && flags.Flags[3] == 3, "saturated core and timestamp mask");
            var weak = new Tracker(image, sites, new[] { 30.0, 32 });
            var blank = Make(100, 0, 0, 0, 0);
            blank.Pixels[4040] = 9000;
            Assert(!weak.Track(blank).Good, "hot pixel cannot lock field");
            var missing = new SequenceField
            {
                XY = new[]
                {
                    30.0,
                    32,
                    64,
                    52
                },
                Target = 0
            };
            missing.Sites = missing.XY;
            missing.Baselines = new[]
            {
                double.NaN,
                2000.0
            };
            var r = new Exposure("test", image)
            {
                Align = new Alignment
                {
                    Status = "GUIDES"
                }
            };
            var science = Make(71);
            missing.Measure(science, r.Align, 4, null, r);
            Assert(r.Quality == "NO_TARGET_BASELINE" && Stats.Finite(r.Flux) && !Stats.Finite(r.Relative), "dark baseline preserves raw flux");
            missing.Baselines[0] = 2000;
            missing.Measure(science, r.Align, 4, null, r);
            Assert(r.Quality == "ONE_COMPARISON" && Stats.Finite(r.Relative), "one independent comparison");
            var coverage = new Coverage(10000, false);
            for (int i = 0; i < coverage.Length; i++)
                coverage.Small[i] = 4;
            coverage.Small[64 + 52 * 100] = 1;
            Assert(!SequenceField.Supported(64, 52, coverage, 100, 100, 3.6, 3), "coverage seam masks aperture");
            var small = new FieldImage
            {
                Width = 4,
                Height = 3,
                Pixels = Enumerable.Repeat(1f, 12).ToArray()
            };
            var cov = new Coverage(12, false);
            for (int i = 1; i < 12; i++)
                cov.Small[i] = 2;
            var snap = new StackImage
            {
                Image = small,
                Coverage = cov,
                Accepted = 2,
                Exposure = .04,
                Start = 0,
                End = .1,
                Mid = .05
            };
            string output = Path.Combine(dir, "coverage.fits");
            StackImage.Fits(output, snap, null);
            byte[] bytes = File.ReadAllBytes(output);
            Assert(bytes.Length == 4 * 2880 && bytes[2880] == 0x7f && bytes[2881] == 0xc0 && Encoding.ASCII.GetString(bytes, 5760, 2880).Contains("'COVERAGE'"), "FITS primary mask and named extension");
            Assert(bytes[8640 + 7] == 2, "big-endian per-pixel contributors");
        }

        static void SparseReference()
        {
            var exemplar=FieldImage.Read(Directory.GetFiles(Path.Combine(root,"sample"),"*.fits").First());
            var stars=exemplar.Sources();
            var guides=Stats.Sites(stars,Enumerable.Range(0,stars.Length/2).Where(i=>stars[i*2+1]>40).Take(12));
            string source=Dir("sparse-science"), output=Dir("sparse-output"),reference=Path.Combine(source,"long.fits");
            var rng=new Random(468861);
            Func<int,FieldImage> sky=j=>{
                var f=new FieldImage{Width=exemplar.Width,Height=exemplar.Height,Midpoint=exemplar.Midpoint+j*.025,Pixels=new float[exemplar.Pixels.Length]};
                f.Cards["BITPIX"]="-32";f.Cards["EXPTIME"]=j<0?"2":"0.020";
                foreach(string k in new[]{"RA","DEC","EQUINOX","XPIXSZ","FOCALLEN","GPS_LAT","GPS_LONG"})
                    if(exemplar.Cards.ContainsKey(k))f.Cards[k]=exemplar.Card(k);
                for(int i=0;i<f.Pixels.Length;i++)f.Pixels[i]=(float)(400+(j<0?5:8)*Math.Sqrt(-2*Math.Log(1-rng.NextDouble()))*Math.Cos(2*Math.PI*rng.NextDouble()));
                return f;
            };
            Action<FieldImage,double,double,double> add=(f,x,y,peak)=>{
                for(int iy=Math.Max(0,(int)y-7);iy<Math.Min(f.Height,(int)y+8);iy++)
                for(int ix=Math.Max(0,(int)x-7);ix<Math.Min(f.Width,(int)x+8);ix++)
                    f.Pixels[iy*f.Width+ix]+=(float)(peak*Math.Exp(-((ix-x)*(ix-x)+(iy-y)*(iy-y))/(2*1.4*1.4)));
            };
            var longFrame=sky(-100);
            for(int i=0;i<guides.Length/2;i++)add(longFrame,guides[i*2],guides[i*2+1],1100/Math.Pow(i+1,.6));
            add(longFrame,226.49,246.62,180);Write(reference,longFrame);
            for(int j=0;j<48;j++){
                var f=sky(j);double x=4+j*.025,y=-3+Math.Sin(j*.2)*.15;
                if(j<32){double[] amplitudes={48,29,12};for(int i=0;i<3;i++)add(f,guides[i*2]+x,guides[i*2+1]+y,amplitudes[i]);
                    if(j<12||j>=20)add(f,226.49+x,246.62+y,20);}
                Write(Path.Combine(source,j.ToString("D3")+".fits"),f);
            }
            string dir=Run(source,output,"--reference "+Quote(reference)+" --target-pixel 226.49 246.62 --object 468861 --max-exposure 0.1");
            var rows=File.ReadAllLines(Path.Combine(dir,"lightcurve.csv")).Skip(1).Select(l=>l.Split(',')).ToArray();
            Assert(rows.Length==48 && rows.Skip(32).All(v=>v[4]=="" && v[11]=="TRACK_LOST"),"blank frames have no target flux");
            var valid=rows.Take(32).Select((v,j)=>new{v,j}).Where(p=>p.v[4]!="").ToArray();
            Assert(valid.Length>=28,"three faint guides recover short exposures");
            var error=valid.Select(p=>Stats.Dist(double.Parse(p.v[9],FieldImage.Inv)-(4+p.j*.025),double.Parse(p.v[10],FieldImage.Inv)-(-3+Math.Sin(p.j*.2)*.15))).OrderBy(v=>v).ToArray();
            Assert(error[(int)(.9*(error.Length-1))]<.8,"sparse 90th-percentile error under 0.8 pixel");
            Func<string[],double> flux=v=>v[4]==""?double.NaN:double.Parse(v[4],FieldImage.Inv);
            Assert(Stats.Median(rows.Skip(12).Take(8).Select(flux))<.35*Stats.Median(rows.Take(12).Select(flux)),"external reference preserves occultation");
        }
        static void KnownEvent(string source)
        {
            string outDir = Run(source, Dir("known-event"), "--object 468861 --report");
            var result = Result(outDir);
            var ev = (Dictionary<string, object>)result["event"];
            Assert((int)result["frames"] == 1801 && (int)result["nstack"] == 32, "known offline reference and frame counts");
            Assert((string)ev["ingress_utc"] == "2026-10-07T17:21:51.150713Z" && (string)ev["egress_utc"] == "2026-10-07T17:21:56.610185Z", "finite-exposure contact times");
            Close(Convert.ToDouble(ev["duration"]), 5.459471464, 1e-6, "occultation duration");
            Assert(File.Exists(Path.Combine(outDir, "lightcurve.png")) && File.ReadAllLines(Path.Combine(outDir, "lightcurve.csv")).Length == 1802, "sequence report and complete light curve");
        }

        public static void Compare(string actual, string golden)
        {
            var a = Result(actual);
            var b = Result(golden);
            foreach (string key in new[]
            {
                "frames",
                "aligned",
                "target_measurements",
                "differential_measurements",
                "solved_windows",
                "backfilled_target_frames",
                "windows",
                "first_sliding_update"
            }

            )
                Assert(Convert.ToInt64(a[key]) == Convert.ToInt64(b[key]), key);
            Close(Convert.ToDouble(a["rolling_seconds"]), Convert.ToDouble(b["rolling_seconds"]), 1e-6, "locked shutter span");
            using (var ca = new StreamReader(Path.Combine(actual, "lightcurve.csv")))
            using (var cb = new StreamReader(Path.Combine(golden, "lightcurve.csv")))
            {
                Assert(ca.ReadLine().Split(',').Take(13).SequenceEqual(cb.ReadLine().Split(',').Take(13)),
                    "original science columns preserved; quality metadata may be appended");
                string l;
                while ((l = ca.ReadLine()) != null)
                {
                    string r = cb.ReadLine();
                    if (r == null)
                        throw new Exception("extra row");
                    var x = l.Split(',');
                    var y = r.Split(',');
                    foreach (int i in new[]
                    {
                        0,
                        1,
                        2,
                        4,
                        11,
                        12
                    }

                    )
                        if (x[i] != y[i])
                            throw new Exception("frame identity or quality: " + x[1] + " " + i);
                    foreach (int i in new[]
                    {
                        3,
                        5,
                        6,
                        7,
                        8,
                        9,
                        10
                    }

                    )
                        if (x[i] != y[i] && (x[i] == "" || y[i] == "" || double.Parse(x[i], FieldImage.Inv) != double.Parse(y[i], FieldImage.Inv)))
                            throw new Exception("photometry mismatch: " + x[1] + " column " + i);
                }

                Assert(cb.ReadLine() == null, "all science rows identical at stored precision");
            }
        }

        static void WeakExposure(string directory, int index, double seconds, bool guides)
        {
            var frame = Make(index, 0, 0, 200, guides ? 2 : 0);
            frame.Midpoint = 1780000000 + index * 300;
            frame.Cards["EXPTIME"] = seconds.ToString("R", FieldImage.Inv);
            Write(Path.Combine(directory, index.ToString("D3") + ".fits"), frame);
        }

        static void ExposureBudget()
        {
            string src = Dir("exact-input");
            WeakExposure(src, 0, 40, true);
            WeakExposure(src, 1, 60, false);
            WeakExposure(src, 2, 40, true);
            WeakExposure(src, 3, 40, true);
            var result = Result(Run(src, Dir("exact-output"), "--replay", true));
            Assert((string)result["state"] == "plate_timeout" && (int)result["aligned"] == 3 && (int)result["frames"] == 4, "only registered frames spend the exposure budget");
            Close(Convert.ToDouble(result["plate_recovery_exposure_s"]), 120, 1e-8, "final solve at exactly 120 s");
            src = Dir("whole-input");
            WeakExposure(src, 0, 55, true);
            WeakExposure(src, 1, 55, true);
            WeakExposure(src, 2, 15, true);
            result = Result(Run(src, Dir("whole-output"), "--replay", true));
            Assert((int)result["frames"] == 2 && Convert.ToDouble(result["plate_recovery_exposure_s"]) == 110, "never include a partial or over-budget exposure");

            src = Dir("boundary-solve-input");
            var sample = FieldImage.Read(Directory.GetFiles(Path.Combine(root, "sample"), "*.fits").First());
            var points = sample.Sources();
            var plate = PlateSolution.Fit(sample, points, Path.Combine(root, "data"), null, null, null);
            var stars = Enumerable.Range(0, plate.Match.Length).Where(i => plate.Match[i] >= 0 &&
                points[i * 2] > 25 && points[i * 2 + 1] > 25 && points[i * 2] < sample.Width - 25 && points[i * 2 + 1] < sample.Height - 25).Take(30).ToArray();
            Assert(stars.Length >= 6, "sample has independent reference stars");
            for (int n = 0; n < 3; n++)
            {
                var f = new FieldImage { Width = sample.Width, Height = sample.Height, Midpoint = sample.Midpoint + n * 65, Pixels = new float[sample.Pixels.Length] };
                var rng = new Random(42 + n);
                for (int j = 0; j < f.Pixels.Length; j++) f.Pixels[j] = 400 + (float)rng.NextDouble() * 4;
                f.Cards["EXPTIME"] = "60";
                f.Cards["BITPIX"] = "-32";
                foreach (int i in stars.Take(n == 0 ? 2 : stars.Length))
                {
                    double x = points[2 * i], y = points[2 * i + 1];
                    for (int yy = (int)y - 8; yy <= (int)y + 8; yy++)
                        for (int xx = (int)x - 8; xx <= (int)x + 8; xx++)
                            f.Pixels[yy * f.Width + xx] += (float)(500 * Math.Exp(-((xx - x) * (xx - x) + (yy - y) * (yy - y)) / 4));
                }
                Write(Path.Combine(src, n + ".fits"), f);
            }
            string pointing = string.Format(FieldImage.Inv, " --ra {0:R} --dec {1:R} --scale {2:R}", plate.Ra, plate.Dec, plate.Scale);
            result = Result(Run(src, Dir("boundary-solve-output"), "--replay" + pointing));
            Assert((string)result["plate_recovery_status"] == "solved" && Convert.ToDouble(result["plate_recovery_exposure_s"]) == 120 &&
                (int)result["frames"] == 3 && Convert.ToDouble(result["stack_exposure_seconds"]) == 180, "solution at exactly 120 s wins; normal stacking continues");
        }

        static void LightDisplay()
        {
            var recent = new RecentLight();
            var history = new LightHistory();
            for (int i=0; i<10000; i++)
            {
                var p = new LightPoint { Mid = 1780000000 + i * .02, Raw = i == 321 ? -23.0 : 120.0, Relative = i == 322 ? double.NaN : 1 };
                recent.Put(p); history.Add(p);
            }
            var points = recent.Snapshot();
            Assert(points.Length == 2048 && points[0].Mid == 1780000000 + 7952 * .02, "bounded recent display");
            points[10].Raw = 20;
            recent.Put(points[10]);
            Assert(recent.Snapshot()[10].Raw == 20 && recent.Snapshot().Length == 2048, "committed measurement replaces provisional chart point");
            Assert(history.Bins.Sum(b => b.Raw.Count) == 10000 && history.Bins.Sum(b => b.Relative.Count) == 9999 &&
                history.Bins.Where(b => b.Raw.Count > 0).Min(b => b.Raw.Min) == -23, "whole-run plot preserves dips, missing values and all exposures");
        }

        static void OfflinePixels()
        {
            // Three image stars and no pointing: astrometry cannot succeed, but an
            // explicit pixel target must still be measured through extinction.
            string input = Dir("offline-pixel-input");
            for (int i=0; i<36; i++)
                Write(Path.Combine(input,i.ToString("D4")+".fits"),
                    Make(i,.3*Math.Sin(i*.1),.3*Math.Cos(i*.1),i>=10 && i<15?0:200,3));
            string output = Run(input,Dir("offline-pixel-output"),"--target-pixel 30 32 --radius 4");
            var result = Result(output);
            Assert(Equals(result["mode"],"offline_pixel") && Equals(result["state"],"completed"),"offline manual directory completes without astrometry");
            Assert((int)result["frames"]==36 && (int)result["target_measurements"]==36,"offline manual mode preserves all frames");
            Assert((int)result["solved_windows"]==0 && Equals(result["latest_astrometry"],"PIXEL_ONLY") && !result.ContainsKey("target_j2000_deg"),"manual target does not fabricate a celestial solution");
            var curve=File.ReadAllLines(Path.Combine(output,"lightcurve.csv")).Skip(1).Select(l=>l.Split(',')).ToArray();
            Assert(curve.Length==36,"offline pixel CSV has one row per exposure");
            Assert(result["aperture_recommendation"]!=null && Convert.ToDouble(result["radius_px"])==4,
                "recommendation persisted without changing the configured science radius");
            double recommended=Convert.ToDouble(result["aperture_recommendation"]);
            string applied=Run(input,Dir("applied-aperture"),"--target-pixel 30 32 --radius "+recommended.ToString("R",FieldImage.Inv));
            var reapplied=Result(applied);
            Assert(Convert.ToDouble(reapplied["radius_px"])==recommended && (int)reapplied["frames"]==36,
                "applied radius starts a complete fresh measurement");
            double bright=Stats.Median(curve.Take(9).Select(a=>double.Parse(a[8],FieldImage.Inv)));
            double dark=Stats.Median(curve.Skip(10).Take(5).Select(a=>double.Parse(a[8],FieldImage.Inv)));
            Assert(bright>1000 && dark<.2*bright,"offline manual aperture retains target extinction");
            var q=Args(input,Dir("reassess-live"));
            q["replay"]=false;
            q["idle_stop"]=12.0;
            var session=new EngineSession();
            int notices=0;
            string reviewed=null;
            session.Run(Path.Combine(root,"OccultOUC.exe"),q,msg=>{
                if(msg.kind=="aperture") {
                    notices++;
                    if(notices==1) session.RequestAperture();
                    else session.Stop();
                }
                if(msg.kind=="done") reviewed=msg.text;
            },true);
            Assert(notices==2 && reviewed!=null && Convert.ToDouble(Result(reviewed)["radius_px"])==4,
                "idle camera rereads bounded samples for explicit reassessment with science radius frozen");
            string report=File.ReadAllText(Path.Combine(output,"report.html"));
            Assert(report.Contains("离线像素测光报告") && report.Contains("未获得可靠的星表解"),"offline pixel report clearly labels uncalibrated positioning");
        }

        static void UnmatchedFields()
        {
            var options = Args(work,work);
            options["ra"] = 332.8; options["dec"] = -16.23; options["scale"] = .93;
            for (int trial=0; trial<8; trial++)
            {
                var rng = new Random(124 + trial);
                var f = new FieldImage { Width = 480, Height = 480, Pixels = new float[480*480] };
                for (int i=0; i<f.Pixels.Length; i++) f.Pixels[i] = (float)(400 + 4 * rng.NextDouble());
                for (int j=0; j<16; j++)
                {
                    int x = rng.Next(20,460), y = rng.Next(20,460);
                    double peak = j < 2 ? 160 : 4 + rng.NextDouble()*4;
                    for (int dy=-6; dy<=6; dy++)
                        for (int dx=-6; dx<=6; dx++)
                            f.Pixels[(y+dy)*f.Width+x+dx] += (float)(peak*Math.Exp(-(dx*dx+dy*dy)/4.0));
                }
                var field = SequenceField.FitStack(f,null,1,options,Path.Combine(root,"data"),null);
                Assert(field.Plate == null, "unrelated faint-star pattern must not identify an APASS field");
                if(trial==0) {
                    bool rejected=false;
                    try { PlateSolution.Fit(f,f.Sources(),Path.Combine(root,"data"),332.8,-16.23,null); }
                    catch(PlateEvidenceException) { rejected=true; }
                    Assert(rejected,"an unknown scale must not turn an unrelated pattern into a solution");
                }
            }
        }

        static void PausedCamera()
        {
            string src = Dir("pause-input"), dest = Dir("pause-output");
            var task = Task.Run(() => Run(src, dest, "--live --update-seconds 0.2", true));
            WeakExposure(src, 0, 60, true);
            string resultFile = null;
            Assert(SpinWait.SpinUntil(() =>
            {
                resultFile = Directory.EnumerateFiles(dest, "result.json", SearchOption.AllDirectories).FirstOrDefault();
                return resultFile != null && Result(Path.GetDirectoryName(resultFile)).ContainsKey("plate_recovery_exposure_s");
            }, 15000), "registered first exposure");
            var dir = Path.GetDirectoryName(resultFile);
            var timer = Stopwatch.StartNew();
            while (timer.Elapsed.TotalSeconds < 122 && !task.IsCompleted) Thread.Sleep(250);
            var paused = Result(dir);
            Assert(!task.IsCompleted && (string)paused["state"] == "running" && Convert.ToDouble(paused["plate_recovery_exposure_s"]) == 60, "camera still waiting after 122 wall seconds at 60 seconds integrated exposure");
            WeakExposure(src, 1, 60, true);
            var ended = Result(task.Result);
            Assert((string)ended["state"] == "plate_timeout" && Convert.ToDouble(ended["plate_recovery_exposure_s"]) == 120, "limit triggers only after the second exposure");
            Console.WriteLine("Camera paused for {0:F1} wall seconds while exposure stayed at 60 s; final integration 120 s.", timer.Elapsed.TotalSeconds);
        }

        public static void Arrivals(string input, int count)
        {
            string incoming = Dir("arrivals"), dest = Dir("camera-results");
            var files = Directory.GetFiles(input, "*.fits").OrderBy(p => p, StringComparer.Ordinal).Take(count).ToArray();
            var task = Task.Run(() => Run(incoming, dest, "--live --idle-stop 3 --object 44353 --radius 6 --save-view" + (count < 2000 ? " --target-pixel 244.26 288.16" : "")));
            Assert(SpinWait.SpinUntil(() => Directory.EnumerateFiles(dest, "result.json", SearchOption.AllDirectories).Any(), 10000), "camera ready");
            var timer = Stopwatch.StartNew();
            double first = FieldImage.Read(files[0], true).Midpoint;
            bool preview = false, backfill = false;
            int written = 0, firstBackfill = 0;
            foreach (var file in files)
            {
                double sec = FieldImage.Read(file, true).Midpoint - first;
                var raw = File.ReadAllBytes(file);
                while (timer.Elapsed.TotalSeconds < sec)
                    Thread.Sleep(1);
                using (var f = new FileStream(Path.Combine(incoming, Path.GetFileName(file)), FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite))
                {
                    int part = raw.Length / 2;
                    f.Write(raw, 0, part);
                    f.Flush();
                    Thread.Sleep(1);
                    f.Write(raw, part, raw.Length - part);
                }

                written++;
                preview |= Directory.EnumerateFiles(dest, "000001.json", SearchOption.AllDirectories).Any();
                if (count >= 2000 && !backfill && preview)
                {
                    var d = Directory.GetDirectories(dest)[0];
                    var snapshot = Result(d);
                    backfill = snapshot.ContainsKey("backfilled_target_frames") && Convert.ToInt64(snapshot["target_measurements"]) > 0;
                    if (backfill) firstBackfill = written;
                }
            }

            var result = Result(task.Result);
            string html = File.ReadAllText(Path.Combine(task.Result, "report.html"));
            Assert(html.Contains("逐帧光变") && File.Exists(Path.Combine(task.Result, "lightcurve.png")), "camera writes final illustrated report");
            Assert(preview, "first preview before final arrival");
            Assert((int)result["frames"] == count && (int)result["target_measurements"] == count, "all live exposures recovered");
            if (count >= 2000)
            {
                Assert(firstBackfill > 0 && firstBackfill < written && result.ContainsKey("first_sliding_update"), "target recovery and sliding during capture");
                Assert((string)result["plate_recovery_status"] == "solved", "recovery solved automatically");
                Console.WriteLine("Backfill observed while writing file {0}/{1}; solved at {2:F3} s exposure; {3} original exposures backfilled; sliding {4:F3} s.", firstBackfill, written, Convert.ToDouble(result["plate_recovery_exposure_s"]), result["backfilled_target_frames"], Convert.ToDouble(result["first_sliding_seconds"]));
            }
        }

        static void RegionalAstrometry()
        {
            var f=new FieldImage {Width=732,Height=540,Midpoint=1791386869.906387};
            var xy=new[]{593.94,53.81,573.02,393.91,559.91,148.61,186.05,407.04,308.56,492.34};
            string data=Path.Combine(root,"data");
            // Centroids from the 44325 reference image. Only the brightest five
            // APASS matches are supplied, without WCS, orientation or pixel scale.
            foreach(double offset in new[]{0.0,5.0,9.5}) {
                double ra=34.78485,dec=18.96512+offset,rad=offset==0?.65:10;
                var timer=Stopwatch.StartNew();
                var catalog=PlateSolution.Catalog(data,ra,dec,rad+.55,true);
                int status;
                var fit=RegionalSearch.Match(f,xy,ra,dec,rad,.25,4,catalog,"TEST",true,out status);
                Assert(fit!=null && fit.Match.Distinct().Count()==5 && fit.Match.All(id=>id>=0),"five real stars solve at offset "+offset);
                var center=fit.World(fit.Cx,fit.Cy);
                double separation=3600*Stats.Dist((center[0]-34.7848483)*Math.Cos(center[1]*PlateSolution.Rad),center[1]-18.9651228);
                Assert(separation<1 && Math.Abs(fit.Scale-.72118)<.002,"independent five-star WCS agrees with full field");
                Console.WriteLine("{0} deg offset, {1} catalog stars, {2:F2} s, {3:F3} arcsec center difference, {4:F3} arcsec RMS",
                    offset,catalog.Length/3,timer.Elapsed.TotalSeconds,separation,fit.Rms);
                if(offset==9.5) {
                    // The occulted star was not one of the five references.
                    var check=fit.Pixel(34.8415827,18.9707293);
                    Assert(Stats.Dist(check[0]-126.56,check[1]-393.71)<1,"held-out target agrees with full reference WCS");
                    for(int trial=0;trial<6;trial++) {
                        var rng=new Random(32490+trial);
                        int count=trial<4?5:12;
                        var noise=new double[count*2];
                        for(int i=0;i<count;i++) {noise[2*i]=30+rng.NextDouble()*672;noise[2*i+1]=30+rng.NextDouble()*480;}
                        Assert(RegionalSearch.Match(f,noise,ra,dec,10,.25,4,catalog,"TEST",true,out status)==null,
                            "unrelated regional pattern "+trial+" must remain unsolved");
                    }
                }
            }
            var frame=new FieldImage {Width=732,Height=540,Midpoint=f.Midpoint};
            var model=new PlateSolution {Ra=34.84,Dec=28.46,Cx=365.5,Cy=269.5};
            model.Mat[0]=-.72;model.Mat[3]=.72;
            var area=PlateSolution.Catalog(data,model.Ra,model.Dec,.12,true);
            var stars=Enumerable.Range(0,area.Length/3).Where(i=>Stats.Finite(area[3*i+2]))
                .OrderBy(i=>area[3*i+2]).Select(i=>model.Pixel(area[3*i],area[3*i+1]))
                .Where(p=>p[0]>20 && p[0]<712 && p[1]>20 && p[1]<520).Take(5).SelectMany(p=>p).ToArray();
            Assert(stars.Length==10,"wide test field populated");
            var skyFit=PlateSolution.Fit(frame,stars,data,null,null,null,"44325");
            var centerPixel=skyFit.Pixel(model.Ra,model.Dec);
            Assert(skyFit.PatternVerified && skyFit.SearchRadius==10 && skyFit.SeedOrigin=="MPCORB_EPHEMERIS" &&
                Stats.Dist(centerPixel[0]-model.Cx,centerPixel[1]-model.Cy)<1,"normal ephemeris entry finds field 9.5 degrees away");
            var target=skyFit.Pixel(34.84,18.97);
            Assert(target[1]<0 || target[1]>=540,"off-detector asteroid is not a requirement for solving");
            string sparse=Dir("sparse-offset");
            frame.Cards["BITPIX"]="-32";frame.Cards["EXPTIME"]="0.12";frame.Cards["OBJECT"]="44325";
            for(int k=0;k<3;k++) {
                frame.Midpoint=f.Midpoint+k*.125;
                var rng=new Random(188+k);
                frame.Pixels=new float[frame.Width*frame.Height];
                for(int p=0;p<frame.Pixels.Length;p++) frame.Pixels[p]=(float)(400+4*rng.NextDouble());
                for(int i=0;i<5;i++) {
                    double x=stars[2*i],y=stars[2*i+1];
                    for(int py=(int)y-7;py<=(int)y+7;py++) for(int px=(int)x-7;px<=(int)x+7;px++)
                        frame.Pixels[py*frame.Width+px]+=(float)((300-i*25)*Math.Exp(-((px-x)*(px-x)+(py-y)*(py-y))/4));
                }
                Write(Path.Combine(sparse,k+".fits"),frame);
            }
            var run=Result(Run(sparse,Dir("sparse-offset-output"),"--replay --save-view"));
            Assert(Convert.ToInt32(run["first_solve_matches"])==5 && Convert.ToDouble(run["first_solve_search_radius_deg"])==10 &&
                Convert.ToInt32(run["target_measurements"])==0 && Convert.ToInt32(run["frames"])==3,
                "FITS replay solves the displaced field without reporting a false target flux");
            var duplicate=new List<double>();
            foreach(double dec in new[]{18.0,19.0}) for(int i=0;i<5;i++) {
                var p=PlateSolution.Sky(.72*(xy[2*i]-365.5),.72*(xy[2*i+1]-269.5),34.0,dec);
                duplicate.AddRange(new[]{p[0],p[1],10.0+i});
            }
            int code;
            var ambiguous=RegionalSearch.Match(f,xy,34,18.5,10,.65,.8,duplicate.ToArray(),"TEST",false,out code);
            Assert(ambiguous==null && code==2,"two different five-star solutions must be rejected");
            Assert(RegionalSearch.Match(f,xy.Take(8).ToArray(),34,18.5,10,.65,.8,duplicate.ToArray(),"TEST",false,out code)==null,"four stars cannot confirm a region");
            var line=Enumerable.Range(0,5).SelectMany(i=>new double[]{100+70*i,75+42*i}).ToArray();
            Assert(RegionalSearch.Match(f,line,34,18.5,10,.65,.8,duplicate.ToArray(),"TEST",false,out code)==null,"collinear pattern rejected");
            var pole=new List<double>();
            for(int i=0;i<5;i++) {
                var sky=PlateSolution.Sky(.72*(xy[2*i]-365.5),-.72*(xy[2*i+1]-269.5),359.99,87.5);
                pole.AddRange(new[]{sky[0],sky[1],10.0+i});
            }
            var polar=RegionalSearch.Match(f,xy,1.0,80.0,10,.25,4,pole.ToArray(),"TEST",true,out code);
            Assert(polar!=null && polar.Match.All(id=>id>=0),"mirrored field crosses RA zero at high declination");
        }

        static T ControlField<T>(Control form, string name)
        {
            return (T)form.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(form);
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern IntPtr SendMessage(IntPtr window, int message, IntPtr keys, IntPtr position);

        static int RenderedTextBrightness(Control control)
        {
            using (var image = new Bitmap(control.Width, control.Height)) {
                control.DrawToBitmap(image, new Rectangle(Point.Empty,control.Size));
                int peak = 0;
                // Exclude the input border and sample the rendered text.
                for (int y=3;y<image.Height-3;y++)
                    for (int x=3;x<image.Width-3;x++)
                        peak = Math.Max(peak,image.GetPixel(x,y).R);
                return peak;
            }
        }

        static void CheckNightDragPaint(Control control, bool eraseOnly, Color? ink)
        {
            const int WmEraseBackground = 0x14, WmPrintClient = 0x318, PrintClientAndBackground = 0x0c;
            using (var image = new Bitmap(control.ClientSize.Width, control.ClientSize.Height,
                                          System.Drawing.Imaging.PixelFormat.Format24bppRgb)) {
                using (var g = Graphics.FromImage(image)) {
                    // Erasure must preserve the black surface between frames. A complete paint
                    // must also cover a fresh destination, including the area around the thumb.
                    g.Clear(eraseOnly ? Color.Black : Color.White);
                    IntPtr dc = g.GetHdc();
                    try {
                        SendMessage(control.Handle, eraseOnly ? WmEraseBackground : WmPrintClient, dc,
                            eraseOnly ? IntPtr.Zero : new IntPtr(PrintClientAndBackground));
                    } finally { g.ReleaseHdc(dc); }
                }
                int black = Color.Black.ToArgb(), foreground = ink.GetValueOrDefault(Color.Black).ToArgb();
                int backgroundPixels = 0, foregroundPixels = 0;
                for (int y = 0; y < image.Height; y++)
                    for (int x = 0; x < image.Width; x++) {
                        int pixel = image.GetPixel(x, y).ToArgb();
                        if (pixel == black) backgroundPixels++;
                        else if (pixel == foreground) foregroundPixels++;
                        else throw new Exception(string.Format("{0} {1} painted #{2:X6} during night drag",
                            control.GetType().Name, eraseOnly ? "WM_ERASEBKGND" : "WM_PRINTCLIENT", pixel & 0xffffff));
                    }
                Assert(backgroundPixels > 0 && (eraseOnly || !ink.HasValue || foregroundPixels > 0),
                    "night drag renders a black background and the slider in its current ink");
            }
        }

        static void DragNightBrightness(MainForm form, LightCurveForm chart)
        {
            var slider = ControlField<TrackBar>(form, "brightness");
            var mode = ControlField<ComboBox>(form, "appearance");
            var stage = ControlField<Label>(form, "stageLabel");
            var snr = ControlField<Label>(chart, "targetSnr");
            var reference = ControlField<Dictionary<string,TextBox>>(form,"entries")["reference_path"];
            string original = reference.Text;
            reference.Text = "reference.fits";
            Assert(!reference.Enabled,"watch mode disables reference selection");
            int saved = slider.Value;
            foreach (int theme in new[] { 1, 2 }) {
                mode.SelectedIndex = theme;
                int middle = slider.ClientSize.Width / 2, y = slider.ClientSize.Height / 2;
                Func<int, IntPtr> position = x => new IntPtr((y << 16) | (x & 0xffff));
                SendMessage(slider.Handle, 0x0201, new IntPtr(1), position(middle)); // WM_LBUTTONDOWN
                try {
                    int dimPeak = 0, dimReference = 0;
                    foreach (int x in new[] { -4, slider.Width + 4 }) {
                        SendMessage(slider.Handle, 0x0200, new IntPtr(1), position(x)); // WM_MOUSEMOVE
                        int value = x < 0 ? slider.Minimum : slider.Maximum;
                        Color ink = theme == 1 ? Color.FromArgb(value,value,value) : Color.FromArgb(value,0,0);
                        Assert(slider.Value == value && stage.ForeColor == ink && snr.ForeColor == ink,
                            "drag recolours main and floating text before the mouse is released");
                        Assert(slider.Capture, "mouse remains captured during the night background check");
                        CheckNightDragPaint(slider, true, ink);
                        CheckNightDragPaint(slider, false, ink);
                        CheckNightDragPaint(slider.Parent, true, null);
                        CheckNightDragPaint(slider.Parent, false, null);
                        int peak = RenderedTextBrightness(snr);
                        int referencePeak = RenderedTextBrightness(reference);
                        if (x < 0) { dimPeak = peak; dimReference = referencePeak; }
                        else {
                            Assert(dimPeak > 0 && peak > dimPeak + 50,"floating S/N text renders brighter during the drag");
                            Assert(dimReference > 0 && referencePeak > dimReference + 50,"disabled input text renders brighter during the drag");
                        }
                    }
                } finally { SendMessage(slider.Handle, 0x0202, IntPtr.Zero, position(slider.Width + 4)); }
                SendMessage(slider.Handle, 0x0100, (IntPtr)Keys.Left, IntPtr.Zero); // WM_KEYDOWN
                SendMessage(slider.Handle, 0x0101, (IntPtr)Keys.Left, IntPtr.Zero); // WM_KEYUP
                Assert(slider.Value == slider.Maximum - slider.SmallChange && stage.ForeColor.R == slider.Value,
                    "arrow keys still adjust night brightness after dragging");
            }
            slider.Value = saved;
            reference.Text = original;
        }

        static void CheckSnrReadout(LightCurveForm chart)
        {
            var label = ControlField<Label>(chart, "targetSnr");
            var units = ControlField<ComboBox>(chart, "units");
            Assert(label.Visible && label.Text == "目标 S/N —", "empty chart has no target S/N");
            var first = new LightPoint {Mid=1780000000, Seconds=.02, Raw=50, Noise=4, Relative=.7};
            chart.SetPoints(new[]{first});
            Assert(label.Text == "目标 S/N 12.5", "target S/N uses this exposure's raw flux and aperture noise");
            units.SelectedIndex = 1;
            Assert(label.Text == "目标 S/N 12.5", "relative-flux display preserves aperture S/N");
            var next = first; next.Mid += .02; next.Raw = -16;
            chart.SetPoints(new[]{first,next});
            Assert(label.Text == "目标 S/N -4.0", "negative net flux has signed S/N");
            next.Raw = 0;
            chart.SetPoints(new[]{first,next});
            Assert(label.Text == "目标 S/N 0.0", "zero flux with measured noise has zero S/N");
            foreach (var fluxAndNoise in new[]{new[]{1.0,0},new[]{1.0,-1},new[]{1.0,double.NaN},new[]{double.NaN,1.0}}) {
                next.Raw = fluxAndNoise[0]; next.Noise = fluxAndNoise[1];
                chart.SetPoints(new[]{first,next});
                Assert(label.Text == "目标 S/N —", "latest invalid aperture measurement clears previous S/N");
            }
            units.SelectedIndex = 0;
            chart.SetPoints(new LightPoint[0]);
        }

        static void PumpUntil(Func<bool> condition, string message)
        {
            var clock = Stopwatch.StartNew();
            while (!condition() && clock.Elapsed.TotalSeconds < 20) { Application.DoEvents(); Thread.Sleep(15); }
            Assert(condition(), message);
        }

        static void Workflow()
        {
            string src = Dir("workflow-input"), dest = Dir("workflow-results");
            string preferences = Path.Combine(work, "ui-settings", "settings.json");
            string exe = Path.Combine(root, "OccultOUC.exe");
            foreach (var bad in new[]{src, Path.Combine(src,"subdir"), Path.Combine(dest, "..", Path.GetFileName(src))}) {
                var si = new ProcessStartInfo(exe, Quote(src)+" "+Quote(bad)+" --replay") { UseShellExecute=false, CreateNoWindow=true };
                using (var process = Process.Start(si)) { process.WaitForExit(); Assert(process.ExitCode!=0, "CLI rejects output in observation directory"); }
            }
            Assert(!Directory.EnumerateFileSystemEntries(src).Any(), "invalid output creates neither logs nor directories in input");
            using (var badArgs = Process.Start(new ProcessStartInfo(exe, Quote(src)+" "+Quote(dest)+" --invalid-option") { UseShellExecute=false, CreateNoWindow=true })) {
                badArgs.WaitForExit();
                Assert(badArgs.ExitCode!=0 && File.ReadAllText(Path.Combine(dest,"run-error.txt")).Contains("--invalid-option"), "safe output still receives CLI syntax errors");
            }
            Application.EnableVisualStyles();
            using (var form = new MainForm(exe, preferences)) {
                form.ShowInTaskbar=false; form.Opacity=0; form.Show();
                var entries=ControlField<Dictionary<string,TextBox>>(form,"entries");
                entries["source"].Text=src; entries["dest"].Text=dest; entries["x"].Text="30";entries["y"].Text="32";
                entries["update_seconds"].Text="0.05";
                ControlField<CheckBox>(form,"live").Checked=true;
                var mode=ControlField<ComboBox>(form,"appearance");
                mode.SelectedIndex=1;
                ControlField<TrackBar>(form,"brightness").Value=88;
                Assert(entries["dest"].BackColor.ToArgb()==Color.Black.ToArgb() && entries["dest"].ForeColor==Color.FromArgb(88,88,88),"grey night palette follows slider");
                mode.SelectedIndex=2;
                Assert(ControlField<SkyCanvas[]>(form,"canvases").All(c=>c.BackColor.ToArgb()==Color.Black.ToArgb() && c.ForeColor==Color.FromArgb(88,0,0)),"red night palette on both canvases");
                ControlField<Button>(form,"start").PerformClick();
                var label=ControlField<Label>(form,"curveLabel");
                var meter=ControlField<WorkMeter>(form,"progressBar");
                PumpUntil(()=>label.Text.Contains("尚未读到完整曝光") && meter.Active && meter.Percent<0,"empty watch displays a waiting reason and indeterminate progress");
                ControlField<Button>(form,"openCurve").PerformClick();
                var chart=ControlField<LightCurveForm>(form,"curveForm");
                Assert(chart!=null && chart.BackColor.ToArgb()==Color.Black.ToArgb(),"chart opens before the first point with the night palette");
                CheckSnrReadout(chart);
                DragNightBrightness(form,chart);
                Assert(chart.Owner==null && chart.ShowInTaskbar && chart.TopMost,"floating chart is independent and initially pinned");
                var pin=ControlField<CheckBox>(chart,"pinWindow");
                pin.Checked=false;
                Assert(!chart.TopMost,"chart can be unpinned while monitoring");
                pin.Checked=true;
                Assert(chart.TopMost,"chart can be pinned again");
                form.WindowState=FormWindowState.Minimized;
                Application.DoEvents();
                Assert(chart.Visible && chart.WindowState!=FormWindowState.Minimized,"chart stays visible when main form is minimized");
                string[] paths=Enumerable.Range(0,6).Select(i=>Path.Combine(src,i.ToString("D3")+".fits")).ToArray();
                for (int i=0;i<paths.Length;i++) Write(paths[i],Make(i,0,0,0));
                var bytes=paths.Select(File.ReadAllBytes).ToArray();
                var stamps=paths.Select(File.GetLastWriteTimeUtc).ToArray();
                bool protectedFile=false;
                try { ObservationPaths.CheckOutput(paths[0],Path.Combine(src,"results")); } catch (ArgumentException) { protectedFile=true; }
                Assert(protectedFile,"selecting one FITS also protects its observation directory");
                foreach (string path in paths) File.SetAttributes(path, File.GetAttributes(path)|FileAttributes.ReadOnly);
                try {
                    PumpUntil(()=>label.Text.Contains("目标亮度过低") && label.Text.Contains("净通量"),"real weak target distinguishes differential baseline from raw flux");
                    var snr=ControlField<Label>(chart,"targetSnr");
                    PumpUntil(()=>snr.Text!="目标 S/N —" && ControlField<LightPoint[]>(form,"lastCurve")!=null,
                        "floating target S/N updates from arriving FITS while main form is minimized");
                    Assert(chart.Visible && form.WindowState==FormWindowState.Minimized,"target S/N update does not restore main form");
                    form.WindowState=FormWindowState.Normal;
                    mode.SelectedIndex=1;
                    Assert(chart.ForeColor==Color.FromArgb(88,88,88),"open chart recolours with main form");
                    mode.SelectedIndex=2;
                    ControlField<Button>(form,"stop").PerformClick();
                    PumpUntil(()=>ControlField<EngineSession>(form,"session")==null,"stop completes and drains all worker events");
                    Assert(!meter.Active && meter.Percent==100 && ControlField<Label>(form,"stageLabel").Text.Contains("结果已保存"),"terminal progress is complete after saving");
                    Assert(paths.Select((p,i)=>File.GetLastWriteTimeUtc(p)==stamps[i] && File.ReadAllBytes(p).SequenceEqual(bytes[i])).All(v=>v)
                        && Directory.EnumerateFileSystemEntries(src).Count()==paths.Length,"input bytes, timestamps and file count unchanged");
                    string output=ControlField<string>(form,"output");
                    Assert(Directory.GetFiles(output,"*.fits",SearchOption.AllDirectories).Length<=1,"no FITS archive for intermediate updates");
                    var csv=File.ReadAllLines(Path.Combine(output,"lightcurve.csv"));
                    Assert(csv.Length==paths.Length+1,"every weak measurement stays in CSV");
                    var header=csv[0].Split(',');
                    var cells=csv.Last().Split(',');
                    double flux=double.Parse(cells[Array.IndexOf(header,"target_ADU")],FieldImage.Inv);
                    double noise=double.Parse(cells[Array.IndexOf(header,"target_noise_ADU")],FieldImage.Inv);
                    Assert(snr.Text=="目标 S/N "+(flux/noise).ToString("0.0",FieldImage.Inv),"floating S/N agrees with the last saved exposure");
                } finally {
                    foreach (string path in paths) File.SetAttributes(path,File.GetAttributes(path)&~FileAttributes.ReadOnly);
                }
                form.Close();
                Assert(chart.IsDisposed,"closing the main program disposes the independent chart");
            }
            using (var reopened=new MainForm(exe,preferences)) {
                var entries=ControlField<Dictionary<string,TextBox>>(reopened,"entries");
                Assert(entries["source"].Text==src && entries["dest"].Text==dest,"both directories restored on restart");
                Assert(ControlField<ComboBox>(reopened,"appearance").SelectedIndex==2 && ControlField<TrackBar>(reopened,"brightness").Value==88,"theme and brightness restored on restart");
            }
            var events=new List<EngineEvent>();
            string blank=Dir("starless-input");
            Write(Path.Combine(blank,"blank.fits"),Make(0,0,0,0,0));
            var q=Args(blank,Dir("starless-results")); q["target_pixel"]=null;
            new EngineSession().Run(exe,q,e=>events.Add(e),false);
            Assert(events.Any(e=>e.kind=="progress" && e.diagnosis.Contains("未识别到可测星点")),"blank FITS reports zero measurable stars");
            Assert(events.Any(e=>e.kind=="progress" && e.total==1 && e.completed==1),"replay reports determinate exposure count");
            Assert(!Directory.GetFiles((string)q["dest"],"*.fits",SearchOption.AllDirectories).Any(),"single exposure never becomes an output FITS copy");
        }

        [STAThread]
        static int Main(string[] args)
        {
            try
            {
                root = Path.GetFullPath(args[0]);
                work = Path.GetFullPath(args[1]);
                Directory.CreateDirectory(work);
                Kernels.Load(root);
                if (args.Length > 2 && args[2] == "--compare")
                    Compare(args[3], args[4]);
                else if (args.Length > 2 && args[2] == "--camera")
                    Arrivals(args[3], int.Parse(args[4]));
                else if (args.Length > 2 && args[2] == "--paused-camera")
                    PausedCamera();
                else if (args.Length > 2 && args[2] == "--known-event")
                    KnownEvent(args[3]);
                else if (args.Length > 2 && args[2] == "--workflow")
                    Workflow();
                else if (args.Length > 2 && args[2] == "--regional")
                    RegionalAstrometry();
                else
                {
                    Scientific();
                    HeaderScaleRecovery();
                    GuidedFiveStars();
                    FitsAndNoise();
                    ExposureTimes();
                    TrackerAndStack();
                    Scanning();
                    ExposureBudget();
                    LightDisplay();
                    OfflinePixels();
                    UnmatchedFields();
                    Workflow();
                }

                Console.WriteLine("PASS " + checks + " checks");
                return 0;
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e);
                return 1;
            }
        }
    }
}
