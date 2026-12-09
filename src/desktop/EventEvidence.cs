using System;
using System.Linq;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace OccultOUC {
    internal static partial class Kernels {
        [DllImport(Photo)] internal static extern int ste_search(double[] y,double[] err,byte[] use,int n,int seed,int simulations,[In,Out] double[] maxima,[Out] double[] scores);
        [DllImport(Photo)] internal static extern int step_intervals(double[] t,double[] ex,double[] y,double[] err,int n,double[] bounds,int nested,int seed,[In,Out] double[] result);
        [DllImport(Photo)] internal static extern int contact_interval(double[] t,double[] ex,double[] y,double[] err,int n,double[] bounds,int seed,[Out] double[] result);
    }
    internal static class EventEvidence {
        const int Draws=1999;
        static bool Join(LightPoint a,LightPoint b) {
            return LightSmoother.Continuous(a,b)&&Math.Abs(a.Seconds-b.Seconds)<1e-8&&Stats.Finite(a.Relative)==Stats.Finite(b.Relative);
        }
        static double Flux(LightPoint p) {return Stats.Finite(p.Relative)?p.Relative:p.Raw/p.Seconds;}
        static double Error(LightPoint p) {return Stats.Finite(p.Relative)?p.RelativeError:p.Noise/p.Seconds;}
        static double Roi(LightPoint p,int star,int col) {
            int i=star*RoiEvidence.Stride+col;
            return p.Diagnostics!=null&&i<p.Diagnostics.Length?p.Diagnostics[i]:double.NaN;
        }
        static double Scale(double[] vals,double floor) {
            double s=Stats.Mad(vals);
            return Math.Max(Stats.Finite(s)?s:0,Math.Max(1e-8,Stats.Finite(floor)?floor:0));
        }
        static double Plane(double[][] hits,int omit) {
            double[,] m=new double[3,4];
            for(int i=0;i<hits.Length;i++)if(i!=omit) {
                var v=new[]{1.0,hits[i][0]-hits[omit][0],hits[i][1]-hits[omit][1]};
                for(int j=0;j<3;j++) {for(int k=0;k<3;k++)m[j,k]+=v[j]*v[k];m[j,3]+=v[j]*hits[i][2];}
            }
            for(int j=0;j<3;j++) {
                int pivot=j;for(int k=j+1;k<3;k++)if(Math.Abs(m[k,j])>Math.Abs(m[pivot,j]))pivot=k;
                if(Math.Abs(m[pivot,j])<1e-9)return double.NaN;
                for(int k=j;k<4;k++){double x=m[j,k];m[j,k]=m[pivot,k];m[pivot,k]=x;}
                double d=m[j,j];for(int k=j;k<4;k++)m[j,k]/=d;
                for(int h=0;h<3;h++)if(h!=j){d=m[h,j];for(int k=j;k<4;k++)m[h,k]-=d*m[j,k];}
            }
            return Math.Abs(m[0,3]-hits[omit][2]);
        }
        // Integral of a unit rising ramp centred at the contact, or a step for width zero.
        static double Primitive(double x,double width) {
            if(width==0)return Math.Max(0,x);
            double v=x+width/2;
            return v<=0?0:v>=width?x:v*v/(2*width);
        }
        static double Rise(LightPoint p,double t,double width) {
            double x=p.Mid-t;return (Primitive(x+p.Seconds/2,width)-Primitive(x-p.Seconds/2,width))/p.Seconds;
        }
        static double Loss(LightPoint[] p,double[] err,double d,double r,double wl,double wr) {
            double sw=0,sv=0,sh=0,shh=0,shv=0,svv=0,offset=Flux(p[0]);
            for(int i=0;i<p.Length;i++) {
                double h=Rise(p[i],d,wl)-Rise(p[i],r,wr),v=Flux(p[i])-offset,w=1/(err[i]*err[i]);
                sw+=w;sv+=w*v;sh+=w*h;shh+=w*h*h;shv+=w*h*v;svv+=w*v*v;
            }
            double variance=shh-sh*sh/sw,cov=shv-sh*sv/sw;
            return svv-sv*sv/sw-(variance>0&&cov<0?cov*cov/variance:0);
        }
        static void Cloud(CurveEvent ev,LightPoint[] p,int a,int b,double[] errors,bool overlap,LightPoint[] outside,bool enough) {
            int stars=p.Max(v=>v.Diagnostics==null?0:v.Diagnostics.Length/RoiEvidence.Stride);
            int begin=Math.Max(0,a-1),end=Math.Min(p.Length,b+1);
            var layers=new bool?[4];var hits=new List<double[]>();var order=new List<string>();
            var records=new List<object>();int usable=0,skyRefs=0,imageRefs=0;
            var synchronous=new int[end-begin];var blurred=new int[end-begin];
            var targetSky=new int[end-begin];var targetNoise=new bool[end-begin];
            bool skyHit=false;
            for(int star=0;star<stars&&enough;star++){
                var med=new double[8];var scale=new double[8];
                for(int col=2;col<=7;col++){
                    var v=outside.Select(f=>Roi(f,star,col)).ToArray();
                    med[col]=v.Count(Stats.Finite)>=10?Stats.Median(v):double.NaN;
                    double floor=col==2?Stats.Median(outside.Select(f=>Roi(f,star,3))):Stats.Mad(v.Skip(1).Select((x,i)=>x-v[i]))/Math.Sqrt(2);
                    scale[col]=Scale(v,floor);
                }
                var faded=new bool[end-begin];int first=-1;double minZ=double.PositiveInfinity,maxBg=0,maxNoise=0,maxWidth=0,maxJitter=0;
                bool fluxOK=false,skyOK=false,imageOK=false;
                for(int i=begin;i<end;i++){
                    int k=i-begin;
                    Func<int,double> z=col=>(Roi(p[i],star,col)-med[col])/scale[col];
                    double flux=z(2),bg=z(4),noise=z(5),width=z(6),jitter=z(7);
                    if(Stats.Finite(flux)){fluxOK=true;minZ=Math.Min(minZ,flux);}
                    if(Stats.Finite(bg)&&Stats.Finite(noise)){skyOK=true;if(Math.Abs(bg)>Math.Abs(maxBg))maxBg=bg;maxNoise=Math.Max(maxNoise,noise);}
                    if(Stats.Finite(width)&&Stats.Finite(jitter)){imageOK=true;maxWidth=Math.Max(maxWidth,width);maxJitter=Math.Max(maxJitter,jitter);}
                    if(star==0){targetSky[k]=bg>=3?1:bg<=-3?-1:0;targetNoise[k]=noise>=3;continue;}
                    if(flux<=-3){faded[k]=true;if(first<0)first=i;}
                    for(int j=Math.Max(0,k-1);j<=Math.Min(end-begin-1,k+1);j++)
                        skyHit|=targetSky[j]*bg>=3||targetNoise[j]&&noise>=3;
                    if(width>=3&&Roi(p[i],star,6)>=1.2*med[6] || jitter>=3&&Roi(p[i],star,7)>.5)blurred[k]++;
                }
                for(int k=0;k<faded.Length;k++)if(faded[k]||k>0&&faded[k-1]||k+1<faded.Length&&faded[k+1])synchronous[k]++;
                if(star>0){if(fluxOK)usable++;if(skyOK)skyRefs++;if(imageOK)imageRefs++;}
                if(star>0&&first>=0){hits.Add(new[]{Roi(p[first],star,0),Roi(p[first],star,1),(double)first});order.Add(star+"@"+(first-a));}
                records.Add(new {star=star,flux_min_z=Products.Number(minZ),background_z=Products.Number(skyOK?maxBg:double.NaN),
                    sky_scatter_z=Products.Number(skyOK?maxNoise:double.NaN),fwhm_z=Products.Number(imageOK?maxWidth:double.NaN),residual_z=Products.Number(imageOK?maxJitter:double.NaN)});
            }
            double drift=double.NaN;
            if(hits.Count>=4){var h=hits.ToArray();double span=h.Max(v=>v[2])-h.Min(v=>v[2]);
                if(span>=2&&span<=5){var residual=h.Select((v,i)=>Plane(h,i)).ToArray();if(residual.All(Stats.Finite))drift=Stats.Median(residual);}}
            if(usable>=2)layers[0]=synchronous.Max()>=Math.Max(2,.6*usable)||drift<=1;
            if(skyRefs>0&&outside.Any(f=>Stats.Finite(Roi(f,0,4))))layers[1]=skyHit;
            double bic=double.NaN;
            if(enough&&ev.Count>5&&!ev.OpenStart&&!ev.OpenEnd&&a>=10&&p.Length-b>=10){
                double ex=p[a].Seconds,box=Loss(p,errors,ev.Start,ev.End,0,0),best=box;
                foreach(int l in new[]{0,2,3,4})foreach(int r in new[]{0,2,3,4})if(l+r>0)
                    best=Math.Min(best,Loss(p,errors,ev.Start,ev.End,l*ex,r*ex)+(l*r==0?1:2)*Math.Log(p.Length));
                bic=box-best;layers[2]=bic>6;
            }
            if(imageRefs>=2)layers[3]=blurred.Max()>=2;
            double[] weights={.4,.25,.2,.15};double sum=0;
            for(int j=0;j<4;j++)if(layers[j].HasValue){ev.Coverage+=weights[j];if(layers[j].Value)sum+=weights[j];}
            if(ev.Coverage>0)ev.CloudScore=100*sum/ev.Coverage;
            ev.CloudLabel=layers.Count(v=>v.HasValue)<2||ev.Coverage<.5?"证据不足":ev.CloudScore>=60?"高云干扰":ev.CloudScore>=30?"疑似云干扰·待复核":"低云干扰";
            if(overlap || layers[0]==true && ev.CloudDrop>.08) {ev.CloudLabel="疑似云干扰·待复核";if(ev.Status=="candidate")ev.Status="review";}
            ev.Evidence=new Dictionary<string,object>{{"comparison",layers[0]},{"sky",layers[1]},{"morphology",layers[2]},{"image",layers[3]},
                {"baseline_points",outside.Length},{"baseline_left",outside.Count(x=>x.Mid<ev.Start)},{"baseline_right",outside.Count(x=>x.Mid>ev.End)},{"overlapping_comparison_dip",overlap},{"comparison_order",order.Zip(hits,(id,h)=>new {id,h}).OrderBy(pair=>pair.h[2]).Select(pair=>pair.id).ToArray()},{"drift_loo_frames",Products.Number(drift)},{"ramp_delta_bic",Products.Number(bic)},{"stars",records}};
        }

        // Two overlapping box components. For each timing proposal solve the three
        // weighted normal equations, comparing against a single box and a gap
        // restored to baseline between two independent dips.
        static void Staircase(LightPoint[] p,double[] times,double[] err,List<CurveEvent> group) {
            foreach(var ev in group.Where(v=>!v.CloudOnly&&!v.OpenStart&&!v.OpenEnd).ToArray()){
                int a=Index(times,ev.Start),b=Index(times,ev.End);
                int l=Math.Max(0,a-64),r=Math.Min(p.Length,b+64);
                if(a-l<5||r-b<5||b-a<2||r-l>8192)continue;
                var local=p.Skip(l).Take(r-l).ToArray();var y=local.Select(Flux).ToArray();var ends=new int[y.Length];
                var errors=err.Skip(l).Take(y.Length).ToArray();
                int count=Kernels.segment_flux(y,y.Length,Stats.Median(errors),Math.Max(24,4*Math.Log(y.Length)),ends);
                for(int k=0;k+4<count;k++){
                    int i=ends[k],j=ends[k+1],m=ends[k+2],n=ends[k+3];
                    if(j-i<2||m-j<2||n-m<2||Math.Abs(j+l-a)>1||Math.Abs(m+l-b)>1)continue;
                    Func<int,double> edge=u=>(local[u-1].Mid+local[u].Mid)/2;
                    double[] t={edge(i),edge(j),edge(m),edge(n)};
                    double single=Math.Min(Loss(local,errors,t[0],t[3],0,0),Loss(local,errors,t[1],t[2],0,0));
                    double best=double.PositiveInfinity;double[] levels=null;bool nested=false;
                    double independent=double.PositiveInfinity;
                    for(int model=0;model<3;model++) {
                        var mat=new double[3,4];var h=new double[3];h[0]=1;
                        double constant=0;
                        for(int u=0;u<y.Length;u++){
                            h[1]=Rise(local[u],t[0],0)-Rise(local[u],model==0?t[2]:model==1?t[3]:t[1],0);
                            h[2]=Rise(local[u],model==2?t[2]:t[1],0)-Rise(local[u],model==1?t[2]:t[3],0);
                            double w=1/(errors[u]*errors[u]);constant+=w*y[u]*y[u];
                            for(int v=0;v<3;v++){for(int z=0;z<3;z++)mat[v,z]+=w*h[v]*h[z];mat[v,3]+=w*h[v]*y[u];}
                        }
                        var rhs=new[]{mat[0,3],mat[1,3],mat[2,3]};
                        for(int v=0;v<3;v++){double scale=mat[v,v];for(int z=v;z<4;z++)mat[v,z]/=scale;
                            for(int u=0;u<3;u++)if(u!=v){scale=mat[u,v];for(int z=v;z<4;z++)mat[u,z]-=scale*mat[v,z];}}
                        double loss=constant;for(int v=0;v<3;v++)loss-=rhs[v]*mat[v,3];
                        if(model==2){independent=loss;continue;}
                        if(loss<best&&mat[0,3]>0&&mat[1,3]<0&&mat[2,3]<0){best=loss;nested=model==1;levels=new[]{-mat[1,3]/mat[0,3],-mat[2,3]/mat[0,3]};}
                    }
                    if(levels!=null&&single-best-3*Math.Log(y.Length)>10&&independent-best>10){
                        if(ev.Evidence.ContainsKey("overlapping_comparison_dip")&&Equals(ev.Evidence["overlapping_comparison_dip"],true)){
                            ev.Evidence["alternative_step_contacts_utc"]=t.Select(FieldImage.Utc).ToArray();
                            ev.Note+=" 阶梯模型与比较星减光重叠，保留原目标接触供复核。";continue;
                        }
                        var bounds=new List<double>();foreach(int u in new[]{i,j,m,n}){
                            bounds.Add(local[u-1].Mid-local[u-1].Seconds/2-t[0]);bounds.Add(local[u].Mid+local[u].Seconds/2-t[0]);}
                        double origin=t[0];var result=new double[14];for(int v=0;v<4;v++)result[v]=t[v]-origin;
                        result[4]=levels[0];result[5]=levels[1];
                        int fit=Kernels.step_intervals(local.Select(v=>v.Mid-origin).ToArray(),local.Select(v=>v.Seconds).ToArray(),
                            y,errors,y.Length,bounds.ToArray(),nested?1:0,a+27,result);Stats.Check(fit);
                        if(fit>0){for(int v=0;v<4;v++)t[v]=origin+result[v];levels=new[]{result[4],result[5]};}
                        if(fit==2)ev.StepCI=Enumerable.Range(0,4).Select(v=>new[]{origin+result[6+2*v],origin+result[7+2*v]}).ToArray();
                        ev.Model="double_step";ev.Method="exposure_integrated_steps";ev.Steps=t;ev.StepDepths=levels;
                        ev.Start=t[0];ev.End=t[3];ev.Depth=levels.Sum();ev.Count=n-i;
                        ev.IngressBracket=new[]{local[i-1].Mid-local[i-1].Seconds/2,local[i].Mid+local[i].Seconds/2};
                        ev.EgressBracket=new[]{local[n-1].Mid-local[n-1].Seconds/2,local[n].Mid+local[n].Seconds/2};
                        ev.D95=ev.StepCI==null?null:ev.StepCI[0];ev.R95=ev.StepCI==null?null:ev.StepCI[3];
                        ev.Evidence["nested_components"]=nested;ev.Note+=" 双阶梯 "+string.Join(" / ",t.Select(FieldImage.Utc));
                    }
                }
            }
        }
        // Keep one homogeneous scalar segment. ROI arrays outside the 2048-frame
        // baseline neighbourhood can be discarded before running resampling.
        static IEnumerable<LightPoint[]> Segments(IEnumerable<LightPoint> source,List<CurveEvent> events) {
            var points=new List<LightPoint>();LightPoint previous=new LightPoint();int next=0;
            foreach(var input in source) {
                var p=input;
                if(points.Count>0&&(!Join(previous,p)||!Stats.Finite(Flux(p))||!Stats.Finite(Flux(previous)))) {
                    yield return points.ToArray();points.Clear();
                }
                double reach=2050*(1.7*Math.Max(p.Seconds,p.Cadence)+.002);
                while(next<events.Count&&events[next].End<p.Mid-reach)next++;
                if(next==events.Count||events[next].Start>p.Mid+reach)p.Diagnostics=null;
                points.Add(p);previous=p;
            }
            if(points.Count>0)yield return points.ToArray();
        }
        public static void Measure(IEnumerable<LightPoint> all,List<CurveEvent> events) {
            var maxima=new double[Draws];var scores=new Dictionary<CurveEvent,double>();bool complete=true;
            bool shortEvents=events.Any(e=>!e.CloudOnly&&e.Count<=5&&!e.OpenStart&&!e.OpenEnd);
            int start=0;
            foreach(var p in Segments(all,events)){
                start+=p.Length;
                if(p.Length<20||p.Any(x=>!Stats.Finite(Flux(x))))continue;
                var y=p.Select(Flux).ToArray();var t=p.Select(x=>x.Mid).ToArray();
                var group=events.Where(v=>v.End>=t[0]&&v.Start<=t[t.Length-1]).ToList();
                var mask=Enumerable.Repeat((byte)1,p.Length).ToArray();
                foreach(var ev in group)for(int i=Index(t,ev.Start);i<Index(t,ev.End);i++)mask[i]=0;
                var diffs=y.Skip(1).Select((v,i)=>mask[i]*mask[i+1]==0?double.NaN:v-y[i]).ToArray();
                double floor=Scale(diffs,1e-8)/Math.Sqrt(2);
                var err=p.Select(x=>Stats.Finite(Error(x))?Math.Max(floor,Error(x)):floor).ToArray();
                var observed=new double[p.Length*5];int result=0;
                if(shortEvents){result=Kernels.ste_search(y,err,mask,p.Length,start,Draws,maxima,observed);Stats.Check(result);if(result==0)complete=false;}
                foreach(var ev in group){
                    int a=Index(t,ev.Start),b=Index(t,ev.End);
                    if(b<=a)continue;
                    int l=Math.Max(0,a-48),r=Math.Min(p.Length,b+48);
                    foreach(var other in group.Where(o=>o!=ev&&!o.CloudOnly)){
                        if(other.End<=ev.Start)l=Math.Max(l,Index(t,other.End));
                        if(other.Start>=ev.End)r=Math.Min(r,Index(t,other.Start));
                    }
                    var local=p.Skip(l).Take(r-l).ToArray();var errors=err.Skip(l).Take(r-l).ToArray();
                    bool overlap=!ev.CloudOnly&&group.Any(o=>o.CloudOnly&&o.Depth>=.25*ev.Depth&&o.Start<ev.End&&o.End>ev.Start);
                    var before=new List<LightPoint>();var after=new List<LightPoint>();
                    for(int i=a-1;i>=0&&i>=a-2048&&before.Count<48;i--)if(mask[i]!=0)before.Add(p[i]);
                    before.Reverse();
                    for(int i=b;i<p.Length&&i<b+2048&&after.Count<48;i++)if(mask[i]!=0)after.Add(p[i]);
                    Cloud(ev,local,a-l,b-l,errors,overlap,before.Concat(after).ToArray(),before.Count>=10&&after.Count>=10);
                    if(ev.CloudOnly||ev.OpenStart||ev.OpenEnd)continue;
                    if(ev.Count<=5&&b-a<=5&&result>0)scores[ev]=observed[a*5+b-a-1];
                    else if(ev.Count>5&&a-l>=10&&r-b>=10){
                        double origin=ev.Start;var ans=new double[7];
                        var bounds=ev.IngressBracket.Concat(ev.EgressBracket).Select(v=>v-origin).ToArray();
                        int ok=Kernels.contact_interval(local.Select(x=>x.Mid-origin).ToArray(),local.Select(x=>x.Seconds).ToArray(),
                            local.Select(Flux).ToArray(),errors,local.Length,bounds,a+1,ans);Stats.Check(ok);
                        if(ok>0){ev.Start=origin+ans[0];ev.End=origin+ans[1];ev.Depth=ans[2];ev.Method="exposure_integrated_box";
                            ev.D95=new[]{origin+ans[3],origin+ans[4]};ev.R95=new[]{origin+ans[5],origin+ans[6]};}
                    }
                }
                Staircase(p,t,err,group);
            }
            foreach(var ev in events){
                ev.Id=(ev.CloudOnly?"C":"E")+(events.IndexOf(ev)+1).ToString("D3");
                if(complete&&ev.Model=="box"&&scores.ContainsKey(ev))ev.Fap=(1+maxima.Count(v=>v>=scores[ev]))/(double)(Draws+1);
                ev.Note+=" "+ev.CloudLabel+(Stats.Finite(ev.CloudScore)?"（"+ev.CloudScore.ToString("0.0")+"）":"");
                if(!ev.CloudOnly)ev.Note+=Stats.Finite(ev.Fap)?" 全搜索 p="+ev.Fap.ToString("0.0000")+(ev.Fap<=.01?"，显著":"，未达门槛"):
                    ev.D95!=null?" D 95% "+FieldImage.Utc(ev.D95[0])+" ～ "+FieldImage.Utc(ev.D95[1])+"；R 95% "+FieldImage.Utc(ev.R95[0])+" ～ "+FieldImage.Utc(ev.R95[1]):" 接触统计不足";
            }
        }
        static int Index(double[] times,double t){int i=Array.BinarySearch(times,t);return i<0?~i:i;}
    }
}