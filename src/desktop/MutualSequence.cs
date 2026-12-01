using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Text;
using System.Drawing;
using System.Windows.Forms;
using System.Web.Script.Serialization;

namespace OccultOUC
{
    internal sealed class MoonReading
    {
        public double X,Y,Flux=double.NaN,Noise=double.NaN,Background=double.NaN;
        public string Flag="OK";
        public bool Predicted;
        public bool Good {get{return Flag=="OK";}}
    }
    internal sealed class MutualTracker
    {
        readonly MutualConfig config;
        readonly MoonMark[] marks;
        readonly double[] positions;
        readonly int guide;
        readonly float[] guidePatch;
        readonly int patchSide;
        double gx,gy;
        public MutualTracker(MutualConfig c,FieldImage reference) {
            config=c;marks=c.Marks;guide=c.Guide==null?1:marks.Length-1;
            positions=marks.SelectMany(m=>new[]{m.X,m.Y,m.Radius}).ToArray();
            var xy=new double[2];
            for(int i=0;i<marks.Length;i++)if(Centre(reference,positions[3*i],positions[3*i+1],marks[i].Radius,xy)) {positions[3*i]=xy[0];positions[3*i+1]=xy[1];}
            gx=positions[3*guide];gy=positions[3*guide+1];
            int radius=Math.Min(64,(int)Math.Ceiling(marks[guide].Radius)+3),cx=(int)Math.Round(gx),cy=(int)Math.Round(gy);
            if(cx-radius>=0 && cy-radius>=(reference.Cards.ContainsKey("GPS_SEQ")?24:0) && cx+radius<reference.Width && cy+radius<reference.Height) {
                patchSide=2*radius+1;guidePatch=new float[patchSide*patchSide];
                for(int y=0;y<patchSide;y++)Array.Copy(reference.Pixels,(cy-radius+y)*reference.Width+cx-radius,guidePatch,y*patchSide,patchSide);
            }
        }
        static bool Centre(FieldImage f,double x,double y,double r,double[] xy) {
            r=Math.Max(4,r);int mask=f.Cards.ContainsKey("GPS_SEQ")?24:0;
            if(x-r<0 || y-r<mask || x+r>=f.Width || y+r>=f.Height)return false;
            return Kernels.mutual_centroid(f.Pixels,f.Width,f.Height,x,y,r,mask,xy)!=0;
        }
        public static double Saturation(FieldImage f) {
            if(Stats.Finite(f.Number("SATURATE")))return f.Number("SATURATE");
            // BITSHIFT is the applied shift from the saved container depth (negative = right shift).
            double bits=f.Number("BITPIX"),shift=f.Number("BITSHIFT",0);
            return bits>0 && bits<=32 && shift<=0 && bits+shift>0?Math.Min(f.Saturation(),Math.Pow(2,bits+shift)-1):f.Saturation();
        }
        public static double Gain(FieldImage f) {
            double gain=f.Number("EGAINSAV"),shift=f.Number("BITSHIFT",0);
            if(gain>0 && Stats.Finite(gain))return gain*Math.Pow(2,-shift);
            return double.NaN; // Camera GAIN controls are not electrons/ADU.
        }
        public MoonReading[] Measure(FieldImage f,out double gain,out bool tracking,bool acquire=false) {
            gain=config.Gain??Gain(f);
            if(f.Width!=config.Width || f.Height!=config.Height) {tracking=false;return marks.Select(m=>new MoonReading {Flag="SIZE_CHANGED"}).ToArray();}
            double sat=config.Saturation??Saturation(f);var xy=new double[2];
            tracking=Centre(f,gx,gy,marks[guide].Radius,xy);
            if(!tracking && acquire && guidePatch!=null && Kernels.mutual_acquire(f.Pixels,f.Width,f.Height,guidePatch,patchSide,gx,gy,f.Cards.ContainsKey("GPS_SEQ")?24:0,xy)!=0)
                tracking=Centre(f,xy[0],xy[1],marks[guide].Radius,xy);
            if(!tracking)return marks.Select((m,i)=>new MoonReading {X=positions[3*i],Y=positions[3*i+1],Flag="GUIDE_LOST"}).ToArray();
            double dx=xy[0]-gx,dy=xy[1]-gy;gx=xy[0];gy=xy[1];
            var rows=new MoonReading[marks.Length];
            for(int i=0;i<marks.Length;i++) {
                double x=positions[3*i]+dx,y=positions[3*i+1]+dy;
                bool found=i==guide || Centre(f,x,y,marks[i].Radius,xy);
                if(i==guide){x=gx;y=gy;}else if(found){x=xy[0];y=xy[1];}
                positions[3*i]=x;positions[3*i+1]=y;
                rows[i]=new MoonReading {X=x,Y=y,Predicted=!found};
            }
            for(int i=0;i<marks.Length;i++) {
                if(config.Guide!=null && i==guide){rows[i].Flag="GUIDE_ONLY";continue;}
                var values=new double[5];
                int flag=Kernels.mutual_aperture(f.Pixels,f.Width,f.Height,positions,marks.Length,i,gain,sat*.9999,f.Cards.ContainsKey("GPS_SEQ")?24:0,values);
                rows[i].Flag=new[]{"OK","NO_BACKGROUND","SATURATED","INVALID_PIXEL","EDGE"}[Math.Max(0,Math.Min(4,flag))];
                for(int j=0;j<marks.Length;j++)if(j!=i && Math.Sqrt(Math.Pow(rows[i].X-rows[j].X,2)+Math.Pow(rows[i].Y-rows[j].Y,2))<marks[i].Radius+marks[j].Radius+1)rows[i].Flag="APERTURE_OVERLAP";
                // Keep negative or zero target flux; a deep occultation is not a missing observation.
                if(rows[i].Good){rows[i].Flux=values[0];rows[i].Noise=values[1];rows[i].Background=values[2];}
            }
            return rows;
        }
    }

