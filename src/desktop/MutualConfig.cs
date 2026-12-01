using System;
using System.IO;
using System.Linq;
using System.Drawing;
using System.Windows.Forms;
using System.Web.Script.Serialization;
using System.Runtime.InteropServices;

namespace OccultOUC
{
    internal static partial class Kernels
    {
        [DllImport(Photo)] internal static extern int mutual_centroid(float[] pixels,int w,int h,double x,double y,double r,int mask,[Out] double[] xy);
        [DllImport(Photo)] internal static extern int mutual_acquire(float[] pixels,int w,int h,float[] patch,int side,double x,double y,int mask,[Out] double[] xy);
        [DllImport(Photo)] internal static extern int mutual_aperture(float[] pixels,int w,int h,double[] marks,int n,int which,double gain,double saturation,int mask,[Out] double[] result);
    }
    public sealed class MoonMark
    {
        public string Name {get;set;}
        public double X {get;set;}
        public double Y {get;set;}
        public double Radius {get;set;}
    }
    public sealed class MutualConfig
    {
        public string Reference {get;set;}
        public MoonMark Target {get;set;}
        public MoonMark Comparison {get;set;}
        public MoonMark Check {get;set;}
        public MoonMark Guide {get;set;}
        public int Width {get;set;}
        public int Height {get;set;}
        public double? Gain {get;set;}
        public double? Saturation {get;set;}
        public MoonMark[] Marks { get {return new[]{Target,Comparison,Check,Guide}.Where(m=>m!=null).ToArray();} }
        public static MutualConfig Read(string path) {
            var c=new JavaScriptSerializer().Deserialize<MutualConfig>(File.ReadAllText(path));
            if(c==null)throw new ArgumentException("手动标记文件为空");
            if(!Path.IsPathRooted(c.Reference??""))c.Reference=Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path)),c.Reference??""));
            c.Validate();return c;
        }
        public void Save(string path) {File.WriteAllText(path,new JavaScriptSerializer().Serialize(this),new System.Text.UTF8Encoding(false));}
        public void Validate() {
            if(!File.Exists(Reference))throw new ArgumentException("找不到手动标记的参考图像，请重新选择。");
            if(Target==null || Comparison==null)throw new ArgumentException("请圈选合成目标及至少一颗比较卫星。");
            if(Width<=0 || Height<=0)throw new ArgumentException("标记文件缺少图像尺寸。");
            foreach(var m in Marks)if(!Stats.Finite(m.X) || !Stats.Finite(m.Y) || !Stats.Finite(m.Radius) || m.Radius<2 || m.Radius>50 || m.X<0 || m.Y<0 || m.X>=Width || m.Y>=Height)
                throw new ArgumentException("请检查标记位置及孔径半径（2–50 px）。");
            var marks=Marks;for(int i=0;i<marks.Length;i++)for(int j=0;j<i;j++)if(Math.Sqrt(Math.Pow(marks[i].X-marks[j].X,2)+Math.Pow(marks[i].Y-marks[j].Y,2))<=marks[i].Radius+marks[j].Radius+1)
                throw new ArgumentException("各标记孔径不能重叠；互掩的两颗卫星请圈在同一个目标孔径内。");
            if(Gain.HasValue && (!Stats.Finite(Gain.Value)||Gain<=0) || Saturation.HasValue && (!Stats.Finite(Saturation.Value)||Saturation<=0))
                throw new ArgumentException("增益和饱和值必须为正数。");
        }
        internal static string First(string source) {
            if(File.Exists(source))return Path.GetFullPath(source);
            return Directory.EnumerateFiles(source).Where(OfflineSequence.IsFits).OrderBy(p=>p,StringComparer.OrdinalIgnoreCase).FirstOrDefault();
        }
    }

    internal sealed class MutualMarkForm : ObservingForm
    {
        readonly SkyCanvas canvas=new SkyCanvas();
        readonly ComboBox role=new NightComboBox {DropDownStyle=ComboBoxStyle.DropDownList,Width=180};
        readonly NumericUpDown radius=new NightNumber {Minimum=2,Maximum=50,DecimalPlaces=1,Increment=.5M,Value=6,Width=70};
        readonly TextBox label=new TextBox {Width=125};
        readonly Label status=new Label {Dock=DockStyle.Bottom,Height=66,Padding=new Padding(8)};
        readonly MoonMark[] marks=new MoonMark[4];
        FieldImage frame;
        string reference;
        readonly MutualConfig original;
        public MutualConfig Result;
        public MutualMarkForm(string path,MutualConfig prior=null,Color? ink=null)
        {
            original=prior;
            Text="手动圈选 · 木卫 / 土卫互掩";ClientSize=new Size(1100,680);MinimumSize=new Size(820,480);
            Font=new Font("Microsoft YaHei UI",9);
            var bar=new FlowLayoutPanel {Dock=DockStyle.Top,AutoSize=true,Padding=new Padding(6)};
            role.Items.AddRange(new object[]{"合成目标（整对卫星）","比较卫星","检验卫星（可选）","导引天体（可选行星）"});role.SelectedIndex=0;
            bar.Controls.AddRange(new Control[]{role,new Label {Text="半径 px",AutoSize=true,Margin=new Padding(3,8,3,3)},radius,label});
            Action<string,Action> button=(text,action)=>{var b=new NightButton {Text=text,AutoSize=true};b.Click+=delegate {action();};bar.Controls.Add(b);};
            button("清除此标记",()=>{marks[role.SelectedIndex]=null;RefreshMarks();});
            button("换参考图",()=>{string next=DesktopDialog.Pick(this,ink,"选择参考 FITS",reference,"FITS|*.fits;*.fit;*.fts");if(next!=null){Array.Clear(marks,0,4);LoadFrame(next);}});
            button("完成标记",()=>{try {
                var c=new MutualConfig {Reference=reference,Width=frame.Width,Height=frame.Height,Target=marks[0],Comparison=marks[1],Check=marks[2],Guide=marks[3],Gain=original==null?null:original.Gain,Saturation=original==null?null:original.Saturation};
                c.Validate();Result=c;DialogResult=DialogResult.OK;Close();
            }catch(Exception e){DesktopDialog.Message(this,ink,e.Message,"标记");}});
            Controls.Add(canvas);Controls.Add(status);Controls.Add(bar);
            NightDisplay.Apply(this,ink);
            role.SelectedIndexChanged+=delegate {var m=marks[role.SelectedIndex];radius.Value=(decimal)(m==null?(role.SelectedIndex==3?18:6):m.Radius);label.Text=m==null?"":m.Name;};
            radius.ValueChanged+=delegate {var m=marks[role.SelectedIndex];if(m!=null){m.Radius=(double)radius.Value;RefreshMarks();}};
            label.TextChanged+=delegate {var m=marks[role.SelectedIndex];if(m!=null){m.Name=label.Text;RefreshMarks();}};
            canvas.PixelPicked+=(x,y)=>{marks[role.SelectedIndex]=new MoonMark {X=x,Y=y,Radius=(double)radius.Value,Name=label.Text.Trim()};RefreshMarks();};
            LoadFrame(path);
            if(prior!=null && string.Equals(prior.Reference,reference,StringComparison.OrdinalIgnoreCase)) {
                // Edit a copy, so cancelling does not mutate the accepted configuration.
                var copy=new JavaScriptSerializer().Deserialize<MutualConfig>(new JavaScriptSerializer().Serialize(prior));
                marks[0]=copy.Target;marks[1]=copy.Comparison;marks[2]=copy.Check;marks[3]=copy.Guide;RefreshMarks();
                radius.Value=(decimal)copy.Target.Radius;label.Text=copy.Target.Name??"";
            }
        }
        void LoadFrame(string path) {reference=Path.GetFullPath(path);frame=FieldImage.Read(reference);RefreshMarks();}
        void RefreshMarks() {
            var rows=marks.Select((m,i)=>m==null?null:new Measurement {id=new[]{"目标","比较","检验","导引"}[i]+(string.IsNullOrWhiteSpace(m.Name)?"":" · "+m.Name),kind=i==0?"target":i==3?"guide":"comparison",x_px=m.X,y_px=m.Y,aperture_radius=m.Radius}).Where(m=>m!=null).ToArray();
            var panel=new SkyPanel {stars=rows,asteroids=new Measurement[0],meta=new FrameMeta {shape=new[]{frame.Height,frame.Width}}};
            Views.Thumb(frame,panel,null);canvas.ShowPanel(panel);
            status.Text=Path.GetFileName(reference)+" · "+FieldImage.Utc(frame.Midpoint)+"\n选择上方角色后点击图像。实线是孔径；虚线是背景环（1.8–3 倍半径）。目标圈住整对卫星；比较与检验应为未参与事件的卫星。\n可用饱和行星作导引，不能作比较。增益留空时按 FITS 元数据估计；标记可保存复用。";
        }
    }
}
