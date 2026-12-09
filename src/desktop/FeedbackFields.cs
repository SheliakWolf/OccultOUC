using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;

namespace OccultOUC
{
    internal sealed class FeedbackSection
    {
        public readonly string Title;
        public readonly bool Common;
        // Each definition gives the worksheet address, display label and optional list choices.
        public readonly string[][] Fields;
        FeedbackSection(string title, bool common, params string[] fields)
        {
            Title = title; Common = common; Fields = fields.Select(s => s.Split('|')).ToArray();
        }
        public static readonly FeedbackSection[] All = {
            new FeedbackSection("观测人和机构", true, "C7|中文姓名（空格分隔）", "C8|英文姓名（可修改）", "C9|组织 / 机构", "C10|机构（英文）", "C11|通讯地址"),
            new FeedbackSection("观测地点", true, "C16|地名（中文）", "C17|地名（英文）", "C19|经度（°，东为正）",
                "C20|纬度（°，北为正）", "C21|海拔（米）", "C23|定位设备"),
            new FeedbackSection("观测设备", true, "G18|望远镜", "G19|光学|施卡|牛反|DOB|RC|折射|其他", "I19|托架|赤道式|地平式|其他",
                "G20|口径（厘米）", "I20|焦比", "G21|有减焦 / 增倍镜|是|否", "I21|有遮光罩|是|否", "G23|相机", "G24|滤镜",
                "I24|是黑白相机|是|否", "G25|计时手段|相机GPS|手机闪光|VTK闪光|NTP+PC", "I25|计时工具"),
            new FeedbackSection("本次拍摄", false, "G4|填写日期", "C28|观测日期（UTC）", "C30|开始时刻（UTC）", "C31|停止时刻（UTC）",
                "G26|曝光时长（毫秒）", "I26|实测帧率（FPS）", "J26|曝光和帧率备注", "G27|有校准帧拍摄|是|否",
                "G22|除雾带已开启|是|否", "I22|未结露|是|否"),
            new FeedbackSection("观测条件", false, "G32|光害等级（Bortle 1–9）", "G33|基线信噪比", "G34|天气状况描述",
                "G40|温度（°C）", "G41|相对湿度（%）", "G42|地面气压（hPa）", "G43|风速（m/s）"),
            new FeedbackSection("恒星和掩天体", false, "C37|Gaia DR3 编号", "C38|其他目标星标识", "C39|Gaia DR3 RUWE",
                "C43|掩天体类型|小行星|行星|天然卫星", "C44|掩天体编号", "C45|名称（英文）", "C46|名称（中文）"),
            new FeedbackSection("观测结果", false, "Outcome|结论|待确认|见掩|未见掩|因天气问题无法观测",
                "I47|缓慢变暗变亮|是|否", "K47|呈现复杂光变|是|否", "G49|见掩天体环|是|否", "G50|见掩天体卫星|是|否",
                "I49|见恒星伴星|是|否", "I50|见其他结构|是|否"),
            new FeedbackSection("初步测量（UTC）", false, "Ingress|掩始时刻", "K55|掩始不确定度（秒）", "L55|掩始 FITS 文件名",
                "Egress|掩终时刻", "K56|掩终不确定度（秒）", "L56|掩终 FITS 文件名", "G57|测量方法", "B61|其他特殊情况")
        };
    }

    internal static class FeedbackFields
    {
        public const string DraftName = "feedback-draft.json";
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        static readonly HashSet<string> Numbers = new HashSet<string>(
            "C19 C20 C21 G20 I20 G26 I26 C39 C44 G32 G33 G40 G41 G42 G43 K55 K56".Split(' '));
        static readonly string[] DateFormats = {"yyyy-MM-dd","yyyy/M/d","yyyy年M月d日"};
        static readonly string[] TimeFormats = {"H:mm:ss","H:mm:ss.FFFFFFF"};
        static readonly string[] StampFormats = {"yyyy-MM-dd H:mm:ss","yyyy-MM-dd H:mm:ss.FFFFFFF",
            "yyyy-MM-dd'T'H:mm:ss","yyyy-MM-dd'T'H:mm:ss.FFFFFFF"};

        internal static Dictionary<string,string> Initial()
        {
            return new Dictionary<string,string> {{"G4",DateTime.Today.ToString("yyyy-MM-dd", Inv)}, {"Outcome","待确认"}};
        }

