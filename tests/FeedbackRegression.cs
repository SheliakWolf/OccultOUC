using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml.Linq;

namespace OccultOUC
{
    internal static class FeedbackRegression
    {
        static void Check(bool valid, string name) { if (!valid) throw new Exception(name); }
        static readonly XNamespace X = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

        [STAThread]
        static int Main(string[] args)
        {
            try {
                string root=Path.GetFullPath(args[0]), source=Path.Combine(root,"raw"), dir=Path.Combine(root,"result");
                Directory.CreateDirectory(source); Directory.CreateDirectory(dir);
                string[] frames={
                    "file,mid_UTC,time_source,exposure_s",
                    "\"A,1.fits\",2026-11-11T23:59:59.970000Z,GPS DATE-AVG,0.025",
                    "B.fits,2026-11-12T00:00:00.020000Z,GPS DATE-AVG,0.025",
                    "C.fits,2026-11-12T00:00:00.070000Z,GPS DATE-AVG,0.025"
                };
                string csv=Path.Combine(dir,"frames.csv");
                File.WriteAllLines(csv,frames,Products.CsvEncoding);
                var h=new FieldImage();
                h.Cards["GPS_LONG"]="120.493434"; h.Cards["GPS_LAT"]="-36.158379"; h.Cards["GPS_ALT"]="0";
                h.Cards["NAXIS1"]="700"; h.Cards["NAXIS2"]="536"; h.Cards["INSTRUME"]="test";
                h.Cards["GPSSTAT"]="no fix";
                var header=FeedbackObservation.Header(h);
                Check(!header.ContainsKey("GPS_LONG"),"unlocked GPS");
                h.Cards["GPSSTAT"]="12 sats"; FeedbackObservation.AddGps(header,h);
                var primary=new { status="candidate",score=15,method="exposure_integrated_box",
                    ingress_utc="2026-11-11T23:59:59.972345Z",egress_utc="2026-11-12T00:00:00.074321Z",
                    ingress_bracket=new[]{FieldImage.Unix("2026-11-11T23:59:59.950000Z"),FieldImage.Unix("2026-11-12T00:00:00.010000Z")} };
                var result=new Dictionary<string,object>{{"source",source},{"mode","offline_pixel"},{"state","completed"},
                    {"query","23070"},{"feedback_header",header},{"objects",new[]{new {name="(23070) Koussa",code="23070"}}},
                    {"event",primary},{"events",new object[]{primary,new {status="cloud",score=80,comparison_only=true}}}};
                string json=Path.Combine(dir,"result.json");
                Products.Json(json,result);
                var obs=FeedbackObservation.Load(dir,root);
                var edit=FeedbackFields.Initial();
                foreach (var kv in obs.Values) edit[kv.Key]=kv.Value;
                edit["C37"]="2528510782608083712"; edit["C39"]="1.45"; edit["C7"]="=1+1 & <观测>";
                bool blocked=false;try{FeedbackFields.Cells(edit,obs);}catch(ArgumentException){blocked=true;}
                Check(edit["Outcome"]=="待确认"&&blocked,"explicit observer confirmation required");edit["Outcome"]="见掩";
                var cells=FeedbackFields.Cells(edit,obs);
                Check(Math.Abs((double)cells["K55"]-.037655)<.0000011 && Math.Abs((double)cells["K56"]-.016821)<.0000011 &&
                    cells.ContainsKey("G58"),"asymmetric bracket and per-frame fallback uncertainty");
                Check(Equals(cells["G26"],25d) && Equals(cells["I26"],20d),"actual cadence independent of exposure");
                Check(Equals(cells["C19"],120.49343) && Equals(cells["C20"],-36.15838) && Equals(cells["C21"],0d),"coordinates and zero altitude");
                Check(((DateTime)cells["C30"]).Millisecond==957 && ((DateTime)cells["C31"]).Day==12,"shutter span over UTC midnight");
                Check(Equals(cells["L55"],"A,1.fits") && Equals(cells["L56"],"C.fits") && Equals(cells["I56"],0),"contact files and UTC midnight");
                Check(Math.Abs((double)cells["J55"]-59.972345)<1e-9 && ((string)cells["B61"]).Contains("2026-11-12"),"contact precision and day");
                Check(Equals(cells["G47"],"否") && Equals(cells["F55"],"是") && ((string)cells["B2"]).Contains("(23070) Koussa 掩 Gaia DR3 2528510782608083712"),"selected event and title");
                string file=Path.Combine(dir,"feedback.xlsx");
                FeedbackWorkbook.Save(file,cells);
                using (var zip=ZipFile.OpenRead(file)) {
                    XDocument sheet;
                    using (var stream=zip.GetEntry("xl/worksheets/sheet1.xml").Open()) sheet=XDocument.Load(stream);
                    var values=sheet.Descendants(X+"c").ToDictionary(c=>(string)c.Attribute("r"));
                    Check((string)values["C37"].Attribute("t")=="inlineStr" && values["C37"].Value=="Gaia DR3 2528510782608083712","exact Excel identifier");
                    Check(values["C7"].Element(X+"f")==null && values["C7"].Value==edit["C7"],"literal observer input");
                    Check(!values.Keys.Any(k=>k.StartsWith("N")) && values["C29"].Value=="" && values["D19"].Value=="" && values["C12"].Value=="","template instructions and intentionally blank rows");
                    using (var sourceTemplate=typeof(FeedbackWorkbook).Assembly.GetManifestResourceStream("OccultOUC.FeedbackTemplate.xlsx"))
                    using (var original=new ZipArchive(sourceTemplate,ZipArchiveMode.Read))
                    using (var stream=original.GetEntry("xl/worksheets/sheet1.xml").Open()) {
                        var template=XDocument.Load(stream);
                        foreach (string tag in new[]{"mergeCells","dataValidations"})
                            Check(XNode.DeepEquals(sheet.Root.Element(X+tag),template.Root.Element(X+tag)),"preserved "+tag);
                    }
                }
                edit["Outcome"]="未见掩";
                var miss=FeedbackFields.Cells(edit);
                Check(Equals(miss["G47"],"是") && !miss.ContainsKey("G46") && !miss.ContainsKey("J55") && !miss.ContainsKey("L56") && !miss.ContainsKey("K55"),"negative leaves weather blank and clears contacts");
                edit["Outcome"]="因天气问题无法观测"; var weather=FeedbackFields.Cells(edit);
                Check(Equals(weather["G46"],"是") && !weather.ContainsKey("G47") && !weather.ContainsKey("J55"),"weather distinct from negative observation");
                string draft=Path.Combine(dir,FeedbackFields.DraftName);
                FeedbackFields.Save(draft,edit); Check(FeedbackFields.ReadSaved(draft)["C37"]==edit["C37"],"draft round trip");
                File.AppendAllText(csv,"D.fits,2026-11-12T00:00:01.000000Z,DATE-AVG,0.25\r\nE.fits,2026-11-12T00:00:01.400000Z,DATE-AVG,0.25\r\n");
                result["event"]=null;result.Remove("events"); Products.Json(json,result); var mixed=FeedbackObservation.Load(dir,root).Values;
                Check(!mixed.ContainsKey("G26") && !mixed.ContainsKey("I26") && mixed["J26"].Contains("700×536") &&
                    mixed["J26"].Contains("25 ms，20 FPS") && mixed["J26"].Contains("250 ms，2.5 FPS"),"all exposure settings");
                Check(mixed["Outcome"]=="待确认" && !mixed.ContainsKey("Ingress") && !mixed.ContainsKey("G25"),"no candidate and mixed timing sources");
                var star=FeedbackGaia.Read(new StringReader("source_id,ruwe\n2528510782608083712,1.45\n"));
                Check(star.Id==edit["C37"] && star.Ruwe=="1.45","Gaia success");
                Check(FeedbackGaia.Read(new StringReader("source_id,ruwe\n1,1\n2,1\n"))==null &&
                    FeedbackGaia.Read(new StringReader("source_id,ruwe\n"))==null && FeedbackGaia.Read(new StringReader("<error>"))==null &&
                    FeedbackGaia.Lookup(null)==null,"ambiguous, missing and failed Gaia");
                Check(FeedbackGaia.Read(new StringReader("source_id,ruwe\n2528510782608083712,\n")).Ruwe=="","missing RUWE");
                result["mode"]="replay";
                result["events"]=new object[]{
                    new {status="review",score=90,ingress_utc=primary.ingress_utc},
                    new {status="candidate",score=12,open_start=true,ingress_utc=primary.ingress_utc,egress_utc=primary.egress_utc},
                    new {status="candidate",score=10,ingress_utc=primary.ingress_utc}};
                Products.Json(json,result);
                var partial=FeedbackObservation.Load(dir,root).Values;
                Check(partial["Outcome"]=="待确认" && !partial.ContainsKey("Ingress") && !partial.ContainsKey("K55") &&
                    partial["L56"]=="C.fits","best candidate and uncovered ingress");
                var four=new[]{primary.ingress_utc,"2026-11-12T00:00:00.010000Z","2026-11-12T00:00:00.040000Z",primary.egress_utc};
                var stair=new {status="candidate",model="double_step",contacts_utc=four};
                var saved=result["events"];result["events"]=new object[]{stair};Products.Json(json,result);
                var binary=FeedbackObservation.Load(dir,root);
                binary.Values["Outcome"]="见掩";bool missingPair=false;try{FeedbackFields.Cells(binary.Values,binary);}catch(ArgumentException){missingPair=true;}
                Check(missingPair,"positive staircase needs an explicit pair");
                for(int pair=0;pair<2;pair++){binary.Select(0,pair);binary.Values["Outcome"]="见掩";
                    var actual=FeedbackFields.Cells(binary.Values,binary);string note=(string)actual["B61"];
                    Check(four.All(note.Contains)&&((string)actual["G57"]).Contains("D"+(pair+1)),"pair and four UTC values in workbook");}
                result["events"]=saved;Products.Json(json,result);
                var names=new Dictionary<string,string>();
                Check(ObserverNames.Suggest("张山 李诗",names)=="Shan Zhang, Shi Li" &&
                    ObserverNames.Suggest("歐陽小明、单安，Alice Smith",names)=="Xiaoming Ouyang, An Shan, Alice Smith","offline observer transliteration");
                FeedbackUiRegression.Run(root,dir,Path.GetFullPath(args[1]),args.Length>2?Path.GetFullPath(args[2]):null);
                Console.WriteLine("Feedback regression passed: "+file); return 0;
            } catch (Exception e) { Console.Error.WriteLine(e); return 1; }
        }
    }
}
