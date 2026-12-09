using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace OccultOUC
{
    internal sealed class FeedbackObservation
    {
        // Read just the fields needed from both the offline and live result formats.
        sealed class Result
        {
            public string source { get; set; }
            public string mode { get; set; }
            public string state { get; set; }
            public string query { get; set; }
            public string resolved_query { get; set; }
            public string fits_object { get; set; }
            public string object_note { get; set; }
            public string target_method { get; set; }
            public int? target { get; set; }
            public int[] shape { get; set; }
            public double[] target_j2000_deg { get; set; }
            public FieldObject[] objects { get; set; }
            public Event @event { get; set; }
            public Event[] events { get; set; }
            public Dictionary<string,string> feedback_header { get; set; }
        }

        internal sealed class Event
        {
            public string event_id {get;set;}
            public string cloud_label {get;set;}
            public string model {get;set;}
            public double depth {get;set;}
            public double? ste_fap {get;set;}
            public double[] ingress_ci95 {get;set;}
            public double[] egress_ci95 {get;set;}
            public string[] contacts_utc {get;set;}
            public override string ToString(){return (event_id??"")+" "+(ingress_utc??"开放")+" "+(model=="double_step"?"双阶梯 ":comparison_only?"比较星 ":status=="candidate"?"候选 ":status=="single"?"单帧 ":"待复核 ")+cloud_label+
                (ste_fap.HasValue?" p="+ste_fap.Value.ToString("0.0000"):ingress_ci95!=null?" D95 "+string.Join(" ～ ",ingress_ci95.Select(FieldImage.Utc))+(egress_ci95!=null?" R95 "+string.Join(" ～ ",egress_ci95.Select(FieldImage.Utc)):""):"");}
            public string status { get; set; }
            public string method { get; set; }
            public string ingress_utc { get; set; }
            public string egress_utc { get; set; }
            public double score { get; set; }
            public bool comparison_only { get; set; }
            public bool open_start { get; set; }
            public bool open_end { get; set; }
            public double[] ingress_bracket { get; set; }
            public double[] egress_bracket { get; set; }
        }

        struct Frame
        {
            public DateTime Mid;
            public double Seconds;
            public string File;
        }

        public readonly Dictionary<string,string> Values = new Dictionary<string,string>();
        readonly List<Frame> frames = new List<Frame>();
        readonly Dictionary<string,double[]> brackets = new Dictionary<string,double[]>();
        public string Source, Folder;
        public Event[] Events;
        public int Index,Pair;
        internal static readonly string[] LocalFields={"Ingress","Egress","K55","L55","K56","L56","G57","B61","Outcome"};
        public string Token {get{return Index<0?"none":(Index+1).ToString()+"-"+(Pair+1);}}
        public string FourContacts {get{
            var e=Index<0?null:Events[Index];return e==null||e.contacts_utc==null||e.contacts_utc.Length!=4?"":"D1/D2/R1/R2 UTC "+string.Join(" / ",e.contacts_utc);
        }}
        public void Select(int index,int pair) {
            Index=index;Pair=pair;
            foreach(var key in LocalFields)Values.Remove(key);
            brackets.Clear();Values["Outcome"]="待确认";
            if(index<0)return;
            var e=Events[index]; if(e.comparison_only)return;
            if(FourContacts.Length!=0&&pair<0)return;
            if(FourContacts.Length!=0){Contact(e.contacts_utc[pair],"Ingress","55",null);Contact(e.contacts_utc[2+pair],"Egress","56",null);}
            else {if(!e.open_start)Contact(e.ingress_utc,"Ingress","55",e.ingress_bracket);
                if(!e.open_end)Contact(e.egress_utc,"Egress","56",e.egress_bracket);}
            Values["G57"]=FourContacts.Length!=0?"双阶梯 D"+(pair+1)+"/R"+(pair+1):
                e.method=="exposure_integrated_box"?"曝光积分光变拟合":"相邻曝光夹定接触时刻";
        }
        public double[] TargetSky;
        public const string Timestamp = "yyyy-MM-dd HH:mm:ss.ffffff";
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public static Dictionary<string,string> Header(FieldImage image)
        {
            var result = new Dictionary<string,string>();
            foreach (var key in new[]{"OBJECT","OBSERVER","TELESCOP","INSTRUME","FILTER","NAXIS1","NAXIS2"})
                if (image.Card(key).Length != 0) result[key] = image.Card(key);
            AddGps(result,image);
            return result;
        }

        internal static void AddGps(Dictionary<string,string> header, FieldImage image)
        {
            if (header.ContainsKey("GPS_ALT") || image.GpsUnavailable()) return;
            double lon=image.Number("GPS_LONG"), lat=image.Number("GPS_LAT"), alt=image.Number("GPS_ALT");
            if (!(Math.Abs(lon)<=180 && Math.Abs(lat)<=90)) return;
            if (!header.ContainsKey("GPS_LONG")) {
                header["GPS_LONG"]=lon.ToString("R", Inv); header["GPS_LAT"]=lat.ToString("R", Inv);
            }
            if (Stats.Finite(alt) && Math.Abs(Numeric(header["GPS_LONG"])-lon)<.0001 &&
                Math.Abs(Numeric(header["GPS_LAT"])-lat)<.0001) header["GPS_ALT"]=alt.ToString("R", Inv);
        }

        static string At(IDictionary<string,string> values, string key)
        {
            string value;
            return values != null && values.TryGetValue(key, out value) ? value : "";
        }

        static double Numeric(string value)
        {
            double parsed;
            return double.TryParse(value, NumberStyles.Float, Inv, out parsed) && Stats.Finite(parsed) ? parsed : double.NaN;
        }

        static bool Utc(string value, out DateTime parsed)
        {
            parsed = default(DateTime);
            return value != null && value.Length >= 19 && value[4] == '-' &&
                DateTime.TryParse(value, Inv, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out parsed);
        }

        internal static string BaseName(string value)
        {
            value = (value ?? "").Trim();
            return value.Substring(1 + Math.Max(value.LastIndexOf('/'), value.LastIndexOf('\\')));
        }

        static int Column(string[] names, string key) { return Array.IndexOf(names, key); }
        static string Cell(string[] row, int i) { return i < 0 || i >= row.Length ? "" : row[i]; }

        void ReadFrames(string file)
        {
            bool allGps = true;
            string serClock=null;
            using (var reader = new StreamReader(file)) {
                string[] columns = CurveAnalysis.Split(reader.ReadLine() ?? "");
                int mid = Column(columns, "mid_UTC"), name = Column(columns, "file"), exp = Column(columns, "exposure_s");
                int clock = Column(columns, "time_source");
                if (mid < 0 || name < 0) throw new InvalidDataException("逐帧表中缺少文件名或 UTC 时刻。");
                string line;
                while ((line = reader.ReadLine()) != null) {
                    var row = CurveAnalysis.Split(line);
                    DateTime time;
                    if (!Utc(Cell(row, mid), out time)) continue;
                    frames.Add(new Frame { Mid=time, Seconds=Numeric(Cell(row, exp)), File=BaseName(Cell(row, name)) });
                    if(serClock==null && Cell(row,clock).StartsWith("SER ",StringComparison.Ordinal)) serClock=Cell(row,clock);
                    allGps &= Cell(row, clock).StartsWith("GPS", StringComparison.OrdinalIgnoreCase);
                }
            }
            if (frames.Count == 0) throw new InvalidDataException("这个结果没有带 UTC 时刻的科学曝光。");
            frames.Sort((a,b) => a.Mid.CompareTo(b.Mid));
            if(serClock!=null) Values["J26"]=serClock;
            if (allGps) Values["G25"] = "相机GPS";
        }

        void CaptureSettings(string size)
        {
            var periods = new Dictionary<double,List<double>>();
            DateTime? first = null, last = null;
            for (int i = 0; i < frames.Count; ++i) {
                Frame f = frames[i];
                if (!(f.Seconds > 0)) continue;
                long half = checked((long)Math.Round(f.Seconds * TimeSpan.TicksPerSecond / 2));
                DateTime start = f.Mid.AddTicks(-half), stop = f.Mid.AddTicks(half);
                if (!first.HasValue || start < first) first = start;
                if (!last.HasValue || stop > last) last = stop;
                List<double> intervals;
                if (!periods.TryGetValue(f.Seconds, out intervals)) periods[f.Seconds] = intervals = new List<double>();
                if (i == 0 || frames[i-1].Seconds != f.Seconds) continue;
                double dt = (f.Mid - frames[i-1].Mid).TotalSeconds;
                if (dt > 0) intervals.Add(dt);
            }
            DateTime date=frames[0].Seconds>0 && first.HasValue ? first.Value : frames[0].Mid;
            Values["C28"] = date.ToString("yyyy-MM-dd", Inv);
            if (first.HasValue && frames[0].Seconds > 0) Values["C30"] = first.Value.ToString(Timestamp, Inv);
            if (last.HasValue && frames[frames.Count-1].Seconds > 0) Values["C31"] = last.Value.ToString(Timestamp, Inv);
            var notes = new List<string>();
            bool unknown = frames.Any(f => !(f.Seconds > 0));
            foreach (var group in periods.OrderBy(kv => kv.Key)) {
                double dt = Stats.Median(group.Value);
                string ms = (group.Key * 1000).ToString("0.######", Inv);
                string fps = dt > 0 ? (1 / dt).ToString("0.###", Inv) : "";
                if (periods.Count == 1 && !unknown) {
                    Values["G26"] = ms;
                    Values["I26"] = fps;
                } else notes.Add(ms + " ms，" + (fps.Length == 0 ? "帧率未知" : fps + " FPS"));
            }
            if (unknown) notes.Add("部分帧曝光时长未知");
            if (notes.Count != 0) Values["J26"] = (size.Length == 0 ? "" : "视场 " + size + " px；") + string.Join("；", notes);
        }

        // The result's times are ordered. If a contact falls in the short readout
        // gap, use the nearer bracketing exposure, never a frame across a long gap.
        int ContactFrame(DateTime time, double[] bracket)
        {
            int lo = 0, hi = frames.Count;
            while (lo < hi) {
                int mid = lo + (hi-lo)/2;
                if (frames[mid].Mid < time) lo = mid+1; else hi = mid;
            }
            int best = -1;
            double distance = double.PositiveInfinity;
            for (int i = Math.Max(0,lo-1); i < Math.Min(frames.Count,lo+1); i++) {
                var f = frames[i];
                if (!(f.Seconds > 0)) continue;
                double dt = Math.Abs((f.Mid-time).TotalSeconds);
                double unix = (f.Mid - FieldImage.Epoch).TotalSeconds;
                bool bracketed = bracket != null && bracket.Length == 2 && unix >= bracket[0] && unix <= bracket[1];
                if ((dt <= f.Seconds/2 + .000001 || bracketed) && dt < distance) { best=i; distance=dt; }
            }
            return best;
        }

        void Contact(string utc, string key, string row, double[] bracket)
        {
            DateTime time;
            if (!Utc(utc, out time)) return;
            Values[key] = time.ToString(Timestamp, Inv);
            brackets[key]=bracket;
            string file;
            double? bound=MeasureContact(key,time,out file);
            if (file.Length!=0) Values["L"+row]=file;
            if (bound.HasValue) Values["K"+row]=bound.Value.ToString("0.######",Inv);
        }

        // The smallest symmetric interval about the reported time that covers
        // the measured bracket [a,b] has radius max(t-a,b-t). No distribution
        // for the unknown time within that interval is assumed.
        internal double? MeasureContact(string key, DateTime time, out string file)
        {
            double[] bracket=null;
            if (At(Values,key)==time.ToString(Timestamp,Inv)) brackets.TryGetValue(key,out bracket);
            double unix=(time-FieldImage.Epoch).TotalSeconds;
            if (bracket==null || bracket.Length!=2 || !(bracket[0]<bracket[1] &&
                bracket[0]<=unix+1e-6 && unix-1e-6<=bracket[1])) bracket=null;
            int index=ContactFrame(time,bracket);
            file=index>=0 ? frames[index].File : "";
            long ticks=time.Ticks-FieldImage.Epoch.Ticks, low, high;
            if (bracket!=null) {
                low=(long)Math.Floor(bracket[0]*1e6)*10;
                high=(long)Math.Ceiling(bracket[1]*1e6)*10;
            } else if (index>=0) {
                Frame f=frames[index];
                long mid=f.Mid.Ticks-FieldImage.Epoch.Ticks, half=(long)Math.Ceiling(f.Seconds*TimeSpan.TicksPerSecond/2);
                low=mid-half; high=mid+half;
            } else return null;
            return Math.Ceiling(Math.Max(ticks-low,high-ticks)/10.0)/1e6;
        }

        void ObjectName(Result result, string headerObject, string data)
        {
            string query = (result.resolved_query ?? result.query ?? "").Trim();
            if (query.Length == 0 && string.IsNullOrEmpty(result.object_note)) {
                string header = string.IsNullOrWhiteSpace(result.fits_object) ? headerObject : result.fits_object;
                if (Regex.IsMatch(header ?? "", @"^[0-9]+$")) query = header;
            }
            var bodies = result.objects ?? new FieldObject[0];
            string name = null;
            if (query.Length == 0 || query == "*") {
                if (result.target_method == "trajectory" && bodies.Length == 1) name = bodies[0].name;
                if (string.IsNullOrEmpty(name)) return;
            } else {
                var body = bodies.FirstOrDefault(b => b.code == OrbitCatalog.Packed(query) || SameName(b.name, query));
                if (body != null) name = body.name;
                if (name == null && File.Exists(Path.Combine(data, "names.tsv.gz"))) {
                    try { name = OrbitCatalog.Names(data).FirstOrDefault(n => SameName(n, query)); }
                    catch (IOException) { } catch (InvalidDataException) { } catch (UnauthorizedAccessException) { }
                }
                name = name ?? query;
            }
            var numbered = Regex.Match(name, @"^\((\d+)\)\s*(.*)$");
            if (numbered.Success) {
                Values["C44"] = numbered.Groups[1].Value;
                Values["C45"] = numbered.Groups[2].Value;
            } else if (Regex.IsMatch(name, @"^\d+$")) Values["C44"] = name;
            else Values["C45"] = name;
            Values["C43"] = "小行星";
        }

        static bool SameName(string name, string query)
        {
            if (string.IsNullOrEmpty(name)) return false;
            if (string.Equals(name, query, StringComparison.OrdinalIgnoreCase)) return true;
            int close = name.IndexOf(')');
            return name[0] == '(' && close > 1 &&
                (string.CompareOrdinal(name, 1, query, 0, close-1) == 0 && query.Length == close-1 ||
                 string.Equals(name.Substring(close+1).TrimStart(), query, StringComparison.OrdinalIgnoreCase));
        }

        static double[] StarPosition(string folder, int? target)
        {
            string path = Path.Combine(folder, "stars.csv");
            if (!target.HasValue || !File.Exists(path)) return null;
            using (var reader = new StreamReader(path)) {
                var columns = CurveAnalysis.Split(reader.ReadLine() ?? "");
                int id = Column(columns, "id"), ra = Column(columns, "ra"), dec = Column(columns, "dec");
                string line;
                while ((line = reader.ReadLine()) != null) {
                    var row = CurveAnalysis.Split(line);
                    if (Cell(row, id) == target.Value.ToString(Inv))
                        return new[]{Numeric(Cell(row, ra)), Numeric(Cell(row, dec))};
                }
            }
            return null;
        }

        static string FrameTable(string folder)
        {
            string frames=Path.Combine(folder,"frames.csv");
            return File.Exists(frames) ? frames : Path.Combine(folder,"lightcurve.csv");
        }

        internal static bool HasExposures(string folder)
        {
            // Stopping an idle scan also produces a result directory and a CSV header.
            try {
                using (var reader=new StreamReader(FrameTable(folder))) {
                    reader.ReadLine();
                    return !reader.EndOfStream;
                }
            } catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        public static FeedbackObservation Load(string folder, string data)
        {
            var json = new JavaScriptSerializer { MaxJsonLength=int.MaxValue };
            var result = json.Deserialize<Result>(File.ReadAllText(Path.Combine(folder, "result.json")));
            string csv = FrameTable(folder);
            if (result == null || string.IsNullOrWhiteSpace(result.source) || !File.Exists(csv) ||
                !string.IsNullOrEmpty(result.mode) && !new[]{"offline_pixel","replay","watch"}.Contains(result.mode) ||
                !string.IsNullOrEmpty(result.state) && result.state != "completed" && result.state != "plate_timeout")
                throw new InvalidDataException("请选择已结束的恒星掩星测光结果。");
            var obs = new FeedbackObservation { Folder=folder, Source=result.source };
            obs.ReadFrames(csv);
            var header = result.feedback_header;
            if (header == null) {
                IEnumerable<string> paths = OfflineSequence.IsFits(result.source) ? new[]{result.source} :
                    Directory.Exists(result.source) ? obs.frames.Select(f => Path.Combine(result.source,f.File)) : Enumerable.Empty<string>();
                foreach (string path in paths) {
                    if (!File.Exists(path)) continue;
                    try { header = Header(FieldImage.Read(path, true)); break; }
                    catch (IOException) { } catch (UnauthorizedAccessException) { }
                    catch (InvalidDataException) { }
                }
            }
            foreach (var pair in new[]{new[]{"OBSERVER","C7"},new[]{"TELESCOP","G18"},new[]{"INSTRUME","G23"},new[]{"FILTER","G24"}})
                if (At(header,pair[0]).Length != 0) obs.Values[pair[1]] = At(header,pair[0]);
            double lon=Numeric(At(header,"GPS_LONG")), lat=Numeric(At(header,"GPS_LAT")), alt=Numeric(At(header,"GPS_ALT"));
            if (Math.Abs(lon) <= 180 && Math.Abs(lat) <= 90) {
                obs.Values["C19"] = lon.ToString("F5", Inv);
                obs.Values["C20"] = lat.ToString("F5", Inv);
                obs.Values["C23"] = "GPS";
                if (Stats.Finite(alt)) obs.Values["C21"] = alt.ToString("0.###", Inv);
            }
            string size = At(header,"NAXIS1").Length > 0 && At(header,"NAXIS2").Length > 0 ? At(header,"NAXIS1")+"×"+At(header,"NAXIS2") :
                result.shape != null && result.shape.Length == 2 ? result.shape[1]+"×"+result.shape[0] : "";
            obs.CaptureSettings(size);
            obs.ObjectName(result, At(header,"OBJECT"), data);
            obs.TargetSky = result.target_j2000_deg ?? StarPosition(folder, result.target);
            obs.Events=result.events??(result.@event==null?new Event[0]:new[]{result.@event});
            string curve=Path.Combine(folder,"lightcurve.csv");
            string snr=ObservationConditions.Baseline(File.Exists(curve)?curve:csv,obs.Events);
            if(snr!=null){obs.Values["G33"]=snr;obs.Values["source/G33"]="本地事件外基线净通量 / 孔径噪声中位数";}
            try{var prediction=Prediction.Load(folder);if(prediction!=null)prediction.Fill(obs.Values);}
            catch(IOException){}catch(ArgumentException){}catch(FormatException){}catch(InvalidOperationException){}catch(InvalidDataException){}
            var preferred=obs.Events.OrderBy(v=>v.comparison_only?3:v.status=="candidate"?0:1).ThenBy(v=>v.ste_fap.HasValue&&v.ste_fap.Value<=.01?0:1).ThenByDescending(v=>v.score).FirstOrDefault();
            obs.Select(Array.IndexOf(obs.Events,preferred),preferred!=null&&preferred.contacts_utc!=null&&preferred.contacts_utc.Length==4?-1:0);
            return obs;
        }
    }
}
