using System;
using System.Drawing;
using System.Linq;
using System.Collections.Generic;
using System.Windows.Forms;

namespace OccultOUC
{
    internal struct LightPoint
    {
        public double Mid, Raw, Relative, Seconds, Noise, Common, RelativeError, Cadence;
        public int Comparisons, Basis;
        public bool TrendBreak;
        public LightPoint(Exposure row) { Mid = row.Mid; Raw = row.Flux; Relative = row.Relative;
            Seconds=row.Seconds; Noise=row.Noise; Common=row.Common; RelativeError=row.RelativeError;
            Comparisons=row.Comparisons; Basis=row.Basis; TrendBreak=false; Cadence=0; }
    }

    // A complete centred boxcar only. Even-length windows are placed at their
    // mean exposure midpoint, never shifted onto the newest exposure's time.
    internal sealed class LightSmoother
    {
        readonly Queue<LightPoint> window = new Queue<LightPoint>();
        double raw, relative, time, origin;
        int nr, nd;
        LightPoint last;
        bool breakLine=true;
        public static int Points(double seconds) { return seconds > .040000000001 ? 5 :
            seconds > 0 ? (int)Math.Min(int.MaxValue,Math.Ceiling(.2 / seconds - 1e-9)) : 0; }
        public static bool Continuous(LightPoint a,LightPoint b)
        {
            return b.Mid>a.Mid && b.Mid-a.Mid<=1.7*Math.Max(Math.Max(a.Seconds,b.Seconds),Math.Max(a.Cadence,b.Cadence))+.002 && a.Basis==b.Basis;
        }
        public bool Add(LightPoint p,out LightPoint trend)
        {
            trend=new LightPoint();
            int count=Points(p.Seconds);
            if(count==0 || count>200000) return false;
            if(window.Count>0 && (!Continuous(last,p) || Math.Abs(p.Seconds-last.Seconds)>1e-8)) {
                window.Clear(); raw=relative=time=0;nr=nd=0;breakLine=true;
            }
            if(window.Count==0) origin=p.Mid;
            window.Enqueue(p); last=p; time+=p.Mid-origin;
            if(Stats.Finite(p.Raw)) {raw+=p.Raw;nr++;}
            if(Stats.Finite(p.Relative)) {relative+=p.Relative;nd++;}
            if(window.Count>count) {
                var old=window.Dequeue();time-=old.Mid-origin;
                if(Stats.Finite(old.Raw)) {raw-=old.Raw;nr--;}
                if(Stats.Finite(old.Relative)) {relative-=old.Relative;nd--;}
            }
            if(window.Count!=count) return false;
            trend=new LightPoint {Mid=origin+time/count,Raw=nr==count?raw/count:double.NaN,
                Relative=nd==count?relative/count:double.NaN,Seconds=p.Seconds,TrendBreak=breakLine};
            breakLine=false;
            return true;
        }
        public static LightPoint[] Smooth(LightPoint[] points)
        {
            var result=new List<LightPoint>();var smooth=new LightSmoother();LightPoint p;
            foreach(var v in points) if(smooth.Add(v,out p)) result.Add(p);
            return result.ToArray();
        }
        public const string Description="曝光 >40 ms：5 点平均；≤40 ms：累计曝光至少 200 ms。完整窗口居中，缺测、间断和参考切换处断开。";
    }

    // Keep the newest raw measurements for the display. A batch can correct
    // provisional samples when it acquires a new comparison-star reference.
    internal sealed class RecentLight
    {
        readonly LightPoint[] ring = new LightPoint[2048];
        int first, count;
        bool changed;
        long nextUpdate;
        public void Put(LightPoint p)
        {
            if (count > 0 && p.Mid <= ring[(first + count - 1) % ring.Length].Mid)
            {
                int lo = 0, hi = count - 1;
                while (lo <= hi)
                {
                    int mid = (lo + hi) / 2, slot = (first + mid) % ring.Length;
                    if (ring[slot].Mid == p.Mid) { ring[slot] = p; changed = true; return; }
                    if (ring[slot].Mid < p.Mid) lo = mid + 1; else hi = mid - 1;
                }
                return;
            }
            ring[(first + count) % ring.Length] = p;
            changed = true;
            if (count < ring.Length) count++; else first = (first + 1) % ring.Length;
        }
        public LightPoint[] TakeUpdate(long elapsedMilliseconds, bool force = false)
        {
            if (!force && (!changed || elapsedMilliseconds < nextUpdate)) return null;
            changed = false;
            nextUpdate = elapsedMilliseconds + 250;
            return Snapshot();
        }
        public LightPoint[] Snapshot()
        {
            var copy = new LightPoint[count];
            int left = Math.Min(count, ring.Length - first);
            Array.Copy(ring, first, copy, 0, left);
            Array.Copy(ring, 0, copy, left, count - left);
            return copy;
        }
    }

