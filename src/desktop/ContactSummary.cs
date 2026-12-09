using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Web.Script.Serialization;

namespace OccultOUC {
    internal static partial class Kernels {
        [DllImport(Photo)] internal static extern void fresnel_cs(double w,[Out] double[] cs);
        [DllImport(Photo)] internal static extern int fit_diffraction_edge(double[] times,double[] exposures,double[] flux,double[] errors,int count,int sign,
            double scale,double search,[Out] double[] result,[Out] double[] wave,[Out] double[] box);
    }
    internal sealed class ContactFit {
        public double[] Time,Wave,Box;
        public double WaveUtc,BoxUtc,ChiWave,ChiBox,Cadence,Exposure;
        public bool WellSampled;
    }
    internal sealed class ContactSummary {
        public double D,R,From,To;
        public double? Speed,Distance,Length,SigmaLength,SigmaDuration,FresnelKm,DeltaChi2,DeltaBic;
        public string VelocitySource,DistanceSource,Classification,Conclusion,TimingLaw;
        public double WavelengthNm=550;
        public bool Relative;
        public ContactFit[] Fits;
        const double AU=149597870.7;
        const string Limited="受曝光步长限制，衍射未显著分辨（与方波一致）";
        static string F(double? v,string fmt){return v.HasValue?v.Value.ToString(fmt,FieldImage.Inv):"—";}
        public string Caption(){
            return Classification+"　D "+FieldImage.Utc(D)+"　R "+FieldImage.Utc(R)+"　时长 "+F(R-D,"0.0000")+" s\n"+
                "投影弦长 "+F(Length,"0.00")+" ± "+F(SigmaLength,"0.00")+" km　影速 "+F(Speed,"0.000")+" km/s（"+(VelocitySource??"未提供")+"）　"+Conclusion+
                (DeltaBic.HasValue?"　Δχ² / ΔBIC "+F(DeltaChi2,"0.0")+" / "+F(DeltaBic,"0.0"):"");
        }
        static double? Uncertainty(double[] ci,double[] bracket){
            if(ci!=null&&ci.Length==2&&ci[1]>ci[0])return (ci[1]-ci[0])/3.91993;
            if(bracket!=null&&bracket.Length==2&&bracket[1]>bracket[0])return (bracket[1]-bracket[0])/Math.Sqrt(12);
            return null;
        }
        internal void Geometry(string data,string id,Prediction prediction){
            if(prediction!=null){
                if(prediction.SpeedKmS>0){Speed=prediction.SpeedKmS;VelocitySource=prediction.Origin;}
                if(prediction.DistanceAu>0){Distance=prediction.DistanceAu;DistanceSource=prediction.Origin;}
                if(string.IsNullOrWhiteSpace(id))id=prediction.Number;
            }
            int number;
            if((!Speed.HasValue||!Distance.HasValue)&&int.TryParse(id,out number)&&number>0){
                double mid=(D+R)/2;
                try{
                    var p=OrbitCatalog.GeocentricTrack(data,id,mid);
                    double rr=0,rv=0;
                    var velocity=new double[3];
                    for(int j=0;j<3;j++){rr+=p[3+j]*p[3+j];velocity[j]=(p[6+j]-p[j])*AU/60;rv+=p[3+j]*velocity[j];}
                    double v=Math.Sqrt(Enumerable.Range(0,3).Sum(j=>Math.Pow(velocity[j]-p[3+j]*rv/rr,2)));
                    string source="MPCORB "+id+" / OccultAstro 地心切平面";
                    if(!Speed.HasValue&&v>0&&Stats.Finite(v)){Speed=v;VelocitySource=source;}
                    if(!Distance.HasValue&&rr>0&&Stats.Finite(rr)){Distance=Math.Sqrt(rr);DistanceSource=source;}
                }catch(IOException){}catch(InvalidDataException){}catch(UnauthorizedAccessException){}
            }
            Length=Speed*(R-D);SigmaLength=Speed*SigmaDuration;
            if(Distance.HasValue)FresnelKm=Math.Sqrt(WavelengthNm*1e-12*AU*Distance.Value/2);
        }
        static bool Valid(LightPoint p){
            return p.Seconds>0&&Stats.Finite(p.Raw)&&p.Noise>0&&(p.Quality==""||p.Quality=="OK"||p.Quality=="ONE_COMPARISON"||p.Quality=="NO_COMPARISON");
        }
        internal static ContactFit Fit(LightPoint[] points,double contact,int sign,double tau,bool relative){
            var p=points.Where(v=>Valid(v)&&(!relative||Stats.Finite(v.Relative))).ToArray();
            if(p.Length<8||p.Length>512)return null;
            var t=p.Select(v=>v.Mid-contact).ToArray();var ex=p.Select(v=>v.Seconds).ToArray();
            var y=p.Select(v=>relative?v.Relative:v.Raw).ToArray();
            double cadence=Stats.Median(t.Skip(1).Select((v,i)=>v-t[i])),exposure=Stats.Median(ex);
            if(!(cadence>0&&tau>0))return null;
            var err=p.Select(v=>relative?(v.RelativeError>0?v.RelativeError:Math.Abs(v.Relative*v.Noise/v.Raw)):v.Noise).ToArray();
            double floor=Stats.Median(y.Skip(1).Select((v,i)=>Math.Abs(v-y[i])))/.95387;
            for(int i=0;i<err.Length;i++)err[i]=Math.Max(Math.Max(1e-12,floor),Stats.Finite(err[i])?err[i]:0);
            var ans=new double[5];var wave=new double[t.Length];var box=new double[t.Length];
            if(Kernels.fit_diffraction_edge(t,ex,y,err,t.Length,sign,tau,Math.Max(tau,1.5*cadence),ans,wave,box)!=0)return null;
            var near=Enumerable.Range(0,t.Length).Where(i=>Math.Abs(t[i]-ans[0])<=2*tau).ToArray();
            bool sampled=near.Length>=7&&near.Count(i=>t[i]<ans[0])>=3&&near.Count(i=>t[i]>ans[0])>=3&&
                near.All(i=>ex[i]<=.5*tau)&&near.Skip(1).Select((j,i)=>t[j]-t[near[i]]).All(dt=>dt<=.6*tau);
            return new ContactFit{Time=p.Select(v=>v.Mid).ToArray(),Wave=wave,Box=box,WaveUtc=contact+ans[0],BoxUtc=contact+ans[1],
                ChiWave=ans[2],ChiBox=ans[3],Cadence=cadence,Exposure=exposure,WellSampled=sampled};
        }
        static LightPoint[] LocalRows(IEnumerable<LightPoint> rows){
            var sample=new List<LightPoint>(512);var rng=new Random(1729);int seen=0;
            foreach(var p in rows){
                seen++;
                if(seen<=512)sample.Add(p);
                else{int i=rng.Next(seen);if(i<512)sample[i]=p;}
            }
            if(seen>512)sample.Sort((a,b)=>a.Mid.CompareTo(b.Mid));
            return sample.ToArray();
        }
        public static ContactSummary Analyze(string dir,string data,string query,Prediction prediction,IList<CurveEvent> events){
            var ev=events.Where(e=>!e.CloudOnly&&!e.OpenStart&&!e.OpenEnd&&e.End>e.Start&&(e.Status=="candidate"||e.Status=="review"))
                .OrderByDescending(e=>e.Status=="candidate").ThenByDescending(e=>e.Fap<=.01).ThenByDescending(e=>e.Score).FirstOrDefault();
            if(ev==null)return null;
            var a=new ContactSummary{D=ev.Start,R=ev.End,Classification=ev.Label+" "+ev.CloudLabel,
                TimingLaw="独立接触近似；95% 区间按正态换算，缺失时按接触夹区的均匀分布；仅传播计时误差"};
            var ds=Uncertainty(ev.D95,ev.IngressBracket);var rs=Uncertainty(ev.R95,ev.EgressBracket);
            if(ds.HasValue&&rs.HasValue)a.SigmaDuration=Math.Sqrt(ds.Value*ds.Value+rs.Value*rs.Value);
            a.Geometry(data,query,prediction);
            using(var table=new CurveFrameTable(Path.Combine(dir,"lightcurve.csv"),null,0)){
                double duration=a.R-a.D;
                var first=table.Range(a.D-duration,a.R,false).FirstOrDefault(p=>p.Seconds>0);
                double pad=Math.Max(duration*.7,first.Seconds*8);
                a.From=Math.Max(table.Start,a.D-pad);a.To=Math.Min(table.End,a.R+pad);
                if(!a.Speed.HasValue||!a.FresnelKm.HasValue){a.Conclusion="缺少影速或地心距，无法检验衍射";return a;}
                if(ev.Model=="double_step"){a.Conclusion="双阶梯，外侧接触跨度；单边缘衍射模型不适用";return a;}
                double tau=a.FresnelKm.Value/a.Speed.Value;
                double width=Math.Max(6*tau,8*first.Seconds);
                var edges=new[]{a.D,a.R}.Select((c,k)=>LocalRows(table.Range(c-width,c+width,false)
                    .Where(p=>Valid(p)&&(k==0?p.Mid<(a.D+a.R)/2:p.Mid>(a.D+a.R)/2)))).ToArray();
                a.Relative=edges.All(edge=>edge.Length>0&&edge.All(p=>Stats.Finite(p.Relative)));
                a.Fits=edges.Select((p,k)=>Fit(p,k==0?a.D:a.R,k==0?-1:1,tau,a.Relative)).ToArray();
                if(a.Fits.Any(f=>f==null)){a.Fits=null;a.Conclusion=first.Seconds>.5*tau?Limited:"接触两侧有效样本不足";return a;}
                a.DeltaChi2=a.Fits.Sum(f=>f.ChiBox-f.ChiWave);a.DeltaBic=a.DeltaChi2;
                a.Conclusion=a.Fits.Any(f=>!f.WellSampled)?Limited:
                    duration<10*tau?"接触相距过近，独立边缘近似不足":
                    a.DeltaBic>10&&a.Fits.All(f=>f.ChiBox>f.ChiWave)?"550 nm 直边模型优于方波，局部衍射显著":"衍射未显著分辨（与方波一致）";
            }
            return a;
        }
        public string Report(string dir){
            var bins=new FluxBin[896];double step=(To-From)/bins.Length;
            if(step<=0)return "";
            using(var table=new CurveFrameTable(Path.Combine(dir,"lightcurve.csv"),null,0))
                foreach(var p in table.Range(From,To,false))bins[Math.Min(bins.Length-1,Math.Max(0,(int)((p.Mid-From)/step)))].Add(p);
            using(var bitmap=new Bitmap(1000,400))using(var g=Graphics.FromImage(bitmap)){
                LightPlot.Draw(g,bitmap.Size,bins,From,To,step,Relative,null,null,null,null,this);
                bitmap.Save(Path.Combine(dir,"contact-fit.png"),System.Drawing.Imaging.ImageFormat.Png);
            }
            string detail="Δ "+F(Distance,"0.00000")+" AU（"+(DistanceSource??"未提供")+"），λ "+WavelengthNm+" nm，F_R "+F(FresnelKm,"0.000")+" km。"+TimingLaw+"。";
            if(Fits!=null)detail+=" 衍射模型拟合 D "+FieldImage.Utc(Fits[0].WaveUtc)+"、R "+FieldImage.Utc(Fits[1].WaveUtc)+"。";
            return "<h2>接触与投影弦长</h2><p>"+System.Net.WebUtility.HtmlEncode(Caption()).Replace("\n","<br>")+"</p><p>"+System.Net.WebUtility.HtmlEncode(detail)+"</p><img src='contact-fit.png' style='max-width:100%'>";
        }
        public void Plot(Graphics g,Rectangle bounds,Func<double,float> x,Func<double,float> y,bool relative,Color ink){
            if(Fits==null||Relative!=relative)return;
            var state=g.Save();g.SetClip(bounds);
            using(var line=new Pen(ink,1.7f))using(var box=new Pen(ink){DashStyle=System.Drawing.Drawing2D.DashStyle.Dash}){
                foreach(var fit in Fits)for(int j=1;j<fit.Time.Length;j++){
                    if(fit.Time[j]-fit.Time[j-1]>2.5*fit.Cadence)continue;
                    float x0=x(fit.Time[j-1]),x1=x(fit.Time[j]);
                    if(x1<bounds.Left||x0>bounds.Right)continue;
                    g.DrawLine(box,x0,y(fit.Box[j-1]),x1,y(fit.Box[j]));
                    g.DrawLine(line,x0,y(fit.Wave[j-1]),x1,y(fit.Wave[j]));
                }
            }g.Restore(state);
        }
    }
}