    internal sealed class MutualBin
    {
        public double Start,Time,Target,Comparison,Check,TimeCheck,RefCheck,CheckFlux,Exposure,TargetVariance,ComparisonVariance;
        public long Count,CheckCount;
        public void Merge(MutualBin b) {Time+=b.Time;Target+=b.Target;Comparison+=b.Comparison;Check+=b.Check;TimeCheck+=b.TimeCheck;RefCheck+=b.RefCheck;CheckFlux+=b.CheckFlux;
            Exposure+=b.Exposure;TargetVariance+=b.TargetVariance;ComparisonVariance+=b.ComparisonVariance;Count+=b.Count;CheckCount+=b.CheckCount;}
        public double Mid {get{return Count>0?Time/Count:Start;}}
        public double Ratio {get{return Count>0 && Comparison>0?Target/Comparison:double.NaN;}}
        public double Control {get{return CheckCount>0 && CheckFlux>0?RefCheck/CheckFlux:double.NaN;}}
        public double Error {get{return Count>0 && Comparison>0?Math.Sqrt(TargetVariance+Ratio*Ratio*ComparisonVariance)/Comparison:double.NaN;}}
    }
    // Bounded history: no image sequence or unbounded measurement list is retained.
    internal sealed class MutualBins
    {
        public double Step=2,Origin=double.NaN;
        public readonly List<MutualBin> Rows=new List<MutualBin>();
        public void Add(double time,double seconds,MoonReading[] r,bool hasCheck) {
            if(double.IsNaN(Origin))Origin=time;
            while((time-Origin)/Step>=4096) {
                var merged=new List<MutualBin>();for(int i=0;i<Rows.Count;i+=2){var b=Rows[i];if(i+1<Rows.Count)b.Merge(Rows[i+1]);merged.Add(b);}
                Rows.Clear();Rows.AddRange(merged);Step*=2;
            }
            int index=Math.Max(0,(int)((time-Origin)/Step));
            while(Rows.Count<=index)Rows.Add(new MutualBin {Start=Origin+Rows.Count*Step});
            var row=Rows[index];
            if(r[0].Good && r[1].Good && r[1].Flux>0){row.Count++;row.Time+=time;row.Target+=r[0].Flux;row.Comparison+=r[1].Flux;row.Exposure+=seconds;row.TargetVariance+=r[0].Noise*r[0].Noise;row.ComparisonVariance+=r[1].Noise*r[1].Noise;}
            if(hasCheck && r[1].Good && r[2].Good && r[2].Flux>0) {row.CheckCount++;row.TimeCheck+=time;row.RefCheck+=r[1].Flux;row.CheckFlux+=r[2].Flux;}
        }
    }

