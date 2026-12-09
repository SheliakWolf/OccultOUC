using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace OccultOUC
{
    public sealed class Measurement
    {
        public string id, kind, name, code, quality, epoch_utc;
        public double x_px, y_px;
        public double? aperture_radius;
        public double? flux_adu, noise_adu, snr, estimated_v, apass_v, gaia_g, ra_deg, dec_deg, predicted_v, h, g, orbit_age_days;
        public bool Asteroid
        {
            get
            {
                return id == null;
            }
        }

        public string Key
        {
            get
            {
                return Asteroid ? "小行星 · " + name + " [" + code + "]" : id;
            }
        }

        public int Rank
        {
            get
            {
                return Asteroid ? 0 : kind == "target" ? 1 : kind == "comparison" ? 2 : 3;
            }
        }

        public static string Format(double? n, int digits)
        {
            return n.HasValue ? n.Value.ToString("F" + digits, CultureInfo.InvariantCulture) : "—";
        }

        public string Label()
        {
            if(aperture_radius.HasValue && !flux_adu.HasValue)return id;
            if (Asteroid)
                return name + "  预测 V " + Format(predicted_v, 1) + "\nRA " + Format(ra_deg, 4) + "°  Dec " + Format(dec_deg, 4) + "°";
            string mag = estimated_v.HasValue ? "  V~" + Format(estimated_v, 1) : apass_v.HasValue ? "  Vcat " + Format(apass_v, 1) : gaia_g.HasValue ? "  Gaia G " + Format(gaia_g,2) : "";
            return id + "  " + Format(flux_adu, 0) + " ADU  S/N " + Format(snr, 1) + mag;
        }

        public string Detail()
        {
            string xy = "   x " + Format(x_px, 1) + "   y " + Format(y_px, 1);
            string sky = "RA " + Format(ra_deg, 5) + "°    Dec " + Format(dec_deg, 5) + "°";
            if(aperture_radius.HasValue)return id+xy+"   "+quality+"\n孔径 "+Format(aperture_radius,1)+" px   净通量 "+Format(flux_adu,1)+" ADU   S/N "+Format(snr,1)+"\n手动像素测光，未定标星等";
            if (Asteroid)
                return name + xy + "\n" + sky + "    预测 V " + Format(predicted_v, 2) + "\n" + epoch_utc;
            return id + xy + "   " + quality + "\n净通量 " + Format(flux_adu, 1) + " ADU   噪声 " + Format(noise_adu, 1) + " ADU   S/N " + Format(snr, 1) + "\n估计 V " + Format(estimated_v, 2) + "   APASS V " + Format(apass_v, 2) + (gaia_g.HasValue?"   Gaia G "+Format(gaia_g,3):"") + (ra_deg.HasValue ? "   " + sky : "");
        }
    }

    public sealed class FrameMeta
    {
        public int[] shape;
        public string mid_utc, start_utc, end_utc, registration;
        public double? exposure_s, summed_exposure_s, gain_e_per_adu, zero_point, radius_px, dx_px, dy_px, rolling_seconds;
        public string file;
        public bool common_grid;
        public string snr_noise_model
        {
            get
            {
                return gain_e_per_adu.HasValue ? "background_plus_source" : "background_only";
            }
        }

        public long accepted, frames;
    }

    public sealed class SkyPanel
    {
        public string name;
        public int width, height;
        public FrameMeta meta;
        public Measurement[] stars, asteroids;
        internal byte[] pixels;
        internal SkyPanel Copy()
        {
            return (SkyPanel)MemberwiseClone();
        }

        internal IEnumerable<Measurement> Rows
        {
            get
            {
                return asteroids.Concat(stars);
            }
        }

        public string Caption()
        {
            if (meta.start_utc == null)
                return name + "   " + Clock(meta.mid_utc) + " UTC   " + Measurement.Format(meta.exposure_s, 3) + " s   " + meta.registration;
            return name + "   " + Clock(meta.start_utc) + "–" + Clock(meta.end_utc) + " UTC   " + meta.accepted + "/" + meta.frames + " 帧   Σ " + Measurement.Format(meta.summed_exposure_s, 2) + " s";
        }

        private static string Clock(string utc)
        {
            return utc == null ? "—" : utc.Split('T').Last().TrimEnd('Z');
        }
    }

    public sealed class EngineEvent
    {
        public string kind, text;
        public string diagnosis;
        public double recommendedRadius;
        public long completed, total, readableTicks, measuredTicks;
        public int number;
        public SkyPanel[] panels;
        internal LightPoint[] light;
        internal ContactSummary contacts;
    }

    internal sealed class EngineSession
    {
        readonly System.Threading.CancellationTokenSource stop = new System.Threading.CancellationTokenSource();
        int reassess;
        public void RequestAperture() { System.Threading.Interlocked.Exchange(ref reassess,1); }
        bool TakeApertureRequest() { return System.Threading.Interlocked.Exchange(ref reassess,0)!=0; }

        public void Stop()
        {
            stop.Cancel();
        }

        public void Run(string location, Dictionary<string, object> request, Action<EngineEvent> receive, bool show = true)
        {
            string root = Path.GetDirectoryName(location), data = Path.Combine(root, "data");
            var progress = new RunProgress(receive);
            progress.Stage("正在检查输入和运行环境");
            ObservationPaths.CheckOutput((string)request["source"], (string)request["dest"]);
            Kernels.Load(root);
            Entry.Validate(request);
            Action<string> log = line => receive(new EngineEvent { kind = "log", text = line });
            Action<LightPoint[]> chart = show ? new Action<LightPoint[]>(points => receive(new EngineEvent { kind="curve", light=points })) : null;
            Action<string> curveFolder=folder=>receive(new EngineEvent{kind="curve_file",text=folder});
            string output;
            if(request.ContainsKey("mutual") && request["mutual"]!=null)
                output=MutualSequence.Run(request,receive,stop.Token,show,progress);
            else if(SerVideo.IsSer((string)request["source"]))
            {
                using(var video=new SerVideo((string)request["source"],request)) {
                    var options=new Dictionary<string,object>(request);
                    options["ser_video"]=video;
                    options["offline_pixel"]=!(bool)request["live"];
                    options["live"]=options["replay"]=options["make_report"]=true;
                    using(var sequence=new LiveSequence(options,data,receive,show,progress)) output=sequence.Run(stop.Token);
                }
            }
            else if(!(bool)request["live"] && request["target_pixel"]!=null && request["reference_path"]==null && Directory.Exists((string)request["source"]))
            {
                // Explicit pixel targets can be measured without an astrometric solution.
                // Reuse the bounded, ordered per-frame pipeline for offline directories.
                var pixels=new Dictionary<string,object>(request);
                pixels["live"]=pixels["replay"]=true;
                pixels["idle_stop"]=null;
                pixels["offline_pixel"]=true;
                pixels["make_report"]=true;
                log("离线手动像素测光：按指定目标位置跟踪；星表匹配失败也保留逐帧测量，结果中明确标记像素定位。");
                using(var sequence=new LiveSequence(pixels,data,receive,show,progress))output=sequence.Run(stop.Token);
            }
            else if ((bool)request["live"])
            {
                using (var live = new LiveSequence(request, data, receive, show, progress, show && !(request.ContainsKey("replay") && (bool)request["replay"]) ? new Func<bool>(TakeApertureRequest) : null))
                    output = live.Run(stop.Token);
            }
            else
            {
                string file = SingleFrame.Input(request);
                if (file == null)
                    output = OfflineSequence.Run(request, data, log, stop.Token, false, progress, chart,curveFolder);
                else
                {
                    try { output = SingleFrame.Run(file, request, data, log, progress, chart); }
                    catch (PlateEvidenceException)
                    {
                        output = OfflineSequence.Run(request, data, log, stop.Token, true, progress, chart,curveFolder);
                    }
                }
            }

            if(Prediction.ForRun(request)!=null&&!File.Exists(Path.Combine(output,"prediction.json")))Prediction.SaveForRun(request,output);
            receive(new EngineEvent { kind = "done", text = output, contacts=progress.FinalContacts });
        }
    }
}