        static DateTime ParseDate(string text, string label)
        {
            DateTime date;
            if (DateTime.TryParseExact(text, DateFormats, Inv, DateTimeStyles.None, out date) && date.Year >= 1900) return date;
            throw new ArgumentException(label + " 请用 yyyy-MM-dd 格式。");
        }

        internal static DateTime ParseTime(string text, string label, DateTime? day)
        {
            DateTime time;
            if (DateTime.TryParseExact(text.TrimEnd('Z'), StampFormats, Inv, DateTimeStyles.None, out time) && time.Year >= 1900) return time;
            if (day.HasValue && DateTime.TryParseExact(text, TimeFormats, Inv, DateTimeStyles.NoCurrentDateDefault, out time))
                return day.Value.Date.Add(time.TimeOfDay);
            throw new ArgumentException(label + " 请填写 UTC 日期及时间，或先填写观测日期，再输入 HH:mm:ss.ffffff。");
        }

        static double ParseNumber(string key, string value, string label)
        {
            double n;
            if (!double.TryParse(value, NumberStyles.Float, Inv, out n) || !Stats.Finite(n) ||
                key=="C19" && Math.Abs(n)>180 || key=="C20" && Math.Abs(n)>90 ||
                key=="C44" && (n<0 || n!=Math.Truncate(n) || n>int.MaxValue) ||
                (key=="G26" || key=="I26" || key=="G20" || key=="I20" || key=="C39") && n<=0 ||
                (key=="G32" && (n<1 || n>9 || n!=Math.Truncate(n))) || (key=="G41" && (n<0 || n>100)) || (key=="G42" && n<=0) || (key=="G33" || key=="G43" || key=="K55" || key=="K56") && n<0) throw new ArgumentException("请检查「" + label + "」的数值。");
            if(key=="G41")return n/100.0; // Excel percent style stores a fraction.
            return key=="C19" || key=="C20" ? Math.Round(n,5,MidpointRounding.AwayFromZero) : n;
        }

        internal static string Get(IDictionary<string,string> fields, string key)
        {
            string value;
            return fields.TryGetValue(key, out value) && value != null ? value.Trim() : "";
        }

