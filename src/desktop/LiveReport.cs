using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Net;
using System.Text;

namespace OccultOUC
{
    internal static class LiveReport
    {
        static string Esc(object v) { return WebUtility.HtmlEncode(Convert.ToString(v, FieldImage.Inv)); }
        static void Graph(string dir, string file, LightHistory series, bool relative,IList<CurveEvent> events)
        {
            using (var bmp = new Bitmap(1200,420))
            using (var g = Graphics.FromImage(bmp))
            {
                LightPlot.Draw(g, bmp.Size, series.Bins, series.Start, series.End, series.Step, relative,events);
                bmp.Save(Path.Combine(dir, file), ImageFormat.Png);
            }
        }
        public static void Save(string dir, LightHistory series, Dictionary<string,object> summary, string target, string reason,IList<CurveEvent> events)
        {
            var html = new StringBuilder("<!doctype html><html lang='zh-CN'><meta charset='utf-8'><meta name='viewport' content='width=device-width,initial-scale=1'><title>实时掩星测光报告</title><style>body{font:16px/1.6 'Microsoft YaHei UI',sans-serif;color:#142c39;max-width:1080px;margin:32px auto;padding:0 20px}h1,h2{line-height:1.25}figure{margin:16px 0}img{max-width:100%;height:auto}figcaption{color:#485a65}a{color:#126780;margin-right:1em}</style><h1>实时掩星测光报告</h1>");
            if (summary.ContainsKey("mode") && Equals(summary["mode"], "offline_pixel"))
                html.Replace("实时掩星测光报告", "离线像素测光报告");
            if (!string.IsNullOrWhiteSpace(target)) html.Append("<p>目标 " + Esc(target) + "</p>");
            if(summary.ContainsKey("object_note")) html.Append("<p>"+Esc(summary["object_note"])+"</p>");
            if(summary.ContainsKey("scale_note")) html.Append("<p>"+Esc(summary["scale_note"])+"</p>");
            if(summary.ContainsKey("time_sources")) html.Append("<p>曝光时标来源　"+Esc(string.Join("、",(string[])summary["time_sources"]))+"</p>");
            if(summary.ContainsKey("catalog_note")) html.Append("<p>"+Esc(summary["catalog_note"])+"</p>");
            if(!summary.ContainsKey("first_solve_matches") && summary.ContainsKey("target_pixel") && summary["target_pixel"]!=null)
                html.Append("<p><b>本结果使用手动像素目标，未获得可靠的星表解。</b>光变来自指定位置及比较星；没有据此生成已校验的天球坐标或定标星等。目标身份需要观测者确认。</p>");
            html.Append("<p>" + Esc(reason) + "。输入目录 " + Esc(summary["source"]) + "</p>");
            if (Stats.Finite(series.Start)) html.Append("<p>曝光中点范围 " + FieldImage.Utc(series.Start) + " 至 " + FieldImage.Utc(series.End) + "（UTC）</p>");
            long raw = Convert.ToInt64(summary["target_measurements"]), diff = Convert.ToInt64(summary["differential_measurements"]);
            html.AppendFormat(FieldImage.Inv,"<p>共 {0} 帧，配准 {1} 帧。取得目标净通量 {2} 帧，差分相对通量 {3} 帧。</p>",
                summary["frames"], summary["aligned"], raw, diff);
            if (summary.ContainsKey("first_solve_exposure_s"))
                html.AppendFormat(FieldImage.Inv,"<p>首次定位用了 {0} 帧，累计曝光 {1:0.###} 秒，匹配 {2} 颗 {4} 星，残差 RMS {3:0.###}″。</p>",
                    summary["first_solve_frames"], summary["first_solve_exposure_s"], summary["first_solve_matches"], summary["first_solve_rms_arcsec"],summary.ContainsKey("first_solve_catalog")?Esc(summary["first_solve_catalog"]):"APASS");
            if (summary.ContainsKey("first_sliding_seconds"))
                html.AppendFormat(FieldImage.Inv,"<p>首次滑动叠加窗口 {0:0.###} 秒。</p>",summary["first_sliding_seconds"]);
            if (summary.ContainsKey("first_solve_search_radius_deg"))
                html.AppendFormat(FieldImage.Inv,"<p>首次星形匹配的搜索半径为 {0:0.###}°，实测角尺度为 {1:0.###}″/像素。</p>",
                    summary["first_solve_search_radius_deg"],summary["first_solve_scale_arcsec_px"]);
            if (summary.ContainsKey("target_j2000_deg"))
            {
                var sky = (double[])summary["target_j2000_deg"];
                html.AppendFormat(FieldImage.Inv,"<p>目标星 J2000 坐标　RA {0:F6}°　Dec {1:F6}°。</p>",sky[0],sky[1]);
            }
            if (summary.ContainsKey("comparison_count"))
                html.AppendFormat(FieldImage.Inv,"<p>最终测光参考取自第 {0} 次叠加，使用 {1} 颗比较星。</p>",summary["active_basis_window"],summary["comparison_count"]);
            if (raw > 0 || diff > 0)
            {
                html.Append("<h2>逐帧光变</h2>");
                if (diff > 0) AddPlot(dir, html, series, true, "lightcurve.png",events);
                if (raw > 0) AddPlot(dir, html, series, false, diff > 0 ? "target-flux.png" : "lightcurve.png",events);
                html.Append("<p>横轴取每张原始曝光的中点。图上同一时间格内显示最低至最高有效通量，缺测处留空。逐帧数值和质量标记见 CSV。</p>");
                html.Append("<p>"+LightSmoother.Description+" 趋势线仅作显示，事件时刻由原始测量拟合。</p>");
                object summaryValue;
                if(summary.TryGetValue("contact_summary",out summaryValue)&&summaryValue is ContactSummary)html.Append(((ContactSummary)summaryValue).Report(dir));
                html.Append(CurveAnalysis.Html(events));
            }
            if (summary.ContainsKey("curve_status")) html.Append("<p>" + Esc(summary["curve_status"]) + "</p>");
            string view = "live-view.png";
            if (!File.Exists(Path.Combine(dir,view)) && summary.ContainsKey("last_archived_image"))
                view = Path.ChangeExtension((string)summary["last_archived_image"], ".png").Replace('\\','/');
            if (File.Exists(Path.Combine(dir,view)))
                html.Append("<h2>观测星场</h2><img alt='最终保存的观测星场' src='" + Esc(view) + "'>");
            html.Append("<h2>观测数据</h2><p><a href='lightcurve.csv'>逐帧测光与质量标记</a><a href='stacks.csv'>叠加与定位记录</a><a href='result.json'>观测摘要</a></p></html>");
            string path = Path.Combine(dir,"report.html");
            File.WriteAllText(path + ".tmp", html.ToString(), Products.Utf8);
            Products.Replace(path + ".tmp", path);
        }

        static void AddPlot(string dir, StringBuilder html, LightHistory series, bool relative, string file,IList<CurveEvent> events)
        {
            Graph(dir, file, series, relative,events);
            string name = relative ? "比较星校正后的差分相对通量" : "目标净通量（ADU）";
            html.Append("<figure><img src='" + file + "' alt='" + name + "'><figcaption>" + name + "</figcaption></figure>");
        }
    }
}
