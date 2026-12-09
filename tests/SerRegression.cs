using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;

namespace OccultOUC {
    internal static class SerRegression {
        const long First=638800000000000007L, Step=500003;
        static void Check(bool ok,string reason){if(!ok)throw new Exception(reason);}
        static Dictionary<string,object> Options(){return new Dictionary<string,object>();}
        static void Generate(string path,int size,int n,int bits,bool little,bool trailer,bool sky=false,int color=0,long utc=First){
            using(var w=new BinaryWriter(File.Create(path))){
                w.Write(Encoding.ASCII.GetBytes("LUCAM-RECORDER"));w.Write(0);w.Write(color);w.Write(little?1:0);
                w.Write(size);w.Write(size);w.Write(bits);w.Write(n);
                var names=new byte[120];Encoding.ASCII.GetBytes("SER observer").CopyTo(names,0);w.Write(names);w.Write(trailer?First:0L);w.Write(utc);
                int[] sx={30,65,42,77,24,67,91},sy={32,52,77,27,66,85,61};
                var pixels=new byte[size*size*(bits/8)];
                for(int i=0;i<n;i++){
                    for(int y=0;y<size;y++)for(int x=0;x<size;x++){
                        int value=(i*53+x*91+y*37)&(bits==8?255:65535);
                        if(sky){
                            double v=900+((x*13+y*71+i*19)%13);
                            for(int k=0;k<sx.Length;k++){
                                int dx=x-sx[k],dy=y-sy[k];
                                if(Math.Abs(dx)<=8&&Math.Abs(dy)<=8)v+=(k==0&&i>=80&&i<103?200:1500+100*k)*Math.Exp(-(dx*dx+dy*dy)/4.0);
                            }
                            value=(int)v;
                        }
                        int pos=(y*size+x)*(bits/8);
                        if(bits==8)pixels[pos]=(byte)value;
                        else{pixels[pos+(little?0:1)]=(byte)value;pixels[pos+(little?1:0)]=(byte)(value>>8);}
                    }
                    w.Write(pixels);
                }
                if(trailer)for(int i=0;i<n;i++)w.Write(First+Step*i);
            }
        }
        static void Reject(Action action,string reason){
            try{action();}catch(InvalidDataException){return;}throw new Exception(reason);
        }
        static void Formats(string dir){
            foreach(int bits in new[]{8,16})foreach(bool little in new[]{true,false}){
                string path=Path.Combine(dir,bits+"-"+little+".ser");Generate(path,64,5,bits,little,true);
                using(var v=new SerVideo(path,Options())){
                    var roi=new float[2500];float[] buffer=null;
                    foreach(int i in new[]{4,0,3}){
                        var f=v.Read(i);Check(f.SerFrame.Ticks==First+i*Step,"UTC precision");
                        Check(buffer==null||ReferenceEquals(buffer,f.Pixels),"single decode buffer");buffer=f.Pixels;
                        for(int y=0;y<64;y++)for(int x=0;x<64;x++)
                            Check(buffer[y*64+x]==((i*53+x*91+y*37)&(bits==8?255:65535)),"raw pixels");
                        foreach(int xy in new[]{0,32,63}){
                            var p=new LightPoint{X=xy,Y=xy,Radius=4,SerFrame=f.SerFrame};
                            FieldImage.ReadRoi(p,roi);
                            for(int j=0;j<2500;j++){
                                int x=p.Left+j%50,y=p.Top+j/50;
                                Check(x<0||y<0||x>=64||y>=64?float.IsNaN(roi[j]):roi[j]==buffer[y*64+x],"ROI pixels");
                            }
                        }
                    }
                }
                if(bits==16){
                    using(var file=new BinaryWriter(File.OpenWrite(path))){file.Seek(22,SeekOrigin.Begin);file.Write(little?0:1);}
                    var q=Options();q["ser_endian"]=little?"little":"big";
                    using(var v=new SerVideo(path,q))Check(v.Read(1).Pixels[0]==53,"forced camera byte order");
                }
            }
            string blocks=Path.Combine(dir,"blocks.ser");Generate(blocks,2,2051,8,true,true);
            using(var video=new SerVideo(blocks,Options()))foreach(int i in new[]{0,255,256,2048,2050,511,512,1})
                Check(video.Read(i).SerFrame.Ticks==First+i*Step,"cross-block indexed seek");
            string missing=Path.Combine(dir,"fallback.ser");Generate(missing,8,4,8,true,false);
            Reject(()=>{using(var v=new SerVideo(missing,Options())){}},"missing cadence");
            var estimate=Options();estimate["ser_fps"]=20;
            using(var v=new SerVideo(missing,estimate))Check(v.Frame(3).Ticks==First+1500000&&v.Clock.Contains("estimated UTC"),"fallback UTC");
            Generate(missing,8,4,8,true,false,false,0,0);
            Reject(()=>{using(var v=new SerVideo(missing,estimate)){}},"missing absolute UTC");
            estimate["ser_start_utc"]=new DateTime(First,DateTimeKind.Utc).ToString("o");
            using(var v=new SerVideo(missing,estimate))Check(v.Frame(0).Ticks==First,"supplied UTC");
            Generate(missing,8,4,8,true,true,false,8);
            Reject(()=>{using(var v=new SerVideo(missing,estimate)){}},"Bayer validation");
            Generate(missing,8,4,8,true,true);using(var f=File.OpenWrite(missing))f.SetLength(f.Length-1);
            Reject(()=>{using(var v=new SerVideo(missing,estimate)){}},"partial trailer");
        }
        static void Bench(string dir){
            string path=Path.Combine(dir,"speed.ser");Generate(path,512,64,16,true,true);
            var p=new LightPoint{X=250,Y=245,Radius=4};var roi=new float[2500];
            using(var v=new SerVideo(path,Options()))using(var process=Process.GetCurrentProcess()){
                v.Read(63);
                var timer=Stopwatch.StartNew();for(int i=0;i<256;i++)v.Read(i%64);timer.Stop();
                Console.WriteLine("512x512 Mono16: 256 full frames {0:F2} ms, {1:F1} MiB/s",timer.Elapsed.TotalMilliseconds,128/timer.Elapsed.TotalSeconds);
                Action<int> read=i=>{p.SerFrame=v.Frame(i*17%64);FieldImage.ReadRoi(p,roi);};
                for(int i=0;i<100;i++)read(i);
                GC.Collect();GC.WaitForPendingFinalizers();process.Refresh();long ws=process.WorkingSet64,heap=GC.GetTotalMemory(true);int handles=process.HandleCount;
                timer.Restart();for(int i=0;i<1000;i++)read(i);timer.Stop();
                long growth=GC.GetTotalMemory(true)-heap;process.Refresh();
                Console.WriteLine("1000 random ROI {0:F2} ms; WS delta {1:F3} MiB; managed delta {2:F2} KiB; handles {3} -> {4}",timer.Elapsed.TotalMilliseconds,(process.WorkingSet64-ws)/1048576d,growth/1024d,handles,process.HandleCount);
                Check(process.HandleCount<=handles+2&&growth<131072&&process.WorkingSet64-ws<8*1048576,"bounded selection memory/handles");
            }
        }
        static void Plate(string root,string dir,string input){
            const int width=732,height=540,n=3;
            string path=Path.Combine(input,"plate.ser"),dest=Path.Combine(dir,"plate-output");
            Generate(path,1,1,16,true,false);
            double[] x={593.94,573.02,559.91,186.05,308.56}, y={53.81,393.91,148.61,407.04,492.34};
            using(var writer=new BinaryWriter(File.OpenWrite(path))){
                writer.Seek(26,SeekOrigin.Begin);writer.Write(width);writer.Write(height);writer.Write(16);writer.Write(n);
                writer.Seek(178,SeekOrigin.Begin);
                var pixels=new ushort[width*height];var bytes=new byte[2*pixels.Length];
                for(int frame=0;frame<n;frame++){
                    for(int i=0;i<pixels.Length;i++)pixels[i]=(ushort)(400+(i*37+frame)%5);
                    for(int k=0;k<x.Length;k++){
                        for(int j=(int)y[k]-7;j<=(int)y[k]+7;j++)for(int i=(int)x[k]-7;i<=(int)x[k]+7;i++){
                            double dx=i-x[k],dy=j-y[k];
                            pixels[j*width+i]+=(ushort)((1500-k*80)*Math.Exp(-(dx*dx+dy*dy)/4));
                        }
                    }
                    Buffer.BlockCopy(pixels,0,bytes,0,bytes.Length);writer.Write(bytes);
                }
            }
            using(var proc=Process.Start(new ProcessStartInfo(Path.Combine(root,"OccultOUC.exe"),"\""+path+"\" \""+dest+"\" --replay --ra 34.78485 --dec 18.96512 --scale .72118 --ser-fps 20 --save-view"){UseShellExecute=false})){
                proc.WaitForExit();Check(proc.ExitCode==0,"SER catalog workflow");
            }
            string json=Directory.GetFiles(dest,"result.json",SearchOption.AllDirectories).Single();
            var result=new System.Web.Script.Serialization.JavaScriptSerializer().Deserialize<Dictionary<string,object>>(File.ReadAllText(json));
            Check(Convert.ToInt32(result["first_solve_matches"])>=5&&Convert.ToInt32(result["aligned"])==3,"catalog solution and registered frames");
            string folder=Path.GetDirectoryName(json);
            Check(Directory.GetFiles(Path.Combine(folder,"stacks"),"*.fits").Length>0,"registered stack output");
            Check(FeedbackObservation.Load(folder,Path.Combine(root,"data")).Values["J26"].Contains("estimated UTC"),"estimated UTC visible on feedback");
            Console.WriteLine("SER catalog: {0} matches; {1} aligned; no-trailer timing marked estimated",result["first_solve_matches"],result["aligned"]);
        }
        static void Pipeline(string root,string input,string dest,bool replay){
            Directory.CreateDirectory(dest);
            string flags=replay?" --replay --stack-seconds 1 --update-seconds 0.5":"";
            var timer=Stopwatch.StartNew();
            using(var process=Process.Start(new ProcessStartInfo(Path.Combine(root,"OccultOUC.exe"),"\""+input+"\" \""+dest+"\" --target-pixel 30 32 --radius 4 --ser-exposure .045"+flags){UseShellExecute=false})){
                process.WaitForExit();Check(process.ExitCode==0,"CLI failed: "+dest);
            }
            var folder=Path.GetDirectoryName(Directory.GetFiles(dest,"result.json",SearchOption.AllDirectories).Single());
            Check(File.Exists(Path.Combine(folder,"report.html")),"report");
            var obs=FeedbackObservation.Load(folder,Path.Combine(root,"data"));
            var ev=obs.Events.FirstOrDefault(e=>e.status=="candidate"&&!e.comparison_only);
            Check(ev!=null&&obs.Values["Outcome"]=="待确认"&&obs.Values.ContainsKey("Ingress")&&obs.Values["C7"]=="SER observer"&&obs.Values["J26"].Contains("SER trailer"),"feedback event and provenance");
            string curve=Path.Combine(folder,"lightcurve.csv");Check(File.ReadLines(curve).Count()==201,"curve length");
            using(var t=new CurveFrameTable(curve,input,4)){
                foreach(int i in new[]{0,80,102,199}){
                    double mid=(First+i*Step-FieldImage.Epoch.Ticks)/1e7;var p=t.Select(mid).Value;
                    Check(p.HasCenter&&p.SerFrame.Index==i&&p.SerFrame.Ticks==First+i*Step,"persisted index and time");
                    var roi=new float[2500];FieldImage.ReadRoi(p,roi);
                    Check(roi[30-p.Left+50*(32-p.Top)]==(int)(900+((30*13+32*71+i*19)%13)+(i>=80&&i<103?200:1500)),"saved curve original ADU");
                }
            }
            double d=FieldImage.Unix(ev.ingress_utc)-(First-FieldImage.Epoch.Ticks)/1e7;
            double r=FieldImage.Unix(ev.egress_utc)-(First-FieldImage.Epoch.Ticks)/1e7;
            Check(Math.Abs(d-4)<.1&&Math.Abs(r-5.15)<.1,"recovered event times");
            Console.WriteLine("{0}: 200 frames, elapsed {1:F3} s, D/R +{2:F6}/+{3:F6} s, depth {4:F4}",replay?"replay":"offline",timer.Elapsed.TotalSeconds,d,r,ev.depth);
        }
        public static int Main(string[] args){
            try{
                string root=Path.GetFullPath(args[0]),dir=Path.GetFullPath(args[1]);Directory.CreateDirectory(dir);Kernels.Load(root);
                Formats(dir);Bench(dir);
                string input=Directory.CreateDirectory(Path.Combine(dir,"input")).FullName;
                string path=Path.Combine(input,"field.ser");Generate(path,104,200,16,true,true,true);
                Pipeline(root,path,Path.Combine(dir,"offline"),false);Pipeline(root,path,Path.Combine(dir,"replay"),true);
                Plate(root,dir,input);
                Console.WriteLine("PASS SER");return 0;
            }catch(Exception e){Console.Error.WriteLine(e);return 1;}
        }
    }
}
