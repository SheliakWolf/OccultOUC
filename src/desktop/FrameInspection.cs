using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace OccultOUC {
    // Owned by the UI thread. One read in flight, one replaceable pending key.
    // Front and back exchange ownership only after the read has completed.
    internal sealed class RoiReader {
        static readonly System.Threading.SemaphoreSlim diskReader=new System.Threading.SemaphoreSlim(1);
        float[] front=new float[2500],back=new float[2500];
        readonly Action<LightPoint,float[],string> publish;
        readonly Action<LightPoint,float[]> read;
        LightPoint? next;
        int generation;
        bool closed;
        internal bool Busy { get; private set; }
        public RoiReader(Action<LightPoint,float[],string> publish,Action<LightPoint,float[]> read=null){
            this.publish=publish;this.read=read??FieldImage.ReadRoi;
        }
        public void Cancel(){generation++;next=null;}
        public void Close(){closed=true;Cancel();if(!Busy)front=back=null;}
        readonly WindowsFormsSynchronizationContext ui=new WindowsFormsSynchronizationContext();
        public void Select(LightPoint p){
            if(closed)return;
            generation++;next=p;
            if(!Busy)StartPending();
        }
        void StartPending(){
            var frame=next.Value;next=null;Busy=true;
            int ticket=generation;var buffer=back;
            Task.Run(delegate{
                string error=null;
                diskReader.Wait();
                try{
                    if(ticket==System.Threading.Volatile.Read(ref generation))read(frame,buffer);
                }catch(Exception ex){error=ex.Message;}
                finally{diskReader.Release();}
                ui.Post(delegate{
                    try{
                        if(ticket==generation&&!closed){
                            if(error==null){var old=front;front=back;back=old;}
                            publish(frame,error==null?front:null,error);
                        }
                    }finally{
                        Busy=false;
                        if(closed)front=back=null;
                        else if(next.HasValue)StartPending();
                    }
                },null);
            });
        }
    }

    internal sealed class FrameInspection : UserControl {
        readonly Label values=new Label{Dock=DockStyle.Fill,Padding=new Padding(4),AutoEllipsis=true};
        readonly Label pointer=new Label{Dock=DockStyle.Bottom,Height=20};
        readonly Picture picture=new Picture();
        readonly RoiReader reader;
        float[] sorted=new float[2500];
        LightPoint current;
        float[] data;
        readonly Bitmap bitmap=new Bitmap(50,50,System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        readonly int[] grayRow=new int[50];
        public FrameInspection(){
            Controls.Add(values);Controls.Add(pointer);Controls.Add(picture);
            picture.Draw=Draw;picture.MouseMove+=delegate(object sender,MouseEventArgs e){
                var rect=ImageRect();if(data==null||!rect.Contains(e.Location)){pointer.Text="";return;}
                int x=(e.X-rect.X)*50/rect.Width,y=(e.Y-rect.Y)*50/rect.Height;
                pointer.Text=string.Format(FieldImage.Inv,"({0}, {1})   {2} ADU",current.Left+x,current.Top+y,Format(data[50*y+x]));
            };
            picture.MouseLeave+=delegate{pointer.Text="";};
            reader=new RoiReader(ShowPixels);LayoutFor(false);Clear("点击选帧 · 滚轮缩放 · 拖动平移 · 双击复位");
        }
        sealed class Picture:Control{
            public Action<Graphics> Draw;
            public Picture(){ResizeRedraw=true;}
            protected override void OnPaint(PaintEventArgs e){if(Draw!=null)Draw(e.Graphics);}
        }
        internal bool Reading { get{return reader.Busy;} }
        internal string Details {get{return values.Text;}}
        public void LayoutFor(bool narrow){
            picture.Dock=narrow?DockStyle.Left:DockStyle.Top;
            if(narrow)picture.Width=152;else picture.Height=154;
        }
        Rectangle ImageRect(){
            int k=Math.Max(1,Math.Min(picture.ClientSize.Width,picture.ClientSize.Height)/50);
            return new Rectangle((picture.Width-50*k)/2,(picture.Height-50*k)/2,50*k,50*k);
        }
        void Draw(Graphics g){
            if(data==null)return;
            var rect=ImageRect();g.InterpolationMode=InterpolationMode.NearestNeighbor;g.PixelOffsetMode=PixelOffsetMode.Half;
            g.DrawImage(bitmap,rect,0,0,50,50,GraphicsUnit.Pixel);
            float k=rect.Width/50f,cx=rect.Left+(float)(current.X-current.Left+.5)*k,cy=rect.Top+(float)(current.Y-current.Top+.5)*k;
            g.SetClip(rect);
            using(var pen=new Pen(Color.OrangeRed)){
                foreach(int factor in new[]{1,2,3}){float r=(float)current.Radius*k*factor;
                    pen.DashStyle=factor==1?DashStyle.Solid:DashStyle.Dot;g.DrawEllipse(pen,cx-r,cy-r,2*r,2*r);}
            }
        }
        static string Format(double x){return Stats.Finite(x)?x.ToString("G7",FieldImage.Inv):"—";}
        string Caption(LightPoint p){
            return (p.SerFrame==null?FieldImage.Utc(p.Mid):p.SerFrame.Utc+" #"+p.SerFrame.Index)+" UTC\n净通量 "+Format(p.Raw)+" ADU　SNR "+Format(p.Noise>0?p.Raw/p.Noise:double.NaN)+"\n质量 "+p.Quality+
                (p.HasCenter?"\n原图测光中心（按定位与配准） ("+Format(p.X)+", "+Format(p.Y)+")\n孔径 "+Format(p.Radius)+" px　背景环 "+Format(2*p.Radius)+"–"+Format(3*p.Radius)+" px":"");
        }
        public void Select(LightPoint p){
            Clear(Caption(p));current=p;
            if(!p.HasCenter||string.IsNullOrEmpty(p.File)){values.Text+="\n缺少可靠原图或测光中心";return;}
            values.Text+="\n读取原图…";reader.Select(p);
        }
        public void Clear(string message){reader.Cancel();data=null;values.Text=message;pointer.Text="";picture.Invalidate();}
        void ShowPixels(LightPoint p,float[] pixels,string error){
            if(IsDisposed)return;
            current=p;data=pixels;values.Text=Caption(p);
            if(error!=null){values.Text+="\n"+error+"（点击可重试）";return;}
            int n=0;foreach(float v in data)if(Stats.Finite(v))sorted[n++]=v;
            Array.Sort(sorted,0,n);
            if(n>0)values.Text+="\n有效 ADU 最小 / 中位 / 最大\n"+Format(sorted[0])+" / "+Format(((double)sorted[(n-1)/2]+sorted[n/2])/2)+" / "+Format(sorted[n-1]);
            else values.Text+="\n裁片内没有有限像素";
            double lo=n>0?sorted[0]:0,hi=n>0?sorted[n-1]:1;
            var locked=bitmap.LockBits(new Rectangle(0,0,50,50),System.Drawing.Imaging.ImageLockMode.WriteOnly,bitmap.PixelFormat);
            try{for(int y=0;y<50;y++){
                for(int x=0;x<50;x++){
                    double v=data[y*50+x];int gray=Stats.Finite(v)?(int)(255*(v-lo)/Math.Max(1e-20,hi-lo)):0;
                    grayRow[x]=Stats.Finite(v)?unchecked((int)0xff000000)|(gray*0x010101):0;
                }
                System.Runtime.InteropServices.Marshal.Copy(grayRow,0,IntPtr.Add(locked.Scan0,y*locked.Stride),50);
            }}finally{bitmap.UnlockBits(locked);}
            picture.Invalidate();
        }
        protected override void Dispose(bool disposing){if(disposing){reader.Close();data=null;sorted=null;bitmap.Dispose();}base.Dispose(disposing);}
    }
}
