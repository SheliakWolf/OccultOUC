using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace OccultOUC {
    [StructLayout(LayoutKind.Sequential)]
    internal struct SerLayout {public int Width,Height,Depth,Flag,Frames,Trailer;public long StartUtc;}
    internal static partial class Kernels {
        [DllImport(Photo)]internal static extern int ser_header(SafeFileHandle file,out SerLayout header,[Out] byte[] names);
        [DllImport(Photo)]internal static extern int ser_ticks(SafeFileHandle file,ref SerLayout header,int frame,out long ticks);
        [DllImport(Photo)]internal static extern int ser_tick_block(SafeFileHandle file,ref SerLayout header,int first,int count,[Out]long[] ticks);
        [DllImport(Photo)]internal static extern int read_ser_frame(SafeFileHandle file,ref SerLayout header,int frame,int little,[Out]float[] pixels,int count);
        [DllImport(Photo)]internal static extern int read_ser_roi(SafeFileHandle file,ref SerLayout header,int frame,int little,int x,int y,[Out]float[] pixels);
    }
    internal sealed class SerFrame {
        public string Source;
        public int Index,Little;
        public long Ticks, SourceStamp;
        public static double Unix(long ticks){return (ticks-FieldImage.Epoch.Ticks)/10000000.0;}
        public string Utc {get{return new DateTime(Ticks,DateTimeKind.Utc).ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'",FieldImage.Inv);}}
    }
    internal sealed class SerVideo : IDisposable {
        public readonly string Source;
        public readonly long Length, Stamp;
        readonly FileStream stream;
        SerLayout h;
        readonly byte[] names=new byte[120];
        public readonly int Little;
        public readonly double Seconds,Period;
        readonly long first;
        public readonly string Clock;
        float[] pixels;
        int resident=-1;
        // Sequential photometry alternates between the image payload and a distant trailer.
        // A fixed 2 KiB clock block avoids seeking to the trailer on every frame.
        readonly long[] tickBlock=new long[256];
        int blockStart=-1;
        public int Count {get{return h.Frames;}}
        public static bool IsSer(string path){return path!=null&&path.EndsWith(".ser",StringComparison.OrdinalIgnoreCase);}
        static SerLayout Header(FileStream stream,byte[] names){
            SerLayout layout;int rc=Kernels.ser_header(stream.SafeFileHandle,out layout,names);
            if(rc!=0)throw new InvalidDataException(rc==-2?"SER ColorID 非 Mono；Bayer、RGB 和 BGR 不能直接用于此灰度测光":
                rc==-3?"SER 尺寸、位深、字节序或帧数无效（支持 8/16 位 Mono）":rc==-4?"SER 帧数据或时间戳尾部长度错误":"SER 文件头无效");
            return layout;
        }
        static long Trailer(FileStream stream,ref SerLayout layout,int index){
            long ticks;if(Kernels.ser_ticks(stream.SafeFileHandle,ref layout,index,out ticks)!=0||ticks<=0||ticks>DateTime.MaxValue.Ticks)
                throw new InvalidDataException("SER 帧 UTC 时间戳无效，索引 "+index);
            return ticks;
        }
        static double Positive(Dictionary<string,object> q,string key){
            object o;if(!q.TryGetValue(key,out o)||o==null)return 0;
            double v=Convert.ToDouble(o,FieldImage.Inv);if(!Stats.Finite(v)||v<=0)throw new ArgumentException(key+" 须为正数");return v;
        }
        public SerVideo(string path,Dictionary<string,object> q){
            Source=Path.GetFullPath(path);
            stream=new FileStream(Source,FileMode.Open,FileAccess.Read,FileShare.Read);
            try{
                h=Header(stream,names);
                Length=stream.Length;Stamp=File.GetLastWriteTimeUtc(Source).Ticks;
                object option;string order=q.TryGetValue("ser_endian",out option)?Convert.ToString(option):"";
                switch((order??"").Trim().ToLowerInvariant()){
                    case "":case "standard":Little=h.Flag;break;
                    case "little":Little=1;break;case "big":Little=0;break;
                    default:throw new ArgumentException("SER 字节序可填 standard、little 或 big");
                }
                double fps=Positive(q,"ser_fps"),ex=Positive(q,"ser_exposure");
                if(h.Trailer!=0){
                    first=Ticks(0);
                    var intervals=new List<double>();long prev=first;
                    for(int i=1;i<Math.Min(65,h.Frames);i++){
                        long ticks=Ticks(i);if(ticks<=prev)throw new InvalidDataException("SER 时间戳未递增");
                        intervals.Add((ticks-prev)*1e-7);prev=ticks;
                    }
                    Period=fps>0?1/fps:intervals.Count>0?Stats.Median(intervals):ex;
                }else{
                    first=h.StartUtc;
                    if(q.TryGetValue("ser_start_utc",out option)&&!string.IsNullOrWhiteSpace(Convert.ToString(option))){
                        DateTimeOffset parsed;
                        string stamp=Convert.ToString(option).Trim();
                        if(stamp.Length<19||stamp[4]!='-'||stamp[7]!='-'||!DateTimeOffset.TryParse(stamp,FieldImage.Inv,DateTimeStyles.AssumeUniversal|DateTimeStyles.AdjustToUniversal,out parsed))
                            throw new ArgumentException("SER 首帧 UTC 无效");
                        first=parsed.UtcDateTime.Ticks;
                    }
                    if(first<=0||first>DateTime.MaxValue.Ticks)throw new InvalidDataException("SER 无有效 UTC，请填写首帧 UTC");
                    Period=fps>0?1/fps:ex;
                }
                Seconds=ex>0?ex:Period;
                if(!(Seconds>0&&Period>=1e-7))throw new InvalidDataException("SER 没有足够的帧间隔信息，请填写帧率或曝光秒数");
                Clock=(h.Trailer!=0?"SER trailer UTC":"SER estimated UTC")+" (treated as exposure midpoint); "+(ex>0?"observer exposure":"exposure estimated from cadence");
                Ticks(Count-1);
            }catch{stream.Dispose();throw;}
        }
        public object Metadata(){return new {frames=Count,width=h.Width,height=h.Height,bit_depth=h.Depth,little_endian=Little!=0,
            header_endian_flag=h.Flag,utc_trailer=h.Trailer!=0,exposure_s=Seconds,nominal_period_s=Period,time_source=Clock};}
        long Ticks(int i){
            if(i<0||i>=Count)throw new ArgumentOutOfRangeException("i");
            long t;
            if(h.Trailer!=0){
                int start=i-i%tickBlock.Length;
                if(start!=blockStart){
                    int count=Math.Min(tickBlock.Length,Count-start);
                    if(Kernels.ser_tick_block(stream.SafeFileHandle,ref h,start,count,tickBlock)!=0)
                        throw new IOException("SER 时间戳块读取失败");
                    blockStart=start;
                }
                t=tickBlock[i-start];
            }else t=checked(first+(long)Math.Round(i*Period*1e7));
            if(t<=0||t>DateTime.MaxValue.Ticks)throw new InvalidDataException("SER 帧时间超出 UTC 范围");
            return t;
        }
        public SerFrame Frame(int index){return new SerFrame{Source=Source,Index=index,Little=Little,Ticks=Ticks(index),SourceStamp=Stamp};}
        public string Key(int index){return Path.Combine(Source,Path.GetFileName(Source)+"#"+index.ToString("D9",FieldImage.Inv));}
        public int Index(string path){return int.Parse(path.Substring(path.LastIndexOf('#')+1),FieldImage.Inv);}
        public void EnsurePixels(int i){
            if(pixels==null)pixels=new float[checked(h.Width*h.Height)];
            if(resident!=i){
                resident=-1;
                if(Kernels.read_ser_frame(stream.SafeFileHandle,ref h,i,Little,pixels,pixels.Length)!=0)throw new IOException("SER 帧读取失败 "+i);
                resident=i;
            }
        }
        public FieldImage Read(int i){
            var frame=Frame(i);
            EnsurePixels(i);
            var f=new FieldImage{Width=h.Width,Height=h.Height,Pixels=pixels,FileName=Path.GetFileName(Key(i)),Complete=true,
                Midpoint=SerFrame.Unix(frame.Ticks),Clock=Clock,SerFrame=frame};
            f.Cards["EXPTIME"]=Seconds.ToString("R",FieldImage.Inv);f.Cards["BITPIX"]=h.Depth.ToString();
            f.Cards["SATURATE"]=h.Depth==8?"255":"65535";f.Cards["NAXIS1"]=h.Width.ToString();f.Cards["NAXIS2"]=h.Height.ToString();
            for(int j=0;j<3;j++)f.Cards[j==0?"OBSERVER":j==1?"INSTRUME":"TELESCOP"]=Encoding.ASCII.GetString(names,j*40,40).TrimEnd('\0',' ');
            return f;
        }
        public void Scan(CancellationToken stop,Action<Exposure,FieldImage> accept,RunProgress progress){
            long last=0;
            for(int i=0;i<Count&&!stop.IsCancellationRequested;i++){
                var f=Read(i);if(f.SerFrame.Ticks<=last)throw new InvalidDataException("SER 帧 UTC 未递增，索引 "+i);
                last=f.SerFrame.Ticks;
                progress.Stage("正在读取 SER 帧",i,Count);
                accept(new Exposure(Key(i),f){Video=this,ReadableTicks=Stopwatch.GetTimestamp()},f);
            }
            progress.EndIntake();
        }
        public static void Roi(LightPoint p,float[] output){
            var frame=p.SerFrame;
            using(var file=new FileStream(frame.Source,FileMode.Open,FileAccess.Read,FileShare.Read)){
                var layout=Header(file,new byte[120]);
                if(frame.SourceStamp!=File.GetLastWriteTimeUtc(frame.Source).Ticks || frame.Index<0||frame.Index>=layout.Frames||p.X<0||p.Y<0||p.X>=layout.Width||p.Y>=layout.Height||
                    layout.Trailer!=0&&Trailer(file,ref layout,frame.Index)!=frame.Ticks)
                    throw new InvalidDataException("SER 原始帧与测光记录不一致");
                if(Kernels.read_ser_roi(file.SafeFileHandle,ref layout,frame.Index,frame.Little,p.Left,p.Top,output)!=0)
                    throw new IOException("SER 裁片读取失败");
            }
        }
        public void Dispose(){pixels=null;stream.Dispose();}
    }
}
