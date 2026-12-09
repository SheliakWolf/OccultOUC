using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Xml.Linq;

namespace OccultOUC
{
    internal static class FeedbackUiRegression
    {
        const BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic;

        static void Check(bool condition,string message)
        {
            if (!condition) throw new Exception(message);
        }

        static T Field<T>(object instance,string name)
        {
            return (T)instance.GetType().GetField(name,Private).GetValue(instance);
        }

        static async Task Until(Func<bool> condition,string message)
        {
            var timer=Stopwatch.StartNew();
            while (!condition()) {
                if (timer.Elapsed.TotalSeconds>90) throw new TimeoutException(message);
                await Task.Delay(40);
            }
        }

        // Drive the same terminal event that the engine posts into the desktop.
        static void Complete(MainForm form,string folder)
        {
            Field<Queue<EngineEvent>>(form,"messages").Enqueue(new EngineEvent {kind="done",text=folder});
            typeof(MainForm).GetMethod("Drain",Private).Invoke(form,null);
        }

        static MainForm Open(string exe,string settings)
        {
            var form=new MainForm(exe,settings) { ShowInTaskbar=false, Opacity=0, StartPosition=FormStartPosition.Manual,
                Location=new Point(-20000,-20000) };
            form.Show();
            return form;
        }

        static async Task Loaded(FeedbackPage page,string folder)
        {
            await Until(delegate {
                var obs=Field<FeedbackObservation>(page,"observation");
                return obs!=null && obs.Folder==folder && !Field<bool>(page,"loading");
            },"load "+folder+" / "+Field<Label>(page,"status").Text);
        }

