using System;
using System.IO;
using System.Linq;
using System.Drawing;
using System.Collections.Generic;
using System.Text;
using System.Web;
using System.Web.Script.Serialization;

namespace OccultOUC
{
    internal static class MutualReport
    {
        static string H(object s){return System.Net.WebUtility.HtmlEncode(Convert.ToString(s,FieldImage.Inv));}
        static void Plot(string path,LightHistory h,bool relative,string units) {
            using(var b=new Bitmap(1400,520))using(var g=Graphics.FromImage(b)) {
                LightPlot.Draw(g,b.Size,h.Bins,h.Start,h.End,h.Step,relative,null,units);b.Save(path);
            }
        }
        public static void Save(string dir,MutualConfig config,MutualBins bins,LightHistory history,LightHistory control,Dictionary<string,object> summary) {
            Plot(Path.Combine(dir,"lightcurve.png"),history,true,"合成目标 / 比较卫星 · 通量比");
            Plot(Path.Combine(dir,"flux.png"),history,false,"合成目标净通量（ADU/s）");
            if(config.Check!=null)Plot(Path.Combine(dir,"control.png"),control,true,"比较卫星 / 检验卫星 · 独立检验");
            var rows=bins.Rows.Where(b=>b.Count>0 && Stats.Finite(b.Ratio)).ToArray();
            var meanHistory=new LightHistory();
            foreach(var b in bins.Rows)meanHistory.Add(new LightPoint {Mid=b.Start+bins.Step/2,Raw=b.Ratio,Relative=b.Ratio,Seconds=bins.Step,Cadence=bins.Step,Basis=1});
            Plot(Path.Combine(dir,"binned.png"),meanHistory,true,"按 "+bins.Step.ToString("G4")+" s 时间窗汇总 · Σ目标 / Σ比较");
            var analysis=new StringBuilder();var warnings=new List<string>();var intervals=new List<Dictionary<string,object>>();
            double baseline=double.NaN,depth=double.NaN;
            if(rows.Length>=20) {
                double span=rows.Last().Mid-rows[0].Mid,window=Math.Min(30,span*.15);
                var left=rows.Where(b=>b.Mid<=rows[0].Mid+window).Select(b=>b.Ratio).ToArray();
                var right=rows.Where(b=>b.Mid>=rows.Last().Mid-window).Select(b=>b.Ratio).ToArray();
                double l=Stats.Median(left),r=Stats.Median(right);baseline=(l+r)/2;
                if(l>0 && r>0) {
                    var norm=rows.Select(b=>b.Ratio/(l+(r-l)*(b.Mid-rows[0].Mid)/span)).ToArray();
                    double bottom=norm.OrderBy(v=>v).ElementAt((int)Math.Floor(.05*(norm.Length-1)));depth=1-bottom;
                    double scatter=Math.Max(Stats.Mad(left)/l,Stats.Mad(right)/r),threshold=Math.Max(.2*depth,5*scatter);
                    analysis.Append("首尾各 "+window.ToString("F0")+" s 的中位亮度比为 "+l.ToString("F4")+" / "+r.ToString("F4")+"。假设两端均在事件之外，以两端之间的直线作基线，低位 5% 分位对应约 <b>"+(100*depth).ToString("F1")+"%</b> 减光。此值是观测曲线统计，不是几何遮挡比例。");
                    if(Math.Abs(l-r)/baseline>.1)warnings.Add("首尾基线相差超过 10%；趋势、孔径损失或事件尚未结束可能影响深度估计。");
                    if(depth>0 && threshold<depth*.8) {
                        int begin=-1;
                        for(int i=0;i<=rows.Length;i++) {
                            bool low=i<rows.Length && 1-norm[i]>threshold;
                            bool gap=i>0 && i<rows.Length && rows[i].Mid-rows[i-1].Mid>1.8*bins.Step;
                            if(begin>=0 && (!low || gap || i==rows.Length)) {
                                int end=i-1;
                                if(end-begin>=2)intervals.Add(new Dictionary<string,object> {
                                    {"start_utc",FieldImage.Utc(rows[begin].Mid)},{"end_utc",FieldImage.Utc(rows[end].Mid)},
                                    {"duration_s",rows[end].Mid-rows[begin].Mid},{"threshold_drop",threshold},
                                    {"incomplete",begin==0 || end==rows.Length-1 || gap || begin>0 && rows[begin].Mid-rows[begin-1].Mid>1.8*bins.Step} });
                                begin=-1;
                            }
                            if(low && begin<0)begin=i;
                        }
                        analysis.Append(" 自动标出相对该基线下降超过 "+(threshold*100).ToString("F1")+"%、持续至少 3 个时间窗的区段（允许多个区段）。时间精度受 "+bins.Step.ToString("G4")+" s 汇总及噪声限制。<b>区段边界不是物理一、二、三、四接触时刻。</b>");
                    }
                    else analysis.Append(" 当前散布不足以可靠标出减光区段。");
                }
                else warnings.Add("首尾有效通量不足，未估计事件深度。");
            }
            else warnings.Add("有效时间窗不足，未估计事件深度或减光区段。");
            if(config.Check==null)warnings.Add("仅有一颗比较卫星，无法通过独立检验卫星排查比较卫星自身变化或差异云遮。");
            else {
                var checks=bins.Rows.Select(b=>b.Control).Where(Stats.Finite).ToArray();
                if(checks.Length>10) {
                    double m=Stats.Median(checks),scatter=m>0?Stats.Mad(checks)/m:double.NaN;
                    summary["control_relative_scatter"]=Products.Number(scatter);
                    analysis.Append(" 比较/检验的稳健相对散布为 "+(100*scatter).ToString("F2")+"%。");
                    if(!Stats.Finite(scatter)||scatter>.03)warnings.Add("比较/检验曲线散布超过 3% 或不可用，需检查云、跟踪、饱和及背景残差；减光区段只作候选。");
                }else warnings.Add("检验卫星有效测量不足，不能排查比较卫星变化。");
            }
            if(((string[])summary["gains_e_per_adu"]).Length>1)warnings.Add("序列增益元数据发生变化，误差条逐帧采用头信息；若相机记录不准确，请填写已校准的电子/ADU 增益重新测量。亮度比不依赖该增益值。");
            if((long)summary["valid"]==0)warnings.Add("没有有效差分测量，请重新检查手动孔径。");
            warnings.Add("首尾基线是否未被互掩影响需人工确认。局部背景平面不能完全消除行星散射光的曲率；请比较不同孔径半径的结果。");
            summary["baseline_ratio"]=Products.Number(baseline);summary["empirical_depth"]=Products.Number(depth);summary["candidate_intervals"]=intervals;summary["warnings"]=warnings;summary["bin_seconds"]=bins.Step;
            File.WriteAllText(Path.Combine(dir,"summary.json"),new JavaScriptSerializer().Serialize(summary),new UTF8Encoding(false));
            using(var csv=new StreamWriter(Path.Combine(dir,"binned.csv"),false,new UTF8Encoding(true))) {
                csv.WriteLine("mid_utc,frames,exposure_sum_s,target_comparison_ratio,ratio_error,comparison_check_ratio,check_frames");
                foreach(var b in bins.Rows)csv.WriteLine(FieldImage.Utc(b.Count>0?b.Mid:b.Start+bins.Step/2)+","+b.Count+","+MutualSequence.N(b.Exposure)+","+MutualSequence.N(b.Ratio)+","+MutualSequence.N(b.Error)+","+MutualSequence.N(b.Control)+","+b.CheckCount);
            }
            var html=new StringBuilder("<!doctype html><html lang='zh-CN'><meta charset='utf-8'><meta name='viewport' content='width=device-width'><title>卫星互掩测光 · OccultOUC</title><style>body{max-width:1120px;margin:32px auto;padding:0 24px;font:16px/1.7 system-ui;color:#172c3b;background:#f7fafb}h1,h2{color:#174b63}figure{margin:24px 0}img{width:100%;background:white;border:1px solid #d5dfe3}table{border-collapse:collapse;width:100%;background:white}td,th{padding:8px;border:1px solid #d5dfe3;text-align:left}aside{border-left:4px solid #cc8425;background:#fff7e9;padding:12px 20px}a{color:#006487}</style><h1>木卫 / 土卫互掩测光</h1>");
            html.Append("<p>手动合成孔径 · "+H(summary["start_utc"])+" — "+H(summary["end_utc"])+" UTC<br>共 "+H(summary["frames"])+" 帧，有效差分 "+H(summary["valid"])+" 帧。无需星场解析；未自动判定卫星身份和互掩方向。</p>");
            if(summary.ContainsKey("time_sources")) html.Append("<p>曝光时标来源　"+H(string.Join("、",(string[])summary["time_sources"]))+"</p>");
            if(summary.ContainsKey("curve_status")) html.Append("<p>"+H(summary["curve_status"])+"</p>");
            html.Append("<p><a href='photometry.csv'>逐帧测光 CSV</a> · <a href='binned.csv'>时间窗汇总 CSV</a> · <a href='marks.json'>手动标记与参数</a> · <a href='summary.json'>分析摘要</a></p>");
            html.Append("<h2>标记与跟踪</h2><figure><img src='field.png'><figcaption>参考帧上的目标、比较、可选检验与导引孔径；坐标从 0 起。导引天体只用于定位。</figcaption></figure><table><tr><th>角色</th><th>名称</th><th>X / Y</th><th>半径 px</th></tr>");
            var names=new[]{"合成目标","比较卫星","检验卫星","导引天体"};var mm=new[]{config.Target,config.Comparison,config.Check,config.Guide};
            for(int i=0;i<4;i++)if(mm[i]!=null)html.Append("<tr><td>"+names[i]+"</td><td>"+H(mm[i].Name)+"</td><td>"+H(mm[i].X.ToString("F2"))+" / "+H(mm[i].Y.ToString("F2"))+"</td><td>"+H(mm[i].Radius)+"</td></tr>");html.Append("</table>");
            html.Append("<h2>差分光变</h2><figure><img src='lightcurve.png'><figcaption>逐帧目标/比较通量比。"+H(LightSmoother.Description)+"</figcaption></figure><figure><img src='binned.png'><figcaption>按固定 UTC 时间窗求通量和后相除，便于查看渐变事件。曝光、缺测和原始噪声均保留在逐帧 CSV 中。</figcaption></figure>");
            html.Append("<h2>减光候选与质量检查</h2><p>"+analysis+"</p>");
            if(intervals.Count>0) {html.Append("<table><tr><th>阈值区段起点 UTC</th><th>终点 UTC</th><th>跨度 s</th><th>截断 / 间断</th></tr>");foreach(var v in intervals)html.Append("<tr><td>"+H(v["start_utc"])+"</td><td>"+H(v["end_utc"])+"</td><td>"+H(((double)v["duration_s"]).ToString("F2"))+"</td><td>"+H(v["incomplete"])+"</td></tr>");html.Append("</table>");}
            html.Append("<aside><ul>"+string.Join("",warnings.Select(s=>"<li>"+H(s)+"</li>"))+"</ul></aside>");
            if(config.Check!=null)html.Append("<figure><img src='control.png'><figcaption>独立检验曲线。共同透明度变化通常在差分中抵消；不相同的云遮或孔径损失仍可能残留。</figcaption></figure>");
            html.Append("<figure><img src='flux.png'><figcaption>净通量除以每帧 EXPTIME。增益或透明度变化仍会影响该曲线；优先结合差分和检验曲线判断。</figcaption></figure>");
            html.Append("<h2>测量方法与可复核范围</h2><p>圆孔径采用 4×4 子像素边界权重。背景环为 1.8–3 倍孔径半径，屏蔽其余标记天体及时间戳，迭代剔除离群像素并拟合局部平面。噪声包含背景残差、背景拟合不确定度和已知增益时的源光子噪声；未包含散射光曲率及其他系统误差。差分误差按目标与比较通量误差传播。负目标通量保留；饱和、越界、导引丢失和孔径重叠均标记缺测。</p><p>两颗参与互掩的卫星放入同一个孔径，测量合成光，不对重叠像进行未经验证的分解。单一导引给出平移，卫星独立局部重心跟踪补偿相对运动；弱目标改用预测孔径。参考框必须覆盖目标整个事件的像和运动。这里只输出经验减光区段；精确物理接触时刻需要卫星身份、几何及光度模型。</p><p>采集结束方式："+((bool)summary["stopped"]?"用户停止并保存已完成帧":"序列完成 / 空闲结束")+"。测量有效性统计："+H(new JavaScriptSerializer().Serialize(summary["quality"]))+"。</p></html>");
            File.WriteAllText(Path.Combine(dir,"report.html"),html.ToString(),new UTF8Encoding(false));
        }
    }
}
