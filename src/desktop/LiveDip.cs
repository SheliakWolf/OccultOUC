using System;
using System.Collections.Generic;
using System.Linq;

namespace OccultOUC
{
    // A bounded causal detector. Only steady, valid points enter the baseline.
    internal sealed class LiveDip
    {
        const int Capacity = 32;
        readonly double[] values = new double[Capacity], scratch = new double[Capacity];
        int count, cursor, recovery;
        double center, scatter, cadence;
        LightPoint last;
        bool prior, relative, open, sustained;
        public string StartKey { get; private set; }
        public double StartMid { get; private set; }
        public void Identify(string key) { StartKey=key; }

        public void CopyFrom(LiveDip other)
        {
            Array.Copy(other.values, values, Capacity);
            count=other.count; cursor=other.cursor; recovery=other.recovery;
            center=other.center; scatter=other.scatter; cadence=other.cadence; last=other.last; prior=other.prior;
            relative=other.relative; open=other.open; sustained=other.sustained;
            StartMid=other.StartMid; StartKey=other.StartKey;
        }

        double Median()
        {
            Array.Sort(scratch,0,count);
            return (scratch[(count-1)/2] + scratch[count/2]) * .5;
        }

        public string Add(LightPoint p, string key)
        {
            bool differential = Stats.Finite(p.Relative);
            double value = differential ? p.Relative : p.Raw;
            double step=p.Mid-last.Mid;
            // Readout can take longer than the exposure. Seed the cadence on the
            // first interval, then detect gaps against previously observed arrivals.
            p.Cadence=cadence>0 ? cadence : prior ? Math.Max(0,step) : 0;
            bool broken = !Stats.Finite(value) || (prior && (!LightSmoother.Continuous(last,p)
                || last.Seconds != p.Seconds || relative != differential));
            string change = null;
            if (broken) {
                if (open) change = "减光边界未定";
                p.Cadence=cadence=0;
                count=cursor=recovery=0; open=sustained=false;
            }
            else if (prior && step>0) cadence=cadence==0 ? step : .9*cadence+.1*step;
            last=p; prior=Stats.Finite(value); relative=differential;
            if (!Stats.Finite(value)) return change;
            if (count >= 20) {
                double noise = differential ? p.RelativeError : p.Noise;
                double sigma = Math.Max(Math.Max(Math.Abs(center)*1e-6,1e-12),scatter);
                if (Stats.Finite(noise)) sigma=Math.Max(sigma,noise);
                if (!open && value < center-3*sigma) {
                    open=true; sustained=false; recovery=0; StartKey=key; StartMid=p.Mid;
                    return "减光开始（暂定）";
                }
                if (open) {
                    recovery=Math.Abs(value-center)<=2*sigma ? recovery+1 : 0;
                    if (recovery==2) {open=false; return "亮度恢复";}
                    if (value<center-2*sigma && !sustained) {sustained=true; return "减光持续";}
                    return null;
                }
            }
            values[cursor]=value;
            cursor=(cursor+1)%Capacity;
            count=Math.Min(count+1,Capacity);
            if (count>=20 && (count<Capacity || cursor%4==0)) {
                Array.Copy(values,scratch,count); center=Median();
                for (int j=0;j<count;j++) scratch[j]=Math.Abs(values[j]-center);
                scatter=1.4826*Median();
            }
            return change;
        }
    }

    // The settled detector advances exactly once per committed frame. Match overlapping
    // provisional and recomputed events before publishing boundary changes.
    internal sealed class DipWindow
    {
        sealed class Mark
        {
            public string Key, State, Frame;
            public double Start, Mid;
        }

        readonly LiveDip live=new LiveDip(), settled=new LiveDip();
        readonly List<Mark> preview=new List<Mark>(), final=new List<Mark>();
        readonly Action<string,string,bool> publish;
        public DipWindow(Action<string,string,bool> publish) { this.publish=publish; }

        public void Add(LightPoint point,string frame,bool provisional)
        {
            var detector=provisional ? live : settled;
            string change=detector.Add(point,frame);
            if (change==null) return;
            var mark=new Mark {Key=detector.StartKey,Start=detector.StartMid,Mid=point.Mid,
                State=change,Frame=frame};
            (provisional ? preview : final).Add(mark);
            if(provisional) publish(change+" · "+FieldImage.Utc(point.Mid),mark.Key,false);
        }

        public void Commit(double end)
        {
            if (preview.Count!=0 || final.Count!=0) {
                var old=preview.GroupBy(m=>m.Key).ToArray();
                var used=new HashSet<string>();
                foreach (var group in final.GroupBy(m=>m.Key)) {
                    var last=group.Last();
                    double right=End(last,end);
                    var overlaps=old.Where(g=>g.First().Start<=right &&
                        group.First().Start<=End(g.Last(),end)).ToArray();
                    var match=overlaps.FirstOrDefault(g=>g.Key==group.Key && !used.Contains(g.Key)) ??
                        overlaps.FirstOrDefault(g=>!used.Contains(g.Key));
                    string id=match==null ? group.Key : match.Key;
                    if(match!=null) used.Add(id);
                    if (match==null || !group.Select(Token).SequenceEqual(match.Select(Token))) {
                        string detail=string.Join("、",group.Select(m=>m.State+" "+FieldImage.Utc(m.Mid)));
                        var parents=overlaps.Where(g=>g.Key!=id).Select(g=>System.IO.Path.GetFileName(g.Key));
                        if (parents.Any()) detail+="（来源 "+string.Join("、",parents)+"）";
                        publish(detail,id,true);
                    }
                    if(last.Key==settled.StartKey) settled.Identify(id);
                }
                foreach(var removed in old.Where(g=>!used.Contains(g.Key)))
                    publish("撤销先前的暂定转移",removed.Key,true);
                preview.Clear(); final.Clear();
            }
            live.CopyFrom(settled);
        }

        static string Token(Mark m) { return m.State+"|"+m.Frame; }
        static double End(Mark m,double windowEnd)
        {
            return m.State=="亮度恢复" || m.State=="减光边界未定" ? m.Mid : windowEnd;
        }
    }
}
