using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;

namespace OccultOUC
{
    internal sealed class CurveEvent
    {
        public double Start, End, Depth, Score, Scatter, CloudDrop, RawDrop=double.NaN;
        public double[] IngressBracket, EgressBracket;
        public int Count;
        public string Id,CloudLabel,Model="box";
        public Dictionary<string,object> Evidence=new Dictionary<string,object>();
        public double CloudScore=double.NaN,Coverage,Fap=double.NaN;
        public double[][] StepCI;
        public double[] D95,R95,Steps,StepDepths;
        public bool OpenStart, OpenEnd, CloudOnly;
        public string Status, Method="threshold", Note;
        public string Label { get { return Status=="candidate"?"掩星候选":Status=="cloud"?"比较星同步减光":Status=="single"?"单帧异常":"待复核减光"; } }
        public string Caption() { return Label+(CloudOnly?" · 开始 ":" · 入掩 ")+(OpenStart?"未覆盖":FieldImage.Utc(Start).Substring(11))+(CloudOnly?" · 结束 ":" · 出掩 ")+
            (OpenEnd?"待恢复/未覆盖":FieldImage.Utc(End).Substring(11))+" · 深度 "+(100*Depth).ToString("0.0",FieldImage.Inv)+"%（UTC）"; }
        public Dictionary<string,object> Json()
        {
            return new Dictionary<string,object> {{"event_id",Id},{"revision",2},{"cloud_score",Products.Number(CloudScore)},{"cloud_label",CloudLabel},{"coverage",Coverage},{"cloud_evidence",Evidence},{"ste_fap",Products.Number(Fap)},{"ingress_ci95",D95},{"egress_ci95",R95},{"model",Model},{"contacts_utc",Steps==null?null:Steps.Select(FieldImage.Utc).ToArray()},{"step_depths",StepDepths},{"step_ci95",StepCI},{"start",Start},{"end",End},{"duration",OpenStart||OpenEnd?(double?)null:End-Start},
                {"ingress_utc",OpenStart?null:FieldImage.Utc(Start)},{"egress_utc",OpenEnd?null:FieldImage.Utc(End)},
                {"depth",Depth},{"score",Score},{"scatter",Scatter},{"n",Count},{"method",Method},{"status",Status},
                {"note",Note},{"comparison_drop",Products.Number(CloudDrop)},{"target_aperture_drop",Products.Number(RawDrop)},{"comparison_only",CloudOnly},
                {"ingress_bracket",IngressBracket},{"egress_bracket",EgressBracket},{"open_start",OpenStart},{"open_end",OpenEnd}};
        }
    }

    internal static class CurveAnalysis
    {
        public const string Description="根据逐帧光变识别减光，分别拟合入掩和出掩。用目标孔径净通量和比较星变化核对差分减光。单帧异常、参考不足及未覆盖的边界单独标记。多次减光本身不能证明双小行星。";
        const int Block=8192, Overlap=2048;
        static double Mean(double[] y,int a,int b) { double s=0;for(int i=a;i<b;i++)s+=y[i];return s/Math.Max(1,b-a); }
        static double Noise(double[] y)
        {
            return Math.Max(1e-6,Stats.Mad(y.Skip(1).Select((v,i)=>v-y[i]))/Math.Sqrt(2));
        }
        public static List<CurveEvent> Analyze(LightPoint[] points,bool fit=true)
        {
            return Classify(AnalyzeBlock(points,fit));
        }
        static List<CurveEvent> AnalyzeBlock(LightPoint[] points,bool fit)
        {
            var result=new List<CurveEvent>();
            // Never interpolate lost frames or normalize across a changed comparison basis.
            for(int begin=0;begin<points.Length;) {
                bool relative=Stats.Finite(points[begin].Relative);
                int end=begin+1;
                while(end<points.Length && end-begin<Block && LightSmoother.Continuous(points[end-1],points[end]) &&
                    Math.Abs(points[end].Seconds-points[end-1].Seconds)<1e-8 &&
                    Stats.Finite(points[end].Relative)==relative && (relative||Stats.Finite(points[end].Raw)))end++;
                if(end-begin>=20) {
                    var p=points.Skip(begin).Take(end-begin).ToArray();
                    var y=p.Select(v=>relative?v.Relative:v.Raw/Math.Max(1e-9,v.Seconds)).ToArray();
                    if(y.All(Stats.Finite)) Find(p,y,false,relative,fit,result);
                    // Keep the common-mode dip visible even if differential photometry
                    // successfully removed it; it must not become a claimed occultation.
                    if(p.All(v=>v.Comparisons>=2 && v.Common>0 && Stats.Finite(v.Common)))
                        Find(p,p.Select(v=>v.Common).ToArray(),true,true,false,result);
                }
                begin=end;
            }
            return result;
        }

