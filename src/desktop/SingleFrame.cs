using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace OccultOUC
{
    internal static class SingleFrame
    {
        static readonly CultureInfo Inv=CultureInfo.InvariantCulture;
        static readonly string[] Flags={"OK","NO_SKY","SATURATED","TIMESTAMP_MASK","EDGE"};
        static double Median(IEnumerable<double> values)
        {
            var a=values.OrderBy(v=>v).ToArray();
            return a.Length==0 ? double.NaN : (a[(a.Length-1)/2]+a[a.Length/2])*.5;
        }
        internal static string Value(double x,int digits)
        {
            return double.IsInfinity(x)||double.IsNaN(x) ? "" : Math.Round(x,digits).ToString("G15",Inv);
        }
        internal static string Csv(params object[] cells)
        {
            return string.Join(",",cells.Select(c=>{
                string s=Convert.ToString(c,Inv)??"";
                return s.IndexOfAny(new[]{',','"','\n','\r'})<0?s:"\""+s.Replace("\"","\"\"")+"\"";
            }));
        }
        internal static string Input(Dictionary<string,object> q)
        {
            if((bool)q["live"] || q["reference_path"]!=null) return null;
            string src=(string)q["source"];
            if(File.Exists(src)) return src;
            if(!Directory.Exists(src)) return null;
            var files=Directory.EnumerateFiles(src).Where(f=>new[]{".fits",".fit",".fts"}.Contains(Path.GetExtension(f),StringComparer.OrdinalIgnoreCase)).Take(2).ToArray();
            return files.Length==1?files[0]:null;
        }
        internal static void WriteWcs(string path,PlateSolution s,double dx=0,double dy=0)
        {
            var crpix=s.Pixel(s.Ra,s.Dec);
            var cards=new Dictionary<string,object>{{"CTYPE1","RA---TAN"},{"CTYPE2","DEC--TAN"},{"CUNIT1","deg"},{"CUNIT2","deg"},
                {"RADESYS","ICRS"},{"CRVAL1",s.Ra},{"CRVAL2",s.Dec},{"CRPIX1",crpix[0]+1+dx},{"CRPIX2",crpix[1]+1+dy},
                {"CD1_1",s.Mat[0]/3600},{"CD1_2",s.Mat[2]/3600},{"CD2_1",s.Mat[1]/3600},{"CD2_2",s.Mat[3]/3600}};
            File.WriteAllLines(path,cards.Select(v=>v.Key.PadRight(8)+"= "+(v.Value is string ? "'"+v.Value+"'" : ((double)v.Value).ToString("G15",Inv))).Concat(new[]{"END"}),Encoding.ASCII);
        }
        public static string Run(string path,Dictionary<string,object> q,string data,Action<string> log,RunProgress progress = null, Action<LightPoint[]> chart = null)
        {
            progress = progress ?? new RunProgress(null);
            progress.Stage("正在读取单帧 FITS");
            progress.Explain("数据量不足，单帧只能取得一个时刻的亮度，至少需要两个时刻才能形成光变。");
            double radius=(double)q["r"]; double? gain=(double?)q["gain"], limit=(double?)q["max_exposure"];
            if(!(radius>=1.5 && radius<=15) || gain<=0 || limit<=0) throw new ArgumentException("孔径应在 1.5–15 px，增益和最长曝光须为正数");
            var f=FieldImage.Read(path);
            double ex=f.Number("EXPTIME");
            if(limit.HasValue && !(ex>0 && ex<=limit.Value)) throw new InvalidDataException("没有符合曝光筛选条件的科学帧");
            string utc=FieldImage.Utc(f.Midpoint),name=Path.GetFileName(path);
            log("正在检星并匹配本地 APASS / Gaia 星表…");
            progress.Stage("正在检星并匹配星表");
            double[] xy=f.Sources();
            var s=PlateSolution.Fit(f,xy,data,(double?)q["ra"],(double?)q["dec"],(double?)q["scale"],(string)q["q"],RegionalSearch.For(q));
            if(s.ScaleNote.Length>0) log(s.ScaleNote);
            int matches=s.Match.Count(i=>i>=0),target=-1;
            string method="unidentified",query=((string)q["q"]).Trim(),orbitNote="";
            var point=(double[])q["target_pixel"];
            progress.Stage("正在核对目标星历");
            bool skip=point!=null && query=="";
            string objectNote="";
            if(!skip) query=OrbitCatalog.ResolveTarget(data,f,s,query,out objectNote);
            if(objectNote.Length>0) log(objectNote);
            if(query=="*") query="";
            var fieldObjects=new List<FieldObject>();
            if(!skip && query!=null) {
                try { fieldObjects=OrbitCatalog.Find(data,f,s,query); }
                catch(InvalidDataException e) { orbitNote=e.Message; log(e.Message); }
            }
            var candidates=new List<int>();
            foreach(var body in fieldObjects) {
                var p=body.pixel[0];
                body.nearby=Enumerable.Range(0,xy.Length/2).Select(i=>new Nearby {star=i+1,
                    sep_arcsec=s.Scale*Math.Sqrt(Math.Pow(xy[2*i]-p[0],2)+Math.Pow(xy[2*i+1]-p[1],2))})
                    .OrderBy(row=>row.sep_arcsec).Take(3).ToArray();
                double tolerance=Math.Max(3,Math.Max(s.Scale*3,s.Rms*4));
                if(body.nearby[0].sep_arcsec<tolerance && body.nearby[1].sep_arcsec>Math.Max(tolerance,body.nearby[0].sep_arcsec+2))
                    candidates.Add(body.nearby[0].star-1);
            }
            if(point!=null) {
                if(point.Length!=2 || !(point[0]>=0 && point[1]>=0 && point[0]<f.Width && point[1]<f.Height))
                    throw new ArgumentException("目标须为参考图内的零起点像素坐标");
                int nearest=Enumerable.Range(0,xy.Length/2).OrderBy(i=>Math.Pow(xy[2*i]-point[0],2)+Math.Pow(xy[2*i+1]-point[1],2)).First();
                target=nearest;
                if(Math.Pow(xy[2*nearest]-point[0],2)+Math.Pow(xy[2*nearest+1]-point[1],2)>1) {
                    target=xy.Length/2;Array.Resize(ref xy,xy.Length+2);Array.Resize(ref s.Mag,target+1);s.Mag[target]=double.NaN;
                    if(s.GaiaG!=null){Array.Resize(ref s.GaiaG,target+1);s.GaiaG[target]=double.NaN;}
                    Array.Resize(ref s.Match,target+1);s.Match[target]=-1;
                }
                xy[2*target]=point[0];xy[2*target+1]=point[1];method="manual_pixel";
            } else if(candidates.Count==1) { target=candidates[0];method="trajectory"; }
            int n=xy.Length/2;
            progress.Stage("正在测量星点孔径通量");
            var measured=new Apertures(f,xy,radius,gain,0,0,false,RoiEvidence.Map(q));
            var flux=measured.Flux;var noise=measured.Error;var flags=measured.Flags;var snr=measured.Snr;
            if (target >= 0) {
                bool valid = flags[target] == 0;
                if (!valid) progress.Explain("本帧缺少目标通量：" + RunProgress.Failure(Flags[flags[target]]));
                if (chart != null) chart(new[] { new LightPoint {
                    File=path,Quality=Flags[flags[target]],X=xy[target*2],Y=xy[target*2+1],Radius=radius,
                    Mid = f.Midpoint, Seconds = ex, Raw = valid ? flux[target] : double.NaN,
                    Noise = valid ? noise[target] : double.NaN, Relative = double.NaN
                }});
            }
            var zp=Enumerable.Range(0,n).Where(i=>flags[i]==0 && snr[i]>=7 && !double.IsNaN(s.Mag[i]) && flux[i]>0)
                .Select(i=>s.Mag[i]+2.5*Math.Log10(flux[i])).ToArray();
            double zero=double.NaN;
            if(zp.Length>=3) {
                double med=Median(zp),cut=Math.Max(.15,3*1.4826*Median(zp.Select(v=>Math.Abs(v-med))));
                var good=zp.Where(v=>Math.Abs(v-med)<cut).ToArray();if(good.Length>=3) zero=Median(good);
            }
            var panel=new SkyPanel {name="单帧",meta=new FrameMeta {shape=new[]{f.Height,f.Width},mid_utc=utc},
                stars=new Measurement[n],asteroids=fieldObjects.Select(o=>new Measurement {name=o.name,code=o.code,
                    ra_deg=o.world[0][0],dec_deg=o.world[0][1],x_px=o.pixel[0][0],y_px=o.pixel[0][1],epoch_utc=utc}).ToArray()};
            string dest=Path.GetFullPath((string)q["dest"]);
            progress.Stage("正在保存单帧测光结果");
            string final=Path.Combine(dest,"Occult_"+DateTime.Now.ToString("yyyyMMdd_HHmmss_ffffff",Inv)+"_"+Guid.NewGuid().ToString("N").Substring(0,6));
            string temp=final+".partial";
            Directory.CreateDirectory(temp);
            using(var stars=new StreamWriter(Path.Combine(temp,"stars.csv"),false,new UTF8Encoding(true)))
            using(var apertures=new StreamWriter(Path.Combine(temp,"apertures.csv"),false,new UTF8Encoding(true))) {
                stars.WriteLine("id,x,y,ra,dec,apass_V,estimated_V,SNR,flag,match,gaia_G");
                apertures.WriteLine("file,mid_UTC,star,x_px,y_px,net_ADU,noise_ADU,SNR,quality,"+RoiEvidence.HotColumns);
                for(int i=0;i<n;++i) {
                    double x=xy[2*i],y=xy[2*i+1];double[] sky=s.World(x,y);
                    double estimated=flux[i]>0 && flags[i]==0 && snr[i]>=3?zero-2.5*Math.Log10(flux[i]):double.NaN;
                    stars.WriteLine(Csv(i+1,Value(x,2),Value(y,2),Value(sky[0],7),Value(sky[1],7),Value(s.Mag[i],2),
                        Value(estimated,2),flags[i]==0?Value(snr[i],2):"",Flags[flags[i]],s.Match[i]>=0,Value(s.GaiaG==null?double.NaN:s.GaiaG[i],3)));
                    apertures.WriteLine(Csv(name,utc,i+1,Value(x,2),Value(y,2),Value(flux[i],2),Value(noise[i],2),Value(snr[i],2),Flags[flags[i]])+","+RoiEvidence.HotCsv(measured.Diagnostics,i));
                    panel.stars[i]=new Measurement {id="S"+(i+1).ToString("D3"),kind=i==target?"target":"star",x_px=x,y_px=y,quality=Flags[flags[i]],
                        flux_adu=flux[i],noise_adu=noise[i],snr=flags[i]==0 && !double.IsNaN(snr[i])?(double?)snr[i]:null,ra_deg=sky[0],dec_deg=sky[1],
                        estimated_v=double.IsNaN(estimated)?(double?)null:estimated,apass_v=double.IsNaN(s.Mag[i])?(double?)null:s.Mag[i],gaia_g=s.GaiaG==null?null:Products.Number(s.GaiaG[i])};
                }
            }
            if(target>=0)File.WriteAllLines(Path.Combine(temp,"lightcurve.csv"),new[]{
                "file,mid_UTC,exposure_s,target_ADU,target_noise_ADU,quality"+Exposure.InspectionColumns,
                Csv(name,utc,ex,flags[target]==0?Products.Number(flux[target]):null,flags[target]==0?Products.Number(noise[target]):null,
                    Flags[flags[target]],xy[target*2],xy[target*2+1],radius)},Products.CsvEncoding);
            File.WriteAllLines(Path.Combine(temp,"frames.csv"),new[]{
                "file,mid_UTC,time_source,gps_sequence,exposure_s,dx_px,dy_px,tracking_OK,registration,registration_score",
                Csv(name,utc,f.Clock,f.Card("GPS_SEQ"),f.Card("EXPTIME"),0,0,true,"REFERENCE_GRID","")},new UTF8Encoding(true));
            WriteWcs(Path.Combine(temp,"first-frame.wcs"),s);
            object zeroPoint=double.IsNaN(zero)?(object)"":Math.Round(zero,3);
            var field=s.World(s.Cx,s.Cy);
            var info=new {source=q["source"],frames=1,curve_status=progress.Curve,start=utc,end=utc,nstack=1,photometry_backend="C++",hot_pixels=RoiEvidence.Settings(q),reference_file=path,
                reference_external=false,photometry_frame=path,max_exposure_s=limit,excluded_long_exposures=0,excluded_unknown_exposures=0,
                target_method=method,target_pixel=point,shape=new[]{f.Height,f.Width},field=field,rms=s.Rms,scale=s.Scale,matches=matches,stars=n,
                target=target<0?(int?)null:target+1,objects=fieldObjects,query=query,trajectory_utc=new[]{utc},comparisons=new int[0],@event=(object)null,
                catalog=s.CatalogName,catalog_epoch=s.GaiaG==null?(double?)null:2016.0,pointing_source=s.SeedOrigin,scale_searched=s.InferredScale,
                header_scale_arcsec_px=s.HeaderScaleHint,scale_note=s.ScaleNote,
                fits_object=f.Card("OBJECT"),object_note=objectNote,
                pattern_search_radius_deg=s.PatternVerified?(double?)s.SearchRadius:null,
                solution=new {origin=new[]{s.Ra,s.Dec},reference_pixel_zero_based=new[]{s.Cx,s.Cy},
                    pixel_to_tangent_arcsec=new[]{s.Mat.Take(2).ToArray(),s.Mat.Skip(2).Take(2).ToArray(),s.Mat.Skip(4).ToArray()}},
                observer_mode=(f.Cards.ContainsKey("GPS_LAT") || f.Cards.ContainsKey("OBSLAT")) && (f.Cards.ContainsKey("GPS_LONG") || f.Cards.ContainsKey("OBSLONG"))?"topocentric":"geocentric",
                gain=gain,aperture_px=radius,zero_point=zeroPoint,time_sources=new[]{f.Clock},failed_tracking=0,gaps=0,orbit_note=orbitNote};
            File.WriteAllText(Path.Combine(temp,"result.json"),new JavaScriptSerializer {MaxJsonLength=int.MaxValue}.Serialize(info),new UTF8Encoding(false));
            if((bool)q["make_report"]) SingleReport.Save(temp,f,panel,field,s.Rms,matches,(objectNote+" "+orbitNote+" "+s.ScaleNote).Trim(),gain);
            Directory.Move(temp,final);
            log(string.Format(Inv,"完成单帧测光：{0} 颗星，{1} 颗 {3} 匹配，RMS {2:F3}″。",n,matches,s.Rms,s.CatalogName));
            return final;
        }
    }
}
