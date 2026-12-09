using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace OccultOUC {
    internal sealed class Prediction {
        public string Star {get;set;}
        public string Gaia {get;set;}
        public string Number {get;set;}
        public string Body {get;set;}
        public string Utc {get;set;}
        public string Origin {get;set;}
        public double Duration {get;set;}
        public double? SpeedKmS {get;set;}
        public double? DistanceAu {get;set;}
        public double? Drop {get;set;}
        public bool Prefill {get;set;}
        const string FileName="prediction.json";
        static readonly CultureInfo Inv=CultureInfo.InvariantCulture;
        static string Find(string text,string pattern){
            var m=Regex.Match(text,pattern,RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(350));
            return m.Success?m.Groups[1].Value.Trim():"";
        }
        static double Numeric(string value){
            double d;
            if(!double.TryParse(value,NumberStyles.Float,Inv,out d)||!Stats.Finite(d))throw new FormatException("预报数值无效");
            return d;
        }
        public override string ToString(){
            return Utc+" UTC  ("+Number+") "+Body+"  ·  "+Star+"  ·  "+Duration.ToString("G",Inv)+" s"+(Drop.HasValue?"  ·  "+Drop.Value.ToString("G",Inv)+" mag":"")+(SpeedKmS.HasValue?" · "+SpeedKmS+" km/s":"")+(DistanceAu.HasValue?" · "+DistanceAu+" AU":"");
        }
        static Prediction Checked(Prediction p){
            p.Gaia=Find(p.Star??"",@"\bGaia\s*DR3[\s:#-]+(\d{6,19})\b");
            if(p.Duration<=0||p.Duration>86400||string.IsNullOrWhiteSpace(p.Star)||string.IsNullOrWhiteSpace(p.Body)||p.Drop<0)
                throw new FormatException("请检查目标星、掩天体、UTC 和持续时间");
            return p;
        }
        static Prediction FromElements(XElement e){
            Func<string,string[]> fields=name=>{
                var node=e.Elements().FirstOrDefault(n=>n.Name.LocalName==name);
                if(node==null)throw new FormatException("Occult XML 缺少 "+name);
                return node.Value.Split(',').Select(cell=>cell.Trim()).ToArray();
            };
            var a=fields("Elements");var s=fields("Star");var b=fields("Object");
            if(a.Length<6||b.Length<2)throw new FormatException("Occult XML 元素列不完整");
            var day=new DateTime(int.Parse(a[2],Inv),int.Parse(a[3],Inv),int.Parse(a[4],Inv),0,0,0,DateTimeKind.Utc);
            var p=Checked(new Prediction{Utc=day.AddTicks(checked((long)Math.Round(Numeric(a[5])*TimeSpan.TicksPerHour))).ToString("yyyy-MM-dd HH:mm:ss.fffffff",Inv),
                Duration=Numeric(a[1]),Star=s[0],Number=b[0],Body=b[1],Drop=s.Length>11&&s[11]!=""?(double?)Numeric(s[11]):null,Origin="Occult XML（地心预报）"});
            if(p.Gaia=="")p.Gaia=Find(string.Join(" ",s.Skip(1)),@"\bGaia\s*DR3[\s:#-]+(\d{6,19})\b");
            // Occult fundamental-plane linear terms dX/dt and dY/dt are in equatorial Earth radii/hour.
            double dx,dy;
            if(a.Length>=10 && double.TryParse(a[8],NumberStyles.Float,Inv,out dx)&&double.TryParse(a[9],NumberStyles.Float,Inv,out dy)){
                double v=Math.Sqrt(dx*dx+dy*dy)*6378.137/3600;
                if(v>0&&Stats.Finite(v))p.SpeedKmS=v;
            }
            foreach(var node in e.Descendants()){
                string k=node.Name.LocalName.ToLowerInvariant();
                string unit=((string)node.Attribute("unit")??(string)node.Attribute("units")??"").Trim().ToLowerInvariant();
                if(unit==""||unit=="km/s"){
                    if(k=="v_perp"||k=="shadowspeedkms"||k=="shadowvelocitykms"||unit=="km/s"&&(k=="shadowspeed"||k=="shadowvelocity"))
                        p.SpeedKmS=Positive(Regex.Replace(node.Value,@"\s*km/s\s*$","",RegexOptions.IgnoreCase))??p.SpeedKmS;
                }
                if(unit==""||unit=="au"){
                    if(k=="distanceau"||k=="geocentricdistanceau"||k=="delta_au"||unit=="au"&&(k=="geocentricdistance"||k=="delta"))
                        p.DistanceAu=Positive(Regex.Replace(node.Value,@"\s*au\s*$","",RegexOptions.IgnoreCase))??p.DistanceAu;
                }
            }
            return p;
        }
        static double? Quantity(string text,string labels,string unit){
            string label="(?:"+labels+")", num=@"(\d+(?:\.\d+)?(?:[eE][+-]?\d+)?)",units="(?:"+unit+")";
            string match=Find(text,label+@"\s*[:：=]?\s*"+num+@"\s*"+units+@"\b");
            if(match=="")match=Find(text,label+@"\s*[\[(（]\s*"+units+@"\s*[\])）]\s*[:：=]?\s*"+num);
            return Positive(match);
        }
        static double? Positive(string value){
            double v;return double.TryParse(value,NumberStyles.Float,Inv,out v)&&v>0&&Stats.Finite(v)?(double?)v:null;
        }
        public static Prediction[] Parse(string input){
            if(input==null||input.Length>ShortRequest.Limit)throw new FormatException("预报内容超过 2 MiB");
            string text=input.TrimStart();
            if(!text.StartsWith("<Occultations",StringComparison.OrdinalIgnoreCase)&&!text.StartsWith("<?xml",StringComparison.OrdinalIgnoreCase))
                text=WebUtility.HtmlDecode(text);
            text=text.Replace('\u00a0',' ');
            var xml=Regex.Match(text,@"<(Occultations|Event)(?:\s[^>]*)?>[\s\S]*?</\1\s*>",RegexOptions.IgnoreCase,TimeSpan.FromMilliseconds(350));
            if(xml.Success){
                using(var reader=XmlReader.Create(new StringReader(xml.Value),new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=ShortRequest.Limit})){
                    var doc=XDocument.Load(reader);
                    var events=doc.Descendants().Where(n=>n.Name.LocalName=="Event").Select(FromElements).ToArray();
                    if(events.Length==0)throw new FormatException("XML 中没有预报事件");
                    return events;
                }
            }
            text=Regex.Replace(text,@"<(script|style)\b[^>]*>[\s\S]*?</\1\s*>"," ",RegexOptions.IgnoreCase,TimeSpan.FromMilliseconds(350));
            text=Regex.Replace(text,@"</?(?:div|p|tr|br|h[1-6])\b[^>]*>","\n",RegexOptions.IgnoreCase);
            text=Regex.Replace(text,@"<[^>]{1,2048}>"," ");
            text=Regex.Replace(text,@"[^\S\n]+"," ");
            string star=Find(text,@"(?:目标星|(?:Target\s+)?Star(?:\s*Name)?)\s*[:：]\s*([^\n;|]+)");
            string gaia=Find(text,@"\bGaia\s*DR3[\s:#-]+(\d{6,19})\b");
            if(star=="")star=Find(text,@"(?:occults|will occult)\s+((?:Gaia\s*DR3|UCAC4|TYC|HIP)\s+[\d-]+)");
            if(star=="")star=gaia!=""?"Gaia DR3 "+gaia:Find(text,@"\b((?:UCAC4|TYC|HIP)\s*[\d-]+)");
            string body=Find(text,@"(?:Occulting\s+object|Asteroid|Object|掩天体|小行星)\s*[:：]?\s*(\(?\d+\)?\s+[A-Za-z][^\n;|]{0,75})");
            if(body=="")body=Find(text,@"(\(\d+\)\s+[A-Za-z][A-Za-z0-9 '-]*)");
            body=Regex.Split(body,@"\s+(?:occults?|will occult)\b",RegexOptions.IgnoreCase)[0];
            string number=Find(body,@"^\(?(\d+)\)?");
            string name=Regex.Replace(body,@"^\(?\d+\)?\s*","").Trim();
            string day=@"\d{4}(?:[-/]\d{1,2}[-/]\d{1,2}|\s+[A-Za-z]{3,9}\s+\d{1,2})";
            string time=@"\d{1,2}:\d{2}(?::\d{2}(?:\.\d+)?)?";
            string datePattern="("+day+@"(?:[ T,]+|\s+at\s+)"+time+")";
            string stamp=Find(text,@"(?:EventTimeUtc|UTC(?:\s+center)?|中心时刻|Event time(?:\s*\(UTC\))?)\s*[:：]?\s*"+datePattern);
            if(stamp=="")stamp=Find(text,datePattern+@"\s*(?:Z|UTC|UT)\b");
            if(stamp==""){
                string d=Find(text,@"(?:Date|日期)\s*[:：]?\s*("+day+")");
                string t=Find(text,@"(?:\bUTC(?: time)?|Time\s*\(UTC\))\s*[:：]?\s*("+time+")");
                if(d!=""&&t!="")stamp=d+" "+t;
            }
            DateTime utc;
            stamp=Regex.Replace(stamp,@"\s+at\s+"," ",RegexOptions.IgnoreCase);
            if(!DateTime.TryParse(stamp,Inv,DateTimeStyles.AssumeUniversal|DateTimeStyles.AdjustToUniversal,out utc))throw new FormatException("未识别预报 UTC 中心，请粘贴含日期和 UTC 的预报文本或导入 XML");
            string duration=Find(text,@"(?:MaxDurSec|(?:Max(?:imum)?[. ]*)?Duration|持续时间|时长)(?:\s*\([^)]*\))?\s*[:：=]?\s*(\d+(?:\.\d+)?)");
            string drop=Find(text,@"(?:Mag(?:nitude)?\s*Drop|降等)(?:\s*\([^)]*\))?\s*[:：=]?\s*(\d+(?:\.\d+)?)");
            var result=Checked(new Prediction{Star=star,Number=number,Body=name,Utc=utc.ToString("yyyy-MM-dd HH:mm:ss.fffffff",Inv),Duration=Numeric(duration),
                Drop=drop==""?null:(double?)Numeric(drop),Origin="OWC 预报"});
            result.SpeedKmS=Quantity(text,@"v[_ ]?perp|v⊥|shadow\s*(?:speed|velocity)|影速", @"km\s*/\s*s|km\s*s\^-1");
            result.DistanceAu=Quantity(text,@"geocentric\s*distance|distance\s+(?:from|to)\s+earth|地心距|Δ", @"AU");
            if(gaia!="")result.Gaia=gaia;
            return new[]{result};
        }
        public static Prediction Load(string dir){
            if(string.IsNullOrEmpty(dir))return null;
            var path=Path.Combine(dir,FileName);
            if(!File.Exists(path))return null;
            using(var file=File.OpenRead(path)){
                if(file.Length>ShortRequest.Limit)throw new InvalidDataException("已保存的预报过大");
                using(var r=new StreamReader(file)){
                    var p=new System.Web.Script.Serialization.JavaScriptSerializer().Deserialize<Prediction>(r.ReadToEnd());
                    if(p==null||!Stats.Finite(p.Duration)||p.Duration<=0||string.IsNullOrEmpty(p.Utc))throw new InvalidDataException("已保存的预报无效");
                    FieldImage.Unix(p.Utc);
                    return p;
                }
            }
        }
        public void Fill(Dictionary<string,string> fields){
            if(!Prefill)return;
            Action<string,string> add=(k,v)=>{
                if(!string.IsNullOrWhiteSpace(v)&&FeedbackFields.Get(fields,k)==""&&!fields.ContainsKey("manual/"+k)){
                    fields[k]=v;fields["source/"+k]=Origin;
                }
            };
            add("C37",Gaia);
            if(string.IsNullOrEmpty(Gaia)||!(Star??"").StartsWith("Gaia DR3",StringComparison.OrdinalIgnoreCase))add("C38",Star);
            if((FeedbackFields.Get(fields,"C44")==""||FeedbackFields.Get(fields,"C44")==Number)&&
                (FeedbackFields.Get(fields,"C45")==""||string.Equals(FeedbackFields.Get(fields,"C45"),Body,StringComparison.OrdinalIgnoreCase))){
                add("C44",Number);add("C45",Body);add("C43","小行星");
            }
        }
        internal static Prediction ForRun(Dictionary<string,object> q){object value;return q.TryGetValue("prediction",out value)?value as Prediction:null;}
        internal static void SaveForRun(Dictionary<string,object> q,string dir){var p=ForRun(q);if(p!=null)p.Save(dir);}
        public void Save(string dir){Products.Json(Path.Combine(dir,FileName),this);}
        public void Draw(Graphics g,Size size,double start,double end,Color color){
            double center=FieldImage.Unix(Utc),left=center-Duration/2,right=center+Duration/2;
            if(end<=start||left>end||right<start||size.Width<=104||size.Height<=102)return;
            float width=size.Width-104, bottom=size.Height-67;
            Func<double,float> x=t=>76+(float)Math.Max(0,Math.Min(1,(t-start)/(end-start)))*width;
            using(var shade=new SolidBrush(Color.FromArgb(32,color)))
            using(var pen=new Pen(color){DashStyle=System.Drawing.Drawing2D.DashStyle.Dash})
            using(var ink=new SolidBrush(color)){
                g.FillRectangle(shade,x(left),35,Math.Max(1,x(right)-x(left)),bottom-35);
                foreach(var t in new[]{left,center,right})if(t>=start&&t<=end)g.DrawLine(pen,x(t),35,x(t),bottom);
                g.DrawString("预报 "+Duration.ToString("G",Inv)+" s",SystemFonts.DefaultFont,ink,Math.Max(76,Math.Min(size.Width-105,x(left))),35);
            }
        }
    }
}
