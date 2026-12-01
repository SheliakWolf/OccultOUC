// Isolated synthetic photometry, manual UI and actual FITS arrival tests. No input files are modified.
using System;
using System.IO;
using System.Linq;
using System.Drawing;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Web.Script.Serialization;

namespace OccultOUC
{
    static class MutualRegression
    {
        static int checks;
        static void Check(bool condition,string message) {if(!condition)throw new Exception(message);checks++;}
        static FieldImage Frame(double dx,double target,double exposure=.1) {
            var f=new FieldImage {Width=300,Height=160,Pixels=new float[48000],Midpoint=1000,FileName="synthetic.fits"};
            f.Cards["EXPTIME"]=exposure.ToString("R",FieldImage.Inv);f.Cards["BITPIX"]="16";f.Cards["BITSHIFT"]="-4";f.Cards["EGAINSAV"]="0.0439";f.Cards["BZERO"]="32768";
            for(int y=0;y<160;y++)for(int x=0;x<300;x++) {
                double v=100+.3*x+.7*y+.2*Math.Sin(x*7+y*11);
                foreach(var star in new[]{new[]{50.0+dx,80.0,target/2},new[]{54.0+dx,80.0,target/2},new[]{120.0+dx,90.0,5000.0},new[]{200.0+dx,40.0,3000.0}})
                    v+=exposure/.1*star[2]/(2*Math.PI*1.2*1.2)*Math.Exp(-((x-star[0])*(x-star[0])+(y-star[1])*(y-star[1]))/(2*1.2*1.2));
                if(Math.Sqrt(Math.Pow(x-200-dx,2)+Math.Pow(y-110,2))<8)v=4095;
                f.Pixels[y*300+x]=(float)v;
            }
            return f;
        }
        static MutualConfig Config() {return new MutualConfig {Width=300,Height=160,Target=new MoonMark {X=52,Y=80,Radius=7},Comparison=new MoonMark {X=120,Y=90,Radius=6},Check=new MoonMark {X=200,Y=40,Radius=6},Guide=new MoonMark {X=200,Y=110,Radius=14}};}
        static void Synthetic() {
            var f=Frame(0,10000);var c=Config();var t=new MutualTracker(c,f);double gain;bool tracking;
            var r=t.Measure(f,out gain,out tracking);
            Check(tracking && r[0].Good && r[1].Good,"synthetic acquisition");
            Check(Math.Abs(r[0].Flux-10000)<30,"blended target total flux with sloped background");
            Check(Math.Abs(r[1].Flux-5000)<20,"reference flux with sloped background");
            Check(Math.Abs(gain-.7024)<1e-6 && MutualTracker.Saturation(f)==4095,"right shifted gain and saturation units");
            Check(r[3].Flag=="GUIDE_ONLY" && !Stats.Finite(r[3].Flux),"saturated guide excluded from photometry");
            for(int i=1;i<=40;i++) {
                double target=i>=15 && i<25?0:10000,ex=i<10?.1:i<20?.05:.02;
                f=Frame(i*.12,target,ex);r=t.Measure(f,out gain,out tracking);
                Check(tracking && r[0].Good && r[1].Good,"moving field remains measured "+i);
                if(target==0)Check(r[0].Predicted && Math.Abs(r[0].Flux)<5,"zero target retained at predicted aperture "+i);
                else Check(Math.Abs(r[0].Flux/r[1].Flux-2)<.015,"mixed exposure ratio "+i);
            }
            Check(Math.Abs(r[0].X-(52+4.8))<.15,"relative tracking accurate");
            t=new MutualTracker(c,Frame(0,10000));r=t.Measure(Frame(-30,10000),out gain,out tracking,true);
            Check(tracking && r[0].Good && Math.Abs(r[0].X-22)<.15,"later marked reference acquired by guide patch");
            f=Frame(0,10000);f.Pixels[80*300+52]=4095;t=new MutualTracker(c,f);r=t.Measure(f,out gain,out tracking);Check(r[0].Flag=="SATURATED","12 bit saturation rejected");
            double[] values=new double[5];int flag=Kernels.mutual_aperture(f.Pixels,300,160,new[]{2.0,80.0,6.0},1,0,1,4095,0,values);Check(flag==4,"edge aperture rejected");
            var points=Enumerable.Range(0,50).Select(i=>new LightPoint {Mid=1000+.044*i,Raw=1,Relative=1,Seconds=.02,Cadence=.044,Basis=1}).ToArray();
            Check(LightSmoother.Smooth(points).Length==41,"20ms exposure with 44ms cadence smooths");
            points[25].Mid+=1;Check(!LightSmoother.Continuous(points[24],points[25]),"real gap breaks trend");
            var bins=new MutualBins();for(int i=0;i<10000;i++)bins.Add(i*2,.1,r,true);Check(bins.Rows.Count<=4096 && bins.Step>=8,"bounded analysis bins");
        }
        static readonly BindingFlags Private=BindingFlags.NonPublic|BindingFlags.Instance;
        static void Reports(MutualConfig config,string dest) {
            foreach(bool events in new[]{false,true}) {
                var bins=new MutualBins();var history=new LightHistory();var control=new LightHistory();
                for(int i=0;i<300;i++) {
                    double cloud=i>=130 && i<170?.4:1;
                    double dim=events?.4*Math.Max(0,1-Math.Abs(i-80)/25.0)+.25*Math.Max(0,1-Math.Abs(i-210)/20.0):0;
                    var r=new[]{new MoonReading {Flux=20000*cloud*(1-dim),Noise=150},new MoonReading {Flux=10000*cloud,Noise=100},new MoonReading {Flux=5000*cloud,Noise=70}};
                    bins.Add(100000+i,.1,r,true);history.Add(new LightPoint {Mid=100000+i,Raw=r[0].Flux/.1,Relative=r[0].Flux/r[1].Flux,Seconds=.1,Cadence=1,Basis=1});control.Add(new LightPoint {Mid=100000+i,Raw=2,Relative=2,Seconds=.1,Cadence=1,Basis=1});
                }
                var summary=new Dictionary<string,object> {{"frames",300L},{"valid",300L},{"start_utc",FieldImage.Utc(100000)},{"end_utc",FieldImage.Utc(100299)},{"stopped",false},{"quality",new Dictionary<string,long>{{"OK",300}}},{"gains_e_per_adu",new[]{"0.7"}}};
                string path=Path.Combine(dest,events?"two-gradual-events":"common-cloud");Directory.CreateDirectory(path);MutualReport.Save(path,config,bins,history,control,summary);
                int count=((List<Dictionary<string,object>>)summary["candidate_intervals"]).Count;
                Check(count==(events?2:0),events?"two separate gradual mutual candidates":"common cloud is not a mutual event");
                Check(File.ReadAllText(Path.Combine(path,"report.html")).Contains("不是物理" ) || !events,"threshold times distinguished from physical contacts");
            }
        }
        static void Ui(string root,MutualConfig config,string dest) {
            string lateFile=Path.Combine(Path.GetDirectoryName(config.Reference),"1111_15872.fits");
            if(File.Exists(lateFile)) {
                var first=FieldImage.Read(config.Reference);var later=FieldImage.Read(lateFile);double gain;bool tracking;
                var tracker=new MutualTracker(config,first);var rows=tracker.Measure(later,out gain,out tracking,true);
                Check(tracking && rows[0].Good,"actual late-frame initial acquisition");
                var copy=new JavaScriptSerializer().Deserialize<MutualConfig>(new JavaScriptSerializer().Serialize(config));
                for(int i=0;i<copy.Marks.Length;i++){copy.Marks[i].X=rows[i].X;copy.Marks[i].Y=rows[i].Y;}
                tracker=new MutualTracker(copy,later);rows=tracker.Measure(first,out gain,out tracking,true);
                Check(tracking && rows[0].Good && Math.Abs(rows[0].X-94.24)<.3,"actual later reference recovers sequence start");
            }
            using(var marking=new MutualMarkForm(config.Reference,config)) {
                marking.ShowInTaskbar=false;marking.Opacity=0;marking.Show();Application.DoEvents();
                var canvas=(SkyCanvas)typeof(MutualMarkForm).GetField("canvas",Private).GetValue(marking);
                var area=(Rectangle)typeof(SkyCanvas).GetMethod("ImageBounds",Private).Invoke(canvas,null);
                int x=area.Left+(int)((config.Target.X+.5)*area.Width/config.Width),y=area.Top+(int)((config.Target.Y+.5)*area.Height/config.Height);
                typeof(SkyCanvas).GetMethod("OnMouseClick",Private).Invoke(canvas,new object[]{new MouseEventArgs(MouseButtons.Left,1,x,y,0)});
                var marks=(MoonMark[])typeof(MutualMarkForm).GetField("marks",Private).GetValue(marking);
                Check(Math.Abs(marks[0].X-config.Target.X)<1 && Math.Abs(marks[0].Y-config.Target.Y)<1,"letterboxed manual click coordinates");
                using(var bitmap=new Bitmap(marking.Width,marking.Height)){marking.DrawToBitmap(bitmap,new Rectangle(0,0,bitmap.Width,bitmap.Height));bitmap.Save(Path.Combine(dest,"manual-ui.png"));}
                marking.Close();
            }
            using(var form=new MainForm(Path.Combine(root,"OccultOUC.exe"),Path.Combine(dest,"test-settings.json"))) {
                var entries=(Dictionary<string,TextBox>)typeof(MainForm).GetField("entries",Private).GetValue(form);
                entries["source"].Text=Path.GetDirectoryName(config.Reference);entries["dest"].Text=dest;
                ((ComboBox)typeof(MainForm).GetField("observation",Private).GetValue(form)).SelectedIndex=1;
                typeof(MainForm).GetField("mutualConfig",Private).SetValue(form,config);
                var request=form.Request();Entry.Validate(request);Check(request["mutual"]!=null && (string)request["q"]=="","manual GUI bypasses asteroid query");
                form.ShowInTaskbar=false;form.Opacity=0;form.Show();Application.DoEvents();
                Check(!entries["q"].Visible && !entries["reference_path"].Visible,"manual mode hides asteroid fields");
                using(var b=new Bitmap(form.Width,form.Height)){form.DrawToBitmap(b,new Rectangle(0,0,b.Width,b.Height));b.Save(Path.Combine(dest,"main-ui.png"));}
                form.Close();
            }
            using(var chart=new LightCurveForm(true) {ShowInTaskbar=false,Opacity=0}) {
                chart.Show();var points=Enumerable.Range(0,150).Select(i=>new LightPoint {Mid=1000+i*.044,Raw=1000,Relative=1.5+Math.Sin(i*.1)*.1,Seconds=.02,Cadence=.044,Basis=1}).ToArray();chart.SetPoints(points);Application.DoEvents();
                var plot=typeof(LightCurveForm).GetField("plot",Private).GetValue(chart);Check((bool)plot.GetType().GetField("Mutual").GetValue(plot),"dedicated mutual curve units");
                Check(((List<CurveEvent>)plot.GetType().GetField("Candidates").GetValue(plot)).Count==0,"mutual chart does not use stellar step timing");
                using(var b=new Bitmap(chart.Width,chart.Height)){chart.DrawToBitmap(b,new Rectangle(0,0,b.Width,b.Height));b.Save(Path.Combine(dest,"curve-ui.png"));}chart.Close();
            }
        }
        static void Live(string root,MutualConfig config,string dest) {
            string source=Path.Combine(dest,"arriving");Directory.CreateDirectory(source);
            var request=new Dictionary<string,object> {{"source",source},{"dest",Path.Combine(dest,"live-results")},{"mutual",config},{"live",true},{"replay",false},{"idle_stop",2.0},{"update_seconds",.5},{"gain",null}};
            var engine=new EngineSession();string output=null;int curves=0,views=0;double first=double.NaN,last=0;
            var run=Task.Run(()=>engine.Run(Path.Combine(root,"OccultOUC.exe"),request,e=>{if(e.kind=="done")output=e.text;if(e.kind=="view")Interlocked.Increment(ref views);if(e.kind=="curve"){Interlocked.Increment(ref curves);if(double.IsNaN(first))first=e.light.Last().Mid;last=e.light.Last().Mid;}},true));
            var selected=Enumerable.Range(1,24).Concat(Enumerable.Range(330,20)).Concat(Enumerable.Range(1025,25)).ToArray();
            foreach(int i in selected) {
                string name="1111_"+i.ToString("D5")+".fits";byte[] bytes=File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(config.Reference),name));
                using(var stream=new FileStream(Path.Combine(source,name),FileMode.CreateNew,FileAccess.Write,FileShare.Read)) {
                    stream.Write(bytes,0,10000);stream.Flush();if(i==1||i==1038)Thread.Sleep(450);stream.Write(bytes,10000,bytes.Length-10000);
                }
                Thread.Sleep(40);
            }
            if(!run.Wait(30000)){engine.Stop();throw new TimeoutException("live mutual pipeline did not finish");}
            Check(output!=null && File.Exists(Path.Combine(output,"report.html")),"live report saved after idle");
            string[] lines=File.ReadAllLines(Path.Combine(output,"photometry.csv"));Check(lines.Length==selected.Length+1,"partial writes processed once after completion");
            Check(curves>=2 && views>=2 && last>first,"independent live brightness and images update");
            Check(lines.Skip(1).Select(l=>l.Split(',')[0]).Distinct().Count()==selected.Length,"no duplicate live rows");
            Console.WriteLine("Live actual FITS: "+selected.Length+" frames, "+views+" images, "+curves+" curve updates; "+output);
        }
        [STAThread]static int Main(string[] args) {
            try {string root=Path.GetFullPath(args[0]),dest=Path.GetFullPath(args[2]);Directory.CreateDirectory(dest);Kernels.Load(root);Application.EnableVisualStyles();
                Synthetic();var config=MutualConfig.Read(args[1]);Reports(config,dest);Ui(root,config,dest);Live(root,config,dest);Console.WriteLine("PASS "+checks+" mutual checks");return 0;
            }catch(Exception e){Console.Error.WriteLine(e);return 1;}
        }
    }
}
