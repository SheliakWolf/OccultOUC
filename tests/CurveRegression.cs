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
        static void HotPixels() {
            const int w=64;var xy=new[]{32.2,32.1};var rng=new Random(34571);
            var blank=new float[w*w];for(int i=0;i<blank.Length;i++)blank[i]=(float)(100+rng.NextDouble()*.8);
            long wing=((long)32<<32)+38,core=((long)32<<32)+32;
            var truth=new List<double>();var clean=new List<double>();var timer=new Stopwatch();double offMs=0,onMs=0;
            for(int level=1;level<=10;level++) {
                var f=(float[])blank.Clone();xy[0]=32+level*.035;
                for(int j=23;j<=41;j++)for(int i=23;i<=41;i++)f[j*w+i]+=(float)(100*level*Math.Exp(-((i-xy[0])*(i-xy[0])+(j-xy[1])*(j-xy[1]))/2));
                var flux=new double[1];var err=new double[1];var flags=new byte[1];var d=new double[12];
                Action<long[],double> measure=(bad,sat)=>{int rc=Kernels.measure_apertures_v2(f,w,w,xy,(UIntPtr)1,7,1,sat,0,flux,err,flags,bad,bad.Length,xy,1,0,0,d);Check(rc==0,"ROI kernel");};
                measure(new long[0],65535);double baseline=flux[0]; truth.Add(baseline);
                Kernels.measure_apertures(f,w,w,xy,(UIntPtr)1,7,1,65535,0,flux,err,flags);Check(flux[0]==baseline,"disabled equals original");
                measure(new[]{wing},65535);Check(d[9]==0&&flux[0]==baseline,"clean core preserved");
                f[32*w+38]+=40;timer.Restart();for(int t=0;t<50;t++)measure(new long[0],65535);offMs+=timer.Elapsed.TotalMilliseconds;
                timer.Restart();for(int t=0;t<50;t++)measure(new[]{wing},65535);onMs+=timer.Elapsed.TotalMilliseconds;
                Check(d[9]==1&&d[10]<0&&Math.Abs(flux[0]-baseline)<=2*err[0],"certified isolated wing");
                clean.Add(flux[0]);f[32*w+26]+=40;measure(new[]{wing},65535);Check(d[11]==2&&d[9]==0,"second uncertified spike veto");
                f[32*w+26]-=40;measure(new[]{wing},130);Check(d[9]==0,"saturated star protected");
                f=(float[])blank.Clone();f[32*w+32]+=200;f[32*w+48]+=180;
                measure(new[]{((long)32<<32)+48},65535);Check(d[8]>=1&&d[9]==0,"background spike already clipped or protected");
                int border=1;var edgeXy=new[]{1.0,1.0};var edgeMap=new[]{((long)border<<32)+border};
                Kernels.measure_apertures_v2(f,w,w,edgeXy,(UIntPtr)1,7,1,65535,0,flux,err,flags,edgeMap,1,edgeXy,1,0,0,d);
                Check(flags[0]!=0&&d[9]==0,"edge ROI never repaired");
                f=(float[])blank.Clone();f[32*w+32]+=200;measure(new[]{core},65535);Check(d[8]==1&&d[9]==0,"undersampled core warning");
            }
            double slope=Enumerable.Range(0,10).Sum(i=>(i-4.5)*(clean[i]-clean.Average()))/
                Enumerable.Range(0,10).Sum(i=>(i-4.5)*(truth[i]-truth.Average()));
            double depthDiff=Math.Abs(clean[1]/clean[9]-truth[1]/truth[9]);
            Check(Math.Abs(slope-1)<.005&&depthDiff<.005,"cleaned flux slope and dip depth");
            Console.WriteLine("hot pixel slope ratio={0:F8} depth_error_pp={1:F6} disabled_us={2:F2} enabled_us={3:F2}",slope,100*depthDiff,offMs*2,onMs*2);
        }
        static void EvidenceModels() {
            for(int k=1;k<=5;k++){
                int length=k;var p=Series(1,128,.009,t=>t>=64&&t<64+length?.3:1);
                var ev=CurveAnalysis.Final(p).Single(x=>!x.CloudOnly);
                Check(ev.Fap<=.01&&ev.D95==null&&ev.CloudLabel=="证据不足","global short pulse "+k);
            }
            var stairs=Series(1,160,.005,t=>t<60||t>=88?1:t<66?.7:t<80?.2:.5);
            var step=CurveAnalysis.Final(stairs).Single(x=>x.Model=="double_step");
            Check(step.Steps.Length==4&&step.StepDepths.Length==2&&step.Steps.SequenceEqual(step.Steps.OrderBy(x=>x)),"resolved four contacts");
            var doubleDip=Series(1,160,.008,t=>t>=50&&t<60||t>=67&&t<77?.3:1);
            var events=CurveAnalysis.Final(doubleDip).Where(x=>!x.CloudOnly).ToArray();
            Check(events.Length==2&&events[0].Id!=events[1].Id&&events.All(x=>x.Model=="box"),"two recovered events");
            var cloud=Series(1,100,.01,t=>t>=48&&t<52?.35:1,t=>t>=48&&t<52?.7:1);
            for(int i=0;i<cloud.Length;i++){
                var d=cloud[i].Diagnostics=new double[5*12];bool dip=i>=48&&i<52;
                for(int j=0;j<5;j++){int z=12*j;d[z]=j%2;d[z+1]=j/2;d[z+2]=dip?500:1000;d[z+3]=8;
                    d[z+4]=dip?120:100;d[z+5]=dip?4:1;d[z+6]=dip?4:2;d[z+7]=dip?1:.1;}
            }
            var drift=Series(1,130,.012,t=>t>=57&&t<68?.4:1);
            for(int i=0;i<drift.Length;i++){var d=drift[i].Diagnostics=new double[5*12];
                for(int j=0;j<5;j++){int z=12*j,x=(j-1)&1,y=(j-1)>>1;d[z]=x;d[z+1]=y;
                    d[z+2]=j>0&&i==58+2*x+3*y?500:1000;d[z+3]=5;d[z+4]=100;d[z+5]=1;d[z+6]=2;d[z+7]=.1;}}
            var plane=CurveAnalysis.Final(drift).Single(x=>!x.CloudOnly);
            Check(Convert.ToDouble(plane.Evidence["drift_loo_frames"])<1e-8&&plane.Evidence["drift_loo_frames"]!=null,"leave-one-star-out spatial drift");
            var polluted=CurveAnalysis.Final(cloud).Single(x=>!x.CloudOnly);
            Check(polluted.CloudScore>99&&polluted.CloudLabel=="疑似云干扰·待复核"&&polluted.Fap<=.01,"independent cloud evidence and short dip");
        }
        static double Gaussian(Random rng){return Math.Sqrt(-2*Math.Log(1-rng.NextDouble()))*Math.Cos(2*Math.PI*rng.NextDouble());}
        static void Calibration(int seed) {
            const int trials=1000,n=100;
            int falseAlarms=0,left=0,right=0,valid=0;
            System.Threading.Tasks.Parallel.For(0,trials,new System.Threading.Tasks.ParallelOptions{MaxDegreeOfParallelism=6},trial=>{
                var rng=new Random(seed+trial*431);
                var y=new double[n];var err=Enumerable.Repeat(.025,n).ToArray();var mask=Enumerable.Repeat((byte)1,n).ToArray();
                for(int i=0;i<n;i++)y[i]=1+err[i]*Gaussian(rng);
                var scores=new double[n*5];var nulls=new double[1999];
                Kernels.ste_search(y,err,mask,n,trial+1000,1999,nulls,scores);double best=scores.Max();
                if((1+nulls.Count(v=>v>=best))/2000.0<=.01)System.Threading.Interlocked.Increment(ref falseAlarms);
                double d=32+rng.NextDouble()*.6-.3,r=64+rng.NextDouble()*.6-.3;
                double[] t=Enumerable.Range(0,n).Select(i=>(double)i).ToArray(),ex=Enumerable.Repeat(1.0,n).ToArray(),ans=new double[7];
                for(int i=0;i<n;i++)y[i]=1-.4*Math.Max(0,Math.Min(i+.5,r)-Math.Max(i-.5,d))+err[i]*Gaussian(rng);
                int ok=Kernels.contact_interval(t,ex,y,err,n,new[]{31.0,33.0,63.0,65.0},trial+717,ans);
                if(ok>0){System.Threading.Interlocked.Increment(ref valid);
                    if(ans[3]<=d&&d<=ans[4])System.Threading.Interlocked.Increment(ref left);
                    if(ans[5]<=r&&r<=ans[6])System.Threading.Interlocked.Increment(ref right);}
            });
            Console.WriteLine("independent trials={0} false alarms={1} identifiable={2} D95 covered={3} R95 covered={4}",trials,falseAlarms,valid,left,right);
            Func<double,int,int,bool> covers=(p,hits,total)=>Math.Abs(hits-total*p)<=1.96*Math.Sqrt(total*p*(1-p));
            Check(covers(.01,falseAlarms,trials)&&covers(.95,left,valid)&&covers(.95,right,valid),"Wilson 95% interval includes nominal level");
        }
        static void MilestoneA()
        {
            var messages=new List<EngineEvent>();
            var progress=new RunProgress(messages.Add);
            progress.Intake(4,1,.75);
            progress.Measure(1,double.NaN,double.NaN,"GUIDE_LOST");
            string status=messages.Last().diagnosis;
            Check(status.Contains("完整待处理 4") && status.Contains("相机写入") && status.Contains("失锁"),
                "incomplete file, backlog and invalid measurement coexist");
            progress.Intake(0,0,0);
            Check(messages.Last().diagnosis.Contains("等待相机下一帧") && !messages.Last().diagnosis.Contains("完整待处理"),
                "drained queue");
            progress.EndIntake();
            Check(!messages.Last().diagnosis.Contains("等待相机"),"finished intake clears camera state");

            var live=new List<string>(); var revisions=new List<string>();
            var window=new DipWindow((change,key,rev)=>(rev?revisions:live).Add(key+" "+change));
            var points=Series(.025,40,0,t=>1);
            Action<int,double,bool> add=(i,v,realtime)=>{
                var p=points[i]; p.Relative=v; p.RelativeError=.015;
                window.Add(p,"frame"+i,realtime);
            };
            for(int i=0;i<22;i++) {add(i,1,true);add(i,1,false);}
            window.Commit(points[21].Mid);
            for(int i=22;i<=28;i++) add(i,i<=25?.25:1,true);
            Check(live.Count==3 && live.All(v=>v.StartsWith("frame22 ")) &&
                live[0].Contains("开始") && live[1].Contains("持续") && live[2].Contains("恢复"),
                "three causal transitions before next UI refresh");
            for(int i=22;i<=28;i++) add(i,i>=23 && i<=25?.25:1,false);
            window.Commit(points[28].Mid);
            Check(live.Count==3 && revisions.Count==1 && revisions[0].StartsWith("frame22 ") &&
                revisions[0].Contains(FieldImage.Utc(points[23].Mid)),"shifted ingress revises original id");
            for(int i=29;i<35;i++) add(i,i==30?.3:1,true);
            for(int i=29;i<35;i++) add(i,1,false);
            window.Commit(points[34].Mid);
            Check(revisions.Last().Contains("frame30 撤销"),"retracted dip is explicit");
            // Replaying an unchanged window emits no second alert. If the second
            // solution resolves two events, preserve the provisional parent ID.
            live.Clear(); revisions.Clear();
            window=new DipWindow((change,key,rev)=>(rev?revisions:live).Add(key+" "+change));
            for(int i=0;i<22;i++) {add(i,1,true);add(i,1,false);}
            window.Commit(points[21].Mid);
            for(int i=22;i<26;i++) {add(i,.25,true);add(i,.25,false);}
            window.Commit(points[25].Mid);
            Check(live.Count==2 && revisions.Count==0,"identical committed history produces no second onset");
            for(int i=26;i<36;i++) add(i,i<32?.25:1,true);
            for(int i=26;i<36;i++) add(i,i>=28 && i<32?.25:1,false);
            window.Commit(points[35].Mid);
            Check(revisions.Any(s=>s.StartsWith("frame22 ")) &&
                revisions.Any(s=>s.StartsWith("frame28 ") && s.Contains("来源 frame22")),
                "split correction keeps both contact identities and parent");

            var detector=new LiveDip();
            foreach(var p in points.Take(22)) detector.Add(p,"base");
            var drop=points[22]; drop.Relative=.1;
            Check(detector.Add(drop,"first").Contains("开始"),"baseline established");
            drop.Mid+=2;
            Check(detector.Add(drop,"after gap").Contains("边界未定"),"gap closes unsupported boundary");
            drop.Basis++; drop.Mid+=.025;
            Check(detector.Add(drop,"new basis")==null,"new basis requires fresh baseline");

            var readout=new LiveDip();
            for(int i=0;i<23;i++) {
                var p=points[i]; p.Mid=points[0].Mid+i*.1; p.Relative=i==22?.25:1;
                string state=readout.Add(p,"frame"+i);
                if(i==22) Check(state!=null && state.Contains("开始"),"camera readout dead time is normal cadence");
            }
            foreach(double width in new[]{.9,1.65,2.8})
            foreach(double offset in new[]{0.0,.33})
            foreach(double brightness in new[]{350.0,1100.0}) {
                var f=new FieldImage {Width=64,Height=64,Pixels=new float[4096]};
                double x=31+offset,y=32-offset;
                for(int j=0;j<64;j++) for(int i=0;i<64;i++)
                    f.Pixels[j*64+i]=(float)(100+(i*7+j*17)%13+brightness*
                        Math.Exp(-((x-i)*(x-i)+(y-j)*(y-j))/(2*width*width)));
                double[] radii={3.75,4.375,5,5.625,6.25};
                var advice=new ApertureAdvice(5);
                var p=new RunProgress(null);
                for(int i=0;i<19;i++) advice.Sample(f,x,y,1,.025,1,p);
                Check(!advice.Recommended.HasValue,"short calibration cannot recommend");
                for(int i=0;i<19;i++) advice.Sample(f,x,y,2,.025,1,p);
                Check(!advice.Recommended.HasValue,"reference changes restart sampling");
                advice.Sample(f,x,y,2,.025,1,p);
                double[] scores=radii.Select(r=>new Apertures(f,new[]{x,y},r,1).Snr[0]).ToArray();
                int trial=Array.IndexOf(radii,advice.Recommended.Value);
                Check(scores[trial]>=.98*scores.Max(),"multi-frame recommendation vs exhaustive scan");
                f.Cards["SATURATE"]="50";
                for(int i=0;i<30;i++) advice.Sample(f,0,0,3,.1,0,p);
                Check(advice.Recommended.Value==radii[trial] && advice.Used==20,"frozen recommendation");
                var bad=new ApertureAdvice(5);
                for(int i=0;i<25;i++) bad.Sample(f,x,y,2,.025,1,p);
                Check(!bad.Recommended.HasValue,"saturation rejected");
                f.Cards.Remove("SATURATE");
                for(int i=0;i<25;i++) bad.Sample(f,1,1,2,.025,1,p);
                Check(!bad.Recommended.HasValue,"clipped ROI rejected");
            }
        }

        static void Print(string name,IList<CurveEvent> events) {
            Console.WriteLine(name+": "+string.Join(" | ",events.Select(e=>e.Caption()+" "+e.Note)));
        }
        // Verify a completed offline pixel observation from its saved measurements.
        // Keep the original FITS and result directory read-only.
        static void VerifySaved(string folder,string output){
            string path=Path.Combine(folder,"lightcurve.csv");var clock=Stopwatch.StartNew();
            var events=CurveAnalysis.Final(path);
            var json=new System.Web.Script.Serialization.JavaScriptSerializer{MaxJsonLength=int.MaxValue};
            var summary=json.Deserialize<Dictionary<string,object>>(File.ReadAllText(Path.Combine(folder,"result.json")));
            summary["events"]=events.Select(e=>e.Json()).ToArray();summary["event"]=CurveAnalysis.Primary(events);
            summary["time_sources"]=((System.Collections.IEnumerable)summary["time_sources"]).Cast<string>().ToArray();
            object sky;if(summary.TryGetValue("target_j2000_deg",out sky)&&sky!=null)
                summary["target_j2000_deg"]=((System.Collections.IEnumerable)sky).Cast<object>().Select(Convert.ToDouble).ToArray();
            var history=new LightHistory();foreach(var p in CurveAnalysis.Read(path))history.Add(p);
            using(var reader=new StreamReader(path))
            using(var writer=new StreamWriter(Path.Combine(output,"lightcurve.csv"),false,Products.CsvEncoding)){
                string header=reader.ReadLine();int col=Array.IndexOf(CurveAnalysis.Split(header),"roi_v2");
                bool append=col>=0&&!header.Contains("hot_quality");writer.WriteLine(header+(append?","+RoiEvidence.HotColumns:""));
                string line;while((line=reader.ReadLine())!=null)
                    writer.WriteLine(line+(append?","+RoiEvidence.HotCsv(RoiEvidence.Unpack(CurveAnalysis.Split(line)[col]),0):""));
            }
            Products.Json(Path.Combine(output,"result.json"),summary);
            LiveReport.Save(output,history,summary,Convert.ToString(summary["query"]),"已从本次离线逐帧测量复核",events);
            var observation=FeedbackObservation.Load(output,Path.Combine(Directory.GetCurrentDirectory(),"data"));
            Console.WriteLine("verified "+output+" elapsed_ms="+clock.ElapsedMilliseconds+" peak_MiB="+(Process.GetCurrentProcess().PeakWorkingSet64/1048576.0).ToString("F2")+
                " selected="+observation.Events[observation.Index].event_id+" outcome="+observation.Values["Outcome"]+" D="+FeedbackFields.Get(observation.Values,"Ingress")+" R="+FeedbackFields.Get(observation.Values,"Egress"));
            Check(observation.Values["Outcome"]=="待确认","unconfirmed real observation");
        }
        [STAThread]
        static int Main(string[] args)
        {
            try {
                Kernels.Load(Path.GetFullPath(args[0]));Directory.CreateDirectory(args[1]);
                if(args.Length>3&&args[2]=="--inspect-saved"){FrameInspectionRegression.Saved(args.Skip(3).ToArray());return 0;}
                if(args.Length>3&&args[2]=="--verify-saved"){VerifySaved(args[3],args[1]);return 0;}
                if(args.Length>2&&args[2]=="--calibrate"){Calibration(args.Length>3?int.Parse(args[3]):912271);return 0;}
                FrameInspectionRegression.Run(Path.Combine(args[1],"frame-inspection"));
                if(args.Length>2&&args[2]=="--inspection")return 0;
                MilestoneA();HotPixels();EvidenceModels();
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
