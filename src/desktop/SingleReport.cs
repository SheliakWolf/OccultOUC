using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;

namespace OccultOUC
{
    internal static class SingleReport
    {
        static string Esc(string v) { return WebUtility.HtmlEncode(v); }
        static double Stretch(double v) { return Math.Log(v+Math.Sqrt(1+v*v)); }
        static Bitmap Image(FieldImage f)
        {
            // Sampling affects display contrast only. The exported photometry uses the original pixels.
            int step=Math.Max(1,f.Pixels.Length/160000);
            var sample=new List<float>();
            for(int i=0;i<f.Pixels.Length;i+=step) if(!float.IsNaN(f.Pixels[i]) && !float.IsInfinity(f.Pixels[i])) sample.Add(f.Pixels[i]);
            sample.Sort();int n=sample.Count;
            double sky=n==0?0:sample[n/2],bright=n==0?1:sample[(int)((n-1)*.999)];
            double sigma=n==0?1:Math.Max(1,1.4826*sample.Select(v=>Math.Abs(v-sky)).OrderBy(v=>v).ElementAt(n/2));
            double max=Math.Max(3.5,Stretch(Math.Max(0,bright-sky+sigma)/(3*sigma)));
            var bitmap=new Bitmap(f.Width,f.Height,PixelFormat.Format8bppIndexed);
            var palette=bitmap.Palette;
            for(int i=0;i<256;i++) palette.Entries[i]=Color.FromArgb(i,i,i);
            bitmap.Palette=palette;
            var data=bitmap.LockBits(new Rectangle(0,0,f.Width,f.Height),ImageLockMode.WriteOnly,bitmap.PixelFormat);
            try {
                var row=new byte[f.Width];
                for(int y=0;y<f.Height;y++) {
                    for(int x=0;x<f.Width;x++) row[x]=(byte)(255*Math.Min(1,Stretch(Math.Max(0,f.Pixels[y*f.Width+x]-sky+sigma)/(3*sigma))/max));
                    Marshal.Copy(row,0,IntPtr.Add(data.Scan0,data.Stride*y),row.Length);
                }
            } finally {bitmap.UnlockBits(data);}
            return bitmap;
        }
        static string Num(double? x,int digits) {return Measurement.Format(x,digits);}
        public static void Save(string dir,FieldImage f,SkyPanel panel,double[] field,double rms,int matches,string note,double? gain,List<FieldObject> tracks=null)
        {
            var svg=new StringBuilder();var table=new StringBuilder();
            using(var image=Image(f))
            using(var marked=new Bitmap(checked(f.Width*2),checked(f.Height*2),PixelFormat.Format24bppRgb))
            using(var g=Graphics.FromImage(marked))
            using(var font=new Font("Microsoft YaHei UI",8)) {
                image.Save(Path.Combine(dir,"field.png"),ImageFormat.Png);
                g.DrawImage(image,0,0,marked.Width,marked.Height);
                if(tracks!=null)foreach(var orbit in tracks){
                    if(orbit.pixel.Length<2 || orbit.pixel.Any(p=>!Stats.Finite(p[0])||!Stats.Finite(p[1])||Math.Abs(p[0])>1e7||Math.Abs(p[1])>1e7))continue;
                    g.DrawLines(Pens.LightPink,orbit.pixel.Select(p=>new PointF((float)(2*p[0]),(float)(2*p[1]))).ToArray());
                    string points=string.Join(" ",orbit.pixel.Select(p=>SingleFrame.Value(p[0],4)+","+SingleFrame.Value(p[1],4)));
                    svg.Append("<polyline fill='none' stroke='lightpink' points='"+points+"'><title>"+Esc(orbit.name)+"</title></polyline>");
                }
                var boxes=new List<RectangleF>();
                foreach(var row in panel.Rows) {
                    string color=row.Asteroid?"#ffa5d8":row.kind=="target"?"#ffbf69":row.apass_v.HasValue?"#69dbcf":"#b7c1d6";
                    string id=row.Asteroid?"mpc-"+Esc(row.code):row.id;
                    string mag=row.apass_v.HasValue?"  APASS V "+Num(row.apass_v,2):row.gaia_g.HasValue?"  Gaia G "+Num(row.gaia_g,2):"  V~ "+Num(row.estimated_v,2);
                    string label=row.Asteroid?row.name:row.id+mag+"  S/N "+Num(row.snr,1);
                    float x=(float)row.x_px*2,y=(float)row.y_px*2;
                    var size=g.MeasureString(label,font);
                    var box=new RectangleF();float best=float.MaxValue;
                    foreach(int dy in new[]{-15,4,-32,23,44}) foreach(float dx in new[]{12f,-size.Width-12}) {
                        var trial=new RectangleF(Math.Max(0,Math.Min(marked.Width-size.Width,x+dx)),
                            Math.Max(0,Math.Min(marked.Height-size.Height,y+dy)),size.Width,size.Height);
                        float cost=Math.Abs(dy)*.2f;
                        foreach(var old in boxes) {var overlap=RectangleF.Intersect(old,trial);cost+=overlap.Width*overlap.Height;}
                        if(cost<best) {best=cost;box=trial;}
                    }
                    if(x>=0 && x<marked.Width && y>=0 && y<marked.Height) {
                        boxes.Add(box);
                        using(var pen=new Pen(ColorTranslator.FromHtml(color),2))
                        using(var brush=new SolidBrush(pen.Color)) {
                            if(row.Asteroid) {g.DrawLine(pen,x-11,y,x+11,y);g.DrawLine(pen,x,y-11,x,y+11);}
                            else g.DrawEllipse(pen,x-8,y-8,16,16);
                            g.FillRectangle(Brushes.Black,box);g.DrawString(label,font,brush,box.Location);
                        }
                        svg.AppendFormat(CultureInfo.InvariantCulture,
                            "<a href='#{0}'><title>{1}</title><circle cx='{2}' cy='{3}' r='6' fill='transparent' stroke='{4}'/><text x='{5}' y='{6}' fill='{4}'>{1}</text></a>",
                            id,Esc(label),Num(row.x_px,3),Num(row.y_px,3),color,Num(box.Left/2,2),Num((box.Top+size.Height*.8)/2,2));
                    }
                    table.Append("<tr id='"+id+"'><td>"+Esc(row.Asteroid?row.name:row.id)+"</td>");
                    foreach(string v in new[]{Num(row.x_px,2),Num(row.y_px,2),Num(row.ra_deg,7),Num(row.dec_deg,7),Num(row.apass_v,2),Num(row.estimated_v,2),Num(row.gaia_g,3),Num(row.snr,2),row.Asteroid?"轨道预测":row.quality})
                        table.Append("<td>"+Esc(v)+"</td>");
                    table.Append("</tr>");
                }
                marked.Save(Path.Combine(dir,"annotated.png"),ImageFormat.Png);
            }
            string target=panel.stars.Where(r=>r.kind=="target").Select(r=>r.id).FirstOrDefault()??"未唯一识别";
            string header="<!doctype html><html lang='zh-CN'><meta charset='utf-8'><title>OccultOUC · 单帧测光</title><style>body{max-width:1080px;margin:2rem auto;padding:0 18px;font:16px system-ui;color:#172937}svg{background:#182029;width:100%;max-height:70vh}svg text{font:8px sans-serif;paint-order:stroke;stroke:#17202a;stroke-width:1px}table{border-collapse:collapse}td,th{border-bottom:1px solid #ddd;text-align:right;padding:.35em}tr:target{background:#fff1b8}</style>";
            var html=new StringBuilder(header).Append("<h1>单帧测光</h1><p>").Append(Esc(panel.meta.mid_utc)).Append(" UTC · ").Append(panel.stars.Length)
                .Append(" 颗星 · ").Append(matches).Append(panel.stars.Any(m=>m.gaia_g.HasValue)?" 颗 Gaia EDR3 匹配 · RMS ":" 颗 APASS 匹配 · RMS ").Append(Num(rms,3)).Append("″</p><p>视场中心 J2000 ")
                .Append(Num(field[0],6)).Append("°，").Append(Num(field[1],6)).Append("°。目标 ").Append(Esc(target)).Append("。").Append(Esc(note)).Append("</p>")
                .Append("<button onclick=\"let e=document.getElementById('marks');e.style.display=e.style.display==='none'?'':'none'\">切换标注</button><svg viewBox='0 0 ")
                .Append(f.Width).Append(' ').Append(f.Height).Append("'><image href='field.png' width='").Append(f.Width).Append("' height='").Append(f.Height)
                .Append("'/><g id='marks'>").Append(svg).Append("</g></svg><h2>星体明细</h2><table><tr><th>对象</th><th>x</th><th>y</th><th>RA °</th><th>Dec °</th><th>APASS V</th><th>估计 V</th><th>Gaia G</th><th>S/N</th><th>质量</th></tr>")
                .Append(table).Append("</table><p>第一个像素为 (0,0)。").Append(gain.HasValue?"S/N 含源光子噪声。":"S/N 仅计背景噪声。")
                .Append("估计 V 使用 APASS 零点，未做色项修正。Gaia G 单独列出，不用 G 代替 V；Gaia 精简表坐标历元为 J2016.0，本地数据无自行，未作逐星历元传播。</p><h2>导出数据</h2>");
            foreach(string file in new[]{"annotated.png","apertures.csv","stars.csv","frames.csv","first-frame.wcs","result.json"})
                html.Append("<a href='"+file+"'>"+file+"</a> ");
            File.WriteAllText(Path.Combine(dir,"report.html"),html.Append("</html>").ToString(),new UTF8Encoding(false));
        }
    }
}
