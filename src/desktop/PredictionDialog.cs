using System;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace OccultOUC {
    internal sealed class PredictionDialog : Form {
        readonly TextBox input=new TextBox{Multiline=true,Dock=DockStyle.Fill,ScrollBars=ScrollBars.Vertical,MaxLength=ShortRequest.Limit};
        readonly ComboBox events=new NightComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Dock=DockStyle.Top};
        readonly Label status=new Label{Dock=DockStyle.Bottom,Height=38,Text="粘贴 OWC 事件链接或预报文本，也可打开 Occult XML。"};
        readonly Button parse=new NightButton{Text="解析",AutoSize=true}, apply=new NightButton{Text="采用预报",Enabled=false,AutoSize=true};
        readonly CheckBox fill=new CheckBox{Text="反馈表预填星与小行星",Checked=true,AutoSize=true};
        public Prediction Selected {get;private set;}
        internal static Uri EventUri(string text){
            if(text.StartsWith("cloud.occultwatcher.net/",StringComparison.OrdinalIgnoreCase))text="https://"+text;
            Uri u;
            if(!Uri.TryCreate(text,UriKind.Absolute,out u)||u.Host!="cloud.occultwatcher.net"||!u.IsDefaultPort||u.UserInfo!=""||
                !(u.Scheme=="http"||u.Scheme=="https")||!u.AbsolutePath.StartsWith("/event/")||u.AbsolutePath.Length<=7)return null;
            return new UriBuilder(u){Scheme="https",Port=-1}.Uri;
        }
        public PredictionDialog(){
            Text="导入掩星预报";StartPosition=FormStartPosition.CenterParent;ClientSize=new Size(660,370);
            var bar=new FlowLayoutPanel{AutoSize=true,Dock=DockStyle.Bottom};
            var xml=new NightButton{Text="打开 XML…",AutoSize=true};
            bar.Controls.AddRange(new Control[]{parse,xml,fill,apply});
            Controls.Add(input);Controls.Add(events);Controls.Add(status);Controls.Add(bar);
            input.TextChanged+=delegate{events.Items.Clear();apply.Enabled=false;};
            parse.Click+=async delegate{await Read(null);};
            xml.Click+=async delegate{
                using(var picker=new OpenFileDialog{Filter="Occult XML|*.xml;*.ocelmnt;*.occelmnt|所有文件|*.*"}){
                    if(picker.ShowDialog(this)==DialogResult.OK)await Read(picker.FileName);
                }
            };
            apply.Click+=delegate{Selected=(Prediction)events.SelectedItem;Selected.Prefill=fill.Checked;DialogResult=DialogResult.OK;};
            events.SelectedIndexChanged+=delegate{apply.Enabled=events.SelectedIndex>=0;};
        }
        int generation;
        async Task Read(string path){
            int version=++generation;string body=input.Text.Trim();var uri=EventUri(body);
            events.Items.Clear();apply.Enabled=false;status.Text="正在解析…";input.ReadOnly=true;parse.Enabled=false;
            try{
                if(path==null&&uri!=null){
                    body=await ShortRequest.Get(uri);
                    if(body==null)throw new IOException("OWC 页面不可用或请求超时");
                }
                var choices=await Task.Run(()=>{
                    if(path!=null){
                        using(var file=File.OpenRead(path)){
                            if(file.Length>ShortRequest.Limit)throw new InvalidDataException("XML 超过 2 MiB，请导出单次事件");
                            using(var r=new StreamReader(file))body=r.ReadToEnd();
                        }
                    }
                    return Prediction.Parse(body);
                });
                if(IsDisposed||version!=generation)return;
                events.Items.AddRange(choices);events.SelectedIndex=0;status.Text=choices.Length+" 个预报，请核对目标、UTC 和时长。";
            }catch(Exception e){if(!IsDisposed&&version==generation)status.Text=e.Message+"。可改为粘贴预报文本或导入 Occult XML。";}
            finally{if(!IsDisposed&&version==generation){parse.Enabled=true;input.ReadOnly=false;}}
        }
    }
}
