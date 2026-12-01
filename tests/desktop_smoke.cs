// Build with tests/run.cmd. Arguments: executable, source, destination, expected live frame count (0 = offline).
// Append --offline-pixel X Y to exercise the manual directory mode with an expected frame count.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace OccultOUC
{
    internal static class DesktopSmoke
    {
        const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
        static T Field<T>(MainForm form, string name)
        {
            return (T)typeof(MainForm).GetField(name, Private).GetValue(form);
        }
        static void Invoke(MainForm form, string name) { typeof(MainForm).GetMethod(name, Private).Invoke(form, null); }

        [STAThread]
        static int Main(string[] args)
        {
            try
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                int expected = int.Parse(args[3]);
                bool pixels = args.Length > 4 && args[4] == "--offline-pixel";
                string dest = Path.GetFullPath(args[2]);
                using (var form = new MainForm(Path.GetFullPath(args[0]),Path.Combine(dest,"test-settings.json")))
                {
                    var entries = Field<Dictionary<string, TextBox>>(form, "entries");
                    entries["source"].Text = Path.GetFullPath(args[1]);
                    entries["dest"].Text = dest; entries["r"].Text = "6";
                    entries["q"].Text = pixels ? "" : expected == 0 ? "468861" : "44353";
                    if(args.Length>5 && args[4]=="--object")entries["q"].Text=args[5];
                    if (pixels) { entries["x"].Text=args[5]; entries["y"].Text=args[6]; entries["r"].Text="5"; }
                    Field<CheckBox>(form, "live").Checked = expected != 0 && !pixels;
                    Field<CheckBox>(form, "report").Checked = expected == 0;
                    form.ShowInTaskbar = false;
                    form.Opacity = 0;
                    form.StartPosition = FormStartPosition.Manual;
                    form.Location = new Point(-20000, -20000);
                    form.Show();
                    var clock = Stopwatch.StartNew();
                    Invoke(form, "StartRun");
                    bool stopped = false;
                    var json = new JavaScriptSerializer();
                    int nextCheck = 0;
                    int chartChanges = 0;
                    double lastTime = double.NaN;
                    while (Field<EngineSession>(form, "session") != null)
                    {
                        Application.DoEvents();
                        var liveCurve = Field<LightPoint[]>(form, "lastCurve");
                        if (liveCurve != null && liveCurve.Length > 0 && liveCurve.Last().Mid != lastTime)
                        {
                            var window = Field<LightCurveForm>(form, "curveForm");
                            if (window == null || !window.Visible || window.Owner != null) throw new Exception("live chart must be visible as an independent window");
                            if (chartChanges == 0)
                            {
                                if (!window.TopMost || !window.ShowInTaskbar) throw new Exception("live chart must be independently accessible and pinned by default");
                                form.WindowState = FormWindowState.Minimized;
                                Application.DoEvents();
                            }
                            if (form.WindowState != FormWindowState.Minimized || !window.Visible || window.WindowState == FormWindowState.Minimized)
                                throw new Exception("minimizing the main window hid the live chart");
                            lastTime = liveCurve.Last().Mid;
                            chartChanges++;
                        }
                        if (clock.Elapsed.TotalSeconds > 180) throw new TimeoutException("No terminal event");
                        string path = Field<string>(form, "output");
                        if (expected != 0 && !pixels && path != null && !stopped && clock.ElapsedMilliseconds >= nextCheck)
                        {
                            nextCheck = (int)clock.ElapsedMilliseconds + 150;
                            string summary = Path.Combine(path, "result.json");
                            if (File.Exists(summary))
                            {
                                Dictionary<string,object> result;
                                try {
                                    using(var handle=new FileStream(summary,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
                                    using(var reader=new StreamReader(handle))result=json.Deserialize<Dictionary<string,object>>(reader.ReadToEnd());
                                } catch(IOException) { continue; }
                                if (Convert.ToInt32(result["frames"]) == expected)
                                {
                                    Invoke(form, "StopRun");
                                    stopped = true;
                                }
                            }
                        }
                        Thread.Sleep(10);
                    }
                    string output = Field<string>(form, "output");
                    string log = Field<TextBox>(form, "log").Text;
                    if (output == null || !log.Contains("结果已保存")) throw new Exception(log);
                    if (expected != 0)
                    {
                        if (pixels) {
                            var result=json.Deserialize<Dictionary<string,object>>(File.ReadAllText(Path.Combine(output,"result.json")));
                            if (!Equals(result["mode"],"offline_pixel") || Convert.ToInt32(result["frames"])!=expected ||
                                !Field<Button>(form,"openCurve").Visible || !Field<TableLayoutPanel>(form,"images").Visible)
                                throw new Exception("offline manual mode did not complete with visible image and chart controls");
                        }
                        var liveCurve = Field<LightPoint[]>(form, "lastCurve");
                        if (chartChanges < 2 || liveCurve == null || !liveCurve.Any(p => Stats.Finite(p.Raw))) throw new Exception("no live brightness updates");
                        string[] lastRow = File.ReadLines(Path.Combine(output,"lightcurve.csv")).Last().Split(',');
                        if (FieldImage.Utc(liveCurve.Last().Mid) != lastRow[2] || Math.Abs(liveCurve.Last().Raw - double.Parse(lastRow[8],FieldImage.Inv)) > 1e-6)
                            throw new Exception("live chart and saved photometry disagree");
                        if (!Field<Button>(form,"openReport").Enabled || !File.Exists(Path.Combine(output,"report.html"))) throw new Exception("report missing after manual stop");
                        var chart = Field<LightCurveForm>(form, "curveForm");
                        var snr = (Label)typeof(LightCurveForm).GetField("targetSnr", Private).GetValue(chart);
                        double noise, flux;
                        string signal = double.TryParse(lastRow[8], System.Globalization.NumberStyles.Float, FieldImage.Inv, out flux)
                            && double.TryParse(lastRow[9], System.Globalization.NumberStyles.Float, FieldImage.Inv, out noise)
                            && Stats.Finite(flux) && Stats.Finite(noise) && noise > 0 ? (flux/noise).ToString("0.0",FieldImage.Inv) : "—";
                        if (snr.Text != "目标 S/N " + signal) throw new Exception("floating target S/N disagrees with the last saved exposure");
                        form.WindowState = FormWindowState.Normal;
                        Application.DoEvents();
                        using (var image = new Bitmap(chart.Width,chart.Height))
                        {
                            chart.DrawToBitmap(image,new Rectangle(Point.Empty,chart.Size));
                            image.Save(Path.Combine(dest,"live-chart.png"),System.Drawing.Imaging.ImageFormat.Png);
                        }
                        Console.WriteLine("Chart updated " + chartChanges + " times. Last measurement agrees with CSV.");
                        var view = new JavaScriptSerializer { MaxJsonLength = 32 * 1024 * 1024 }
                            .Deserialize<Dictionary<string, object>>(File.ReadAllText(Path.Combine(output, "live-view.json")));
                        var rows = Field<Dictionary<string, Measurement[]>>(form, "objects");
                        var canvases = Field<SkyCanvas[]>(form, "canvases");
                        var details = Field<Label[]>(form, "details");
                        var chooser = Field<ComboBox>(form, "chooser");
                        for (int i = 0; i < 2; ++i)
                        {
                            var panel = (Dictionary<string, object>)view[i == 0 ? "raw" : "stack"];
                            foreach (string group in new[] { "stars", "asteroids" })
                            {
                                var entriesOnDisk = (System.Collections.IEnumerable)panel[group];
                                var measurements = entriesOnDisk.Cast<Dictionary<string, object>>().ToArray();
                                if (rows.Values.Count(r => r[i] != null && r[i].Asteroid == (group == "asteroids")) != measurements.Length)
                                    throw new Exception("Object count mismatch");
                                foreach (var entry in measurements)
                                {
                                    var m = new JavaScriptSerializer().ConvertToType<Measurement>(entry);
                                    var row = rows[m.Key][i];
                                    if (m.Detail() != row.Detail() || m.snr != row.snr || m.predicted_v != row.predicted_v)
                                        throw new Exception("Inspector disagrees with export");
                                    chooser.SelectedItem = m.Key;
                                    if (details[i].Text != m.Detail()) throw new Exception("Selection did not update");
                                }
                            }
                            var shape = ((System.Collections.IEnumerable)panel["shape"]).Cast<int>().ToArray();
                            var r0 = rows.Values.Select(r => r[i]).First(r => r != null);
                            double scale = Math.Min((double)canvases[i].Width / shape[1], (double)canvases[i].Height / shape[0]);
                            var point = new Point((int)((canvases[i].Width - shape[1] * scale) / 2 + (r0.x_px + .5) * scale),
                                (int)((canvases[i].Height - shape[0] * scale) / 2 + (r0.y_px + .5) * scale));
                            if (canvases[i].Nearest(point) == null) throw new Exception("Hit test failed");
                        }
                        chooser.SelectedItem = rows.Keys.FirstOrDefault(k => k.StartsWith("小行星")) ?? rows.Keys.First();
                        using (var image = new Bitmap(form.Width, form.Height)) {
                            form.DrawToBitmap(image, new Rectangle(Point.Empty, form.Size));
                            image.Save(Path.Combine(dest, "desktop.png"), System.Drawing.Imaging.ImageFormat.Png);
                        }
                    }
                    Console.OutputEncoding = Encoding.UTF8;
                    Console.WriteLine("{0:F2} seconds, result {1}", clock.Elapsed.TotalSeconds, output);
                    return 0;
                }
            }
            catch (Exception e) { Console.Error.WriteLine(e); return 1; }
        }
    }
}
