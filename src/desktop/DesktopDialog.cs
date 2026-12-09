using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace OccultOUC
{
    internal static class DesktopDialog
    {
        static NightButton Button(string text, Action click)
        {
            var b = new NightButton { Text=text, AutoSize=true };
            b.Click += delegate { click(); };
            return b;
        }

        public static DialogResult Message(Form owner, Color? ink, string message, string title, bool confirm = false)
        {
            if (!ink.HasValue) return MessageBox.Show(owner,message,title,confirm ? MessageBoxButtons.YesNo : MessageBoxButtons.OK);
            using (var dialog = new ObservingForm { Text=title, Font=owner.Font, StartPosition=FormStartPosition.CenterParent,
                ShowInTaskbar=false, MinimizeBox=false, MaximizeBox=false, FormBorderStyle=FormBorderStyle.FixedDialog,
                AutoSize=true, AutoSizeMode=AutoSizeMode.GrowAndShrink, Padding=new Padding(12) }) {
                var layout=new FlowLayoutPanel { Dock=DockStyle.Fill, AutoSize=true, FlowDirection=FlowDirection.TopDown, WrapContents=false };
                layout.Controls.Add(new Label { Text=message, MaximumSize=new Size(520,0), AutoSize=true, Margin=new Padding(3,6,3,12) });
                var actions=new FlowLayoutPanel { AutoSize=true };
                var accept=Button(confirm?"是":"确定",()=>dialog.DialogResult=confirm?DialogResult.Yes:DialogResult.OK);
                actions.Controls.Add(accept); dialog.AcceptButton=accept;
                if (confirm) {
                    var cancel=Button("否",()=>dialog.DialogResult=DialogResult.No);
                    dialog.CancelButton=cancel; actions.Controls.Add(cancel);
                } else dialog.CancelButton=accept;
                layout.Controls.Add(actions); dialog.Controls.Add(layout);
                NightDisplay.Apply(dialog,ink);
                return dialog.ShowDialog(owner);
            }
        }

        public static Form FeedbackPrompt(Form owner, Color? ink, Action review)
        {
            var dialog=new ObservingForm { Text="测光完成", Font=owner.Font, ShowInTaskbar=false,
                MinimizeBox=false, MaximizeBox=false, FormBorderStyle=FormBorderStyle.FixedDialog,
                StartPosition=FormStartPosition.Manual, AutoSize=true, AutoSizeMode=AutoSizeMode.GrowAndShrink, Padding=new Padding(12) };
            var layout=new FlowLayoutPanel { Dock=DockStyle.Fill, AutoSize=true, FlowDirection=FlowDirection.TopDown, WrapContents=false };
            layout.Controls.Add(new Label { Text="测光结果已保存。现在填写掩星观测反馈表吗？",
                AutoSize=true, Margin=new Padding(3,6,3,12) });
            var actions=new FlowLayoutPanel { AutoSize=true };
            var accept=Button("填写反馈表",()=>{ dialog.Close(); review(); });
            var later=Button("稍后",dialog.Close);
            actions.Controls.Add(accept); actions.Controls.Add(later);
            dialog.AcceptButton=accept; dialog.CancelButton=later;
            layout.Controls.Add(actions); dialog.Controls.Add(layout);
            NightDisplay.Apply(dialog,ink);
            dialog.Load+=delegate {
                var area=Screen.FromControl(owner).WorkingArea;
                int x=owner.Left+(owner.Width-dialog.Width)/2, y=owner.Top+(owner.Height-dialog.Height)/2;
                dialog.Location=new Point(Math.Max(area.Left,Math.Min(x,area.Right-dialog.Width)),
                    Math.Max(area.Top,Math.Min(y,area.Bottom-dialog.Height)));
            };
            return dialog;
        }

        public static string Pick(Form owner, Color? ink, string title, string initial, string filter,
            bool folder=false, bool save=false, string defaultName=null)
        {
            string first = DesktopPreferences.DirectoryOf(initial);
            if (!ink.HasValue) {
                if (folder) using (var d=new FolderBrowserDialog { Description=title, SelectedPath=first, ShowNewFolderButton=save })
                    return d.ShowDialog(owner)==DialogResult.OK ? d.SelectedPath : null;
                using (FileDialog d = save ? (FileDialog)new SaveFileDialog() : new OpenFileDialog()) {
                    d.Title=title; d.Filter=filter; d.InitialDirectory=first; d.FileName=defaultName??""; d.RestoreDirectory=true;
                    return d.ShowDialog(owner)==DialogResult.OK ? d.FileName : null;
                }
            }
            using (var dialog = new ObservingForm { Text=title, Font=owner.Font, StartPosition=FormStartPosition.CenterParent,
                ShowInTaskbar=false, MinimizeBox=false, ClientSize=new Size(620,420), MinimumSize=new Size(420,280) }) {
                var layout=new TableLayoutPanel { Dock=DockStyle.Fill, Padding=new Padding(8), ColumnCount=1, RowCount=4 };
                layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
                layout.RowStyles.Add(new RowStyle(SizeType.AutoSize)); layout.RowStyles.Add(new RowStyle(SizeType.Percent,100));
                layout.RowStyles.Add(new RowStyle(SizeType.AutoSize)); layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                var address=new TextBox { Dock=DockStyle.Fill, AccessibleName="目录或文件路径" };
                var list=new ListBox { Dock=DockStyle.Fill, IntegralHeight=false, DrawMode=DrawMode.OwnerDrawFixed };
                var info=new Label { Dock=DockStyle.Fill, AutoSize=true };
                var actions=new FlowLayoutPanel { AutoSize=true, Dock=DockStyle.Fill };
                string current=null, chosen=null;
                var patterns=(filter??"").Split('|');
                string[] extensions=patterns.Length>1 ? patterns[1].Split(';').Select(p=>p.TrimStart('*')).ToArray() : new string[0];
                int generation=0;
                Action<string> navigate = async directory => {
                    int request=++generation;
                    try {
                        current=directory;
                        address.Text=directory==null?"":Path.Combine(directory,defaultName??"");
                        list.Items.Clear(); info.Text="正在读取目录…";
                        var items=await Task.Run(()=>directory==null ? Directory.GetLogicalDrives().Select(d=>(FileSystemInfo)new DirectoryInfo(d)).ToArray() :
                            new DirectoryInfo(directory).EnumerateFileSystemInfos()
                                .Where(f=>f is DirectoryInfo || (!folder && extensions.Contains(f.Extension,StringComparer.OrdinalIgnoreCase)))
                                .OrderByDescending(f=>f is DirectoryInfo).ThenBy(f=>f.Name,StringComparer.CurrentCultureIgnoreCase).ToArray());
                        if (dialog.IsDisposed || generation!=request) return;
                        list.BeginUpdate();
                        try { list.Items.AddRange(items); } finally { list.EndUpdate(); }
                        info.Text=directory??"选择驱动器";
                    } catch(Exception e) {
                        if (!dialog.IsDisposed && generation==request) info.Text=e.Message;
                    }
                };
                Action accept=()=> {
                    try {
                        if (string.IsNullOrWhiteSpace(address.Text)) return;
                        string path=Path.GetFullPath(Path.Combine(current??"",address.Text.Trim()));
                        if (!folder && Directory.Exists(path)) { navigate(path); return; }
                        if (!save && !(folder?Directory.Exists(path):File.Exists(path))) { info.Text="路径不存在，请重新选择。"; return; }
                        if (save && !folder) {
                            if (Path.GetExtension(path)=="" && extensions.Length>0) path+=extensions[0];
                            if (!Directory.Exists(Path.GetDirectoryName(path))) { info.Text="保存目录不存在。"; return; }
                            if (File.Exists(path) && Message(dialog,ink,"覆盖已有文件？",title,true)!=DialogResult.Yes) return;
                        }
                        if (folder && File.Exists(path)) { info.Text="请选择目录。"; return; }
                        chosen=path; dialog.DialogResult=DialogResult.OK;
                    } catch(Exception e) { info.Text=e.Message; }
                };
                list.DrawItem+=(s,e)=>{
                    e.Graphics.FillRectangle(Brushes.Black,e.Bounds);
                    if (e.Index<0 || e.Index>=list.Items.Count) return;
                    var item=(FileSystemInfo)list.Items[e.Index];
                    string text=item is DirectoryInfo?"["+item.Name+"]":item.Name;
                    TextRenderer.DrawText(e.Graphics,text,list.Font,e.Bounds,ink.Value,TextFormatFlags.VerticalCenter|TextFormatFlags.NoPrefix);
                    if ((e.State & DrawItemState.Selected)!=0) using (var pen=new Pen(ink.Value))
                        e.Graphics.DrawRectangle(pen,e.Bounds.X,e.Bounds.Y,e.Bounds.Width-1,e.Bounds.Height-1);
                };
                list.SelectedIndexChanged+=delegate {
                    var item=list.SelectedItem as FileSystemInfo;
                    if (item!=null) address.Text=item.FullName;
                };
                list.DoubleClick+=delegate {
                    var item=list.SelectedItem as FileSystemInfo;
                    if (item is DirectoryInfo) navigate(item.FullName); else if (item!=null) accept();
                };
                actions.Controls.Add(Button("上一级",()=>{var parent=current==null?null:Directory.GetParent(current);navigate(parent==null?null:parent.FullName);}));
                actions.Controls.Add(Button("驱动器",()=>navigate(null)));
                var ok=Button(folder?"选择目录":save?"保存":"打开",accept);
                var cancel=Button("取消",()=>dialog.DialogResult=DialogResult.Cancel);
                actions.Controls.Add(ok); actions.Controls.Add(cancel);
                dialog.AcceptButton=ok; dialog.CancelButton=cancel;
                layout.Controls.Add(address,0,0); layout.Controls.Add(list,0,1); layout.Controls.Add(info,0,2); layout.Controls.Add(actions,0,3);
                dialog.Controls.Add(layout); NightDisplay.Apply(dialog,ink);
                dialog.Shown+=delegate { navigate(first.Length==0?Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments):first); };
                return dialog.ShowDialog(owner)==DialogResult.OK ? chosen : null;
            }
        }
    }
}