        static List<CurveEvent> Classify(List<CurveEvent> result)
        {
            var clouds=result.Where(e=>e.CloudOnly).ToArray();
            foreach(var ev in result.Where(e=>!e.CloudOnly)) {
                double commonDepth=clouds.Where(c=>c.End>ev.Start && c.Start<ev.End).Select(c=>c.Depth).DefaultIfEmpty(0).Max();
                if(commonDepth<=0)continue;
                // A weak transparency trend may enclose both contacts. Require the
                // unnormalized target to fade against both flanks before retaining it.
                bool distinct=ev.RawDrop>=.5*ev.Depth && Math.Abs(ev.CloudDrop)<.25*ev.Depth && commonDepth<.25*ev.Depth;
                if(!distinct && ev.Status=="candidate")ev.Status="review";
                ev.Note+=(ev.Note.Length>0?"；":"")+(distinct?"期间比较星有较弱变化，目标孔径净通量也有独立减光":
                    "减光与比较星共同变暗重合，需排查透明度影响");
            }
            return result.OrderBy(e=>e.Start).ToList();
        }

        static int Segment(double[] y,double sigma,int[] ends)
        {
            int count=Kernels.segment_flux(y,y.Length,sigma,Math.Max(24,4*Math.Log(y.Length)),ends);
            Stats.Check(count);return count;
        }

