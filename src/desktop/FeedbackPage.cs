using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace OccultOUC
{
    internal sealed partial class FeedbackPage : UserControl
    {
        readonly Form owner;
        readonly Func<Color?> ink;
        readonly Func<string> resultRoot, sourcePath;
        readonly string profilePath, unassignedPath, data;
        readonly Timer saveTimer = new Timer();
        readonly Dictionary<string,string> profileChanges = new Dictionary<string,string>();
        readonly Dictionary<string,string> draftChanges = new Dictionary<string,string>();
        readonly Dictionary<string,Control> editors = new Dictionary<string,Control>();
        readonly Label status = new Label { AutoSize=true, Dock=DockStyle.Fill, Padding=new Padding(3,5,3,5), AutoEllipsis=true };
        readonly Panel scroll = new Panel { Dock=DockStyle.Fill, AutoScroll=true };
        readonly ComboBox candidate=new NightComboBox {DropDownStyle=ComboBoxStyle.DropDownList,Width=420,AccessibleName="测光候选"};
        readonly ComboBox contactPair=new NightComboBox {DropDownStyle=ComboBoxStyle.DropDownList,Width=100,AccessibleName="接触对"};
        readonly Button current, browse, export, saveAs;
        readonly Label saveState = new Label { AutoSize=true, Anchor=AnchorStyles.Left, Text="修改会自动保存" };
        Dictionary<string,string> profile;
        FeedbackObservation observation;
        string available, pendingReview, queued, previousChinese;
        bool filling, loading, exporting, starEdited, manualEnglish;
        int generation, starEdits;
        string automaticRuwe;
        Task gaia = Task.FromResult(0);

        public FeedbackPage(Form owner, Func<Color?> ink, string settingsPath, string data, Func<string> resultRoot, Func<string> sourcePath)
        {
            this.owner=owner; this.ink=ink; this.data=data; this.resultRoot=resultRoot; this.sourcePath=sourcePath;
            profilePath=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(settingsPath)), "feedback-profile.json");
            unassignedPath=Path.Combine(Path.GetDirectoryName(profilePath),"feedback-form.json");
            saveTimer.Tick+=delegate { FlushChanges(); };
            Dock=DockStyle.Fill;
            var layout=new TableLayoutPanel { Dock=DockStyle.Fill, ColumnCount=1, RowCount=3, Padding=new Padding(7) };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize)); layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            var bar=new FlowLayoutPanel { Dock=DockStyle.Fill, AutoSize=true };
            current=ActionButton("载入最近测光", () => OpenResult(available));
            browse=ActionButton("打开已有结果…", Browse);
            export=ActionButton("生成反馈表", () => Export(false));
            saveAs=ActionButton("另存为…", () => Export(true));
            contactPair.Items.AddRange(new[]{"D1 / R1","D2 / R2"});
            candidate.SelectedIndexChanged+=delegate {SwitchCandidate(false);};
            contactPair.SelectedIndexChanged+=delegate {SwitchCandidate(true);};
            bar.Controls.AddRange(new Control[]{export,saveAs,browse,current,candidate,contactPair,saveState});
            bar.Controls.Add(ActionButton("联网补全观测条件", FetchConditions));
            bar.Controls.Add(ActionButton("带入曲线预报", ImportPrediction));
            layout.Controls.Add(bar,0,0); layout.Controls.Add(status,0,1); layout.Controls.Add(scroll,0,2);
            Controls.Add(layout);

            var body=new TableLayoutPanel { Dock=DockStyle.Top, AutoSize=true, ColumnCount=2, RowCount=1 };
            var columns=new TableLayoutPanel[2];
            for (int i=0;i<2;i++) {
                body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));
                columns[i]=new TableLayoutPanel { Dock=DockStyle.Top, AutoSize=true, ColumnCount=1, RowCount=0, Margin=new Padding(3) };
                columns[i].ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
                body.Controls.Add(columns[i],i,0);
            }
            foreach (var section in FeedbackSection.All) {
                var column=columns[section.Common?0:1];
                column.Controls.Add(Section(section),0,column.RowCount++);
            }
            scroll.Controls.Add(body);
            try { profile=FeedbackFields.ReadSaved(profilePath); }
            catch (Exception e) { profile=new Dictionary<string,string>(); status.Text="无法读取常用资料："+e.Message; }
            available=SavedFolder("recent_result");
            pendingReview=SavedFolder("last_result") ?? available;
            if (available==null) available=pendingReview;
            Dictionary<string,string> unassigned=null;
            try { unassigned=FeedbackFields.ReadSaved(unassignedPath); }
            catch (Exception e) { status.Text="无法读取上次填写："+e.Message; }
            Fill(null,unassigned);
            if (status.Text.Length==0) status.Text="可先填写观测人和设备资料，也可以打开已有测光结果。";
            Buttons();
        }

        static Button ActionButton(string text, Action action)
        {
            var b=new NightButton { Text=text, AutoSize=true, AutoSizeMode=AutoSizeMode.GrowAndShrink };
            b.Click+=delegate { action(); }; return b;
        }

        string SavedFolder(string key)
        {
            string folder=FeedbackFields.Get(profile,key);
            return Directory.Exists(folder) && File.Exists(Path.Combine(folder,"result.json")) ? folder : null;
        }

        Control Section(FeedbackSection section)
        {
            var group=new GroupBox { Text=section.Title, AutoSize=true, Dock=DockStyle.Top, Padding=new Padding(8,6,8,7) };
            var grid=new TableLayoutPanel { AutoSize=true, Dock=DockStyle.Top, ColumnCount=2, RowCount=section.Fields.Length };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            for (int i=0;i<section.Fields.Length;i++) {
                string[] field=section.Fields[i]; string key=field[0];
                Control edit;
                if (field.Length>2) {
                    var combo=new NightComboBox { DropDownStyle=ComboBoxStyle.DropDownList };
                    combo.Items.Add(""); combo.Items.AddRange(field.Skip(2).ToArray()); edit=combo;
                } else {
                    bool longText=key=="B61" || key=="J26";
                    edit=new NightEntry { Multiline=longText, Height=longText?44:24 };
                }
                edit.Dock=DockStyle.Fill; edit.AccessibleName=field[1]; editors[key]=edit;
                int timeEdited=-1;
                edit.TextChanged+=delegate {
                    if (filling) return;
                    if (observation!=null) SetProfile("last_result",observation.Folder);
                    Record(key,edit.Text,section.Common);
                    EditedCondition(key);
                    if (key=="C7") ChineseChanged(edit.Text);
                    if (key=="C8") {
                        manualEnglish=true;
                        Record("C7",editors["C7"].Text,true);
                        Record("manual_english","1",true);
                        ObserverNames.Remember(editors["C7"].Text,edit.Text,SetProfile);
                    }
                    if (key=="C37" || key=="C39") {
                        starEdits++; starEdited=true;
                        Record("manual_gaia","1",false);
                        if (key=="C37" && automaticRuwe!=null && editors["C39"].Text==automaticRuwe)
                            editors["C39"].Text="";
                        automaticRuwe=null;
                    }
                    if (key=="Outcome") ContactControls();
                    if (key=="Ingress" || key=="Egress") {
                        timeEdited=generation;
                        string row=key=="Ingress"?"55":"56";
                        editors["K"+row].Text=""; editors["L"+row].Text="";
                        if (observation!=null && editors["G57"].Text==FeedbackFields.Get(observation.Values,"G57"))
                            editors["G57"].Text="人工复核接触时刻";
                    }
                };
                if (key=="Ingress" || key=="Egress") edit.Leave+=delegate {
                    if (timeEdited!=generation || filling) return;
                    timeEdited=-1;
                    if (observation==null || edit.Text.Trim().Length==0) return;
                    string row=key=="Ingress"?"55":"56";
                    try {
                        DateTime day;
                        DateTime? date=DateTime.TryParse(editors["C28"].Text, FieldImage.Inv,
                            System.Globalization.DateTimeStyles.None, out day) ? (DateTime?)day : null;
                        DateTime time=FeedbackFields.ParseTime(edit.Text.Trim(),field[1],date);
                        string file; double? bound=observation.MeasureContact(key,time,out file);
                        if (editors["L"+row].Text.Length==0) editors["L"+row].Text=file;
                        if (editors["K"+row].Text.Length==0 && bound.HasValue)
                            editors["K"+row].Text=bound.Value.ToString("0.######",FieldImage.Inv);
                    } catch (ArgumentException) { }
                };
                if(key=="G32")edit.Leave+=delegate{RememberSky();};
                if(key=="C19"||key=="C20")edit.Leave+=delegate{RestoreSky();};
                grid.Controls.Add(new Label { Text=field[1], AutoSize=true, Anchor=AnchorStyles.Left },0,i);
                grid.Controls.Add(edit,1,i);
            }
            group.Controls.Add(grid); return group;
        }

        void ContactControls()
        {
            bool positive=editors["Outcome"].Text=="见掩";
            foreach (string key in new[]{"Ingress","Egress","K55","L55","K56","L56","G57"})
                editors[key].Enabled=positive;
        }

        string DraftKey(string key) {
            return observation!=null && FeedbackObservation.LocalFields.Contains(key)?"event/"+observation.Token+"/"+key:key;
        }
        void SwitchCandidate(bool pairChanged) {
            if(loading||exporting||filling||observation==null||candidate.SelectedIndex<0)return;
            if(!FlushChanges()){
                filling=true;try{candidate.SelectedIndex=observation.Index;contactPair.SelectedIndex=observation.Pair;}finally{filling=false;}return;
            }
            var draft=FeedbackFields.ReadSaved(Path.Combine(observation.Folder,FeedbackFields.DraftName));
            var selected=observation.Events[candidate.SelectedIndex];
            observation.Select(candidate.SelectedIndex,pairChanged?contactPair.SelectedIndex:
                selected.contacts_utc!=null&&selected.contacts_utc.Length==4?-1:0);
            ApplyChoice(observation,draft);draftChanges["selection"]=observation.Token;ScheduleSave();
        }
        void ApplyChoice(FeedbackObservation obs,Dictionary<string,string> draft) {
            filling=true;
            try {candidate.SelectedIndex=obs.Index;contactPair.SelectedIndex=obs.Pair;
                contactPair.Visible=obs.FourContacts.Length!=0;}
            finally{filling=false;}
            var fields=new Dictionary<string,string>(draft);
            foreach(string key in FeedbackObservation.LocalFields) {
                string value; fields.Remove(key);
                if(draft.TryGetValue(DraftKey(key),out value))fields[key]=value;
                else if(key!="Outcome"&&obs.Events.Length<=1&&obs.Index<=0&&obs.Pair==0&&draft.TryGetValue(key,out value))fields[key]=value;
            }
            Fill(obs,fields);
        }
        void Buttons()
        {
            bool ready=!loading && !exporting;
            candidate.Visible=observation!=null&&observation.Events.Length>0;candidate.Enabled=contactPair.Enabled=ready;
            contactPair.Visible=observation!=null&&observation.FourContacts.Length!=0;
            current.Enabled=ready && available!=null; browse.Enabled=export.Enabled=ready;
            saveAs.Visible=observation!=null; saveAs.Enabled=scroll.Enabled=ready;
        }

        public void OfferResult(string folder)
        {
            available=pendingReview=Path.GetFullPath(folder);
            SetProfile("recent_result",available);
            SetProfile("last_result",available);
            if (profileChanges.Count!=0) ScheduleSave();
            Buttons();
        }

        public void ActivateResult()
        {
            if (pendingReview!=null) OpenResult(pendingReview);
        }

        void Fill(FeedbackObservation obs, Dictionary<string,string> draft)
        {
            var initial=FeedbackFields.Initial();
            foreach (var section in FeedbackSection.All.Where(s=>s.Common))
                foreach (var f in section.Fields) if (profile.ContainsKey(f[0])) initial[f[0]]=profile[f[0]];
            if (obs!=null) foreach (var kv in obs.Values) initial[kv.Key]=kv.Value;
            if (profile.ContainsKey("C7")) initial["C7"]=profile["C7"];
            if (draft!=null) foreach (var kv in draft) initial[kv.Key]=kv.Value;
            string chinese=FeedbackFields.Get(initial,"C7");
            var names=draft!=null && (draft.ContainsKey("C7") || draft.ContainsKey("C8")) ? draft : profile;
            string saved=FeedbackFields.Get(names,"C8"), suggested=ObserverNames.Suggest(chinese,profile);
            bool paired=FeedbackFields.Get(names,"C7")==chinese;
            manualEnglish=paired && (FeedbackFields.Get(names,"manual_english")=="1" ||
                !names.ContainsKey("manual_english") && saved.Length!=0 && saved!=suggested);
            initial["C8"]=paired && (saved.Length!=0 || manualEnglish) ? saved : suggested;
            previousChinese=chinese;
            filling=true;
            try {
                foreach (var kv in editors) kv.Value.Text=FeedbackFields.Get(initial,kv.Key);
                ContactControls();
            } finally { filling=false; }
            RestoreSources(initial,draft);
            RestoreSky();
            starEdited=draft!=null && FeedbackFields.Get(draft,"manual_gaia")=="1";
            automaticRuwe=draft!=null && !starEdited ? FeedbackFields.Get(draft,"C39") : null;
        }

        void ChineseChanged(string chinese)
        {
            string english=editors["C8"].Text;
            if (!ObserverNames.People(previousChinese).SequenceEqual(ObserverNames.People(chinese))) {
                if (manualEnglish) ObserverNames.Remember(previousChinese,english,SetProfile);
                english=ObserverNames.Suggest(chinese,profile);
                filling=true;
                try { editors["C8"].Text=english; } finally { filling=false; }
                manualEnglish=false;
            }
            Record("C8",english,true);
            Record("manual_english",manualEnglish?"1":"0",true);
            previousChinese=chinese;
        }

        Dictionary<string,string> Inputs()
        {
            var fields=editors.ToDictionary(kv=>kv.Key,kv=>kv.Value.Text.Trim());
            foreach(var kv in origins)fields["source/"+kv.Key]=kv.Value;
            return fields;
        }

        void Browse()
        {
            string path=DesktopDialog.Pick(owner,ink(),"打开测光结果 result.json",observation==null?resultRoot():observation.Folder,"测光结果 (result.json)|*.json");
            if (path==null) return;
            if (!Path.GetFileName(path).Equals("result.json",StringComparison.OrdinalIgnoreCase)) { status.Text="请选择测光结果目录中的 result.json。"; return; }
            OpenResult(Path.GetDirectoryName(path));
        }

        async void OpenResult(string folder)
        {
            if (folder==null) return;
            pendingReview=null;
            if (loading || exporting) { queued=folder; return; }
            if (!FlushChanges()) return;
            conditionVersion++;
            int version=++generation;
            loading=true; Buttons(); status.Text="正在读取逐帧观测数据…";
            try {
                var obs=await Task.Run(()=>FeedbackObservation.Load(folder,data));
                string draftError=null;
                var draft=new Dictionary<string,string>();
                try { draft=FeedbackFields.ReadSaved(Path.Combine(folder,FeedbackFields.DraftName)); }
                catch (Exception e) { draftError=e.Message; }
                if (IsDisposed || version!=generation) return;
                observation=obs;candidate.Items.Clear();candidate.Items.AddRange(obs.Events);
                string[] selection=FeedbackFields.Get(draft,"selection").Split('-');int index,pair;
                if(selection.Length==2&&int.TryParse(selection[0],out index)&&int.TryParse(selection[1],out pair)&&
                    index>=1&&index<=obs.Events.Length&&pair>=0&&pair<=2)obs.Select(index-1,pair-1);
                ApplyChoice(obs,draft);
                SetProfile("last_result",Path.GetFullPath(folder));
                if (profileChanges.Count!=0) ScheduleSave();
                status.Text=(draft.Count!=0 ? "已恢复本次填写　" : obs.Values["Outcome"]=="见掩"
                    ? "已带入首选候选的接触时刻　" : "请复核候选并确认观测结论　")+folder;
                if (draftError!=null) status.Text+="　草稿读取失败："+draftError;
                gaia=Lookup(obs,version,starEdits);
            } catch (Exception e) { if (!IsDisposed) status.Text="无法载入观测反馈表："+e.Message; }
            finally {
                if (!IsDisposed && version==generation) {
                    loading=false; Ready();
                    if (!loading && Visible && editors["C7"].Text.Length==0) editors["C7"].Focus();
                }
            }
        }

        void Ready()
        {
            Buttons();
            if (queued==null) return;
            string folder=queued; queued=null;
            if (observation==null || !string.Equals(observation.Folder,folder,StringComparison.OrdinalIgnoreCase))
                OpenResult(folder);
        }

        async Task Lookup(FeedbackObservation obs, int version, int edits)
        {
            if (obs.TargetSky==null || starEdited || editors["C37"].Text.Length!=0 || editors["C39"].Text.Length!=0) return;
            var request=Task.Run(()=>FeedbackGaia.Lookup(obs.TargetSky));
            if (await Task.WhenAny(request,Task.Delay(FeedbackGaia.TimeoutMs))!=request) return;
            FeedbackGaia match=await request;
            if (IsDisposed || match==null || version!=generation || edits!=starEdits) return;
            filling=true;
            try { editors["C37"].Text=match.Id; editors["C39"].Text=match.Ruwe; automaticRuwe=match.Ruwe; }
            finally { filling=false; }
            Record("C37",match.Id,false); Record("C39",match.Ruwe,false);
        }

        void CheckOutput(string folder)
        {
            if (observation!=null) ObservationPaths.CheckOutput(observation.Source,folder);
            string active=sourcePath().Trim();
            if (Directory.Exists(active) || File.Exists(active)) ObservationPaths.CheckOutput(active,folder);
        }

        void SetProfile(string key, string value)
        {
            string old;
            if (profile.TryGetValue(key,out old) ? old==value : value==null) return;
            if (value==null) profile.Remove(key); else profile[key]=value;
            profileChanges[key]=value;
        }

        void Record(string key, string value, bool common)
        {
            if (common) SetProfile(key,value);
            if (observation!=null || !common) draftChanges[DraftKey(key)]=value;
            ScheduleSave();
        }

        void ScheduleSave()
        {
            saveState.Text="正在自动保存…";
            saveTimer.Stop(); saveTimer.Interval=650; saveTimer.Start();
        }

        public bool FlushChanges()
        {
            saveTimer.Stop();
            if (profileChanges.Count==0 && draftChanges.Count==0) return true;
            string failure=null;
            if (profileChanges.Count!=0) try {
                CheckOutput(Path.GetDirectoryName(profilePath));
                profile=FeedbackFields.UpdateSaved(profilePath,profileChanges);
                profileChanges.Clear();
            } catch (Exception e) { failure=e.Message; }
            if (draftChanges.Count!=0) try {
                string path=observation==null ? unassignedPath : Path.Combine(observation.Folder,FeedbackFields.DraftName);
                CheckOutput(Path.GetDirectoryName(path));
                FeedbackFields.UpdateSaved(path,draftChanges);
                draftChanges.Clear();
            } catch (Exception e) { failure=e.Message; }
            if (failure!=null) {
                saveState.Text="自动保存失败："+failure;
                saveTimer.Interval=5000; saveTimer.Start();
                return false;
            }
            saveState.Text="已自动保存";
            return true;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) saveTimer.Dispose();
            base.Dispose(disposing);
        }

        async void Export(bool choosePath)
        {
            if (loading || exporting) return;
            exporting=true; Buttons();
            try {
                FlushChanges();
                var cells=FeedbackFields.Cells(Inputs(),observation);
                string id=cells.ContainsKey("C44") ? ((double)cells["C44"]).ToString("0",FieldImage.Inv) : "";
                string date=cells.ContainsKey("C28") ? ((DateTime)cells["C28"]).ToString("yyyyMMdd",FieldImage.Inv)+"_" : "";
                string name=date+(id.Length==0?"":id+"_")+(observation!=null&&observation.Events.Length>1?"候选"+observation.Token+"_":"")+"掩星观测反馈表.xlsx";
                bool automaticPath=observation!=null && !choosePath;
                string path=automaticPath ? Path.Combine(observation.Folder,name) :
                    DesktopDialog.Pick(owner,ink(),"保存观测反馈表",observation==null?resultRoot():observation.Folder,
                        "Excel 工作簿|*.xlsx",false,true,name);
                if (path==null) return;
                CheckOutput(Path.GetDirectoryName(path));
                if (!gaia.IsCompleted) {
                    status.Text="正在生成反馈表…";
                    await gaia;
                    if (IsDisposed) return;
                }
                path=FeedbackWorkbook.Save(path,FeedbackFields.Cells(Inputs(),observation),automaticPath);
                if (observation!=null) {
                    // Keep the reviewed form with its observation, including fields supplied by the FITS headers.
                    foreach (var kv in Inputs()) draftChanges[DraftKey(kv.Key)]=kv.Value;
                    draftChanges["manual_english"]=manualEnglish?"1":"0";
                    draftChanges["manual_gaia"]=starEdited?"1":"0";
                }
                FlushChanges();
                status.Text="反馈表已生成　"+path;
            } catch (Exception e) { if (!IsDisposed) status.Text="无法生成反馈表："+e.Message; }
            finally { if (!IsDisposed) { exporting=false; Ready(); } }
        }
    }
}