    internal struct FluxRange
    {
        public long Count;
        public double Min, Max, Sum;
        public void Add(double value)
        {
            if (!Stats.Finite(value)) return;
            Min = Count == 0 ? value : Math.Min(Min, value);
            Max = Count == 0 ? value : Math.Max(Max, value);
            Count++;
            Sum+=value;
        }
        public void Merge(FluxRange other)
        {
            if (other.Count == 0) return;
            Min = Count == 0 ? other.Min : Math.Min(Min, other.Min);
            Max = Count == 0 ? other.Max : Math.Max(Max, other.Max);
            Count += other.Count;
            Sum += other.Sum;
        }
    }

    internal struct FluxBin
    {
        public FluxRange Raw, Relative, SmoothRaw, SmoothRelative;
        public bool BreakRaw,BreakRelative;
        public void Add(LightPoint p) { Raw.Add(p.Raw); Relative.Add(p.Relative); }
        public void Trend(LightPoint p) { SmoothRaw.Add(p.Raw); SmoothRelative.Add(p.Relative);
            BreakRaw|=p.TrendBreak||!Stats.Finite(p.Raw);BreakRelative|=p.TrendBreak||!Stats.Finite(p.Relative); }
    }

    // The full-run image retains extrema, including single-frame dips, with fixed memory.
    // The original per-exposure measurements are independently saved in the CSV.
    internal sealed class LightHistory
    {
        public readonly FluxBin[] Bins = new FluxBin[1024];
        public double Start = double.NaN, End, Step = .01;
        readonly LightSmoother smoother=new LightSmoother();
        public void Add(LightPoint p)
        {
            if (double.IsNaN(Start)) Start = p.Mid;
            End = p.Mid;
            while (End - Start >= Step * Bins.Length)
            {
                for (int i = 0; i < Bins.Length / 2; i++)
                {
                    var merged = Bins[2*i];
                    merged.Raw.Merge(Bins[2*i+1].Raw);
                    merged.Relative.Merge(Bins[2*i+1].Relative);
                    merged.SmoothRaw.Merge(Bins[2*i+1].SmoothRaw);
                    merged.SmoothRelative.Merge(Bins[2*i+1].SmoothRelative);
                    merged.BreakRaw|=Bins[2*i+1].BreakRaw;merged.BreakRelative|=Bins[2*i+1].BreakRelative;
                    Bins[i] = merged;
                }
                Array.Clear(Bins, Bins.Length / 2, Bins.Length / 2);
                Step *= 2;
            }
            Bins[(int)((End - Start) / Step)].Add(p);
            LightPoint trend;
            if(smoother.Add(p,out trend)) Bins[Math.Max(0,Math.Min(Bins.Length-1,(int)((trend.Mid-Start)/Step)))].Trend(trend);
        }
    }