        static void Find(LightPoint[] p,double[] y,bool common,bool differential,bool fit,List<CurveEvent> output)
        {
            double baseline=Stats.Median(y),sigma=Noise(y);
            if(!(baseline>0))return;
            // Observed differential scatter includes comparison noise; the target
            // aperture uncertainty supplies a floor when the samples are unusually quiet.
            if(!common) {
                double noise=Stats.Median(p.Select(v=>differential?v.RelativeError:v.Noise/Math.Max(1e-9,v.Seconds)));
                if(Stats.Finite(noise))sigma=Math.Max(sigma,.7*noise);
            }
            sigma=Math.Max(sigma,baseline*.0001);
            var ends=new int[y.Length];
            double[] proposed=y;
            int count=Segment(y,sigma,ends);
            int stableLength=Math.Min(20,Math.Max(5,y.Length/20));
            for(int k=0;k<count;k++) {
                int start=k==0?0:ends[k-1];
                if(ends[k]-start>=stableLength)baseline=Math.Max(baseline,Mean(y,start,ends[k]));
            }
            // Detect isolated positive excursions above the supported bright state.
            // A brief recovery to the normal baseline between two dips is retained.
            for(int k=0;k<count && count>1;k++) {
                int a=k==0?0:ends[k-1],b=ends[k];
                if(b-a>2 || Mean(y,a,b)<=baseline+4*sigma)continue;
                if(proposed==y)proposed=(double[])y.Clone();
                double left=a==0?double.NaN:Mean(y,k==1?0:ends[k-2],a);
                double right=b==y.Length?double.NaN:Mean(y,b,ends[k+1]);
                for(int i=a;i<b;i++)proposed[i]=!Stats.Finite(left)?right:!Stats.Finite(right)?left:
                    left+(right-left)*(i-a+1)/(b-a+1);
            }
            if(proposed!=y)count=Segment(proposed,sigma,ends);
            var starts=new int[count];var means=new double[count];var low=new bool[count];
            for(int k=0;k<count;k++) {
                starts[k]=k==0?0:ends[k-1];means[k]=Mean(proposed,starts[k],ends[k]);
            }
            for(int k=0;k<count;k++)low[k]=baseline-means[k]>Math.Max(3*sigma/Math.Sqrt(ends[k]-starts[k]),baseline*.003);
            for(int k=0;k<count;k++) {
                if(!low[k])continue;
                // A deeper step inside a broad transparency dip is a separate
                // event. Do not swallow it into the surrounding low baseline.
                int last=k;while(last+1<count && low[last+1] && Math.Abs(means[last+1]-means[last])<=2*sigma)last++;
                int a=starts[k],b=ends[last],n=b-a;
                int l=k==0?a:Math.Max(starts[k-1],a-Math.Max(20,3*n));
                int r=last+1==count?b:Math.Min(ends[last+1],b+Math.Max(20,3*n));
                double left=l<a?Mean(proposed,l,a):double.NaN,right=r>b?Mean(proposed,b,r):double.NaN;
                double level=Stats.Median(new[]{left,right});
                if(!Stats.Finite(level)) {k=last;continue;}
                double insideLevel=Mean(proposed,a,b);
                bool both=l<a && r>b;
                double baselineVariance=both?.25*(1.0/(a-l)+1.0/(r-b)):1.0/(a-l+r-b);
                double drop=level-insideLevel,score=drop/sigma/Math.Sqrt(1.0/n+baselineVariance);
                if(score<7 || drop<=0 || (both && insideLevel>=Math.Min(left,right))) {k=last;continue;}
                double cadence=Stats.Median(p.Skip(1).Select((v,i)=>v.Mid-p[i].Mid));
                var ev=new CurveEvent {Start=a>0?.5*(p[a-1].Mid+p[a].Mid):p[a].Mid-p[a].Seconds/2,
                    End=b<p.Length?.5*(p[b-1].Mid+p[b].Mid):p[b-1].Mid+p[b-1].Seconds/2,
                    Depth=drop/level,Score=score,Scatter=sigma,Count=n,CloudOnly=common,
                    OpenStart=a==0,OpenEnd=b==p.Length,CloudDrop=double.NaN,
                    IngressBracket=a>0?new[]{p[a-1].Mid-p[a-1].Seconds/2,p[a].Mid+p[a].Seconds/2}:null,
                    EgressBracket=b<p.Length?new[]{p[b-1].Mid-p[b-1].Seconds/2,p[b].Mid+p[b].Seconds/2}:null};
                var notes=new List<string>();
                bool review=ev.OpenStart||ev.OpenEnd||a-l<3||r-b<3;
                double localNoise=Stats.Mad(y.Skip(l).Take(a-l).Concat(y.Skip(b).Take(r-b)));
                if(localNoise>sigma*1.5 && score*sigma/localNoise<7) {review=true;notes.Add("附近亮度存在相关波动，显著性需复核");}
                if(ev.OpenStart||ev.OpenEnd)notes.Add("未覆盖完整边界，无法给出完整时长");
                else if(a-l<3||r-b<3)notes.Add("边界旁有效曝光不足，接触时刻需复核");
                if(!differential || p.Skip(l).Take(r-l).Any(v=>v.Comparisons<2)) {review=true;notes.Add("可靠比较星不足 2 颗，不能排除云层/透明度变化");}
                if(Stats.Finite(left)&&Stats.Finite(right)&&Math.Abs(left-right)>Math.Max(.08*level,4*sigma)) {
                    review=true;notes.Add("减光前后基线不一致");
                }
                if(!common && both) {
                    double rawOutside=Math.Min(Stats.Median(p.Skip(l).Take(a-l).Select(v=>v.Raw)),
                        Stats.Median(p.Skip(b).Take(r-b).Select(v=>v.Raw)));
                    double rawInside=Stats.Median(p.Skip(a).Take(n).Select(v=>v.Raw));
                    if(rawOutside>0)ev.RawDrop=1-rawInside/rawOutside;
                }
                var inside=p.Skip(a).Take(n).Where(v=>v.Comparisons>=2&&v.Common>0).Select(v=>v.Common).ToArray();
                var outside=p.Skip(l).Take(a-l).Concat(p.Skip(b).Take(r-b)).Where(v=>v.Comparisons>=2&&v.Common>0).Select(v=>v.Common).ToArray();
                if(inside.Length>=n*.8&&outside.Length>=4) {
                    double cm=Stats.Median(outside),cn=Math.Max(.0001*cm,Stats.Mad(outside));
                    ev.CloudDrop=1-Stats.Median(inside)/cm;
                    if(!common && Math.Abs(ev.CloudDrop)>Math.Max(.08,4*cn/cm/Math.Sqrt(Math.Max(1,n)))) {
                        review=true;notes.Add(ev.CloudDrop>0?"比较星同步变暗，疑似云层；保留目标额外减光供复核":
                            "比较星亮度明显上升，差分归一化可能造成假减光");
                    }
                }
                if(last>k+1) {review=true;notes.Add("减光内部有多个亮度层次，需复核渐变或复合事件");}
                if(fit&&!common&&!ev.OpenStart&&!ev.OpenEnd&&n>=3) {
                    // Exclude neighbouring events from each independent contact fit.
                    int first=l,stop=r;
                    double center=.5*(ev.Start+ev.End),reach=Math.Max(15,3*(ev.End-ev.Start));
                    while(first<a&&p[first].Mid<center-reach)first++;
                    while(stop>b&&p[stop-1].Mid>center+reach)stop--;
                    if(stop-first>10) {
                        double origin=ev.Start;var answer=new double[3];
                        int code=Kernels.fit_contacts(p.Skip(first).Take(stop-first).Select(v=>v.Mid-origin).ToArray(),
                            p.Skip(first).Take(stop-first).Select(v=>v.Seconds).ToArray(),y.Skip(first).Take(stop-first).ToArray(),
                            (UIntPtr)(uint)(stop-first),ev.End-ev.Start,cadence,answer);
                        Stats.Check(code);
                        if(code>0&&origin+answer[0]>=ev.IngressBracket[0]&&origin+answer[0]<=ev.IngressBracket[1]&&
                            origin+answer[1]>=ev.EgressBracket[0]&&origin+answer[1]<=ev.EgressBracket[1]) {
                            ev.Start=origin+answer[0];ev.End=origin+answer[1];ev.Depth=answer[2];ev.Method="exposure_integrated_box";
                        }
                    }
                }
                if(n==1)notes.Add("仅一张曝光变暗，不能独立确认事件");
                ev.Status=common?"cloud":n==1?"single":review?"review":"candidate";
                if(common)notes.Add("比较星共同变化；同步大气或仪器影响，不能单独据此认定掩星");
                ev.Note=string.Join("；",notes.ToArray());output.Add(ev);k=last;
            }
        }

