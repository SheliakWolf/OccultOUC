using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace OccultOUC {
    internal sealed partial class FeedbackPage {
        readonly Dictionary<string,string> origins=new Dictionary<string,string>();
        readonly HashSet<string> manual=new HashSet<string>();
        static readonly string[] conditionKeys={"G32","G33","G34","G40","G41","G42","G43","C37","C38","C43","C44","C45"};
        static readonly string[] weatherKeys={"G34","G40","G41","G42","G43"};
        internal Func<Uri,string,Task<string>> ConditionsRequest=ShortRequest.Get;
        int conditionVersion;
        string StationKey(){return ObservationConditions.Site(editors["C19"].Text,editors["C20"].Text);}
        void RestoreSources(Dictionary<string,string> values,Dictionary<string,string> draft){
            conditionVersion++;origins.Clear();manual.Clear();
            foreach(string k in conditionKeys){
                string source=FeedbackFields.Get(values,"source/"+k);
                bool edited=FeedbackFields.Get(values,"manual/"+k)=="1"||
                    draft!=null&&draft.ContainsKey(k)&&!draft.ContainsKey("source/"+k)&&
                    (observation==null||FeedbackFields.Get(observation.Values,k)!=draft[k]);
                if(edited)manual.Add(k);
                else if(source!=""&&editors[k].Text!="")origins[k]=source;
            }
        }
        void EditedCondition(string key){
            if(conditionKeys.Contains(key)){
                manual.Add(key);origins.Remove(key);Record("manual/"+key,"1",false);Record("source/"+key,"",false);
                if(key=="G32")RememberSky();
            }
            bool site=key=="C19"||key=="C20";
            if(site||key=="C28"||key=="C30"||key=="C31"){
                conditionVersion++;
                foreach(string k in weatherKeys.Concat(site?new[]{"G32"}:new string[0])){
                    if(!origins.ContainsKey(k))continue;
                    origins.Remove(k);filling=true;try{editors[k].Text="";}finally{filling=false;}
                    Record(k,"",false);Record("source/"+k,"",false);
                }
            }
        }
        bool Suggest(string key,string value,string origin){
            if(value==null||value==""||manual.Contains(key)||editors[key].Text!="")return false;
            filling=true;try{editors[key].Text=value;}finally{filling=false;}
            origins[key]=origin;Record(key,value,false);Record("source/"+key,origin,false);return true;
        }
        void RememberSky(){
            string site=StationKey(),value=editors["G32"].Text.Trim();
            int level;
            if(site==null||!manual.Contains("G32")||!int.TryParse(value,out level)||level<1||level>9)return;
            SetProfile("sky/"+site,value);SetProfile("sky-origin/"+site,null);ScheduleSave();
        }
        void RestoreSky(){
            string site=StationKey();
            if(site!=null)Suggest("G32",FeedbackFields.Get(profile,"sky/"+site),("台站光害缓存 "+FeedbackFields.Get(profile,"sky-origin/"+site)).Trim());
        }
        void ImportPrediction(){
            if(loading||exporting||observation==null)return;
            try{
                var p=Prediction.Load(observation.Folder);
                if(p==null){status.Text="请先在本次光变曲线页导入预报";return;}
                if(!p.Prefill){status.Text="这份预报仅用于曲线参考";return;}
                ApplyForecast(p);
            }catch(Exception ex){status.Text="预报读取失败 "+ex.Message;}
        }
        internal void PlanningForecast(Prediction p){
            if(observation==null&&!loading)ApplyForecast(p);
        }
        void ApplyForecast(Prediction p){
            var keys=new[]{"C37","C38","C43","C44","C45"};
            foreach(string k in keys){
                string origin;
                if(manual.Contains(k)||!origins.TryGetValue(k,out origin)||!(origin.StartsWith("OWC")||origin.StartsWith("Occult XML")))continue;
                filling=true;try{editors[k].Text="";}finally{filling=false;}
                origins.Remove(k);Record(k,"",false);Record("source/"+k,"",false);
            }
            var fields=Inputs();foreach(string k in manual)fields["manual/"+k]="1";
            p.Fill(fields);
            foreach(var k in keys)
                if(Suggest(k,FeedbackFields.Get(fields,k),p.Origin)&&k=="C37")starEdits++;
        }
        // Optional network data never gates export. Compare the request generation again on the UI thread.
        async void FetchConditions(){
            if(loading||exporting)return;
            RememberSky();RestoreSky();
            string site=StationKey();
            if(site==null){status.Text="请先填写有效的台站经纬度";return;}
            int version=++conditionVersion;
            string key=Environment.GetEnvironmentVariable("DARKSKYSITES_API_KEY");
            DateTime utc;
            DateTime? observationUtc=null;
            var fields=Inputs();
            try{
                DateTime day;
                DateTime? date=DateTime.TryParse(fields["C28"],FieldImage.Inv,System.Globalization.DateTimeStyles.None,out day)?(DateTime?)day:null;
                utc=FeedbackFields.ParseTime(fields["C30"],"观测开始",date);
                DateTime end=fields["C31"]==""?utc:FeedbackFields.ParseTime(fields["C31"],"观测停止",date);
                if(end>=utc)observationUtc=utc.AddTicks((end.Ticks-utc.Ticks)/2);
            }catch(ArgumentException){}
            if(!observationUtc.HasValue)status.Text="天气补全需要完整的观测 UTC";
            await Task.WhenAll(FetchWeather(site,observationUtc,version),FetchSky(site,key,version));
        }
        async Task FetchWeather(string site,DateTime? utc,int version){
            if(!utc.HasValue||!weatherKeys.Any(k=>!manual.Contains(k)&&editors[k].Text==""))return;
            try{
                Uri uri=ObservationConditions.WeatherUri(site,utc.Value,DateTime.UtcNow);
                var json=await ConditionsRequest(uri,null);
                if(json==null||IsDisposed||version!=conditionVersion)return;
                var fields=ObservationConditions.ParseWeather(json,utc.Value);
                string origin="Open-Meteo "+(uri.Host.StartsWith("archive")?"archive":"forecast")+" "+utc.Value.ToString("yyyy-MM-dd HH:00")+" UTC";
                foreach(var kv in fields)Suggest(kv.Key,kv.Value,origin);
            }catch(System.Net.WebException){}catch(IOException){}catch(ArgumentException){}catch(FormatException){}catch(InvalidOperationException){}catch(OverflowException){}
        }
        async Task FetchSky(string site,string key,int version){
            if(string.IsNullOrWhiteSpace(key)||manual.Contains("G32")||editors["G32"].Text!="")return;
            try{
                string[] xy=site.Split(',');
                string json=await ConditionsRequest(new Uri("https://darkskysites.com/api/sqm?lat="+xy[0]+"&lng="+xy[1]),key);
                if(IsDisposed||version!=conditionVersion)return;
                string origin;
                string value=ObservationConditions.ParseSky(json,out origin);
                if(Suggest("G32",value,origin)){SetProfile("sky/"+site,value);SetProfile("sky-origin/"+site,origin);ScheduleSave();}
            }catch(System.Net.WebException){}catch(IOException){}catch(ArgumentException){}catch(FormatException){}catch(InvalidOperationException){}catch(OverflowException){}
        }
    }
}
