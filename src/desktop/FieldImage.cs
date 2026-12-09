using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace OccultOUC
{
    internal static partial class Kernels
    {
        const string Astro = "OccultAstro.dll", Photo = "OccultPhotometry.dll";
        static readonly object Sync=new object();
        static string loadedRoot;
        internal static void Load(string root)
        {
            lock(Sync) {
                root=Path.GetDirectoryName(Path.GetFullPath(Path.Combine(root,"OccultOUC.exe")));
                if(loadedRoot!=null) {
                    if(!string.Equals(loadedRoot,root,StringComparison.OrdinalIgnoreCase))
                        throw new IOException("当前进程已使用另一发行目录，请重新启动程序后切换版本。");
                    return;
                }
                NativeRuntime.Verify(root,typeof(Kernels).Assembly,true);
                loadedRoot=root;
            }
        }
        [DllImport(Astro)] internal static extern int detect_sources(float[] pixels, int bits, int w, int h, out IntPtr rows, out int count);
        [DllImport(Astro)] internal static extern void free_sources(IntPtr rows);
        [DllImport(Astro)] internal static extern int detect_faint_sources(float[] pixels, int w, int h, out IntPtr rows, out int count);
        [DllImport(Astro)] internal static extern void pointing_j2000(double equinox, ref double ra, ref double dec);
        [DllImport(Astro)] internal static extern int solve_plate(double[] xy, int n, double[] catalog, int m, int w, int h,
            double ra, double dec, double scale, double[] seed, [Out] double[] matrix, [Out] int[] ids, out double rms);
        [DllImport(Astro)] internal static extern int refine_frame_wcs(double[] xy,int n,double[] catalog,int m,int w,int h,
            double ra,double dec,double scale,double[] seed,[Out] double[] matrix,[Out] int[] ids,out double rms);
        [DllImport(Astro)] internal static extern int solve_region(double[] xy,int n,double[] catalog,int m,int w,int h,
            double ra,double dec,double radius,double lo,double hi,[Out] double[] center,[Out] double[] matrix,[Out] int[] ids,out double rms);
        [DllImport(Astro)] internal static extern int observer_position(double unix, double lat, double lon, double alt, out double tt, [Out] double[] pos);
        [DllImport(Astro)] internal static extern int perturbed_positions(double epoch, double[] initial, double[] tt, double[] observer,
            double[] light, int n, [Out] double[] relative, [Out] double[] sun);
        [DllImport(Photo)] internal static extern int orbit_states(byte[] records, UIntPtr n, double[] tt, UIntPtr nt,
            [Out] double[] position, [Out] double[] velocity);
        [DllImport(Photo)] internal static extern int field_candidates(byte[] records, int n, double tt, double[] observer,
            double ra, double dec, double radius, [Out] int[] indices);
        [DllImport(Photo)] internal static extern int read_fits_roi(Microsoft.Win32.SafeHandles.SafeFileHandle file,long offset,int bits,int w,int h,
            int x,int y,float scale,float zero,[Out] float[] pixels);
        [DllImport(Photo)] internal static extern int read_fits_pixels(Microsoft.Win32.SafeHandles.SafeFileHandle file,
            long offset, int bitpix, UIntPtr count, float scale, float zero, [Out] float[] pixels);
        [DllImport(Photo)] internal static extern int measure_apertures(float[] pixels, int w, int h, double[] xy, UIntPtr n,
            double r, double gain, double saturation, int overlay, [Out] double[] flux, [Out] double[] noise, [Out] byte[] flags);
    }

    internal sealed partial class FieldImage
    {
        public readonly Dictionary<string,string> Cards = new Dictionary<string,string>();
        public int Width, Height;
        public bool Complete;
        public SerFrame SerFrame;
        public float[] Pixels;
        public double Midpoint;
        public string Clock, FileName;
        public FieldImage SequenceWcs;
        public bool HasSkyWcs
        {
            get { return Card("CTYPE1").Contains("RA") && Card("CTYPE2").Contains("DEC") &&
                Stats.Finite(Number("CRVAL1")) && Math.Abs(Number("CRVAL2"))<=90; }
        }
        public void UseSequenceWcs(FieldImage header,double dx=0,double dy=0)
        {
            if (SequenceWcs == null && !HasSkyWcs && header != null && header.HasSkyWcs &&
                ReferenceRecovery.SameObservation(this,header)) {
                SequenceWcs=header.WithPixels(null);
                // Registration samples the raw frame at (grid X + dx, grid Y + dy).
                if(dx!=0 && SequenceWcs.Cards.ContainsKey("CRPIX1"))
                    SequenceWcs.Cards["CRPIX1"]=(SequenceWcs.Number("CRPIX1")-dx).ToString("R",Inv);
                if(dy!=0 && SequenceWcs.Cards.ContainsKey("CRPIX2"))
                    SequenceWcs.Cards["CRPIX2"]=(SequenceWcs.Number("CRPIX2")-dy).ToString("R",Inv);
            }
        }
        internal static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        internal static readonly DateTime Epoch = new DateTime(1970,1,1,0,0,0,DateTimeKind.Utc);
        public string Card(string key, string missing = "") { string v; return Cards.TryGetValue(key,out v) ? v : missing; }
        public double Number(string key, double missing = double.NaN)
        {
            double v;
            return double.TryParse(Card(key).Replace('D','E'),NumberStyles.Float,Inv,out v) ? v : missing;
        }
        internal static double Unix(string value)
        {
            // FITS timestamps can carry more than six fractional digits. Truncate
            // to the established microsecond clock before ordering and reporting.
            int dot=value.IndexOf('.');
            if(dot>=0){int end=dot+1;while(end<value.Length && char.IsDigit(value[end]))end++;
                if(end-dot>7)value=value.Remove(dot+7,end-dot-7);}
            long ticks=DateTimeOffset.Parse(value,Inv,DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal).UtcDateTime.Ticks-Epoch.Ticks;
            return (ticks/10)/1e6;
        }
        public static string Utc(double seconds)
        {
            long whole=checked((long)Math.Floor(seconds));
            return Epoch.AddTicks(checked(whole*10000000+(long)Math.Round((seconds-whole)*1e6)*10)).ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'",Inv);
        }
        void ReadHeader(BinaryReader reader)
        {
            for (;;) {
                byte[] block=reader.ReadBytes(2880);
                if (block.Length!=2880) throw new InvalidDataException("FITS 头损坏");
                string cards=Encoding.ASCII.GetString(block);
                for(int i=0;i<2880;i+=80) {
                    string key=cards.Substring(i,8).Trim();
                    if (key=="END") return;
                    if (cards[i+8]!='=' || cards[i+9]!=' ') continue;
                    string field=cards.Substring(i+10,70).TrimStart();
                    if (field.StartsWith("'")) {
                        var text=new StringBuilder();
                        for(int j=1;j<field.Length;j++) {
                            if (field[j]=='\'' && (j+1>=field.Length || field[j+1]!='\'')) {
                                if (key=="DATE-AVG" || key=="DATE-OBS" || key=="DATE-OB2") {
                                    string tail=field.Substring(j+1).TrimStart();
                                    if (tail.StartsWith("/") && tail.Substring(1).TrimStart().StartsWith("GPS:",StringComparison.OrdinalIgnoreCase))
                                        GpsDateCards.Add(key);
                                }
                                break;
                            }
                            text.Append(field[j]); if (field[j]=='\'') ++j;
                        }
                        Cards[key]=text.ToString().Trim();
                    }
                    else Cards[key]=field.Split('/')[0].Trim();
                }
            }
        }
        public FieldImage WithPixels(float[] pixels)
        {
            var f=new FieldImage { Width=Width, Height=Height, Midpoint=Midpoint, Clock=Clock, Pixels=pixels, SequenceWcs=SequenceWcs, FileName=FileName };
            foreach(var kv in Cards) f.Cards[kv.Key]=kv.Value;
            return f;
        }
        internal static void ReadRoi(LightPoint p,float[] pixels) {
            if(pixels.Length!=2500||!p.HasCenter)throw new InvalidDataException("该帧没有可靠测光中心");
            if (p.SerFrame != null) { SerVideo.Roi(p,pixels); return; }
            using(var file=new FileStream(p.File,FileMode.Open,FileAccess.Read,FileShare.Read))
            using(var reader=new BinaryReader(file)){
                var f=new FieldImage();f.ReadHeader(reader);f.ReadTime();
                double exposure=f.Number("EXPTIME");
                if(!Stats.Finite(f.Midpoint)||!Stats.Finite(p.Mid)||!(exposure>0)||Math.Abs(f.Midpoint-p.Mid)>1.1e-6||Math.Abs(exposure-p.Seconds)>1e-7)
                    throw new InvalidDataException("原图曝光时刻或时长已改变");
                if(f.Number("NAXIS")!=2)throw new InvalidDataException("需要二维单色 FITS");
                int w=checked((int)f.Number("NAXIS1")),h=checked((int)f.Number("NAXIS2"));
                if(p.X<0||p.X>=w||p.Y<0||p.Y>=h)throw new InvalidDataException("测光中心位于原图外");
                long offset=file.Position;
                double bits=f.Number("BITPIX");if(!new[]{8.0,16,32,64,-32,-64}.Contains(bits)||
                    w!=f.Number("NAXIS1")||h!=f.Number("NAXIS2"))throw new InvalidDataException("FITS 格式或尺寸无效");
                float scale=f.Cards.ContainsKey("BSCALE")?(float)f.Number("BSCALE"):1;
                float zero=f.Cards.ContainsKey("BZERO")?(float)f.Number("BZERO"):0;
                int code=Kernels.read_fits_roi(file.SafeFileHandle,offset,(int)bits,w,h,p.Left,p.Top,scale,zero,pixels);
                if(code<0)throw new InvalidDataException("原图像素不完整或 FITS 格式不受支持");
            }
        }
        public static FieldImage Read(string path,bool headerOnly=false,float[] buffer=null,bool allowIncomplete=false,bool requireBuffer=false)
        {
            var f=new FieldImage {FileName=Path.GetFileName(path)};
            using (var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read))
            using (var reader=new BinaryReader(file)) {
                f.ReadHeader(reader);
                f.ReadTime();
                int bits=(int)f.Number("BITPIX");
                if (f.Number("NAXIS")!=2 || !new[]{8,16,32,64,-32,-64}.Contains(bits))
                    throw new InvalidDataException("需要支持的二维单色 FITS 主图像");
                f.Width=checked((int)f.Number("NAXIS1")); f.Height=checked((int)f.Number("NAXIS2"));
                int n=checked(f.Width*f.Height);
                long offset=file.Position;
                f.Complete=file.Length-offset >= (long)n*(Math.Abs(bits)/8);
                if(f.Width<=0 || f.Height<=0 || (!f.Complete && !allowIncomplete))
                    throw new InvalidDataException("FITS 像素数据不完整");
                if(headerOnly) return f;
                if (requireBuffer && (buffer==null || buffer.Length!=n))
                    throw new InvalidDataException("原帧尺寸与复用缓冲不一致");
                f.Pixels=buffer!=null && buffer.Length==n ? buffer : new float[n];
                int status=Kernels.read_fits_pixels(file.SafeFileHandle,offset,bits,(UIntPtr)(uint)n,
                    (float)f.Number("BSCALE",1),(float)f.Number("BZERO",0),f.Pixels);
                if(status<0) throw new IOException("无法读取 FITS 像素");
                if(status==1 && requireBuffer) throw new InvalidDataException("孔径复评帧含非有限像素");
                if(status==1) {
                    var sorted=f.Pixels.Where(v=>!float.IsNaN(v)).OrderBy(v=>v).ToArray();
                    float median=sorted.Length==0 ? float.NaN : (float)(((double)sorted[(sorted.Length-1)/2]+sorted[sorted.Length/2])/2);
                    for(int i=0;i<n;++i) {
                        float v=f.Pixels[i];
                        if(float.IsNaN(v)) f.Pixels[i]=median;
                        else if(float.IsInfinity(v)) f.Pixels[i]=v>0?float.MaxValue:float.MinValue;
                    }
                }
            }
            return f;
        }
        public double[] Sources(bool faint = false)
        {
            IntPtr rows; int n;
            int status = faint ? Kernels.detect_faint_sources(Pixels,Width,Height,out rows,out n)
                               : Kernels.detect_sources(Pixels,32,Width,Height,out rows,out n);
            if(status!=0) throw new InvalidDataException("SEP 检星失败");
            try {
                var values=new double[checked(n*3)];
                if(n>0) Marshal.Copy(rows,values,0,values.Length);
                var xy=new List<double>(2*n);
                for(int i=0;i<n;++i) {
                    if(Cards.ContainsKey("GPS_SEQ") && values[3*i+1]<=23) continue;
                    xy.Add(values[3*i]); xy.Add(values[3*i+1]);
                }
                return xy.ToArray();
            }
            finally { Kernels.free_sources(rows); }
        }
        public double Saturation()
        {
            double limit=Number("SATURATE");
            if(!double.IsNaN(limit)) return limit;
            double bits=Number("BITPIX");
            if(bits==8 || bits==16) return Number("BZERO",0)+Number("BSCALE",1)*(bits==8?255:32767);
            return double.PositiveInfinity;
        }
    }
}