        // The final live report reads scalar CSV data in overlapping bounded
        // blocks. It never retains the FITS sequence or an ever-growing curve.
        public static List<CurveEvent> Final(string path) {
            var events=Scan(Read(path,false));
            if(events.Count!=0)EventEvidence.Measure(Read(path),events);
            return events;
        }
        public static List<CurveEvent> Final(IEnumerable<LightPoint> source) {
            var events=Scan(source);
            if(events.Count!=0)EventEvidence.Measure(source,events);
            return events;
        }
        public static List<CurveEvent> Scan(IEnumerable<LightPoint> source)
        {
            var all=new List<CurveEvent>();var block=new List<LightPoint>(Block);
            foreach(var p in source) {
                block.Add(p);
                if(block.Count==Block) {Merge(all,AnalyzeBlock(block.ToArray(),true));block.RemoveRange(0,Block-Overlap);}
            }
            if(block.Count>0)Merge(all,AnalyzeBlock(block.ToArray(),true));
            return Classify(all);
        }
        static void Merge(List<CurveEvent> all,List<CurveEvent> more)
        {
            foreach(var ev in more) {
                var old=all.LastOrDefault(v=>v.CloudOnly==ev.CloudOnly && Math.Min(v.End,ev.End)-Math.Max(v.Start,ev.Start)>
                    .3*Math.Min(v.End-v.Start,ev.End-ev.Start));
                if(old==null) {all.Add(ev);continue;}
                bool complete=!ev.OpenStart&&!ev.OpenEnd;
                if(complete || (old.OpenStart||old.OpenEnd)&&ev.Count>old.Count) {all.Remove(old);all.Add(ev);}
                else if(old.OpenEnd&&ev.OpenStart) {old.End=Math.Max(old.End,ev.End);old.OpenEnd=ev.OpenEnd;
                    old.Status="review";old.Note="持续异常跨分析段，接触时刻未作完整联合拟合";}
            }
        }
        public static Dictionary<string,object> Primary(IList<CurveEvent> events)
        {
            var best=events.Where(e=>e.Status=="candidate").OrderByDescending(e=>e.Score).FirstOrDefault();
            return best==null?null:best.Json();
        }
        public static string Html(IList<CurveEvent> events)
        {
            var s=new StringBuilder("<h2>自动减光判定</h2><p>"+Description+"</p>");
            if(events.Count==0)return s.Append("<p>未找到显著候选；这不等同于排除低信噪比或观测范围外的掩星。</p>").ToString();
            s.Append("<p>掩星候选 "+events.Count(e=>e.Status=="candidate")+" 次；其余异常保留供复核。绿色标出候选，橙色标出待复核的目标减光。</p>");
            foreach(bool common in new[]{false,true}) {
                var group=events.Where(e=>e.CloudOnly==common).ToArray();if(group.Length==0)continue;
                if(common)s.Append("<details><summary>比较星共同亮度变化（"+group.Length+" 段，展开查看）</summary>");
                s.Append("<div style='overflow-x:auto'><table style='border-collapse:collapse;width:100%;font-size:14px'><tr><th>判定</th><th>"+(common?"开始":"入掩")+" UTC</th><th>"+(common?"结束":"出掩")+" UTC</th><th>持续 s</th><th>深度</th><th>说明</th></tr>");
                foreach(var e in group) s.Append("<tr><td style='padding:6px;border-bottom:1px solid #ddd'>"+e.Label+"</td><td>"+(e.OpenStart?"未覆盖":FieldImage.Utc(e.Start))+"</td><td>"+
                (e.OpenEnd?"待恢复/未覆盖":FieldImage.Utc(e.End))+"</td><td>"+(e.OpenStart||e.OpenEnd?"—":(e.End-e.Start).ToString("0.000",FieldImage.Inv))+
                "</td><td>"+(100*e.Depth).ToString("0.0",FieldImage.Inv)+"%</td><td>"+WebUtility.HtmlEncode(e.Note)+
                (e.Note.Length==0?"":"；")+(e.Method=="exposure_integrated_box"?"原始曝光积分拟合":"边界由相邻曝光夹定")+
                (!common && Stats.Finite(e.RawDrop)?"<br>目标孔径净通量变化 "+(-e.RawDrop).ToString("+0.0%;-0.0%;0.0%",FieldImage.Inv):"")+
                (!common && Stats.Finite(e.CloudDrop)?"<br>同期比较星变化 "+(-e.CloudDrop).ToString("+0.0%;-0.0%;0.0%",FieldImage.Inv):"")+"</td></tr>");
                s.Append("</table></div>");if(common)s.Append("</details>");
            }
            return s.Append("<p>JSON 分别保存实际曝光夹定范围与可辨识接触的 95% 统计区间。短事件检验搜索同组连续曝光中所有 1–5 帧窗口，1999 次模拟的全局 p≤0.01 标记统计显著。单帧噪声、闪烁和云层仍需结合原始图像复核。</p>").ToString();
        }
        internal static string[] Split(string line)
        {
            var cells=new List<string>();var s=new StringBuilder();bool quote=false;
            for(int i=0;i<line.Length;i++) {
                char c=line[i];if(c=='"') {if(quote&&i+1<line.Length&&line[i+1]=='"'){s.Append(c);i++;}else quote=!quote;}
                else if(c==','&&!quote) {cells.Add(s.ToString());s.Clear();}else s.Append(c);
            }
            cells.Add(s.ToString());return cells.ToArray();
        }
        public static IEnumerable<LightPoint> Read(string path,bool diagnostics=true)
        {
            using(var reader=new StreamReader(path)) {
                var names=Split(reader.ReadLine());
                int ser=Array.IndexOf(names,"ser_ticks_utc");
                Func<string[],string,double> get=(cells,key)=>{int index=Array.IndexOf(names,key);double v;
                    return index>=0&&index<cells.Length&&double.TryParse(cells[index],System.Globalization.NumberStyles.Float,FieldImage.Inv,out v)?v:double.NaN;};
                string line;
                while((line=reader.ReadLine())!=null) {
                    var cells=Split(line);int utc=Array.IndexOf(names,"mid_UTC");
                    double basis=get(cells,"photometry_basis_window"),refs=get(cells,"comparison_count");
                    int roi=Array.IndexOf(names,"roi_v2");
                    long ticks;double mid=ser>=0 && ser<cells.Length && long.TryParse(cells[ser],out ticks)?SerFrame.Unix(ticks):FieldImage.Unix(cells[utc]);
                    yield return new LightPoint {Diagnostics=diagnostics&&roi>=0&&roi<cells.Length?RoiEvidence.Unpack(cells[roi]):null,Mid=mid,Seconds=get(cells,"exposure_s"),
                        Raw=get(cells,"target_ADU"),Noise=names.Contains("target_noise_ADU")?get(cells,"target_noise_ADU"):get(cells,"aperture_noise_ADU"),
                        Relative=get(cells,"relative_flux"),Common=get(cells,"comparison_ensemble"),RelativeError=get(cells,"target_aperture_error_relative"),
                        Basis=Stats.Finite(basis)?(int)basis:0,Comparisons=Stats.Finite(refs)?(int)refs:0};
                }
            }
        }
    }
}
