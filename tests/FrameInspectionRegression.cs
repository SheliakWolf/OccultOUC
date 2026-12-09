using System;
using System.IO;
using System.Text;
using System.Linq;
using System.Diagnostics;
using System.Drawing;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using System.Collections.Generic;

namespace OccultOUC {
    internal static class FrameInspectionRegression {
        const int W=67,H=59;
        const double Epoch=1794355195;
        static void Check(bool ok,string why){if(!ok)throw new Exception(why);}
        static void Pump(Func<bool> done){
            var watch=Stopwatch.StartNew();while(!done()&&watch.ElapsedMilliseconds<30000){Application.DoEvents();Thread.Sleep(1);}
            Check(done(),"UI read timed out");
        }
        static byte[] Header(int bits,double mid){
            string[] cards={"SIMPLE  = T","BITPIX  = "+bits,"NAXIS   = 2","NAXIS1  = "+W,"NAXIS2  = "+H,
                "BSCALE  = 1.75","BZERO   = -6.25","EXPTIME = 0.5","DATE-AVG= '"+FieldImage.Utc(mid)+"'","END"};
            return Encoding.ASCII.GetBytes(string.Concat(cards.Select(k=>k.PadRight(80))).PadRight(2880));
        }
        static byte[] Payload(int bits){
            using(var ms=new MemoryStream()){
                for(int i=0;i<W*H;i++){
                    double v=i%241-115.5;
                    byte[] b=bits==8?new[]{(byte)(i%253)}:bits==16?BitConverter.GetBytes((short)v):
                        bits==32?BitConverter.GetBytes((int)v*56789):bits==64?BitConverter.GetBytes((long)v*123456789):
                        bits==-32?BitConverter.GetBytes((float)(v*.011)):BitConverter.GetBytes(v*.013);
                    Array.Reverse(b);ms.Write(b,0,b.Length);
                }
                return ms.ToArray();
            }
        }
        static LightPoint Write(string dir,string name,int bits,double mid,byte[] payload){
            string path=Path.Combine(dir,name);
            using(var f=File.Create(path)){var header=Header(bits,mid);f.Write(header,0,header.Length);f.Write(payload,0,payload.Length);}
            return new LightPoint{File=path,Mid=mid,Seconds=.5,Raw=24,Noise=2,Quality="OK",X=33.2,Y=27.7,Radius=4.25};
        }
        static void Pixels(string dir){
            foreach(int bits in new[]{8,16,32,64,-32,-64}){
                var p=Write(dir,"test"+bits+".fits",bits,Epoch,Payload(bits));
                var full=FieldImage.Read(p.File);var roi=new float[2500];
                foreach(var pos in new[]{new[]{33.2,28.5},new[]{.1,.1},new[]{W-.6,H-.6}}){
                    p.X=pos[0];p.Y=pos[1];FieldImage.ReadRoi(p,roi);
                    for(int j=0;j<50;j++)for(int i=0;i<50;i++){int x=p.Left+i,y=p.Top+j;
                        Check(x<0||y<0||x>=W||y>=H?float.IsNaN(roi[j*50+i]):roi[j*50+i]==full.Pixels[y*W+x],"ROI mismatch BITPIX "+bits);}
                }
                using(var f=new FileStream(p.File,FileMode.Open,FileAccess.Write,FileShare.None))f.SetLength(f.Length-1);
                bool refused=false;try{FieldImage.ReadRoi(p,roi);}catch(InvalidDataException){refused=true;}Check(refused,"truncated FITS");
            }
        }
        const string Columns="file,mid_UTC,exposure_s,target_ADU,target_noise_ADU,relative_flux,quality,target_x_px,target_y_px,radius_px";
        static void InvalidPixels(string dir){
            var payload=Payload(-32);int i=28*W+33;byte[] nan=BitConverter.GetBytes(float.NaN);Array.Reverse(nan);Array.Copy(nan,0,payload,i*4,4);
            var p=Write(dir,"invalid.fits",-32,Epoch,payload);var pixels=new float[2500];FieldImage.ReadRoi(p,pixels);
            Check(float.IsNaN(pixels[(28-p.Top)*50+33-p.Left]),"preserve raw undefined ADU");
            p.Mid++;bool mismatch=false;try{FieldImage.ReadRoi(p,pixels);}catch(InvalidDataException){mismatch=true;}
            Check(mismatch,"replaced frame timestamp");
        }
        static void Table(string dir){
            string path=Path.Combine(dir,"lightcurve.csv");
            using(var sw=new StreamWriter(path,false,Products.CsvEncoding)){
                sw.WriteLine(Columns);for(int i=0;i<6000;i++){if(i==3000)continue;
                    sw.WriteLine(SingleFrame.Csv("星,"+i+".fits",FieldImage.Utc(Epoch+i),.5,i,2,.9,"OK",12.75,14.1,5));}
                sw.Write("partial,incomplete");
            }
            System.Threading.Tasks.Task publish;
            using(var t=new CurveFrameTable(path,dir,5)){
                Check(t.Start==Epoch-.25&&t.End==Epoch+5999.25,"entire time extent "+t.Start.ToString("R")+" / "+t.End.ToString("R"));
                foreach(int i in new[]{0,7,2048,3999,5999}){var p=t.Select(Epoch+i).Value;Check(p.Raw==i&&p.X==12.75&&Path.GetFileName(p.File)=="星,"+i+".fits","old or recent UTC lookup");}
                Check(t.Range(Epoch+10,Epoch+19).Count()==10&&!t.Select(Epoch+3000).HasValue&&!t.Select(Epoch+.4).HasValue,"gap and range");
                File.WriteAllLines(path+".tmp",new[]{Columns,SingleFrame.Csv("revised.fits",FieldImage.Utc(Epoch),.5,42,3,.8,"REVISED",23,29,4)});
                publish=System.Threading.Tasks.Task.Run(()=>CurveFrameTable.Replace(path+".tmp",path));
            }
            publish.Wait();
            using(var revised=new CurveFrameTable(path,dir,5))Check(revised.Select(Epoch).Value.Quality=="REVISED","atomic backfill snapshot");
        }
        static long[] Memory(){
            GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
            using(var p=Process.GetCurrentProcess()){p.Refresh();return new[]{p.WorkingSet64,GC.GetTotalMemory(false),(long)p.HandleCount};}
        }
        static T Field<T>(object instance,string name){return (T)instance.GetType().GetField(name,BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic).GetValue(instance);}
        static void Mouse(Control plot,string name,int x,int delta=0){
            typeof(Control).GetMethod(name,BindingFlags.NonPublic|BindingFlags.Instance).Invoke(plot,new object[]{new MouseEventArgs(MouseButtons.Left,1,x,70,delta)});
        }
        static void Gestures(string dir,LightPoint[] frames){
            string csv=Path.Combine(dir,"lightcurve.csv"),json=Path.Combine(dir,"result.json");
            using(var sw=new StreamWriter(csv,false,Products.CsvEncoding)){sw.WriteLine(Columns);
                foreach(var p in frames)sw.WriteLine(SingleFrame.Csv(Path.GetFileName(p.File),FieldImage.Utc(p.Mid),p.Seconds,p.Raw,p.Noise,1,p.Quality,p.X,p.Y,p.Radius));}
            Products.Json(json,new {source=Path.GetFullPath(dir),radius_px=4.25,mode="offline_pixel"});
            using(var form=LightCurveForm.OpenSaved(json)){
                form.Show();Application.DoEvents();var plot=Field<Control>(form,"plot");var panel=Field<FrameInspection>(form,"inspect");
                Pump(()=>!Field<bool>(form,"drawing"));double home=Field<double>(plot,"From"),end=Field<double>(plot,"To");
                int x=76+(plot.Width-104)/3;double f=(x-76)/(double)(plot.Width-104);
                Mouse(plot,"OnMouseWheel",x,120);
                double a=Field<double>(plot,"From"),b=Field<double>(plot,"To");
                Check(b-a<end-home&&Math.Abs((home+(end-home)*f)-(a+(b-a)*f))<1e-5,"wheel anchor");
                Mouse(plot,"OnMouseDown",x);Mouse(plot,"OnMouseMove",x+16);Mouse(plot,"OnMouseUp",x+16);
                Check(Field<double>(plot,"From")<a,"pan shifts UTC");
                typeof(Control).GetMethod("OnDoubleClick",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(plot,new object[]{EventArgs.Empty});
                Check(Field<double>(plot,"From")==home&&Field<double>(plot,"To")==end,"double-click reset");
                Mouse(plot,"OnMouseDown",76);Mouse(plot,"OnMouseUp",76);Pump(()=>!panel.Reading);
                Check(panel.Details.Contains(FieldImage.Utc(Epoch))&&panel.Details.Contains("中位"),"first exposure selected on plot");
                form.ClientSize=new Size(660,550);Application.DoEvents();Check(panel.Dock==DockStyle.Bottom,"narrow inspection below plot");
                form.ClientSize=new Size(1000,550);Application.DoEvents();Check(panel.Dock==DockStyle.Right,"wide inspection beside plot");
                string line=File.ReadAllLines(csv)[1].Replace(",24,2,",",72,2,");
                File.WriteAllLines(csv+".tmp",new[]{Columns,line});CurveFrameTable.Replace(csv+".tmp",csv);
                form.Source(dir,Path.GetFullPath(dir),4.25,true);Pump(()=>!panel.Reading);
                Check(panel.Details.Contains("SNR 36"),"revised selection refreshes metadata");
                form.Close();
            }
        }
        static void Selection(string dir){
            using(var host=new Form()){var panel=new FrameInspection{Dock=DockStyle.Fill};host.Controls.Add(panel);host.Show();Application.DoEvents();
                var payload=Payload(8);
                var frames=Enumerable.Range(0,1000).Select(i=>Write(dir,"selection"+i+".fits",8,Epoch+i,payload)).ToArray();
                Action<int> select=i=>{panel.Select(frames[i]);Pump(()=>!panel.Reading);Check(panel.Details.Contains(FieldImage.Utc(Epoch+i))&&
                    panel.Details.Contains("SNR 12")&&panel.Details.Contains("质量 OK")&&panel.Details.Contains("中位"),"selected-frame metadata and pixels");};
                Gestures(dir,frames);for(int i=0;i<120;i++)select(i);Console.WriteLine("inspection warm-up complete");
                long[] start=Memory();for(int i=0;i<500;i++)select(i);long[] half=Memory();Console.WriteLine("500 selections complete");for(int i=500;i<1000;i++)select(i);
                long[] end=Memory();
                Console.WriteLine("1000 completed reads; working_set_MiB {0:F2} / {1:F2} / {2:F2}; retained_managed_KiB {3:F1}; handles {4}/{5}/{6}",
                    start[0]/1048576.0,half[0]/1048576.0,end[0]/1048576.0,(end[1]-start[1])/1024.0,start[2],half[2],end[2]);
                Check(end[1]-start[1]<1024*1024&&end[0]-half[0]<8*1024*1024&&end[2]-start[2]<15,"unbounded inspection resources");
                int active=0,peak=0,reads=0,published=0;LightPoint last=new LightPoint();
                using(var gate=new ManualResetEventSlim(false))using(var entered=new ManualResetEventSlim(false)){
                    var worker=new RoiReader((p,buf,error)=>{last=p;published++;},(p,buf)=>{
                        peak=Math.Max(peak,Interlocked.Increment(ref active));Interlocked.Increment(ref reads);
                        entered.Set();gate.Wait();FieldImage.ReadRoi(p,buf);Interlocked.Decrement(ref active);
                    });
                    worker.Select(frames[0]);Check(entered.Wait(5000),"first read started");
                    for(int i=1;i<1000;i++)worker.Select(frames[i]);
                    gate.Set();Pump(()=>!worker.Busy);
                    Check(peak==1&&reads==2&&published==1&&last.Mid==frames[999].Mid,"single reader, overwritten pending request and stale result");
                }
                panel.Select(frames[0]);panel.Clear("缺帧");Pump(()=>!panel.Reading);Check(panel.Details=="缺帧","stale cancellation");
                using(var exclusive=new FileStream(frames[999].File,FileMode.Open,FileAccess.ReadWrite,FileShare.None)){}
                host.Close();
            }
        }
        internal static void Saved(string[] folders){
            Control.CheckForIllegalCrossThreadCalls=true;
            using(var owner=new Form()){
                owner.Show();
                foreach(string folder in folders){
                    var form=LightCurveForm.OpenSaved(Path.Combine(folder,"result.json"));
                    var panel=Field<FrameInspection>(form,"inspect");
                    form.Show(owner);
                    try {
                        LightPoint frame;
                        using(var table=new CurveFrameTable(Path.Combine(folder,"lightcurve.csv"),null,4)){
                            frame=table.Range(table.Start,table.End).First(p=>p.HasCenter);
                        }
                        {
                            var pick=typeof(LightCurveForm).GetMethod("Pick",BindingFlags.NonPublic|BindingFlags.Instance);
                            pick.Invoke(form,new object[]{frame.Mid,true});Pump(()=>!panel.Reading);
                            Check(panel.Details.Contains("中位"),panel.Details);Console.WriteLine(panel.Details);
                            pick.Invoke(form,new object[]{frame.Mid,true});
                        }
                    }finally{form.Close();form.Dispose();}
                    Pump(()=>!panel.Reading);
                }
            }
        }
        public static void Run(string dir){Control.CheckForIllegalCrossThreadCalls=true;Directory.CreateDirectory(dir);Pixels(dir);InvalidPixels(dir);Table(dir);Selection(dir);Console.WriteLine("PASS frame inspection");}
    }
}