        static async Task Exercise(string root,string fixture,string exe,string raw)
        {
            string first=Path.Combine(root,"review-first"), second=Path.Combine(root,"review-second");
            foreach (string dest in new[]{first,second}) {
                Directory.CreateDirectory(dest);
                foreach (string name in new[]{"result.json","frames.csv"}) File.Copy(Path.Combine(fixture,name),Path.Combine(dest,name));
            }
            string profileDir=Path.Combine(root,"observer"), settings=Path.Combine(profileDir,"settings.json");
            FeedbackFields.Save(Path.Combine(profileDir,"feedback-profile.json"),new Dictionary<string,string>{
                {"C7","欧阳小明"},{"C8","Ming Ouyang"}});
            using (var form=Open(exe,settings)) {
                Field<TabControl>(form,"pages").SelectedIndex=1;
                var edits=Field<Dictionary<string,Control>>(Field<FeedbackPage>(form,"feedback"),"editors");
                Check(edits["C8"].Text=="Ming Ouyang","legacy manual English retained");
                edits["B61"].Text="待关联备注"; edits["C19"].Text="-";
                form.Close();
            }
            using (var form=Open(exe,settings)) {
                var pages=Field<TabControl>(form,"pages");
                pages.SelectedIndex=1;
                var edits=Field<Dictionary<string,Control>>(Field<FeedbackPage>(form,"feedback"),"editors");
                Check(edits["B61"].Text=="待关联备注" && edits["C19"].Text=="-","standalone draft and partial entry restored");
                edits["C19"].Text=""; pages.SelectedIndex=0;
                string empty=Directory.CreateDirectory(Path.Combine(root,"empty-scan")).FullName;
                File.WriteAllText(Path.Combine(empty,"lightcurve.csv"),"file,mid_UTC,time_source,exposure_s\r\n");
                Complete(form,empty);
                Check(Field<Form>(form,"feedbackPrompt")==null,"idle scan with zero exposures");
                Complete(form,first);
                var prompt=Field<Form>(form,"feedbackPrompt");
                Check(prompt!=null && prompt.Visible && pages.SelectedIndex==0,"automatic question on completion");
                prompt.CancelButton.PerformClick();
                Check(Field<Form>(form,"feedbackPrompt")==null && pages.SelectedIndex==0 &&
                    !Directory.GetFiles(first,"*.xlsx").Any(),"later leaves workbook and screen untouched");
                form.Close();
            }
            using (var form=Open(exe,settings)) {
                var pages=Field<TabControl>(form,"pages");
                var page=Field<FeedbackPage>(form,"feedback");
                var edits=Field<Dictionary<string,Control>>(page,"editors");
                pages.SelectedIndex=1; await Loaded(page,first);
                Check(edits["B61"].Text=="" && !Directory.GetFiles(first,"*.xlsx").Any(),"deferred review survives restart");
                pages.SelectedIndex=0;
                if (raw==null) Complete(form,first);
                else {
                    var input=Field<Dictionary<string,TextBox>>(form,"entries");
                    input["source"].Text=raw; input["dest"].Text=Path.Combine(root,"measured");
                    input["q"].Text="468861"; input["x"].Text="350"; input["y"].Text="268";
                    Field<CheckBox>(form,"live").Checked=false;
                    Field<Button>(form,"start").PerformClick();
                    await Until(()=>Field<EngineSession>(form,"session")==null,"finish real FITS photometry");
                    first=Field<string>(form,"output");
                    Check(first!=null && File.Exists(Path.Combine(first,"result.json")),"real sequence saved");
                }
                var prompt=Field<Form>(form,"feedbackPrompt");
                Check(prompt!=null && pages.SelectedIndex==0,"confirmation precedes review");
                prompt.AcceptButton.PerformClick();
                await Loaded(page,first);
                Check(pages.SelectedIndex==1 && !Directory.GetFiles(first,"*.xlsx").Any(),"review before generation");
                edits["C7"].Text="张山 李诗";
                Check(edits["C8"].Text=="Shan Zhang, Shi Li","two Chinese observers in requested format");
                edits["C8"].Text="Sam Chang, Shih Lee";
                edits["C7"].Text="李诗 王小明 欧阳小明 张山";
                Check(edits["C8"].Text=="Shih Lee, Xiaoming Wang, Ming Ouyang, Sam Chang","personal spellings after reorder and addition");
                edits["C7"].Text="张山 李诗";
                if(raw==null){
                    var list=Field<ComboBox>(page,"candidate");int original=list.SelectedIndex;
                    edits["B61"].Text="候选独立草稿";edits["Outcome"].Text="见掩";
                    list.SelectedIndex=0;Check(edits["B61"].Text==""&&edits["Outcome"].Text=="待确认","switch clears confirmation and notes");
                    Field<Button>(page,"export").PerformClick();Check(Directory.GetFiles(first,"*.xlsx").Length==0,"pending candidate blocks export");
                    list.SelectedIndex=original;Check(edits["B61"].Text=="候选独立草稿"&&edits["Outcome"].Text=="见掩","switch restores candidate edits");
                }
                edits["Outcome"].Text="未见掩"; edits["C9"].Text="海边台站"; edits["B61"].Text="第一场备注";
                string draft=Path.Combine(first,FeedbackFields.DraftName);
                string profile=Path.Combine(profileDir,"feedback-profile.json");
                await Until(()=>FeedbackFields.ReadSaved(draft).Any(v=>v.Key.EndsWith("/B61")&&v.Value=="第一场备注") &&
                    FeedbackFields.Get(FeedbackFields.ReadSaved(profile),"C8")=="Sam Chang, Shih Lee","debounced autosave");
                Check(!Directory.GetFiles(first,"*.xlsx").Any(),"autosave only creates a draft");
                Field<Button>(page,"export").PerformClick();
                await Until(()=>Directory.GetFiles(first,"*.xlsx").Length==1,"generate first workbook");
                string path=Directory.GetFiles(first,"*.xlsx").Single();
                using (var zip=ZipFile.OpenRead(path))
                using (var stream=zip.GetEntry("xl/worksheets/sheet1.xml").Open()) {
                    XNamespace ns="http://schemas.openxmlformats.org/spreadsheetml/2006/main";
                    var cells=XDocument.Load(stream).Descendants(ns+"c").ToDictionary(c=>(string)c.Attribute("r"),c=>c.Value);
                    Check(cells["C7"]=="张山 李诗" && cells["C8"]=="Sam Chang, Shih Lee","exported manual spelling");
                }
                var firstBytes=File.ReadAllBytes(path);
                edits["B61"].Text="第一场修改"; Field<Button>(page,"export").PerformClick();
                await Until(()=>Directory.GetFiles(first,"*.xlsx").Length==2,"generate another workbook");
                Check(firstBytes.SequenceEqual(File.ReadAllBytes(path)),"earlier report preserved");
                Complete(form,second);
                Field<Form>(form,"feedbackPrompt").AcceptButton.PerformClick(); await Loaded(page,second);
                Check(edits["C8"].Text=="Sam Chang, Shih Lee" && edits["C9"].Text=="海边台站" && edits["B61"].Text=="",
                    "common fields reused and observation-specific notes isolated");
                edits["C8"].Text=""; edits["B61"].Text="第二场备注";
                form.Close();
            }
            using (var form=Open(exe,settings)) {
                var page=Field<FeedbackPage>(form,"feedback"); Field<TabControl>(form,"pages").SelectedIndex=1;
                await Loaded(page,second);
                var edits=Field<Dictionary<string,Control>>(page,"editors");
                Check(edits["C7"].Text=="张山 李诗" && edits["C8"].Text=="" && edits["B61"].Text=="第二场备注",
                    "last draft, explicit blank and rapid close restored");
                page.OfferResult(first); page.ActivateResult(); await Loaded(page,first);
                Check(edits["C8"].Text=="Sam Chang, Shih Lee" && edits["B61"].Text=="第一场修改","original observation restored");
                form.Close();
            }
        }

        public static void Run(string root,string fixture,string exe,string raw)
        {
            Application.EnableVisualStyles();
            Control.CheckForIllegalCrossThreadCalls=true;
            Exception failure=null;
            using (var loop=new ApplicationContext()) {
                EventHandler start=null;
                start=async delegate {
                    Application.Idle-=start;
                    try { await Exercise(root,fixture,exe,raw); }
                    catch (Exception e) { failure=e; }
                    finally { loop.ExitThread(); }
                };
                Application.Idle+=start;
                Application.Run(loop);
            }
            if (failure!=null) throw new Exception("feedback UI",failure);
        }
    }
}