    internal static class LightPlot
    {
        public static string Tick(double seconds,double duration)
        {
            var utc=FieldImage.Epoch.AddSeconds(seconds);
            return utc.ToString(duration<2?"HH:mm:ss.fff":duration<30?"HH:mm:ss.ff":"HH:mm:ss",FieldImage.Inv);
        }
        public static void Draw(Graphics g, Size size, FluxBin[] bins, double start, double end, double step, bool relative, IList<CurveEvent> events=null,string customUnits=null, Color? nightInk=null, string emptyMessage=null)
        {
            g.Clear(nightInk.HasValue ? Color.Black : Color.White);
            Color dim = nightInk.HasValue ? Color.FromArgb(nightInk.Value.R/2,nightInk.Value.G/2,nightInk.Value.B/2) : Color.FromArgb(150,178,192);
            using (var font = new Font("Microsoft YaHei UI", 9))
            using (var title = new SolidBrush(nightInk ?? Color.Black))
            using (var labels = new SolidBrush(nightInk ?? Color.DimGray))
            using (var ink = new Pen(dim, 1.2f))
            using (var smoothInk = new Pen(nightInk ?? Color.FromArgb(207, 91, 18), 2f))
            using (var grid = new Pen(nightInk.HasValue ? Color.FromArgb(dim.R/2,dim.G/2,dim.B/2) : Color.FromArgb(224,230,234)))
            {
                var box = new Rectangle(76, 35, Math.Max(1, size.Width - 104), Math.Max(1, size.Height - 102));
                string units = customUnits ?? (relative ? "差分相对通量" : "目标净通量（ADU）");
                g.DrawString(units, font, title, 14, 9);
                var bounds = new FluxRange();
                foreach (var b in bins) bounds.Merge(relative ? b.Relative : b.Raw);
                if (bounds.Count == 0) { g.DrawString(emptyMessage ?? "尚无有效测量", font, labels, box); return; }
                double pad = bounds.Min == bounds.Max ? Math.Max(.01, Math.Abs(bounds.Min) * .025) : .045 * (bounds.Max - bounds.Min);
                double lo = bounds.Min - pad, hi = bounds.Max + pad, duration = Math.Max(0, end - start);
                Func<double,float> y = v => box.Bottom - (float)((v - lo) / (hi - lo) * box.Height);
                Func<double,float> xpos=t=>box.Left+(float)((t-start)/Math.Max(duration,1e-9))*box.Width;
                if(events!=null) foreach(var ev in events) {
                    if(ev.CloudOnly || ev.End<start || ev.Start>end)continue;
                    using(var shade=new SolidBrush(Color.FromArgb(35,nightInk ?? (ev.Status=="candidate"?Color.Green:Color.DarkOrange))))
                        g.FillRectangle(shade,xpos(Math.Max(start,ev.Start)),box.Top,Math.Max(2,xpos(Math.Min(end,ev.End))-xpos(Math.Max(start,ev.Start))),box.Height);
                }
                for (int i = 0; i <= 4; i++)
                {
                    float row = box.Bottom - i * box.Height / 4f, x = box.Left + i * box.Width / 4f;
                    g.DrawLine(grid, box.Left, row, box.Right, row);
                    g.DrawString((lo + (hi - lo) * i / 4).ToString("G4", FieldImage.Inv), font, labels, 4, row - 8);
                    if (duration > 0 || i == 0)
                    {
                        string label = Tick(start+duration*i/4,duration);
                        float width = g.MeasureString(label,font).Width;
                        g.DrawString(label,font,labels,Math.Min(size.Width-width-2,x-width/2),box.Bottom+3);
                    }
                }
                for (int i = 0; i < bins.Length; i++)
                {
                    var range = relative ? bins[i].Relative : bins[i].Raw;
                    if (range.Count == 0) continue;
                    float x = box.Left + (duration > 0 ? (float)(Math.Min(duration,(i + .5) * step) / duration) * box.Width : 0);
                    float top = y(range.Max), bottom = y(range.Min);
                    g.DrawLine(ink, x, top - .8f, x, bottom + .8f);
                }
                PointF? previous=null;
                for(int i=0;i<bins.Length;i++) {
                    var range=relative?bins[i].SmoothRelative:bins[i].SmoothRaw;
                    if(relative?bins[i].BreakRelative:bins[i].BreakRaw)previous=null;
                    if(range.Count==0) continue;
                    var p=new PointF(xpos(start+Math.Min(duration,(i+.5)*step)),y(range.Sum/range.Count));
                    if(previous.HasValue)g.DrawLine(smoothInk,previous.Value,p);
                    else g.DrawEllipse(smoothInk,p.X-.5f,p.Y-.5f,1,1);
                    previous=p;
                }
                string dates=FieldImage.Epoch.AddSeconds(start).ToString("yyyy-MM-dd");
                if(FieldImage.Epoch.AddSeconds(end).Date!=FieldImage.Epoch.AddSeconds(start).Date)dates+=" → "+FieldImage.Epoch.AddSeconds(end).ToString("yyyy-MM-dd");
                g.DrawString("UTC 时刻 · "+dates+(nightInk.HasValue?"    细线：逐帧测量　粗线：平滑趋势":"    蓝灰：逐帧测量　橙：平滑趋势"), font, labels, box.Left, box.Bottom + 29);
            }
        }
    }

