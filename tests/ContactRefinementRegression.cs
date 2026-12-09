using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
namespace OccultOUC {
    internal static class ContactRefinementRegression {
        const BindingFlags Private=BindingFlags.NonPublic|BindingFlags.Instance;
        static void Check(bool ok,string name){if(!ok)throw new Exception(name);}
        static double Intensity(double w){
            // Independent Simpson quadrature of the complex amplitude.
            double c=0,s=0;const int n=256;
            for(int i=0;i<=n;i++){
                double x=w*i/n,phase=Math.PI*x*x/2;int weight=i==0||i==n?1:i%2==0?2:4;
                c+=weight*Math.Cos(phase);s+=weight*Math.Sin(phase);
            }
            c=.5+c*w/(3*n);s=.5+s*w/(3*n);return (c*c+s*s)/2;
        }
        static CurveEvent Event(double d,double r){return new CurveEvent{Status="candidate",Start=d,End=r,Score=80,D95=new[]{d-.00196,d+.00196},R95=new[]{r-.00392,r+.00392}};}
        static void Series(string dir,double dt,double tau,bool box=false){
            Directory.CreateDirectory(dir);var rng=new Random(100);double start=1700000000;
            using(var w=new StreamWriter(Path.Combine(dir,"lightcurve.csv"))){
                w.WriteLine("file,mid_UTC,exposure_s,target_ADU,target_noise_ADU,relative_flux,target_aperture_error_relative,quality");
                for(int i=0;i<=3/dt;i++){
                    double t=i*dt,off=(t<1.5?1-t:t-2),y=0;
                    for(int j=0;j<20;j++){
                        double u=(off+dt*((j+.5)/20-.5))/tau;
                        y+=box?(u>=0?1:0):Math.Abs(u)>8?(u>0?1:0):Intensity(u);
                    }
                    y=.1+.9*y/20+.002*(rng.NextDouble()-.5);
                    w.WriteLine(SingleFrame.Csv("a",FieldImage.Utc(start+t),dt,1000*y,2,y,.002,"OK"));
                }
            }
        }
        static void Models(string dir,string data){
            var refCS=new[]{new[]{1d,.779893400376823,.438259147390355},new[]{2d,.488253406075341,.343415678363698},new[]{.5,.492344225871446,.0647324328599993}};
            foreach(var row in refCS){var ans=new double[2];Kernels.fresnel_cs(row[0],ans);Check(Math.Abs(row[1]-ans[0])<1e-12&&Math.Abs(row[2]-ans[1])<1e-12,"C/S absolute references");}
            foreach(double w in new[]{.12347,2.01437,7.23641,11.96328,13.0342,-11.96328}){
                const int n=32768;double c=0,s=0;
                for(int i=0;i<=n;i++){double x=w*i/n,phase=Math.PI*x*x/2;int weight=i==0||i==n?1:i%2==0?2:4;c+=weight*Math.Cos(phase);s+=weight*Math.Sin(phase);}
                var cs=new double[2];Kernels.fresnel_cs(w,cs);
                Check(Math.Abs(cs[0]-c*w/(3*n))<5e-10&&Math.Abs(cs[1]-s*w/(3*n))<5e-10,"off-grid C/S "+w);
            }
            var prediction=new Prediction{SpeedKmS=20,DistanceAu=2,Origin="OWC",Number="23070"};
            double tau=Math.Sqrt(550e-12*149597870.7*2/2)/20;
            var ev=Event(1700000001.003,1700000001.998);
            foreach(string name in new[]{"fast","slow","square"}){
                var dest=Path.Combine(dir,name);Series(dest,name=="slow"?.07:.002,tau,name=="square");
                var a=ContactSummary.Analyze(dest,data,"23070",prediction,new[]{ev});
                Console.WriteLine(name+" "+a.Caption());
                Check(a.VelocitySource=="OWC"&&a.DistanceSource=="OWC"&&Math.Abs(a.Length.Value-19.9)<1e-4&&Math.Abs(a.SigmaLength.Value-.04472)<.0001,"forecast and duration propagation");
                if(name=="fast"){
                    Check(a.Conclusion.Contains("局部衍射显著")&&a.Fits.All(f=>f.WellSampled)&&Math.Abs(a.Fits[0].WaveUtc-1700000001)<.001&&Math.Abs(a.Fits[1].WaveUtc-1700000002)<.001,"recover D/R");
                    Products.Json(Path.Combine(dest,"result.json"),new {source=dir,contact_summary=a});
                    using(var form=LightCurveForm.OpenSaved(Path.Combine(dest,"result.json"))){
                        var plot=typeof(LightCurveForm).GetField("plot",Private).GetValue(form);
                        Func<string,double> get=k=>(double)plot.GetType().GetField(k).GetValue(plot);
                        Check(Math.Abs(get("From")-a.From)<1e-6&&Math.Abs(get("To")-a.To)<1e-6,"auto focus");
                        typeof(LightCurveForm).GetMethod("Window",Private).Invoke(form,new object[]{0d,0d,true});
                        Check(get("From")<a.From&&get("To")>a.To,"reset full sequence");
                    }
                }else if(name=="slow")Check(a.Conclusion.Contains("曝光步长限制"),"low cadence");
                else Check(!a.Conclusion.Contains("局部衍射显著"),"square control");
            }
            var empty=new ContactSummary{D=ev.Start,R=ev.End};empty.Geometry(data,"",null);
            Check(!empty.Speed.HasValue&&!empty.Length.HasValue,"no invented geometry");
        }
        static void Benchmark(){
            const int n=101,iterations=40;double[] t=new double[n],ex=new double[n],y=new double[n],err=new double[n],wave=new double[n],box=new double[n],ans=new double[5];
            for(int j=0;j<n;j++){t[j]=(j-50)*.002;ex[j]=.002;err[j]=.01;y[j]=Intensity(t[j]/.02);}
            Action run=()=>{foreach(int sign in new[]{-1,1}){
                Array.Reverse(y);Check(Kernels.fit_diffraction_edge(t,ex,y,err,n,sign,.02,.02,ans,wave,box)==0,"benchmark fit");
            }};
            run();var proc=Process.GetCurrentProcess();proc.Refresh();long ws=proc.WorkingSet64,priv=proc.PrivateMemorySize64;
            var timings=new List<double>();var timer=new Stopwatch();
            for(int i=0;i<iterations;i++){timer.Restart();run();timer.Stop();timings.Add(timer.Elapsed.TotalMilliseconds);}
            proc.Refresh();Console.WriteLine("native two edges n={0} each, median={1:F3} ms P95={2:F3} ms; table+fit records+caller arrays={3} B; warmed WS delta={4} B private delta={5} B",n,Stats.Median(timings),timings.OrderBy(v=>v).ElementAt(37),ans[4]+8*(6*n+5),proc.WorkingSet64-ws,proc.PrivateMemorySize64-priv);
        }
        static void Planning(string root,string dir){
            string input=Directory.CreateDirectory(Path.Combine(dir,"raw")).FullName;
            var forecast=Prediction.Parse("Object: (23070) Koussa\nStar: Gaia DR3 2528510782608083712\nUTC: 2026-11-11 12:12:15\nDuration: 1.2 s\nv_perp: 19.6 km/s\n地心距: 1.8 AU").Single();
            Check(forecast.SpeedKmS==19.6&&forecast.DistanceAu==1.8,"prediction geometry parsing");forecast.Prefill=true;
            using(var form=new MainForm(Path.Combine(root,"OccultOUC.exe"),Path.Combine(dir,"settings.json"))){
                var entries=(Dictionary<string,TextBox>)typeof(MainForm).GetField("entries",Private).GetValue(form);
                entries["source"].Text=input;entries["dest"].Text=Path.Combine(dir,"output");
                form.ApplyPrediction(forecast);
                ((CheckBox)typeof(MainForm).GetField("live",Private).GetValue(form)).Checked=true;
                var request=typeof(MainForm).GetMethod("Request",Private);
                var q=(Dictionary<string,object>)request.Invoke(form,null);
                Check((string)q["q"]=="23070"&&q["prediction"]==forecast&&(double)q["idle_stop"]==10,"main forecast and idle default");
                q["idle_stop"]=.25;
                string folder=null;new EngineSession().Run(Path.Combine(root,"OccultOUC.exe"),q,msg=>{if(msg.kind=="done")folder=msg.text;},false);
                Check(folder!=null&&Prediction.Load(folder).SpeedKmS==19.6,"planning forecast delivered to saved observation");
                entries["idle_stop"].Text="0";q=(Dictionary<string,object>)request.Invoke(form,null);Check(q["idle_stop"]==null,"UI disable");
            }
            foreach(var pair in new[]{new[]{"--live","10"},new[]{"--live --idle-stop 0",""},new[]{"--live --idle-stop 2","2"},new[]{"--replay",""}}){
                var args=new[]{input,dir}.Concat(pair[0].Split(' ')).ToArray();
                var q=(Dictionary<string,object>)typeof(Entry).GetMethod("Parse",BindingFlags.NonPublic|BindingFlags.Static).Invoke(null,new object[]{args});
                Check(Convert.ToString(q["idle_stop"])==pair[1],"CLI "+pair[0]);
            }
            var clock=Stopwatch.StartNew();using(var p=Process.Start(new ProcessStartInfo(Path.Combine(root,"OccultOUC.exe"),"\""+input+"\" \""+Path.Combine(dir,"idle")+"\" --live"){UseShellExecute=false})){
                Check(p.WaitForExit(25000)&&p.ExitCode==0,"default idle terminates");}
            Check(clock.Elapsed.TotalSeconds>=9.8,"idle stop premature");Console.WriteLine("watch idle stop {0:F3} s",clock.Elapsed.TotalSeconds);
        }
        [STAThread]static int Main(string[] args){
            try{
                string root=Path.GetFullPath(args[0]),dir=Directory.CreateDirectory(Path.GetFullPath(args[1])).FullName,data=Path.Combine(root,"data");Kernels.Load(root);
                Planning(root,dir);Benchmark();Models(dir,data);
                for(int i=2;i+1<args.Length;i+=2){
                    string id=args[i],input=args[i+1],outDir=Directory.CreateDirectory(Path.Combine(dir,id)).FullName;
                    string path=Path.Combine(outDir,"lightcurve.csv");File.Copy(input,path);
                    var events=CurveAnalysis.Final(path);
                    var a=ContactSummary.Analyze(outDir,data,id,null,events);
                    if(id=="44232"){
                        var deep=events.Where(v=>!v.CloudOnly&&v.Start>1793625530&&v.Start<1793625531).ToList();
                        var other=ContactSummary.Analyze(outDir,data,id,null,deep);
                        if(other!=null)Console.WriteLine("44232 known deep drop "+other.Caption());
                    }
                    Check(a!=null&&a.Speed>0&&a.Distance>0&&a.VelocitySource.Contains("MPCORB"),"local ephemeris "+id);
                    Products.Json(Path.Combine(outDir,"result.json"),new {source=Path.GetDirectoryName(input),contact_summary=a});a.Report(outDir);
                    double expected=id=="23070"?7.315:id=="44232"?16.722:a.Speed.Value;
                    Check(Math.Abs(a.Speed.Value-expected)<.01,"geocentric speed regression");
                    Console.WriteLine(id+" "+a.Caption()+" distance="+a.Distance+" focus="+FieldImage.Utc(a.From)+".."+FieldImage.Utc(a.To));
                }
                Console.WriteLine("PASS contact refinements");return 0;
            }catch(Exception e){Console.Error.WriteLine(e);return 1;}
        }
    }
}