        internal static Dictionary<string,object> Cells(IDictionary<string,string> fields, FeedbackObservation observation=null)
        {
            var cells = new Dictionary<string,object>();
            string dayText = Get(fields,"C28"), outcome = Get(fields,"Outcome");
            DateTime? day = dayText=="" ? (DateTime?)null : ParseDate(dayText,"观测日期");
            bool positive = outcome == "见掩", negative = outcome == "未见掩", weather = outcome == "因天气问题无法观测";
            if(positive&&observation!=null&&observation.FourContacts.Length!=0&&observation.Pair<0)
                throw new ArgumentException("请选择本表使用 D1/R1 或 D2/R2。");
            if(!positive&&!negative&&!weather)throw new ArgumentException("请先确认本次观测结论，再生成反馈表。");
            foreach (var section in FeedbackSection.All) foreach (var field in section.Fields) {
                string key = field[0], value = Get(fields,key);
                if (value.Length==0 || key=="Outcome" || key=="Ingress" || key=="Egress") continue;
                if (!positive && (key=="K55" || key=="K56" || key=="L55" || key=="L56" || key=="G57")) continue;
                if (key=="C37") {
                    string id = value.StartsWith("Gaia DR3 ",StringComparison.OrdinalIgnoreCase) ? value.Substring(9).Trim() : value;
                    long n;
                    if (!long.TryParse(id,NumberStyles.None,Inv,out n) || n<=0) throw new ArgumentException("Gaia DR3 编号须为完整的十进制整数。");
                    cells[key] = "Gaia DR3 " + id;
                } else if (Numbers.Contains(key)) cells[key] = ParseNumber(key,value,field[1]);
                else if (key=="G4" || key=="C28") cells[key] = ParseDate(value,field[1]);
                else if (key=="C30" || key=="C31") cells[key] = ParseTime(value,field[1],day);
                else if (key=="L55" || key=="L56") cells[key] = FeedbackObservation.BaseName(value);
                else cells[key] = value;
            }
            
            if (cells.ContainsKey("C30") && cells.ContainsKey("C31") && (DateTime)cells["C30"] > (DateTime)cells["C31"])
                throw new ArgumentException("停止时刻早于开始时刻。跨 UTC 午夜时请填写完整日期。");
            if (positive || negative || weather) {
                if (!negative) cells["G46"] = weather ? "是" : "否";
                if (!weather) cells["G47"] = negative ? "是" : "否";
                cells["F55"] = "否";
            }
            string notes = Get(fields,"B61");
            if(positive&&observation!=null&&observation.FourContacts.Length!=0)notes+="\n"+observation.FourContacts;
            DateTime? ingress = null;
            var estimated=new List<string>();
            if (positive) foreach (var key in new[]{"Ingress","Egress"}) {
                string value = Get(fields,key), row = key=="Ingress" ? "55" : "56";
                if (value.Length == 0) { cells.Remove("L"+row); cells.Remove("K"+row); continue; }
                DateTime t = ParseTime(value, key=="Ingress"?"掩始时刻":"掩终时刻", day);
                if (key=="Ingress") ingress=t;
                else if (ingress.HasValue && t < ingress.Value) throw new ArgumentException("掩终时刻早于掩始。跨 UTC 午夜时请填写完整日期。");
                cells["H"+row] = t.Hour; cells["I"+row] = t.Minute;
                cells["J"+row] = (t.Ticks % TimeSpan.TicksPerMinute) / (double)TimeSpan.TicksPerSecond;
                cells["F55"] = "是";
                if (observation!=null && cells.ContainsKey("K"+row)) {
                    string file;
                    double? bound=observation.MeasureContact(key,t,out file);
                    if (bound.HasValue && Math.Abs(bound.Value-(double)cells["K"+row])<.0000005)
                        estimated.Add(key=="Ingress"?"掩始":"掩终");
                }
                if (!day.HasValue || t.Date != day.Value.Date)
                    notes += "\n" + (key=="Ingress"?"掩始":"掩终") + "日期（UTC）" + t.ToString("yyyy-MM-dd",Inv);
            }
            if (estimated.Count!=0)
                cells["G58"]=string.Join("、",estimated)+"不确定度取接触时刻至曝光区间较远端的距离，绝对授时误差另计。";
            string body = Get(fields,"C45"), idText = Get(fields,"C44");
            if (idText.Length != 0) body = ("("+idText+") "+body).TrimEnd();
            string title = day.HasValue ? day.Value.ToString("yyyy年M月d日 ",Inv) : "";
            if (body.Length != 0) title += body + " ";
            cells["B2"] = title + (cells.ContainsKey("C37") ? "掩 " + cells["C37"] + " 事件观测反馈表" : "掩星观测反馈表");
            var sources=fields.Where(kv=>kv.Key.StartsWith("source/") && !string.IsNullOrWhiteSpace(kv.Value) && cells.ContainsKey(kv.Key.Substring(7)))
                .GroupBy(kv=>kv.Value).Select(group=>string.Join("、",group.Select(kv=>kv.Key.Substring(7)))+" "+group.Key);
            foreach(string source in sources)notes+="\n"+source;
            cells["B61"] = "本表部分内容由 OccultOUC 根据观测数据自动填写。" + (notes.Trim().Length==0 ? "" : "\n"+notes.Trim());
            return cells;
        }

        public static Dictionary<string,string> ReadSaved(string path)
        {
            return File.Exists(path) ? new JavaScriptSerializer().Deserialize<Dictionary<string,string>>(File.ReadAllText(path))
                ?? new Dictionary<string,string>() : new Dictionary<string,string>();
        }

        public static void Save(string path, Dictionary<string,string> fields)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try {
                File.WriteAllText(temp, new JavaScriptSerializer().Serialize(fields), Products.Utf8);
                Products.Replace(temp,path);
            } finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        internal static Dictionary<string,string> UpdateSaved(string path, Dictionary<string,string> changes)
        {
            // Several observing windows can share the same profile or draft.
            using (var guard=new System.Threading.Mutex(false,@"Local\OccultOUC.FeedbackSettings")) {
                try {
                    if (!guard.WaitOne(350)) throw new IOException("其他窗口正在保存。");
                } catch (System.Threading.AbandonedMutexException) { }
                try {
                    var saved=ReadSaved(path);
                    foreach (var kv in changes) {
                        if (kv.Value==null) saved.Remove(kv.Key); else saved[kv.Key]=kv.Value;
                    }
                    Save(path,saved);
                    return saved;
                } finally { guard.ReleaseMutex(); }
            }
        }
    }
}