    internal sealed class LightCurveForm : ObservingForm
    {
        sealed class Plot : Control
        {
            public LightPoint[] Points = new LightPoint[0];
            public bool Relative;
            public bool Mutual;
            public Color? Ink;
            public string Diagnosis;
            public List<CurveEvent> Candidates=new List<CurveEvent>();
            public Plot() { DoubleBuffered = true; ResizeRedraw = true; Dock = DockStyle.Fill; }
            protected override void OnPaint(PaintEventArgs e)
            {
                double start = Points.Length == 0 ? 0 : Points[0].Mid, end = Points.Length == 0 ? start : Points[Points.Length-1].Mid;
                var bins = new FluxBin[Math.Max(1, ClientSize.Width - 104)];
                double step = Math.Max(1e-9, (end-start)/bins.Length);
                foreach (var p in Points) bins[Math.Min(bins.Length-1,(int)((p.Mid-start)/step))].Add(p);
                foreach(var p in LightSmoother.Smooth(Points)) bins[Math.Min(bins.Length-1,Math.Max(0,(int)((p.Mid-start)/step)))].Trend(p);
                LightPlot.Draw(e.Graphics, ClientSize, bins, start, end, step, Relative,Candidates,Mutual?(Relative?"合成目标 / 比较卫星 · 通量比":"合成目标净通量（ADU/s）"):null, Ink, Diagnosis);
            }
        }
        readonly Plot plot = new Plot();
        readonly ComboBox units = new NightComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 145 };
        readonly Label status = new Label { AutoSize = true, Margin = new Padding(12,7,0,0) };
        readonly Label targetSnr = new Label { AutoSize = true, Text = "目标 S/N —", Margin = new Padding(8,7,3,0) };
        readonly CheckBox pinWindow = new NightCheckBox { AutoSize = true, Checked = true, Text = "置顶", Margin = new Padding(8,6,3,0) };
        readonly Label eventStatus=new Label {Dock=DockStyle.Bottom,Height=70,Padding=new Padding(10,2,5,2)};
        readonly Label measurementStatus=new Label {Dock=DockStyle.Bottom,AutoSize=true,Padding=new Padding(10,2,5,2)};
        DateTime nextAnalysis;
        readonly bool mutual;
        public LightCurveForm(bool mutualMode=false)
        {
            mutual=plot.Mutual=mutualMode;
            Text = "目标实时光变 · OccultOUC";
            ShowInTaskbar = true;
            TopMost = pinWindow.Checked;
            pinWindow.CheckedChanged += delegate { TopMost = pinWindow.Checked; };
            MinimumSize = new Size(585,300);
            ClientSize = new Size(785,380);
            Font = new Font("Microsoft YaHei UI", 9);
            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8,5,5,3) };
            units.Items.AddRange(new object[] { "自动选择通量", mutual?"目标/比较通量比":"差分相对通量", mutual?"目标通量（ADU/s）":"目标净通量（ADU）" });
            units.SelectedIndex = 0;
            units.SelectedIndexChanged += delegate { UpdatePlot(); };
            bar.Controls.AddRange(new Control[] { units, targetSnr, pinWindow, status });
            Controls.Add(plot); Controls.Add(bar); Controls.Add(measurementStatus); Controls.Add(eventStatus);
        }
        protected override bool ShowWithoutActivation { get { return true; } }
        public void SetInk(Color? ink) { plot.Ink = ink; NightDisplay.Apply(this, ink); }
        public void SetDiagnosis(string text) { plot.Diagnosis = text; measurementStatus.Text=text; UpdatePlot(); }
        public void SetPoints(LightPoint[] points) {
            plot.Points = points;
            double snr = double.NaN;
            if (points.Length > 0) {
                var latest = points[points.Length - 1];
                if (Stats.Finite(latest.Raw) && Stats.Finite(latest.Noise) && latest.Noise > 0)
                    snr = latest.Raw / latest.Noise;
            }
            targetSnr.Text = "目标 S/N " + (Stats.Finite(snr) ? snr.ToString("0.0", FieldImage.Inv) : "—");
            if (points.Length==0) { eventStatus.Text=""; UpdatePlot(); return; }
            if(DateTime.UtcNow>=nextAnalysis) {
                nextAnalysis=DateTime.UtcNow.AddSeconds(1);
                plot.Candidates=mutual?new List<CurveEvent>():CurveAnalysis.Analyze(points,false);
                var last=plot.Candidates.LastOrDefault(v=>!v.CloudOnly)??plot.Candidates.LastOrDefault();
                eventStatus.Text=LightSmoother.Description+Environment.NewLine+(last==null?"当前窗口未发现显著减光；全程判定将在结束报告中保存。":"实时暂定："+last.Caption());
                if(mutual)eventStatus.Text=LightSmoother.Description+Environment.NewLine+"卫星互掩：显示最近逐帧亮度；结束后保存全程曲线、检验曲线和渐变减光区段。";
            }
            UpdatePlot();
        }
        void UpdatePlot()
        {
            var points = plot.Points;
            plot.Relative = units.SelectedIndex == 1 || (units.SelectedIndex == 0 && points.Any(p => Stats.Finite(p.Relative)));
            measurementStatus.Visible = !string.IsNullOrEmpty(plot.Diagnosis) && points.Any(p => Stats.Finite(plot.Relative ? p.Relative : p.Raw));
            if (points.Length == 0) status.Text = "等待目标测量";
            else
            {
                var p = points[points.Length-1];
                double value = plot.Relative ? p.Relative : p.Raw;
                status.Text = FieldImage.Utc(p.Mid).Substring(11) + "    " +
                    (Stats.Finite(value) ? value.ToString("G5", FieldImage.Inv) + (plot.Relative ? " 相对通量" : mutual?" ADU/s":" ADU") : "缺测") +
                    "    最近 " + points.Length + " 帧";
            }
            plot.Invalidate();
        }
    }
}
