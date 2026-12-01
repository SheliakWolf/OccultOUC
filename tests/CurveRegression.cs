using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;

namespace OccultOUC
{
    internal static class CurveRegression
    {
        static int checks;
        static void Check(bool ok,string text) {if(!ok)throw new Exception(text);checks++;}
        static LightPoint[] Series(double ex,int n,double noise,Func<double,double> target,Func<double,double> cloud=null)
        {
            var rng=new Random(19487);var p=new LightPoint[n];
            for(int i=0;i<n;i++) {
                double t=i*ex,c=cloud==null?1:cloud(t),v=target(t)+noise*Math.Sqrt(-2*Math.Log(1-rng.NextDouble()))*Math.Cos(2*Math.PI*rng.NextDouble());
                p[i]=new LightPoint {Mid=1794355195+t,Seconds=ex,Raw=v*c*10000,Relative=v,Common=c,
                    Noise=noise*10000,RelativeError=noise,Comparisons=4};
            }
            return p;
        }
        static void Print(string name,IList<CurveEvent> events) {
            Console.WriteLine(name+": "+string.Join(" | ",events.Select(e=>e.Caption()+" "+e.Note)));
        }
        static int Main(string[] args)
        {
            try {
                Kernels.Load(Path.GetFullPath(args[0]));Directory.CreateDirectory(args[1]);
                foreach(double ex in new[]{.12,.041,.04,.03,.025,.02,.001}) {
                    int window=LightSmoother.Points(ex);
                    Check(ex>.04?window==5:window*ex>=.2-1e-9 && (window-1)*ex<.2,"exposure-based smoothing "+ex);
                    var p=Series(ex,Math.Max(250,2*window+10),0,t=>t);
                    var smooth=LightSmoother.Smooth(p);
                    Check(smooth.Length==p.Length-window+1,"complete windows only");
                    Check(Math.Abs(smooth[0].Mid-(p[0].Mid+p[window-1].Mid)/2)<1e-6,"true temporal centering");
                    Check(Math.Abs(smooth[0].Relative-ex*(window-1)/2)<1e-8,"arithmetic trend");
                    p[window].Relative=double.NaN;
                    Check(LightSmoother.Smooth(p).Count(v=>!Stats.Finite(v.Relative))==window,"no smoothing over missing values");
                }
                var doubleDip=Series(.02,1600,.025,t=>t>=8&&t<8.6?.35:t>=9&&t<9.5?.72:1);
                var events=CurveAnalysis.Analyze(doubleDip);Print("two unequal dips",events);
                var candidates=events.Where(e=>e.Status=="candidate").ToArray();
                Check(candidates.Length==2,"two partial occultations retained separately");
                Check(candidates.All(e=>e.Depth>0&&e.Depth<1)&&Math.Abs(candidates[1].Depth-.28)<.04,"free residual light");
                Check(Math.Abs(candidates[0].Start-doubleDip[400].Mid)<.04,"unsmoothed ingress");
                var cloud=Series(.02,1600,.025,t=>1,t=>t>8&&t<12?.45:1);
                events=CurveAnalysis.Analyze(cloud);Print("cloud",events);
                Check(events.Any(e=>e.Status=="cloud")&&!events.Any(e=>e.Status=="candidate"),"common cloud is not occultation");
                var mixed=Series(.02,1600,.025,t=>t>9&&t<9.6?.65:1,t=>t>8&&t<12?.45:1);
                events=CurveAnalysis.Analyze(mixed);Print("cloud plus dip",events);
                Check(events.Any(e=>!e.CloudOnly&&e.Status=="review"),"cloud coincidence retained for review");
                // A weak transparency trough surrounds a much deeper short target dip.
                // One anomalously bright measurement used to make both flanks look dark.
                var spike=Series(.025,1600,.035,t=>t>=15&&t<16.125?.18:t<16.125?.95:1,
                    t=>t>=5&&t<20?.95:1);
                for(int width=1;width<=2;width++) {
                    spike[319+width].Relative=2.8;
                    foreach(bool fit in new[]{false,true}) {
                        events=CurveAnalysis.Analyze(spike,fit);
                        var target=events.Where(e=>!e.CloudOnly).ToArray();
                        Check(target.Length==1 && target[0].Status=="candidate" && target[0].Count==45,
                            "isolated bright outlier does not invent dim intervals; weak transparency preserves target");
                        Check(Math.Abs(target[0].Start-spike[600].Mid)<.03 && target[0].RawDrop>.7 &&
                            Math.Abs(target[0].CloudDrop)<.02 && events.Any(e=>e.CloudOnly),
                            "both target and comparisons corroborate local contacts");
                    }
                }
                var uncorroborated=spike.ToArray();
                for(int i=0;i<uncorroborated.Length;i++)uncorroborated[i].Raw=10000*uncorroborated[i].Common;
                Check(CurveAnalysis.Scan(uncorroborated).Any(e=>!e.CloudOnly && e.Status=="review"),
                    "weak comparison coincidence still reviewed without a raw target dip");
                var one=Series(.12,600,.02,t=>Math.Abs(t-30)<.01?.05:1);
                events=CurveAnalysis.Analyze(one);Print("single",events);
                Check(!events.Any(e=>e.Status=="candidate")&&events.Any(e=>e.Status=="single"),"single exposure is ambiguous");
                var gap=Series(.02,1000,.02,t=>t>9&&t<11?.2:1);
                gap[450].Relative=gap[450].Raw=double.NaN;
                events=CurveAnalysis.Analyze(gap);Print("gap at ingress",events);
                Check(events.All(e=>e.Status!="candidate")&&events.Any(e=>e.OpenStart),"no invented ingress through gap");
                var noRefs=Series(.02,1000,.02,t=>t>9&&t<11?.2:1);
                for(int i=0;i<noRefs.Length;i++)noRefs[i].Comparisons=1;
                Check(CurveAnalysis.Analyze(noRefs).All(e=>e.Status!="candidate"),"one comparison cannot exclude cloud");
                var normalization=Series(.02,1000,.025,t=>t>9&&t<11?.7:1,t=>t>9&&t<11?1.4:1);
                Check(CurveAnalysis.Analyze(normalization).Any(e=>e.Status=="review"&&!e.CloudOnly),"bright comparison normalization artefact flagged");
                var closePair=Series(.02,1000,.02,t=>(t>=9&&t<9.4)||(t>=9.42&&t<9.8)?.3:1);
                Check(CurveAnalysis.Analyze(closePair).Count(e=>!e.CloudOnly)==2,"one-frame recovery separates high SNR events");
                var longDip=Series(.02,1000,.025,t=>t>3&&t<17?.5:1);
                Check(CurveAnalysis.Analyze(longDip).Any(e=>e.Status=="candidate"&&e.End-e.Start>13),"long dip may occupy most of recording");
                var expChange=Series(.02,1000,.02,t=>1);
                for(int i=500;i<1000;i++){expChange[i].Seconds=.04;expChange[i].Common=2;expChange[i].Raw*=2;}
                Check(!CurveAnalysis.Analyze(expChange).Any(),"exposure change is not a cloud or occultation");
                var shallow=Series(.02,2000,.08,t=>t>10&&t<12?.9:1);
                Check(CurveAnalysis.Analyze(shallow).Any(e=>e.Status=="candidate"&&e.Depth<.2),"shallow low per-frame SNR interval");
                for(int i=0;i<12;i++) {
                    var noise=Series(.02,1000+i*7,.05,t=>1);
                    Check(!CurveAnalysis.Analyze(noise).Any(e=>e.Status=="candidate"),"quiet control "+i);
                }
                var longRun=Series(.02,22000,.02,t=>t>162&&t<166?.4:t>284&&t<285?.7:1);
                events=CurveAnalysis.Scan(longRun);Print("chunk boundary",events);
                Check(events.Count(e=>e.Status=="candidate")==2,"overlap preserves boundary event once");
                Check(LightPlot.Tick(doubleDip[0].Mid,32)=="23:59:55" && LightPlot.Tick(doubleDip[400].Mid,32)=="00:00:03","UTC midnight labels");
                var history=new LightHistory();foreach(var p in doubleDip)history.Add(p);
                using(var bmp=new Bitmap(1200,420))using(var g=Graphics.FromImage(bmp)) {
                    LightPlot.Draw(g,bmp.Size,history.Bins,history.Start,history.End,history.Step,true,CurveAnalysis.Analyze(doubleDip));
                    bmp.Save(Path.Combine(args[1],"two-events.png"));
                }
                var timer=Stopwatch.StartNew();
                for(int i=0;i<10;i++)CurveAnalysis.Analyze(Series(.02,2048,.04,t=>1),false);
                Console.WriteLine("recent analysis mean ms="+timer.Elapsed.TotalMilliseconds/10);
                timer.Restart();CurveAnalysis.Scan(longRun);Console.WriteLine("22000-sample report scan ms="+timer.Elapsed.TotalMilliseconds);
                if(args.Length>2) {
                    var real=CurveAnalysis.Read(args[2]).ToArray();
                    for(int i=0;i<real.Length;i++){if(!Stats.Finite(real[i].Seconds))real[i].Seconds=.12;if(real[i].Comparisons==0)real[i].Comparisons=8;}
                    events=CurveAnalysis.Scan(real);Print("44232",events);
                    var known=events.Single(e=>!e.CloudOnly && e.Start>1793625530 && e.Start<1793625531);
                    Check(known.Status=="review"&&known.Depth>.9&&known.End-known.Start<.6,"44232 deep event isolated and transparency caveat retained");
                    Check(events.Where(e=>!e.CloudOnly&&e.Start>1793625569&&e.Start<1793625570).All(e=>e.Status=="review"),"44232 comparison-brightening dip flagged");
                }
                if(args.Length>3) {
                    events=CurveAnalysis.Scan(CurveAnalysis.Read(args[3]));
                    var target=events.Where(e=>!e.CloudOnly).Single();
                    Check(target.Status=="candidate" && target.Count==45 && target.Depth>.78 && target.Depth<.85,
                        "23070 has one target candidate and no dim plateaus next to the spike");
                    Check(Math.Abs(target.Start-FieldImage.Unix("2026-11-11T12:12:14.507Z"))<.025 &&
                        Math.Abs(target.End-FieldImage.Unix("2026-11-11T12:12:15.639Z"))<.025 &&
                        Math.Abs(target.CloudDrop)<.03 && target.RawDrop>.75, "23070 GPS contacts and independent target drop");
                }
                Console.WriteLine("PASS "+checks+" curve checks");return 0;
            }catch(Exception e){Console.Error.WriteLine(e);return 1;}
        }
    }
}
