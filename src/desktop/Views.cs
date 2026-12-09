using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Windows.Forms;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace OccultOUC
{
    internal static class Views
    {
        internal static SkyPanel Stars(FieldImage f, SequenceField field, Apertures a, Coverage coverage, long count, double dx, double dy, bool independent, bool live, double radius)
        {
            var panel = new SkyPanel
            {
                name = "单帧",
                stars = new Measurement[field.XY.Length / 2],
                asteroids = new Measurement[0],
                meta = new FrameMeta
                {
                    shape = new[]
                    {
                        f.Height,
                        f.Width
                    },
                    radius_px = radius
                }
            };
            var sol = independent ? null : field.Plate;
            var zs = new List<double>();
            for (int i = 0; i < panel.stars.Length; i++)
            {
                double x = field.XY[2 * i] + dx, y = field.XY[2 * i + 1] + dy;
                bool ok = a.Flags[i] == 0 && SequenceField.Supported(x, y, coverage, f.Width, f.Height, .9 * count, (int)Math.Ceiling(3 * radius));
                double mag = sol == null ? double.NaN : sol.Mag[i];
                if (ok && a.Snr[i] >= (live ? 8 : 7) && a.Flux[i] > 0 && Stats.Finite(mag) && (!live || i != field.Target))
                    zs.Add(mag + 2.5 * Math.Log10(a.Flux[i]));
                double[] sky = sol == null ? null : sol.World(x - dx, y - dy);
                panel.stars[i] = new Measurement
                {
                    id = (independent ? "R" : "S") + (i + 1).ToString("D3"),
                    kind = !independent && i == field.Target ? "target" : !independent && field.Comparisons.Contains(i) ? "comparison" : "star",
                    x_px = x,
                    y_px = y,
                    flux_adu = ok ? Products.Number(a.Flux[i]) : null,
                    noise_adu = ok ? Products.Number(a.Error[i]) : null,
                    snr = ok ? Products.Number(a.Snr[i]) : null,
                    apass_v = Products.Number(mag),
                    gaia_g = sol==null || sol.GaiaG==null ? null : Products.Number(sol.GaiaG[i]),
                    ra_deg = sky == null ? null : (double? )sky[0],
                    dec_deg = sky == null ? null : (double? )sky[1],
                    quality = a.Flags[i] != 0 ? Apertures.Labels[a.Flags[i]] : ok ? "OK" : "LOW_COVERAGE"
                };
            }

            if (zs.Count >= 3)
            {
                double mid = Stats.Median(zs), cut = Math.Max(.15, (live ? 4 : 3) * Stats.Mad(zs));
                var good = zs.Where(z => live ? Math.Abs(z - mid) <= cut : Math.Abs(z - mid) < cut).ToArray();
                if (good.Length >= 3)
                {
                    double zp = Stats.Median(good);
                    panel.meta.zero_point = zp;
                    foreach (var m in panel.stars)
                        if (m.snr >= 3 && m.flux_adu > 0)
                            m.estimated_v = zp - 2.5 * Math.Log10(m.flux_adu.Value);
                }
            }

            return panel;
        }

        public static void Thumb(FieldImage f, SkyPanel panel, Coverage coverage)
        {
            double scale = Math.Min(1, Math.Min(680.0 / f.Width, 480.0 / f.Height));
            int w = panel.width = Math.Max(1, (int)Math.Round(f.Width * scale)), h = panel.height = Math.Max(1, (int)Math.Round(f.Height * scale));
            var sample = new float[w * h];
            var valid = new List<float>(sample.Length);
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    double xx = (x + .5) * f.Width / w - .5, yy = (y + .5) * f.Height / h - .5;
                    int ix = (int)xx, iy = (int)yy;
                    int x1 = Math.Min(f.Width - 1, ix + 1), y1 = Math.Min(f.Height - 1, iy + 1);
                    double fx = xx - ix, fy = yy - iy;
                    float v = (float)((1 - fy) * ((1 - fx) * f.Pixels[iy * f.Width + ix] + fx * f.Pixels[iy * f.Width + x1]) + fy * ((1 - fx) * f.Pixels[y1 * f.Width + ix] + fx * f.Pixels[y1 * f.Width + x1]));
                    if (coverage != null && coverage[(int)Math.Round(yy) * f.Width + (int)Math.Round(xx)] == 0)
                        v = float.NaN;
                    sample[y * w + x] = v;
                    if (Stats.Finite(v))
                        valid.Add(v);
                }

            panel.pixels = new byte[sample.Length];
            if (valid.Count == 0)
                return;
            valid.Sort();
            double sky = valid[valid.Count / 2], noise = Math.Max(valid[(int)((valid.Count - 1) * .84)] - sky, 1.1920929e-7 * Math.Max(1, Math.Abs(sky)));
            Func<double, double> stretch = v => Math.Log(v + Math.Sqrt(v * v + 1));
            double maximum = stretch(Math.Max(6, (valid[(int)((valid.Count - 1) * .9998)] - sky) / noise));
            for (int i = 0; i < sample.Length; i++)
                if (Stats.Finite(sample[i]))
                    panel.pixels[i] = (byte)Math.Min(255, 255 * stretch(Math.Max(0, (sample[i] - sky) / noise)) / maximum);
        }

        public static void Png(string path, SkyPanel[] panels)
        {
            const int w = 680, h = 480;
            using (var bitmap = new Bitmap(panels.Length * (w + 12) + 12, h + 74))
            using (var g = Graphics.FromImage(bitmap))
            using (var font = new Font("Microsoft YaHei UI", 10))
            {
                g.Clear(Color.FromArgb(20, 28, 35));
                for (int i = 0; i < panels.Length; i++)
                {
                    var p = panels[i];
                    int left = 12 + i * (w + 12);
                    g.DrawString(p.Caption(), font, Brushes.White, left, 8);
                    if (p.width == 0)
                        continue;
                    using (var control = new SkyCanvas
                    {
                        Size = new Size(w, h)
                    }

                    )
                    using (var view = new Bitmap(w, h))
                    {
                        control.ShowPanel(p);
                        control.DrawToBitmap(view, new Rectangle(0, 0, w, h));
                        g.DrawImageUnscaled(view, left, 36);
                    }
                }

                g.DrawString("恒星为净 ADU 和孔径 S/N；小行星为预测位置和 V 星等。", font, Brushes.Silver, 12, h + 42);
                string tmp = path + ".tmp";
                bitmap.Save(tmp, ImageFormat.Png);
                Products.Replace(tmp, path);
            }
        }

        public static void Export(string dir, EngineEvent view)
        {
            if (view == null)
                return;
            var doc = new Dictionary<string, object>
            {
                {
                    "update",
                    view.number
                },
                {
                    "asteroid_status",
                    view.text
                },
                {
                    "photometry",
                    "净 ADU；孔径信噪比。叠加图未修正像素插值协方差。"
                }
            };
            for (int i = 0; i < 2; i++)
            {
                var p = view.panels[i];
                var obj = typeof(FrameMeta).GetFields().ToDictionary(k => k.Name, k => k.GetValue(p.meta));
                obj["snr_noise_model"] = p.meta.snr_noise_model;
                obj["stars"] = p.stars.Select(m => new { m.id, m.kind, m.x_px, m.y_px, m.flux_adu, m.noise_adu, m.snr, m.estimated_v, m.apass_v, m.gaia_g, m.quality, m.ra_deg, m.dec_deg }).ToArray();
                obj["asteroids"] = p.asteroids.Select(m => new { m.code, m.name, m.x_px, m.y_px, m.ra_deg, m.dec_deg, m.predicted_v, m.h, m.g, m.epoch_utc, predicted = true, m.orbit_age_days }).ToArray();
                doc[i == 0 ? "raw" : "stack"] = obj;
            }

            Products.Json(Path.Combine(dir, "live-view.json"), doc);
            Png(Path.Combine(dir, "live-view.png"), view.panels);
        }

        public static void AppendCurve(string dir, List<Exposure> rows, double[] flux, IList<CurveEvent> events, int[] refs,ContactSummary analysis=null)
        {
            string content = "<h2>序列测光</h2><p>" + rows.Count + " 帧 · " + FieldImage.Utc(rows[0].Mid) + " — " + FieldImage.Utc(rows.Last().Mid) + " UTC</p>";
            content += "<p>曝光时标来源　" + System.Net.WebUtility.HtmlEncode(string.Join("、", rows.Select(row => row.Clock).Distinct())) + "</p>";
            if (flux != null)
            {
                var history=new LightHistory();
                foreach(var row in rows) history.Add(new LightPoint(row));
                using (var plot = new Bitmap(1200, 420))
                using (var g = Graphics.FromImage(plot))
                {
                    bool relative=flux.Any(Stats.Finite);
                    LightPlot.Draw(g,plot.Size,history.Bins,history.Start,history.End,history.Step,relative,events);
                    plot.Save(Path.Combine(dir,"lightcurve.png"),ImageFormat.Png);
                }
                content += "<img src='lightcurve.png' style='max-width:100%'><p>"+LightSmoother.Description+" 趋势线仅作显示，事件时刻使用原始曝光数据。</p><p><a href='lightcurve.csv'>逐帧光变 CSV</a></p>";
            }
            content += "<p>比较星 " + (refs.Length == 0 ? "—" : string.Join("、", refs.Select(i => "S" + (i + 1).ToString("D3")))) + "；失锁 " + rows.Count(row => !row.Align.Good) + " 帧。</p>";
            if(analysis!=null)content+=analysis.Report(dir);
            content += CurveAnalysis.Html(events);
            string path = Path.Combine(dir, "report.html");
            string html = File.ReadAllText(path).Replace("单帧测光", "序列测光").Replace("</html>", content + "</html>");
            File.WriteAllText(path, html, Products.Utf8);
        }
    }
    // Keep the most recent view while the independent orbit search runs. Never mutate a snapshot published to the UI.
    internal sealed class PreviewWorker
    {
        internal sealed class Job
        {
            public EngineEvent View;
            public FieldImage Raw, Stack;
            public PlateSolution Plate;
            public double Mid, DX, DY;
            public bool Common;
        }

        readonly Ephemeris ephemeris;
        readonly Action<EngineEvent> send;
        readonly object gate = new object ();
        Job pending;
        Task task;
        int latest;
        public EngineEvent Last;
        public int FullScans
        {
            get
            {
                return ephemeris.FullScans;
            }
        }

        public PreviewWorker(string data, string query, Action<EngineEvent> receive)
        {
            ephemeris = new Ephemeris(data, query);
            send = receive;
        }

        public void Offer(Job job)
        {
            lock (gate)
            {
                latest = job.View.number;
                Last = job.View;
                send(Last);
                pending = job.Plate == null ? null : job;
                if (pending != null && task == null)
                    task = Task.Run((Action)Work);
            }
        }

        void Work()
        {
            while (true)
            {
                Job job;
                lock (gate)
                {
                    if (pending == null)
                    {
                        task = null;
                        return;
                    }

                    job = pending;
                    pending = null;
                }

                var panels = job.View.panels.Select(p => p.Copy()).ToArray();
                string text;
                try
                {
                    if (job.Common)
                        panels[0].asteroids = ephemeris.At(job.Raw, job.Plate, job.Raw.Midpoint, job.DX, job.DY);
                    panels[1].asteroids = ephemeris.At(job.Stack, job.Plate, job.Mid, 0, 0);
                    text = "本地 MPCORB · " + (job.Common ? "单帧 " + panels[0].asteroids.Length + " 颗" : "单帧无法定位") + " · 叠加 " + panels[1].asteroids.Length + " 颗" + ephemeris.Status;
                }
                catch (Exception e)
                {
                    text = "星历查询失败：" + e.Message;
                }

                lock (gate)
                {
                    if (latest == job.View.number)
                    {
                        Last = new EngineEvent
                        {
                            kind = "view",
                            number = latest,
                            panels = panels,
                            text = text
                        };
                        send(Last);
                    }
                }
            }
        }

        public void Finish()
        {
            Task running;
            lock (gate)
                running = task;
            if (running != null)
                running.GetAwaiter().GetResult();
        }
    }
}