    internal static class MutualSequence
    {
        internal static string N(double v){return Stats.Finite(v)?v.ToString("G12",FieldImage.Inv):"";}
        static string Csv(string s){return "\""+(s??"").Replace("\"","\"\"")+"\"";}
        internal static SkyPanel Panel(FieldImage f,MutualConfig c,MoonReading[] r,double gain,string name) {
            var marks=c.Marks;
            var panel=new SkyPanel {name=name,stars=marks.Select((m,i)=>new Measurement {id=new[]{"目标","比较","检验","导引"}[c.Check==null && c.Guide!=null && i==2?3:i]+(string.IsNullOrWhiteSpace(m.Name)?"":" · "+m.Name),kind=i==0?"target":c.Guide!=null && i==marks.Length-1?"guide":"comparison",
                x_px=r[i].X,y_px=r[i].Y,aperture_radius=m.Radius,flux_adu=Products.Number(r[i].Flux),noise_adu=Products.Number(r[i].Noise),snr=Products.Number(r[i].Flux/r[i].Noise),quality=r[i].Flag+(r[i].Predicted?" / 预测孔径":"")}).ToArray(),asteroids=new Measurement[0],
                meta=new FrameMeta {shape=new[]{f.Height,f.Width},mid_utc=FieldImage.Utc(f.Midpoint),exposure_s=f.Number("EXPTIME"),gain_e_per_adu=Products.Number(gain),registration="手动目标跟踪",file=f.FileName}};
            Views.Thumb(f,panel,null);return panel;
        }
        internal static void SavePanel(SkyPanel panel,string path) {
            using(var canvas=new SkyCanvas {Size=new Size(1200,600)})using(var bitmap=new Bitmap(1200,600)) {
                canvas.ShowPanel(panel);canvas.DrawToBitmap(bitmap,new Rectangle(0,0,1200,600));bitmap.Save(path);
            }
        }
        public static string Run(Dictionary<string,object> request,Action<EngineEvent> send,CancellationToken stop,bool show,RunProgress progress = null) {
            progress = progress ?? new RunProgress(send);
            progress.Stage("正在检查参考图和卫星标记");
            var c=(MutualConfig)request["mutual"];c.Validate();
            string source=(string)request["source"];
            if(!Directory.Exists(source))throw new ArgumentException("卫星互掩请使用观测序列目录。");
            var reference=FieldImage.Read(c.Reference);
            if(reference.Width!=c.Width || reference.Height!=c.Height)throw new ArgumentException("标记与参考图像尺寸不一致，请重新标记。");
            string dir=Path.Combine((string)request["dest"],"Mutual_"+DateTime.Now.ToString("yyyyMMdd_HHmmss_fff")+"_"+Guid.NewGuid().ToString("N").Substring(0,6));Directory.CreateDirectory(dir);c.Save(Path.Combine(dir,"marks.json"));
            send(new EngineEvent {kind="output",text=dir});
            Action<string> log=s=>send(new EngineEvent {kind="log",text=s});
            log("木卫 / 土卫互掩：手动合成孔径 + 比较卫星，跳过星场解析、星表与小行星检索。");
            log("原始 FITS 保持不变；逐帧记录实际曝光时间、位置、通量、背景、质量和噪声。饱和导引不参与测光。");
            var tracker=new MutualTracker(c,reference);double initialGain;bool initialTracking;
            var initial=tracker.Measure(reference,out initialGain,out initialTracking);
            if(!initialTracking || !initial[0].Good || !initial[1].Good || initial[1].Flux<=0)
                throw new ArgumentException("参考图中的目标或比较孔径不可测量："+initial[0].Flag+" / "+initial[1].Flag+"。请检查位置、半径、饱和与图像边缘。");
            var fixedPanel=Panel(reference,c,initial,initialGain,"标记参考图");SavePanel(fixedPanel,Path.Combine(dir,"field.png"));reference=null;
            var recent=new RecentLight();var history=new LightHistory();var controlHistory=new LightHistory();var bins=new MutualBins();
            var timeSources = new SortedSet<string>(StringComparer.Ordinal);
            var cadence=new Queue<double>();var flags=new Dictionary<string,long>();var exposures=new Dictionary<string,long>();var gains=new HashSet<string>();
            long total=0,valid=0,predicted=0;double last=double.NaN,first=double.NaN,end=0,next=0;
            var watch=Stopwatch.StartNew();SkyPanel lastPanel=null;
            Action updateChart = delegate {
                if (!show) return;
                var points = recent.TakeUpdate(watch.ElapsedMilliseconds);
                if (points != null) send(new EngineEvent { kind="curve", light=points });
            };
            bool live=(bool)request["live"],replay=!live || (bool)request["replay"],acquired=false;
            using(var csv=new StreamWriter(Path.Combine(dir,"photometry.csv"),false,new UTF8Encoding(true))) {
                csv.Write("file,mid_utc,exposure_s,cadence_s,gain_e_per_adu,target_rate_adu_s,comparison_rate_adu_s,target_comparison_ratio,ratio_error,comparison_check_ratio");
                foreach(string label in c.Marks.Select((m,i)=>"m"+i))csv.Write(","+label+"_x,"+label+"_y,"+label+"_flux_adu,"+label+"_noise_adu,"+label+"_background_adu,"+label+"_quality,"+label+"_predicted");csv.WriteLine(",time_source");
                ExposureScan.Run(source,replay,(double?)request["idle_stop"],stop,(row,f)=>{
                    total++;if(double.IsNaN(first))first=row.Mid;end=row.Mid;
                    timeSources.Add(row.Clock);
                    string exp=N(row.Seconds);if(!exposures.ContainsKey(exp))exposures[exp]=0;exposures[exp]++;
                    double gap=row.Mid-last;if(Stats.Finite(gap) && gap>0 && gap<Math.Max(2,10*row.Seconds)){cadence.Enqueue(gap);if(cadence.Count>31)cadence.Dequeue();}last=row.Mid;
                    double spacing=cadence.Count==0?row.Seconds:Stats.Median(cadence);
                    double gain;bool tracking;var r=tracker.Measure(f,out gain,out tracking,!acquired);if(tracking)acquired=true;gains.Add(N(gain));
                    bool ok=r[0].Good && r[1].Good && r[1].Flux>0;
                    string quality=!r[0].Good?r[0].Flag:!r[1].Good?r[1].Flag:r[1].Flux<=0?"REFERENCE_NONPOSITIVE":"OK";
                    if(!flags.ContainsKey(quality))flags[quality]=0;flags[quality]++;
                    if(ok)valid++;if(r[0].Predicted)predicted++;
                    double ratio=ok?r[0].Flux/r[1].Flux:double.NaN;
                    double error=ok?Math.Sqrt(r[0].Noise*r[0].Noise+ratio*ratio*r[1].Noise*r[1].Noise)/r[1].Flux:double.NaN;
                    double control=c.Check!=null && r[1].Good && r[2].Good && r[2].Flux>0?r[1].Flux/r[2].Flux:double.NaN;
                    var point=new LightPoint {Mid=row.Mid,Raw=r[0].Flux/row.Seconds,Relative=ratio,Seconds=row.Seconds,Cadence=spacing,Noise=r[0].Noise/row.Seconds,RelativeError=error,Comparisons=1,Basis=1};
                    progress.Measure(row.Mid, point.Raw, ratio, quality);
                    if (r[0].Good && !r[1].Good)
                        progress.Explain("目标净通量已保留，比较卫星不可测：" + RunProgress.Failure(r[1].Flag));
                    recent.Put(point);history.Add(point);controlHistory.Add(new LightPoint {Mid=row.Mid,Raw=control,Relative=control,Seconds=row.Seconds,Cadence=spacing,Basis=1});bins.Add(row.Mid,row.Seconds,r,c.Check!=null);
                    csv.Write(Csv(f.FileName)+","+FieldImage.Utc(row.Mid)+","+exp+","+N(spacing)+","+N(gain)+","+N(point.Raw)+","+N(r[1].Flux/row.Seconds)+","+N(ratio)+","+N(error)+","+N(control));
                    foreach(var v in r)csv.Write(","+N(v.X)+","+N(v.Y)+","+N(v.Flux)+","+N(v.Noise)+","+N(v.Background)+","+v.Flag+","+(v.Predicted?"1":"0"));csv.WriteLine(","+Csv(row.Clock));
                    updateChart();
                    if(watch.Elapsed.TotalSeconds>=next) {
                        next=watch.Elapsed.TotalSeconds+Math.Max(.5,(double)request["update_seconds"]);
                        lastPanel=Panel(f,c,r,gain,"当前单帧");
                        if(show)send(new EngineEvent {kind="view",panels=new[]{lastPanel,fixedPanel},text="左：当前单帧；右：标记参考图。互掩以逐帧合成孔径测量，不需要叠加解析。"});
                        csv.Flush();log("已测 "+total+" 帧 / 有效 "+valid+" 帧 · "+FieldImage.Utc(row.Mid)+" · 目标/比较 "+N(ratio));
                    }
                },updateChart,log,null,progress);
            }
            if(total==0)throw new InvalidDataException("没有读到完整且带有效曝光时间的 FITS。标记和空表已保存在输出目录。");
            if(show)send(new EngineEvent {kind="curve",light=recent.Snapshot()});
            var summary=new Dictionary<string,object> { {"frames",total},{"valid",valid},{"predicted_target_frames",predicted},{"quality",flags},{"exposures_s",exposures},{"gains_e_per_adu",gains.ToArray()},
                {"start_utc",FieldImage.Utc(first)},{"end_utc",FieldImage.Utc(end)},{"elapsed_seconds",watch.Elapsed.TotalSeconds},{"stopped",stop.IsCancellationRequested},{"reference",c.Reference} };
            summary["time_sources"] = timeSources.ToArray();
            summary["curve_status"] = progress.Curve;
            progress.Stage("正在生成互掩光变和报告");
            MutualReport.Save(dir,c,bins,history,controlHistory,summary);
            log("互掩报告已保存："+valid+" / "+total+" 帧有效；耗时 "+watch.Elapsed.TotalSeconds.ToString("F2")+" s。亮度比未强制归一化，见报告的首尾基线检查。");
            return dir;
        }
    }
}
