using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace OccultOUC
{
    internal sealed class PlateSolution
    {
        public const double Rad=Math.PI/180, Arc=3600/Rad;
        public double Ra,Dec,Cx,Cy,Rms,Scale;
        public readonly double[] Mat = new double[6];
        public double[] Mag;
        public double[] GaiaG;
        public string CatalogName = "APASS";
        internal static bool HasGaia(string data) { return File.Exists(Path.Combine(data,"gaia","manifest.json")); }
        public int[] Match;
        public string SeedOrigin;
        public bool InferredScale, PatternVerified, GuidedVerified;
        public double SearchRadius;
        public double? HeaderScaleHint;
        public string ScaleNote {get {return HeaderScaleHint.HasValue && Math.Abs(Scale/HeaderScaleHint.Value-1)>.09
            ?string.Format(FieldImage.Inv,"帧头估算角尺度 {0:0.000}″/像素与星形不符；重新匹配得到 {1:0.000}″/像素（{2} 颗 {3} 星）。",HeaderScaleHint.Value,Scale,Match.Count(i=>i>=0),CatalogName):"";}}
        bool seedConfirmed;

        public static double[] Sky(double x, double y, double ra, double dec)
        {
            x/=Arc;y/=Arc;
            double d=dec*Rad,den=Math.Cos(d)-y*Math.Sin(d);
            return new[]{(ra+Math.Atan2(x,den)/Rad+360)%360, Math.Atan2(Math.Sin(d)+y*Math.Cos(d),Math.Sqrt(x*x+den*den))/Rad};
        }
        static double[] Tangent(double ra, double dec, double originRa, double originDec)
        {
            double r=(ra-originRa)*Rad,d=dec*Rad,b=originDec*Rad;
            double den=Math.Sin(d)*Math.Sin(b)+Math.Cos(d)*Math.Cos(b)*Math.Cos(r);
            return new[]{Arc*Math.Cos(d)*Math.Sin(r)/den,Arc*(Math.Sin(d)*Math.Cos(b)-Math.Cos(d)*Math.Sin(b)*Math.Cos(r))/den};
        }
        public double[] World(double x,double y)
        {
            return Sky((x-Cx)*Mat[0]+(y-Cy)*Mat[2]+Mat[4],(x-Cx)*Mat[1]+(y-Cy)*Mat[3]+Mat[5],Ra,Dec);
        }
        public double[] Pixel(double ra,double dec)
        {
            double[] pos=Tangent(ra,dec,Ra,Dec);
            double x=pos[0]-Mat[4],y=pos[1]-Mat[5],det=Mat[0]*Mat[3]-Mat[1]*Mat[2];
            return new[]{Cx+(x*Mat[3]-y*Mat[2])/det,Cy+(y*Mat[0]-x*Mat[1])/det};
        }
        static double Angle(string text,bool hours)
        {
            var fields=Regex.Split(text.Trim(),"[: hmsd]+").Where(v=>v.Length>0).ToArray();
            if(fields.Length==0) throw new InvalidDataException("请提供大致 J2000 指向");
            double value=0;
            for(int i=0;i<fields.Length;i++) value+=Math.Abs(double.Parse(fields[i],FieldImage.Inv))/Math.Pow(60,i);
            return value*(text.TrimStart().StartsWith("-")?-1:1)*(hours && fields.Length>1?15:1);
        }
        internal static double[] Catalog(string data,double ra,double dec,double radius,bool spherical=false,bool gaia=false)
        {
            if(gaia) {
                data=Path.Combine(data,"gaia");
                var meta=new System.Web.Script.Serialization.JavaScriptSerializer().Deserialize<Dictionary<string,object>>(File.ReadAllText(Path.Combine(data,"manifest.json")));
                object encoding;
                if(!meta.TryGetValue("encoding",out encoding) || !Equals(encoding,"soa_delta_x_v1"))throw new InvalidDataException("不支持的 Gaia 星表编码，请使用配套数据包");
            }
            var rows=new List<double>();
            using(var idx=new BinaryReader(File.OpenRead(Path.Combine(data,"sky-index.npy"))))
            using(var db=new BinaryReader(File.OpenRead(Path.Combine(data,"sky.bin")))) {
                if(!idx.ReadBytes(6).SequenceEqual(new byte[]{147,78,85,77,80,89})) throw new InvalidDataException("APASS 索引头损坏");
                byte major=idx.ReadByte(); idx.ReadByte();
                int size=major==1?idx.ReadUInt16():idx.ReadInt32();
                if(size<=0 || size>65536) throw new InvalidDataException("无效的 APASS 索引头");
                string header=Encoding.ASCII.GetString(idx.ReadBytes(size));
                if(!header.Contains("'<u4'") || !header.Contains("(180, 360, 3)") || !header.Contains("False"))
                    throw new InvalidDataException("不支持的 APASS 索引格式");
                long start=idx.BaseStream.Position;
                double rr=Math.Abs(dec)+radius>=90 ? 180 : Math.Min(180,radius/Math.Max(.0001,Math.Cos(Rad*(Math.Abs(dec)+radius))));
                var columns=new SortedSet<int>();
                double edge=Math.Pow(Math.Sin(.5*Rad*radius),2),cosDec=Math.Cos(dec*Rad);
                for(int r=(int)Math.Floor(ra-rr);r<=(int)Math.Floor(ra+rr);r++) columns.Add((r%360+360)%360);
                for(int d=Math.Max(-90,(int)Math.Floor(dec-radius));d<=Math.Min(89,(int)Math.Floor(dec+radius));d++)
                foreach(int r in columns) {
                    idx.BaseStream.Position=start+12*((d+90)*360+r);
                    uint pos=idx.ReadUInt32();int bytes=checked((int)idx.ReadUInt32()),count=checked((int)idx.ReadUInt32());
                    if(bytes==0) continue;
                    db.BaseStream.Position=pos;
                    byte[] block=db.ReadBytes(bytes);
                    if(bytes<6 || block.Length!=bytes || (block[0]&15)!=8 || ((block[0]*256+block[1])%31)!=0)
                        throw new InvalidDataException("APASS 星区数据损坏");
                    // Framework DeflateStream expects the raw DEFLATE payload inside each zlib member.
                    using(var raw=new MemoryStream(block,2,bytes-6))
                    using(var inflate=new DeflateStream(raw,CompressionMode.Decompress))
                    using(var reader=new BinaryReader(inflate)) {
                        uint a=1,b=0;
                        byte[] pixels=reader.ReadBytes(checked(count*6));
                        if(pixels.Length!=count*6 || reader.BaseStream.ReadByte()!=-1) throw new InvalidDataException("APASS 星区长度错误");
                        foreach(byte value in pixels) {a=(a+value)%65521;b=(b+a)%65521;}
                        uint checksum=((uint)block[bytes-4]<<24)|((uint)block[bytes-3]<<16)|((uint)block[bytes-2]<<8)|block[bytes-1];
                        if((b<<16|a)!=checksum) throw new InvalidDataException("APASS 星区校验失败");
                        if(gaia) {
                            var unpacked=new byte[pixels.Length];int x=0;
                            for(int j=0;j<count;j++) {
                                x=(x+pixels[j]+256*pixels[count+j])&65535;
                                unpacked[6*j]=(byte)x;unpacked[6*j+1]=(byte)(x>>8);
                                for(int c=2;c<6;c++)unpacked[6*j+c]=pixels[c*count+j];
                            }
                            pixels=unpacked;
                        }
                        for(int i=0;i<pixels.Length;i+=6) {
                            double longitude=r+BitConverter.ToUInt16(pixels,i)/65535.0,latitude=d+BitConverter.ToUInt16(pixels,i+2)/65535.0;
                            double dx=((longitude-ra+540)%360-180)*Math.Cos(dec*Rad),dy=latitude-dec;
                            if(spherical) {
                                double halfLon=Math.Sin(.5*(longitude-ra)*Rad),halfLat=Math.Sin(.5*dy*Rad);
                                if(halfLat*halfLat+cosDec*Math.Cos(latitude*Rad)*halfLon*halfLon>edge) continue;
                            } else if(dx*dx+dy*dy>=radius*radius) continue;
                            int v=BitConverter.ToUInt16(pixels,i+4);
                            rows.Add(longitude);rows.Add(latitude);rows.Add(v==65535?double.NaN:gaia?v/1000.0-5:v/100.0);
                        }
                    }
                }
            }
            return rows.ToArray();
        }
        internal static double HeaderScale(FieldImage image)
        {
            if(image.HasSkyWcs && image.Cards.ContainsKey("CD1_1") && image.Cards.ContainsKey("CD2_2")) {
                double det=image.Number("CD1_1")*image.Number("CD2_2")-image.Number("CD1_2",0)*image.Number("CD2_1",0);
                double wcs=3600*Math.Sqrt(Math.Abs(det));
                if(wcs>0 && Stats.Finite(wcs)) return wcs;
            }
            double optical=206.264806*image.Number("XPIXSZ")/image.Number("FOCALLEN");
            if(optical>0 && Stats.Finite(optical)) return optical;
            return image.Cards.ContainsKey("CD1_1")
                ? 3600*Math.Sqrt(Math.Pow(image.Number("CD1_1"),2)+Math.Pow(image.Number("CD2_1",0),2))
                : 3600*Math.Abs(image.Number("CDELT1"));
        }

        public static PlateSolution Fit(FieldImage image,double[] xy,string data,double? ra,double? dec,double? scale,string query=null,RegionalSearch region=null,bool allowWide=true)
        {
            if(xy.Length<10) throw new PlateEvidenceException("可用星点不足 5 颗");
            var s=new PlateSolution { Cx=(image.Width-1)/2.0, Cy=(image.Height-1)/2.0 };
            bool usedOrbit=false;
            string target=RegionalSearch.Target(image,query);
            region=region??new RegionalSearch();
            double pix=scale ?? HeaderScale(image);
            bool telescope=image.Card("RA",image.Card("OBJCTRA")).Trim().Length>0 && image.Card("DEC",image.Card("OBJCTDEC")).Trim().Length>0;
            // Another exposure's WCS constrains the local catalog and scale. Fit the
            // reference pixels independently; never copy another frame's transformation.
            var hintFrame=image.SequenceWcs;
            bool triedFrame=false;
            if(!ra.HasValue && !image.HasSkyWcs && hintFrame!=null) {
                s.Ra=hintFrame.Number("CRVAL1");s.Dec=hintFrame.Number("CRVAL2");
                double guess=scale??HeaderScale(hintFrame);
                if(!(guess>0 && Stats.Finite(guess))) guess=pix;
                if(guess>0 && Stats.Finite(guess)) {
                    triedFrame=true;
                    if(TryScale(image,xy,data,s,guess,hintFrame) && (s.seedConfirmed || s.Match.Count(i=>i>=0)>5)) {
                        s.SeedOrigin="SEQUENCE_FRAME_WCS";return s;
                    }
                    var borrowed=telescope?null:region.Search(image,xy,data,s.Ra,s.Dec,guess,"SEQUENCE_FRAME_WCS",false);
                    if(borrowed!=null) return borrowed;
                }
            }
            if(ra.HasValue && dec.HasValue) {s.Ra=ra.Value;s.Dec=dec.Value;s.SeedOrigin="MANUAL_J2000";}
            else if(image.Card("CTYPE1").Contains("RA") && image.Cards.ContainsKey("CRVAL1") && image.Cards.ContainsKey("CRVAL2")) {
                s.Ra=image.Number("CRVAL1");s.Dec=image.Number("CRVAL2");s.SeedOrigin="FITS_WCS";
            } else if(telescope) {
                s.Ra=Angle(image.Card("RA",image.Card("OBJCTRA")),true);s.Dec=Angle(image.Card("DEC",image.Card("OBJCTDEC")),false);
                s.SeedOrigin="TELESCOPE_POINTING";
                double epoch=image.Number("EQUINOX",2000);
                if(Math.Abs(epoch-2000)>.01) Kernels.pointing_j2000(epoch,ref s.Ra,ref s.Dec);
            } else {
                if(target.Length==0) {
                        if(triedFrame) throw new PlateEvidenceException("同序列 WCS 提供了搜索范围，参考图中尚无足够的独立匹配星");
                        throw new InvalidDataException("FITS 缺少星场指向，请填写小行星编号或大致 J2000 赤经、赤纬");
                }
                var hint=region.Orbit(data,image,target);
                s.Ra=hint[0];s.Dec=hint[1];
                s.SeedOrigin="MPCORB_EPHEMERIS";
                usedOrbit=true;
            }
            bool known=pix>0 && Stats.Finite(pix);
            if(scale.HasValue && !known) throw new InvalidDataException("请填写有效的像元角尺度");
            if(known && TryScale(image,xy,data,s,pix) &&
                (s.seedConfirmed || s.Match.Count(id=>id>=0)>5)) return s;
            bool opticalHint=!scale.HasValue && !image.HasSkyWcs && image.SequenceWcs==null;
            var found=region.Search(image,xy,data,s.Ra,s.Dec,pix,s.SeedOrigin,usedOrbit && allowWide,opticalHint);
            if(found!=null) return found;
            if(target.Length>0 && !usedOrbit && allowWide) {
                // A stale header may describe the previous pointing. A failed first
                // guess must not mask the ephemeris of the requested asteroid.
                try {
                    var prediction=region.Orbit(data,image,target);
                    s.Ra=prediction[0];s.Dec=prediction[1];s.SeedOrigin="MPCORB_EPHEMERIS";
                } catch(InvalidDataException) { if(!ra.HasValue && !telescope && !image.HasSkyWcs) throw; }
            }
            // A prior WCS is verified through the ordinary fit above. Scale-free
            // or sparse identifications are independently tested as patterns.
            if(!usedOrbit && allowWide && target.Length>0) {
                found=region.Search(image,xy,data,s.Ra,s.Dec,pix,s.SeedOrigin,true,opticalHint);
                if(found!=null) return found;
            }
            throw new PlateEvidenceException("未获得唯一可靠的星图匹配，可继续补叠或提供参考帧");
        }

        static double Sip(double[,] coefficients,double x,double y)
        {
            if(coefficients==null) return 0;
            int order=coefficients.GetLength(0)-1;
            double result=0;
            for(int i=order;i>=0;i--) {
                double row=0;
                for(int j=order-i;j>=0;j--) row=row*y+coefficients[i,j];
                result=result*x+row;
            }
            return result;
        }
        static double[,] SipTerms(FieldImage f,string name)
        {
            int order=(int)f.Number(name+"_ORDER",0);
            if(!f.Card("CTYPE1").EndsWith("-SIP",StringComparison.Ordinal) || order<2 || order>9) return null;
            var terms=new double[order+1,order+1];
            for(int i=0;i<=order;i++) for(int j=0;j<=order-i;j++) terms[i,j]=f.Number(name+"_"+i+"_"+j,0);
            return terms;
        }
        static bool TryScale(FieldImage image,double[] xy,string data,PlateSolution s,double pix,FieldImage wcs=null)
        {
            return TryScaleCatalog(image,xy,data,s,pix,wcs,false) || (HasGaia(data) && TryScaleCatalog(image,xy,data,s,pix,wcs,true));
        }
        static bool TryScaleCatalog(FieldImage image,double[] xy,string data,PlateSolution s,double pix,FieldImage wcs,bool gaia)
        {
            double radius=Math.Max(.18,1.5*Math.Sqrt((double)image.Width*image.Width+(double)image.Height*image.Height)*pix/3600);
            if(radius>8) return false;
            double[] catalog=Catalog(data,s.Ra,s.Dec,radius,false,gaia),seed=null;
            bool borrowed=wcs!=null;
            wcs=wcs??image;
            if(wcs.HasSkyWcs && wcs.Card("CTYPE1").Contains("TAN") && new[]{"CRPIX1","CRPIX2","CD1_1","CD2_2"}.All(wcs.Cards.ContainsKey)) {
                seed=new double[xy.Length];
                var a=SipTerms(wcs,"A");var b=SipTerms(wcs,"B");
                double cx=wcs.Number("CRPIX1"),cy=wcs.Number("CRPIX2"),ra0=wcs.Number("CRVAL1"),dec0=wcs.Number("CRVAL2");
                double m11=3600*wcs.Number("CD1_1"),m12=3600*wcs.Number("CD1_2",0),m21=3600*wcs.Number("CD2_1",0),m22=3600*wcs.Number("CD2_2");
                for(int i=0;i<xy.Length;i+=2) {
                    double x=xy[i]+1-cx,y=xy[i+1]-cy;
                    double u=x+Sip(a,x,y),v=y+Sip(b,x,y);
                    var world=Sky(m11*u+m12*v,m21*u+m22*v,ra0,dec0);
                    Tangent(world[0],world[1],s.Ra,s.Dec).CopyTo(seed,i);
                }
            }
            s.Match=new int[xy.Length/2];
            if(catalog.Length<15) return false;
            if(seed!=null) {
                int guided=Kernels.refine_frame_wcs(xy,s.Match.Length,catalog,catalog.Length/3,image.Width,image.Height,
                    s.Ra,s.Dec,pix,seed,s.Mat,s.Match,out s.Rms);
                if(guided<0) throw new InvalidDataException("WCS 引导匹配内核执行失败");
                if(guided==0) {
                    s.seedConfirmed=s.GuidedVerified=true;
                    SetCatalogMatches(s,catalog,gaia);
                    return true;
                }
                // The borrowed frame provides a specific geometric hypothesis.
                // The ordinary pointing fallback below Fit's borrowed-WCS branch
                // already handles a stale hint without a second blind pair search.
                if(borrowed) return false;
            }
            int status=Kernels.solve_plate(xy,s.Match.Length,catalog,catalog.Length/3,image.Width,image.Height,
                s.Ra,s.Dec,pix,seed,s.Mat,s.Match,out s.Rms);
            if(status>0) return false;
            if(status<0) throw new InvalidDataException("星图匹配内核执行失败");
            SetCatalogMatches(s,catalog,gaia);
            s.seedConfirmed=seed!=null && Enumerable.Range(0,s.Match.Length).Count(i=>{
                if(s.Match[i]<0) return false;
                int j=3*s.Match[i];
                var p=Tangent(catalog[j],catalog[j+1],s.Ra,s.Dec);
                return Stats.Dist(p[0]-seed[2*i],p[1]-seed[2*i+1])<Math.Max(1.65,2.2*pix);
            })>=5;
            return true;
        }
        internal static void SetCatalogMatches(PlateSolution s,double[] catalog,bool gaia=false)
        {
            s.Mag=s.Match.Select(i=>i<0?double.NaN:catalog[3*i+2]).ToArray();
            s.CatalogName=gaia?"GAIA_EDR3":"APASS";
            s.GaiaG=gaia?s.Mag:null;
            if(gaia)s.Mag=Enumerable.Repeat(double.NaN,s.Match.Length).ToArray();
            s.Scale=Math.Sqrt(Math.Abs(s.Mat[0]*s.Mat[3]-s.Mat[1]*s.Mat[2]));
        }
    }
}
