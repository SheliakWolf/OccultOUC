using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace OccultOUC {
    internal static class ShortRequest {
        internal const int Limit=2*1024*1024, Deadline=4500;
        public static async Task<string> Get(Uri uri,string key=null){
            using(var deadline=new CancellationTokenSource(Deadline)){
                var token=deadline.Token;
                var task=Task.Run(()=>Read(uri,key,token));
                if(await Task.WhenAny(task,Task.Delay(Timeout.Infinite,token)).ConfigureAwait(false)==task)return await task.ConfigureAwait(false);
                return null;
            }
        }
        static string Read(Uri uri,string key,CancellationToken token){
            try{
                if(ServicePointManager.SecurityProtocol!=0)ServicePointManager.SecurityProtocol|=SecurityProtocolType.Tls12;
                for(int redirects=0;redirects<=2&&!token.IsCancellationRequested;redirects++){
                    var req=(HttpWebRequest)WebRequest.Create(uri);
                    req.AllowAutoRedirect=false;req.Timeout=req.ReadWriteTimeout=Deadline;
                    req.AutomaticDecompression=DecompressionMethods.GZip|DecompressionMethods.Deflate;
                    req.UserAgent="OccultOUC";if(key!=null)req.Headers["x-api-key"]=key;
                    using(token.Register(req.Abort))
                    using(var response=(HttpWebResponse)req.GetResponse()){
                        int status=(int)response.StatusCode;
                        if(status>=300&&status<400){
                            Uri next;
                            if(!Uri.TryCreate(uri,response.Headers["Location"],out next)||next.Scheme!=uri.Scheme||
                                next.Authority!=uri.Authority||next.UserInfo!="")return null;
                            uri=next;continue;
                        }
                        if(response.StatusCode!=HttpStatusCode.OK||response.ContentLength>Limit)return null;
                        using(var stream=response.GetResponseStream())using(var bytes=new MemoryStream()){
                            var buffer=new byte[8192];int n;
                            while((n=stream.Read(buffer,0,buffer.Length))>0){
                                if(bytes.Length+n>Limit)return null;
                                bytes.Write(buffer,0,n);
                            }
                            return Encoding.UTF8.GetString(bytes.GetBuffer(),0,(int)bytes.Length);
                        }
                    }
                }
            }catch(WebException){return null;}catch(IOException){return null;}catch(ObjectDisposedException){return null;}
            return null;
        }
    }
    internal static class ObservationConditions {
        static readonly CultureInfo Inv=CultureInfo.InvariantCulture;
        public static string Site(string longitude,string latitude){
            double lon,lat;
            if(!double.TryParse(longitude,NumberStyles.Float,Inv,out lon)||!double.TryParse(latitude,NumberStyles.Float,Inv,out lat)||
                !Stats.Finite(lon)||!Stats.Finite(lat)||Math.Abs(lon)>180||Math.Abs(lat)>90)return null;
            return lat.ToString("F5",Inv)+","+lon.ToString("F5",Inv);
        }
        public static Uri WeatherUri(string site,DateTime utc,DateTime today){
            string[] xy=site.Split(',');int days=(today.Date-utc.Date).Days;
            string query=days>=0&&days<=7?"https://api.open-meteo.com/v1/forecast?past_days="+days+"&forecast_days=1":
                "https://archive-api.open-meteo.com/v1/archive?start_date="+utc.ToString("yyyy-MM-dd",Inv)+"&end_date="+utc.ToString("yyyy-MM-dd",Inv);
            return new Uri(query+"&latitude="+xy[0]+"&longitude="+xy[1]+"&hourly=temperature_2m,relative_humidity_2m,surface_pressure,wind_speed_10m,weather_code&wind_speed_unit=ms&timezone=GMT");
        }
        sealed class Hours {
            public string[] time{get;set;}
            public double?[] temperature_2m{get;set;} public double?[] relative_humidity_2m{get;set;}
            public double?[] surface_pressure{get;set;} public double?[] wind_speed_10m{get;set;}
            public double?[] weather_code{get;set;}
        }
        sealed class Weather {public Hours hourly{get;set;}}
        static string Description(double code){
            if(code!=Math.Truncate(code))return null;
            switch((int)code){
                case 0:return "晴";case 1:return "大部晴朗";case 2:return "局部多云";case 3:return "阴";
                case 45:case 48:return "雾";case 51:case 53:case 55:return "毛毛雨";case 56:case 57:return "冻毛毛雨";
                case 61:case 63:case 65:return "雨";case 66:case 67:return "冻雨";case 71:case 73:case 75:case 77:return "雪";
                case 80:case 81:case 82:return "阵雨";case 85:case 86:return "阵雪";case 95:return "雷暴";case 96:case 99:return "雷暴伴冰雹";
                default:return null;
            }
        }
        public static Dictionary<string,string> ParseWeather(string json,DateTime utc){
            var result=new Dictionary<string,string>();if(string.IsNullOrEmpty(json))return result;
            var data=new JavaScriptSerializer().Deserialize<Weather>(json);
            var h=data==null?null:data.hourly;if(h==null||h.time==null)return result;
            int i=Array.IndexOf(h.time,utc.ToString("yyyy-MM-dd'T'HH:00",Inv));if(i<0)return result;
            Action<string,double?[],double,double> add=(cell,values,min,max)=>{
                if(values==null||i>=values.Length||!values[i].HasValue)return;
                double v=values[i].Value;if(!Stats.Finite(v)||v<min||v>max)return;
                string s=cell=="G34"?Description(v):v.ToString("0.###",Inv);
                if(s!=null)result[cell]=s;
            };
            add("G34",h.weather_code,0,99);add("G40",h.temperature_2m,-150,100);add("G41",h.relative_humidity_2m,0,100);
            add("G42",h.surface_pressure,1,1200);add("G43",h.wind_speed_10m,0,200);return result;
        }
        sealed class Sky {public double? sqm{get;set;}public int? bortleClass{get;set;}}
        public static string ParseSky(string json,out string origin){
            origin=null;
            if(string.IsNullOrEmpty(json))return null;
            var sky=new JavaScriptSerializer().Deserialize<Sky>(json);
            if(sky==null||!sky.bortleClass.HasValue||sky.bortleClass<1||sky.bortleClass>9)return null;
            origin="DarkSkySites.com 天顶模型"+(sky.sqm>0?" SQM "+sky.sqm.Value.ToString("0.00",Inv):"");
            return sky.bortleClass.Value.ToString(Inv);
        }
        public static string Baseline(string path,FeedbackObservation.Event[] events){
            if(!File.Exists(path))return null;
            var spans=new List<Tuple<double,double>>();
            foreach(var ev in events){
                if(ev.ingress_utc==null&&ev.egress_utc==null)continue;
                spans.Add(Tuple.Create(ev.ingress_utc==null?double.NegativeInfinity:FieldImage.Unix(ev.ingress_utc),
                    ev.egress_utc==null?double.PositiveInfinity:FieldImage.Unix(ev.egress_utc)));
            }
            spans.Sort((a,b)=>a.Item1.CompareTo(b.Item1));
            var sample=new List<double>(2048);var rng=new Random(321);int seen=0,span=0;
            using(var reader=new StreamReader(path)){
                var names=CurveAnalysis.Split(reader.ReadLine()??"");
                int raw=Array.IndexOf(names,"target_ADU"),noise=Array.IndexOf(names,"target_noise_ADU"),time=Array.IndexOf(names,"mid_UTC"),quality=Array.IndexOf(names,"quality");
                if(noise<0)noise=Array.IndexOf(names,"aperture_noise_ADU");
                if(raw<0||noise<0||time<0)return null;
                string line;while((line=reader.ReadLine())!=null){
                    var row=CurveAnalysis.Split(line);
                    if(row.Length<=Math.Max(Math.Max(raw,noise),Math.Max(time,quality))||quality>=0&&row[quality]!=""&&row[quality]!="OK"&&row[quality]!="ONE_COMPARISON"&&row[quality]!="NO_COMPARISON")continue;
                    double flux,error;
                    if(!double.TryParse(row[raw],NumberStyles.Float,Inv,out flux)||!double.TryParse(row[noise],NumberStyles.Float,Inv,out error)||error<=0||!Stats.Finite(flux/error))continue;
                    if(spans.Count>0){double t=FieldImage.Unix(row[time]);while(span<spans.Count&&spans[span].Item2<t)span++;
                        if(span<spans.Count&&spans[span].Item1<=t)continue;}
                    seen++;if(sample.Count<2048)sample.Add(flux/error);else{int j=rng.Next(seen);if(j<sample.Count)sample[j]=flux/error;}
                }
            }
            double snr=Stats.Median(sample);return snr>0?snr.ToString("0.##",Inv):null;
        }
    }
}
