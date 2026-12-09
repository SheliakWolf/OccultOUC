// Build alongside desktop sources with /define:ARRIVAL_BENCHMARK /main:OccultOUC.ArrivalBenchmark.
// Arguments: application root, FITS folder, new working folder, x, y, radius, skip, take.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace OccultOUC
{
    internal static class ArrivalBenchmark
    {
        static readonly Stopwatch clock = new Stopwatch();
        static double[] mid, ready, measured, painted;
        static int displayed;

        internal static void Measured(double utc)
        {
            int i=Array.BinarySearch(mid,utc);
            if (i>=0) measured[i]=clock.Elapsed.TotalMilliseconds;
        }

        internal static void Painted(double utc)
        {
            int last=Array.BinarySearch(mid,utc);
            double now=clock.Elapsed.TotalMilliseconds;
            while (displayed<=last) painted[displayed++]=now;
        }

        static T Field<T>(MainForm form,string name)
        {
            return (T)typeof(MainForm).GetField(name,BindingFlags.Instance|BindingFlags.NonPublic).GetValue(form);
        }

        [STAThread]
        static int Main(string[] args)
        {
            try {
                string app=Path.GetFullPath(args[0]), dest=Path.GetFullPath(args[2]);
                string incoming=Path.Combine(dest,"camera"), output=Path.Combine(dest,"result");
                if (Directory.Exists(dest)) throw new IOException("Use a fresh benchmark folder");
                Directory.CreateDirectory(incoming); Directory.CreateDirectory(output);
                Kernels.Load(app);
                var files=Directory.GetFiles(args[1]).Where(OfflineSequence.IsFits)
                    .OrderBy(s=>s,StringComparer.OrdinalIgnoreCase).Skip(int.Parse(args[6])).Take(int.Parse(args[7]))
                    .Select(s=>new {Path=s, Mid=FieldImage.Read(s,true).Midpoint}).OrderBy(f=>f.Mid).ToArray();
                mid=files.Select(f=>f.Mid).ToArray();
                int n=mid.Length, burst=n/2, last=burst+Math.Min(64,n/4)-1;
                if(n<40) throw new ArgumentException("Need at least 40 FITS");
                ready=new double[n]; measured=new double[n]; painted=new double[n];
                Application.EnableVisualStyles();
                using (var form=new MainForm(Path.Combine(app,"OccultOUC.exe"),Path.Combine(dest,"settings.json"))) {
                    var e=Field<Dictionary<string,TextBox>>(form,"entries");
                    e["source"].Text=incoming; e["dest"].Text=output;
                    e["x"].Text=args[3]; e["y"].Text=args[4]; e["r"].Text=args[5];
                    e["update_seconds"].Text="1"; e["idle_stop"].Text="";
                    Field<CheckBox>(form,"live").Checked=true;
                    form.Opacity=0; form.ShowInTaskbar=false; form.Show();
                    typeof(MainForm).GetMethod("StartRun",BindingFlags.NonPublic|BindingFlags.Instance).Invoke(form,null);
                    var engine=Field<EngineSession>(form,"session");
                    if(engine==null) throw new Exception("Engine did not start");
                    // Capture when the observer's status label paints each transition.
                    var eventPaints=new List<string>();
                    string previousState=null;
                    var label=Field<Label>(form,"curveLabel");
                    label.Paint+=delegate {
                        string text=label.Text;
                        int prefix=text.LastIndexOf(" · ",StringComparison.Ordinal);
                        if(prefix<0 || !text.EndsWith(".fits",StringComparison.OrdinalIgnoreCase)) return;
                        int start=text.LastIndexOf("减光开始",StringComparison.Ordinal);
                        start=Math.Max(start,text.LastIndexOf("减光持续",StringComparison.Ordinal));
                        start=Math.Max(start,text.LastIndexOf("亮度恢复",StringComparison.Ordinal));
                        if(start<0) return;
                        string state=text.Substring(start);
                        if(state!=previousState) eventPaints.Add(clock.Elapsed.TotalMilliseconds.ToString("F3",FieldImage.Inv)+"\t"+state);
                        previousState=state;
                    };
                    clock.Start();
                    var writer=Task.Run(delegate {
                        for(int i=0;i<n;i++) {
                            // Preserve camera cadence around a queued burst; give the queue time to empty.
                            double due=(mid[i]-mid[0])*1000+500;
                            if(i>=burst && i<=last) due=(mid[burst]-mid[0])*1000+500;
                            if(i>last) due+=1500;
                            string path=Path.Combine(incoming,Path.GetFileName(files[i].Path));
                            File.Copy(files[i].Path,path+".part");
                            while(clock.Elapsed.TotalMilliseconds<due) Thread.Sleep(1);
                            File.Move(path+".part",path);
                            ready[i]=clock.Elapsed.TotalMilliseconds;
                        }
                    });
                    bool stopped=false;
                    while(Field<EngineSession>(form,"session")!=null) {
                        Application.DoEvents();
                        if(writer.IsFaulted) writer.Wait();
                        if(!stopped && writer.IsCompleted && clock.Elapsed.TotalMilliseconds>ready[n-1]+1200) {
                            engine.Stop(); stopped=true;
                        }
                        if(clock.Elapsed.TotalSeconds>180+mid[n-1]-mid[0]) throw new TimeoutException();
                        Thread.Sleep(5);
                    }
                    writer.Wait();
                    if(displayed<n) {
                        var chart=Field<LightCurveForm>(form,"curveForm");
                        if(chart!=null) chart.Refresh();
                    }
                    if(displayed!=n || measured.Any(t=>t==0))
                        throw new Exception("Incomplete display or measurement: "+displayed+"/"+n);
                    double[] latency=painted.Select((t,i)=>t-ready[i]).OrderBy(t=>t).ToArray();
                    int finished=0, peak=0;
                    for(int i=0;i<n;i++) {
                        while(finished<i && measured[finished]<=ready[i]) finished++;
                        peak=Math.Max(peak,i+1-finished);
                    }
                    Console.WriteLine("frames={0} paintP95_ms={1:F1} backlog={2} drain_ms={3:F1} peak_MiB={4:F2}",
                        n,latency[(int)Math.Ceiling(.95*n)-1],peak,measured[last]-ready[last],
                        Process.GetCurrentProcess().PeakWorkingSet64/1048576.0);
                    var metrics=Enumerable.Range(0,n).Select(i=>string.Join(",",new[]{
                        Path.GetFileName(files[i].Path),ready[i].ToString("F3",FieldImage.Inv),
                        measured[i].ToString("F3",FieldImage.Inv),painted[i].ToString("F3",FieldImage.Inv)}));
                    File.WriteAllLines(Path.Combine(dest,"timing.csv"),new[]{"file,ready_ms,measured_ms,painted_ms"}.Concat(metrics));
                    File.WriteAllLines(Path.Combine(dest,"event-paints.tsv"),eventPaints);
                    File.WriteAllText(Path.Combine(dest,"observer.log"),Field<TextBox>(form,"log").Text);
                    foreach(var f in files) File.Delete(Path.Combine(incoming,Path.GetFileName(f.Path)));
                }
                return 0;
            } catch(Exception ex) {Console.Error.WriteLine(ex);return 1;}
        }
    }
}
