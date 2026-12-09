using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Xml.Linq;

namespace OccultOUC {
    internal static class PredictionConditionsRegression {
        const string Text="Asteroid: (3200) Phaethon\nTarget Star: Gaia DR3 2528510782608083712\nEvent time (UTC): 2026-11-02 02:41:12.250\nMax duration: 0.42 sec\nMagnitude drop: 4.45 mag";
        const string Html="<html><table><tr><td>Object</td><td>(3200) Phaethon</td></tr><tr><td>Star:</td><td>Gaia DR3 2528510782608083712</td></tr><tr><td>UTC:</td><td>2026-11-02 02:41:12.250</td></tr><tr><td>Duration</td><td>0.42 s</td></tr><tr><td>Mag Drop:</td><td>4.45</td></tr></table></html>";
        const string XmlEvent="<Event><Elements>JPL#1024+Ephem,0.22,2026,11,2,2.6761720</Elements><Star>UCAC4 634-113475,21.42,36.62,11.26,11.19,11.06,0,0,,21.43,36.74,4.45,3.79</Star><Object>3200,Phaethon,15.61</Object></Event>";
        const string Weather="{\"hourly\":{\"time\":[\"2026-11-02T01:00\",\"2026-11-02T02:00\"],\"temperature_2m\":[4,-3.2],\"relative_humidity_2m\":[73,72],\"surface_pressure\":[919,920.4],\"wind_speed_10m\":[2,0],\"weather_code\":[3,45]}}";
        static readonly BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic;
        static void Check(bool b,string name){if(!b)throw new Exception(name);}
        static object Call(object target,string method,params object[] args){return target.GetType().GetMethod(method,Private).Invoke(target,args);}
        static T Field<T>(object target,string name){return (T)target.GetType().GetField(name,Private).GetValue(target);}
        static void Wait(Func<bool> ok){var timer=Stopwatch.StartNew();while(!ok()){Application.DoEvents();Thread.Sleep(2);if(timer.ElapsedMilliseconds>10000)throw new TimeoutException();}}
        static void ParseAndPaint(){
            var timer=Stopwatch.StartNew();var a=Prediction.Parse(Text).Single();var b=Prediction.Parse(Html).Single();
            Check(a.ToString()==b.ToString()&&a.Body=="Phaethon"&&a.Gaia=="2528510782608083712"&&a.Duration==.42&&a.Drop==4.45,"text and HTML");
            var xml=Prediction.Parse("<Occultations>"+XmlEvent+XmlEvent+"</Occultations>");
            Check(xml.Length==2&&xml[0].Utc=="2026-11-02 02:40:34.2192000"&&xml[0].Duration==.22&&xml[0].Drop==4.45,"Occult XML columns and decimal UT");
            Check(PredictionDialog.EventUri("cloud.occultwatcher.net/event/123")!=null&&PredictionDialog.EventUri("https://cloud.occultwatcher.net.example/event/123")==null,"OWC URL");
            Console.WriteLine("text + HTML + two XML events: {0:F2} ms",timer.Elapsed.TotalMilliseconds);
            double mid=FieldImage.Unix(a.Utc);
            using(var bmp=new Bitmap(504,200))using(var g=Graphics.FromImage(bmp)){
                g.Clear(Color.White);a.Draw(g,bmp.Size,mid-1,mid+1,Color.Blue);
                Check(bmp.GetPixel(270,90).B>bmp.GetPixel(270,90).R&&bmp.GetPixel(180,90).ToArgb()==Color.White.ToArgb(),"prediction band centered on UTC");
                g.Clear(Color.White);a.Draw(g,bmp.Size,mid+1,mid+2,Color.Blue);Check(bmp.GetPixel(270,90).ToArgb()==Color.White.ToArgb(),"window outside zoom");
            }
        }
        static void Deadline(){
            var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();
            try{
                var start=Stopwatch.StartNew();
                var request=ShortRequest.Get(new Uri("http://127.0.0.1:"+((IPEndPoint)listener.LocalEndpoint).Port+"/"));
                Check(!request.IsCompleted,"caller released");
                using(var peer=listener.AcceptTcpClient()){
                    Check(request.GetAwaiter().GetResult()==null&&start.ElapsedMilliseconds<5000,"4.5 second total timeout");
                }
                Console.WriteLine("unresponsive mock: {0:F1} ms",start.Elapsed.TotalMilliseconds);
            }finally{listener.Stop();}
        }
        static void Workflow(string root){
            var p=Prediction.Parse(Text).Single();p.Prefill=true;
            string folder=Directory.CreateDirectory(Path.Combine(root,"result")).FullName;
            string raw=Directory.CreateDirectory(Path.Combine(root,"raw")).FullName;
            Products.Json(Path.Combine(folder,"result.json"),new {source=raw,mode="offline_pixel",state="completed",
                feedback_header=new Dictionary<string,string>{{"GPS_LONG","120.5"},{"GPS_LAT","36.1"}},
                events=new[]{new {status="candidate",ingress_utc="2026-11-02T02:41:12Z",egress_utc="2026-11-02T02:41:14Z"}}});
            File.WriteAllLines(Path.Combine(folder,"lightcurve.csv"),new[]{
                "file,mid_UTC,exposure_s,target_ADU,target_noise_ADU,quality",
                "a,2026-11-02T02:41:10Z,.1,200,4,OK","b,2026-11-02T02:41:11Z,.1,900,1,SATURATED",
                "c,2026-11-02T02:41:13Z,.1,3,4,OK","d,2026-11-02T02:41:15Z,.1,220,4,OK"});
            p.Save(folder);
            var date=new DateTime(2026,11,2,2,41,12);
            string site=ObservationConditions.Site("120.50000","36.100");
            Check(ObservationConditions.WeatherUri(site,date,date.AddDays(2)).Query.Contains("past_days=2")&&ObservationConditions.WeatherUri(site,date,date.AddDays(40)).Host.StartsWith("archive-api"),"routing");
            string origin;Check(ObservationConditions.ParseSky("{\"sqm\":21.77,\"bortleClass\":2}",out origin)=="2"&&origin.Contains("21.77"),"SQM");
            var timer=Stopwatch.StartNew();for(int i=0;i<100;i++)ObservationConditions.ParseWeather(Weather,date);
            Console.WriteLine("weather JSON, 100 parses: {0:F2} ms",timer.Elapsed.TotalMilliseconds);
            using(var owner=new Form())using(var page=new FeedbackPage(owner,()=>null,Path.Combine(root,"profile","settings.json"),root,()=>root,()=>raw)){
                owner.Controls.Add(page);owner.Show();
                SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
                Call(page,"OpenResult",folder);
                Wait(()=>Field<FeedbackObservation>(page,"observation")!=null&&!Field<bool>(page,"loading"));
                var edits=Field<Dictionary<string,Control>>(page,"editors");
                Check(edits["G33"].Text=="52.5"&&edits["C44"].Text=="3200"&&edits["C37"].Text==p.Gaia,"offline defaults");
                edits["C45"].Text="Custom";Call(page,"ImportPrediction");Check(edits["C45"].Text=="Custom","manual name preserved");
                edits["G32"].Text="4";Call(page,"RememberSky");page.FlushChanges();
                string profile=Path.Combine(root,"profile","feedback-profile.json");
                Check(FeedbackFields.ReadSaved(profile)["sky/"+site]=="4","station cache on disk");
                var waiting=new TaskCompletionSource<string>();page.ConditionsRequest=(uri,key)=>waiting.Task;
                timer.Restart();Call(page,"FetchConditions");timer.Stop();
                Console.WriteLine("mock weather UI dispatch: {0:F2} ms",timer.Elapsed.TotalMilliseconds);
                edits["G40"].Text="-1.5";edits["B61"].Text="人工备注";waiting.SetResult(Weather);
                Wait(()=>edits["G42"].Text=="920.4");Check(edits["G40"].Text=="-1.5","manual edit while pending");
                edits["Outcome"].Text="未见掩";
                var values=(Dictionary<string,string>)Call(page,"Inputs");
                var cells=FeedbackFields.Cells(values,Field<FeedbackObservation>(page,"observation"));
                string file=FeedbackWorkbook.Save(Path.Combine(folder,"feedback.xlsx"),cells);
                using(var zip=ZipFile.OpenRead(file))using(var stream=zip.GetEntry("xl/worksheets/sheet1.xml").Open()){
                    var x=XDocument.Load(stream);XNamespace ns=x.Root.Name.Namespace;
                    var table=x.Descendants(ns+"c").ToDictionary(c=>(string)c.Attribute("r"));
                    var expected=new Dictionary<string,string>{{"G32","4"},{"G33","52.5"},{"G34","雾"},{"G40","-1.5"},{"G41","0.72"},{"G42","920.4"},{"G43","0"}};
                    foreach(var kv in expected)Check(table[kv.Key].Value==kv.Value&&(kv.Key=="G34"||table[kv.Key].Element(ns+"v")!=null),"actual worksheet "+kv.Key);
                    string notes=table["B61"].Value;Check(notes.Contains("Open-Meteo")&&notes.Contains("本地")&&notes.Contains("OWC")&&notes.Contains("人工备注")&&!notes.Contains("G40"),"field-specific provenance");
                }
                page.FlushChanges();
                string other=Directory.CreateDirectory(Path.Combine(root,"other")).FullName;
                foreach(string name in new[]{"result.json","lightcurve.csv"})File.Copy(Path.Combine(folder,name),Path.Combine(other,name));
                Call(page,"OpenResult",other);Wait(()=>Field<FeedbackObservation>(page,"observation").Folder==other&&!Field<bool>(page,"loading"));
                Check(edits["G32"].Text=="4","second observation restores same station");
                edits["C19"].Text="121";Call(page,"RestoreSky");Check(edits["G32"].Text=="","different station: "+edits["G32"].Text+" / "+Field<Label>(page,"status").Text+" / "+string.Join(",",Field<Dictionary<string,string>>(page,"origins").Keys));
            }
        }
        [STAThread]static int Main(string[] args){
            try{Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);ParseAndPaint();Deadline();Workflow(Path.GetFullPath(args[0]));Console.WriteLine("PASS prediction and conditions");return 0;}
            catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        }
    }
}
