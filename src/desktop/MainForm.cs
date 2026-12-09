using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace OccultOUC
{
    internal sealed class MainForm : ObservingForm
    {
        readonly TableLayoutPanel settings = new TableLayoutPanel(), images = new TableLayoutPanel();
        readonly Dictionary<string, TextBox> entries = new Dictionary<string, TextBox>();
        readonly CheckBox live = new NightCheckBox { Text = "实时扫描并叠加", AutoSize = true };
        readonly CheckBox report = new NightCheckBox { Text = "生成图文报告", AutoSize = true };
        readonly CheckBox advanced = new NightCheckBox { Text = "手动目标与测光参数", AutoSize = true };
        readonly ComboBox observation = new NightComboBox {DropDownStyle=ComboBoxStyle.DropDownList,Dock=DockStyle.Fill};
        readonly ComboBox appearance = new NightComboBox {DropDownStyle=ComboBoxStyle.DropDownList,Width=115};
        readonly BrightnessSlider brightness = new BrightnessSlider { Minimum=24, Maximum=160, TickStyle=TickStyle.None, AutoSize=false, Width=108, Height=25, SmallChange=2, LargeChange=10, AccessibleName="夜间亮度" };
        readonly Label brightnessLabel = Caption("亮度");
        readonly Label stageLabel = Caption("就绪"), curveLabel = Caption("目标光变 · 等待开始测光");
        readonly WorkMeter progressBar = new WorkMeter();
        readonly Stopwatch elapsed = new Stopwatch();
        readonly string preferencesPath;
        readonly DesktopPreferences preferences;
        Color? Ink { get { return NightDisplay.Ink(appearance.SelectedIndex, brightness.Value); } }
        bool stopping;
        string stage, diagnosis;
        long processed, total;
        readonly FlowLayoutPanel mutualBar=new FlowLayoutPanel {AutoSize=true,Dock=DockStyle.Fill};
        MutualConfig mutualConfig;
        bool Mutual {get{return observation.SelectedIndex==1;}}
        readonly Button applyRadius, reviewRadius;
        double? suggestedRadius;
        readonly Button start, stop, results, referenceFile, singleFile, openCurve, openReport;
        readonly SkyCanvas[] canvases = { new SkyCanvas(), new SkyCanvas() };
        readonly Label[] captions = { Caption("单帧"), Caption("累计叠加") };
        readonly Label[] details = { Caption(""), Caption("") };
        readonly ComboBox chooser = new NightComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 215 };
        readonly Label note = Caption("");
        readonly Label inspectLabel=Caption("查看星点或小行星");
        readonly TextBox log = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill };
        readonly Timer timer = new Timer { Interval = 100 };
        readonly object inbox = new object();
        readonly Queue<EngineEvent> messages = new Queue<EngineEvent>();
        EngineEvent pendingView, pendingCurve, pendingProgress;
        LightPoint[] lastCurve;
        LightCurveForm curveForm;
        Prediction planned;
        ContactSummary finalContacts;
        readonly Button importPrediction=new NightButton{Text="导入预报",AutoSize=true};
        string curveFolder,curveSource;
        double curveRadius;
        bool curveShown, curveMutual, pixelSequence, offlineDirectory;
        EngineSession session;
        readonly string enginePath;
        Dictionary<string, Measurement[]> objects = new Dictionary<string, Measurement[]>();
        string output;
        bool closeWhenSaved;
        readonly TableLayoutPanel right = new TableLayoutPanel();
        readonly TabControl pages = new NightTabs { Dock=DockStyle.Fill };
        readonly FeedbackPage feedback;
        Form feedbackPrompt;
        string pendingFeedback;

        static Label Caption(string text)
        {
            return new Label { Text = text, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 4, 3, 4) };
        }

        static Button ButtonFor(string text, Action action)
        {
            var b = new NightButton { Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
            b.Click += delegate { action(); };
            return b;
        }

        public MainForm(string engine = null, string settingsFile = null)
        {
            enginePath = engine ?? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "OccultOUC.exe");
            preferencesPath = settingsFile ?? DesktopPreferences.DefaultPath;
            preferences = DesktopPreferences.Load(preferencesPath);
            Text = "OccultOUC · 掩星测光";
            Font = new Font("Microsoft YaHei UI", 9F);
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(1240, 730);
            MinimumSize = new Size(850, 520);
            StartPosition = FormStartPosition.CenterScreen;
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(8), ColumnCount = 2, RowCount = 1 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 310));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var workspace = new TabPage("测光工作台");
            workspace.Controls.Add(layout);
            var feedbackTab = new TabPage("观测反馈表");
            feedback = new FeedbackPage(this, () => Ink, preferencesPath, Path.Combine(Path.GetDirectoryName(enginePath),"data"),
                () => entries["dest"].Text, () => entries["source"].Text);
            feedbackTab.Controls.Add(feedback);
            pages.TabPages.Add(workspace); pages.TabPages.Add(feedbackTab);
            pages.SelectedIndexChanged += delegate { if (pages.SelectedTab==feedbackTab) feedback.ActivateResult(); };
            Controls.Add(pages);
            var sidebar = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
            layout.Controls.Add(sidebar, 0, 0);
            settings.Dock = DockStyle.Top;
            settings.AutoSize = true;
            settings.ColumnCount = 2;
            settings.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            settings.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            sidebar.Controls.Add(settings);
            appearance.Items.AddRange(new object[]{"日间模式","夜间 · 灰色","夜间 · 深红"});
            appearance.SelectedIndex = preferences.Theme;
            brightness.Value = preferences.Brightness;
            var display = Bar();
            display.Controls.AddRange(new Control[]{appearance, brightnessLabel, brightness});
            FullRow(display);
            observation.Items.AddRange(new object[]{"恒星掩星（自动解析）","木卫 / 土卫互掩（手动标记）"});observation.SelectedIndex=0;
            FullRow(observation);
            AddPath("source", "观测序列", preferences.SourceDirectory ?? "", false);
            var browse = Bar();
            browse.Controls.Add(ButtonFor("序列目录", delegate { Folder("source"); }));
            singleFile = ButtonFor("FITS / SER", delegate { Fits("source"); });
            browse.Controls.Add(singleFile);
            browse.Controls.Add(importPrediction);
            importPrediction.Click+=delegate{using(var dialog=new PredictionDialog())if(dialog.ShowDialog(this)==DialogResult.OK)ApplyPrediction(dialog.Selected);};
            FullRow(browse);
            AddPath("dest", "输出目录", !string.IsNullOrWhiteSpace(preferences.OutputDirectory) ? preferences.OutputDirectory :
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "OccultOUC Results"), true);
            AddPath("reference_path", "长曝光参考帧", "", false);
            referenceFile = ButtonFor("选择参考 FITS", delegate { Fits("reference_path"); });
            FullRow(referenceFile);
            AddEntry("q", "小行星编号或名称", "");
            mutualBar.Controls.Add(ButtonFor("手动圈选",MarkMutual));
            mutualBar.Controls.Add(ButtonFor("读取标记", LoadMarks));
            mutualBar.Controls.Add(ButtonFor("保存标记", SaveMarks));
            FullRow(mutualBar);
            FullRow(live);
            AddEntry("stack_seconds", "分组秒数（0 自动）", "0");
            AddEntry("update_seconds", "更新间隔（秒）", "5");
            AddEntry("idle_stop", "空闲结束（秒，0 或空白关闭）", "10");
            FullRow(report);
            FullRow(advanced);
            int first = settings.RowCount;
            AddEntry("ra", "赤经 J2000（°）", ""); AddEntry("dec", "赤纬 J2000（°）", "");
            AddEntry("scale", "角尺度（″/px）", ""); AddEntry("r", "孔径半径（px）", "4");
            applyRadius=ButtonFor("应用推荐孔径（下次整段测光）",delegate {
                if (suggestedRadius.HasValue) entries["r"].Text=suggestedRadius.Value.ToString("R",FieldImage.Inv);
            });
            reviewRadius=ButtonFor("重新评估孔径",delegate {
                if (session!=null) session.RequestAperture();
            });
            var radiusActions=Bar();
            radiusActions.Controls.AddRange(new Control[]{reviewRadius,applyRadius});
            FullRow(radiusActions);
            AddEntry("ser_fps","SER 帧率（可选）","");
            AddEntry("ser_exposure","SER 实际曝光秒数","");
            AddEntry("ser_start_utc","SER 无尾标时首帧 UTC","");
            AddEntry("ser_endian","SER 字节序 standard / little / big","standard");
            AddEntry("hot_pixels","暗场坏点表（留空关闭）","");
            AddEntry("x", "目标 X（从 0 起）", ""); AddEntry("y", "目标 Y（从 0 起）", "");
            AddEntry("gx", "导星 X（从 0 起）", ""); AddEntry("gy", "导星 Y（从 0 起）", "");
            AddEntry("gain", "增益（电子/ADU）", ""); AddEntry("max_exposure", "序列曝光上限（秒）", "");
            var optional = settings.Controls.Cast<Control>().Where(c => settings.GetRow(c) >= first).ToList();
            foreach (var c in optional) c.Visible = false;
            advanced.CheckedChanged += delegate { UpdateControls(); };
            start = ButtonFor("开始测光", StartRun);
            stop = ButtonFor("结束扫描", StopRun);
            openCurve = ButtonFor("目标光变", ShowCurve);
            results = ButtonFor("打开结果目录", delegate {
                if (Directory.Exists(output)) Process.Start(new ProcessStartInfo(output) { UseShellExecute = true });
            });
            openReport = ButtonFor("打开图文报告", delegate {
                string file = Path.Combine(output, "report.html");
                if (File.Exists(file)) Process.Start(new ProcessStartInfo(file) { UseShellExecute = true });
            });
            var actions = Bar();
            actions.Controls.AddRange(new Control[] { start, stop, openCurve, ButtonFor("打开已有光变",OpenSavedCurve), results, openReport });
            FullRow(actions);

            right.Dock = DockStyle.Fill;
            right.RowCount = 2;
            right.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            right.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            right.RowStyles.Add(new RowStyle(SizeType.Absolute, 105));
            var workArea = new TableLayoutPanel { Dock=DockStyle.Fill, ColumnCount=1, RowCount=4 };
            workArea.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            workArea.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            workArea.RowStyles.Add(new RowStyle(SizeType.Absolute,16));
            workArea.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            workArea.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            stageLabel.Dock = curveLabel.Dock = DockStyle.Fill;
            workArea.Controls.Add(stageLabel,0,0);
            workArea.Controls.Add(progressBar,0,1);
            workArea.Controls.Add(curveLabel,0,2);
            workArea.Controls.Add(right,0,3);
            layout.Controls.Add(workArea, 1, 0);
            images.Dock = DockStyle.Fill;
            images.ColumnCount = 2;
            images.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            images.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            images.RowCount = 5;
            images.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            images.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            for (int i = 0; i < 3; ++i) images.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            for (int i = 0; i < 2; ++i)
            {
                images.Controls.Add(captions[i], i, 0);
                images.Controls.Add(canvases[i], i, 1);
                images.Controls.Add(details[i], i, 3);
                canvases[i].Picked += key => chooser.SelectedItem = key;
            }
            var inspect = Bar();
            inspect.Controls.Add(inspectLabel);
            inspect.Controls.Add(chooser);
            images.Controls.Add(inspect, 0, 2);
            images.SetColumnSpan(inspect, 2);
            images.Controls.Add(note, 0, 4);
            images.SetColumnSpan(note, 2);
            right.Controls.Add(images, 0, 0);
            right.Controls.Add(log, 0, 1);
            chooser.SelectedIndexChanged += delegate { ShowDetails(); };
            entries["source"].TextChanged += delegate { UpdateControls(); };
            live.CheckedChanged += delegate { UpdateControls(); };
            observation.SelectedIndexChanged+=delegate {UpdateControls();};
            timer.Tick += delegate { Drain(); };
            FormClosing += ClosingRun;
            Resize += delegate { ShowFeedbackPrompt(); };
            FormClosed += delegate { RememberPaths(false); };
            appearance.SelectedIndexChanged += delegate { ApplyAppearance(); RememberPaths(false); };
            brightness.ValueChanged += delegate { ApplyAppearance(); };
            brightness.MouseUp += delegate { RememberPaths(false); };
            brightness.KeyUp += delegate { RememberPaths(false); };
            ApplyAppearance();
            UpdateControls();
        }

        void ApplyAppearance()
        {
            brightness.Visible = brightnessLabel.Visible = Ink.HasValue;
            NightDisplay.Apply(this, Ink);
            if (curveForm != null && !curveForm.IsDisposed) curveForm.SetInk(Ink);
            if (feedbackPrompt!=null) NightDisplay.Apply(feedbackPrompt,Ink);
        }

        void RememberPaths(bool acceptDestination)
        {
            string source = DesktopPreferences.DirectoryOf(entries["source"].Text.Trim());
            string reference = DesktopPreferences.DirectoryOf(entries["reference_path"].Text.Trim());
            string dest = entries["dest"].Text.Trim();
            if (source.Length == 0) source = preferences.SourceDirectory;
            if (reference.Length == 0) reference = preferences.ReferenceDirectory;
            if (Directory.Exists(dest) || acceptDestination) dest = Path.GetFullPath(dest);
            else dest = preferences.OutputDirectory;
            if (source == preferences.SourceDirectory && dest == preferences.OutputDirectory &&
                reference == preferences.ReferenceDirectory && preferences.Theme == appearance.SelectedIndex &&
                preferences.Brightness == brightness.Value) return;
            var saved = new DesktopPreferences { SourceDirectory=source, OutputDirectory=dest, ReferenceDirectory=reference,
                Theme=appearance.SelectedIndex, Brightness=brightness.Value };
            try {
                if (!string.IsNullOrEmpty(source)) ObservationPaths.CheckOutput(source,Path.GetDirectoryName(preferencesPath));
                saved.Save(preferencesPath);
                preferences.SourceDirectory=source; preferences.OutputDirectory=dest; preferences.ReferenceDirectory=reference;
                preferences.Theme=saved.Theme; preferences.Brightness=saved.Brightness;
            } catch (IOException e) { log.AppendText("无法保存界面设置：" + e.Message + Environment.NewLine); }
              catch (UnauthorizedAccessException e) { log.AppendText("无法保存界面设置：" + e.Message + Environment.NewLine); }
              catch (ArgumentException e) { log.AppendText("无法保存界面设置：" + e.Message + Environment.NewLine); }
        }

        static FlowLayoutPanel Bar()
        {
            return new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Margin = Padding.Empty };
        }

        void FullRow(Control c)
        {
            int row = settings.RowCount++;
            settings.Controls.Add(c, 0, row);
            settings.SetColumnSpan(c, 2);
        }

        void AddEntry(string key, string label, string initial)
        {
            int row = settings.RowCount++;
            var entry = new NightEntry { Text = initial, Dock = DockStyle.Fill };
            entries.Add(key, entry);
            settings.Controls.Add(Caption(label), 0, row);
            settings.Controls.Add(entry, 1, row);
        }

        void AddPath(string key, string label, string initial, bool selectFolder)
        {
            FullRow(Caption(label));
            var entry = new NightEntry { Text = initial, Dock = DockStyle.Fill };
            entries.Add(key, entry);
            FullRow(entry);
            if (selectFolder) FullRow(ButtonFor("选择输出目录", delegate { Folder(key); }));
        }

        void Folder(string key)
        {
            string path = DesktopDialog.Pick(this, Ink, key=="dest"?"选择输出目录":"选择观测序列目录",
                entries[key].Text, null, true, key=="dest");
            if (path == null) return;
            if (key=="dest" && DesktopPreferences.DirectoryOf(entries["source"].Text).Length>0) {
                try { ObservationPaths.CheckOutput(entries["source"].Text,path); }
                catch(Exception e) { DesktopDialog.Message(this,Ink,e.Message,"输出目录"); return; }
            }
            entries[key].Text=path; RememberPaths(key=="dest");
        }

        void Fits(string key)
        {
            string initial = DesktopPreferences.DirectoryOf(entries[key].Text);
            if (initial.Length == 0) initial = key=="reference_path" ? preferences.ReferenceDirectory : preferences.SourceDirectory;
            string path = DesktopDialog.Pick(this,Ink,"选择观测文件",initial ?? entries["source"].Text,key=="source"?"FITS / SER|*.fits;*.fit;*.fts;*.ser|所有文件|*.*":"FITS|*.fits;*.fit;*.fts");
            if (path != null) { if(key=="source" && !SerVideo.IsSer(path)) live.Checked=false; entries[key].Text=path; RememberPaths(false); }
        }

        void LoadMarks()
        {
            string path = DesktopDialog.Pick(this,Ink,"读取互掩标记",entries["dest"].Text,"手动标记|*.json");
            if (path == null) return;
            try {
                mutualConfig=MutualConfig.Read(path);
                entries["gain"].Text=mutualConfig.Gain.HasValue?mutualConfig.Gain.Value.ToString("R",FieldImage.Inv):"";
                log.AppendText("已读取互掩标记："+path+Environment.NewLine);
            } catch(Exception e) { DesktopDialog.Message(this,Ink,e.Message,"标记"); }
        }

        void SaveMarks()
        {
            if (mutualConfig==null) { DesktopDialog.Message(this,Ink,"请先手动圈选目标和比较卫星。","标记"); return; }
            string path=DesktopDialog.Pick(this,Ink,"保存互掩标记",entries["dest"].Text,"手动标记|*.json",false,true,"mutual-marks.json");
            if (path == null) return;
            try {
                string folder=Path.GetDirectoryName(path);
                if (Directory.Exists(entries["source"].Text)) ObservationPaths.CheckOutput(entries["source"].Text,folder);
                if (OfflineSequence.IsFits(path)) throw new ArgumentException("标记请保存为 JSON 文件。");
                mutualConfig.Save(path);
            } catch(Exception e) { DesktopDialog.Message(this,Ink,e.Message,"标记"); }
        }

        void MarkMutual() {
            try {
                Kernels.Load(Path.GetDirectoryName(enginePath));
                string path=mutualConfig==null?MutualConfig.First(entries["source"].Text.Trim()):mutualConfig.Reference;
                if(path==null)throw new ArgumentException("请先选择包含至少一张完整 FITS 的目录，然后圈选；也可读取此前保存的标记。");
                using(var dialog=new MutualMarkForm(path,mutualConfig,Ink))if(dialog.ShowDialog(this)==DialogResult.OK) {
                    mutualConfig=dialog.Result;log.AppendText("互掩标记已就绪：目标 + 比较"+(mutualConfig.Check==null?"":" + 检验")+(mutualConfig.Guide==null?"":" + 导引")+"。\r\n");
                }
            }catch(Exception e){DesktopDialog.Message(this,Ink,e.Message,"手动标记");}
        }

        void UpdateControls()
        {
            bool watch = live.Checked, busy = session != null, visual=watch || Mutual || pixelSequence;
            observation.Enabled=!busy;mutualBar.Visible=Mutual;mutualBar.Enabled=!busy;
            importPrediction.Enabled=!busy&&!Mutual;
            bool video=!Mutual && SerVideo.IsSer(entries["source"].Text.Trim());
            live.Text=Mutual?"实时扫描并测光":video?"回放 SER 并叠加":"实时扫描并叠加";
            live.Enabled = !busy;
            start.Enabled = !busy;
            stop.Enabled = busy && visual && !stopping;
            results.Enabled = Directory.Exists(output);
            openReport.Enabled = !busy && output != null && File.Exists(Path.Combine(output, "report.html"));
            referenceFile.Enabled = report.Enabled = entries["reference_path"].Enabled = singleFile.Enabled = !watch;
            report.Visible = !watch && !Mutual;
            openCurve.Visible = visual || offlineDirectory || lastCurve != null;
            openCurve.Enabled = lastCurve != null || (openCurve.Visible && (busy || output != null));

            foreach (string key in new[] { "stack_seconds", "update_seconds", "idle_stop", "gx", "gy" }) entries[key].Enabled = watch;
            foreach(string key in new[]{"q","ra","dec","scale","x","y","gx","gy","max_exposure","reference_path","r"})if(Mutual)entries[key].Enabled=false;else entries[key].Enabled=key=="gx"||key=="gy"?watch:key=="reference_path"?!watch:true;
            entries["stack_seconds"].Enabled=watch && !Mutual;
            entries["update_seconds"].Enabled=visual;
            inspectLabel.Text=Mutual?"查看目标、比较或导引":"查看星点或小行星";
            if(objects.Count==0) {captions[0].Text=Mutual?"当前单帧":"单帧";captions[1].Text=Mutual?"标记参考图":"累计叠加";}
            referenceFile.Enabled=!watch && !Mutual;singleFile.Enabled=!Mutual;
            entries["idle_stop"].Enabled=watch && !video;
            advanced.Text=Mutual?"增益校准参数（可选）":"手动目标与测光参数";
            foreach(string key in new[]{"q","stack_seconds","ra","dec","scale","r","hot_pixels","ser_fps","ser_exposure","ser_start_utc","ser_endian","x","y","gx","gy","gain","max_exposure"}) {
                int row=settings.GetRow(entries[key]);bool basic=key=="q" || key=="stack_seconds";
                foreach(Control child in settings.Controls)if(settings.GetRow(child)==row)child.Visible=basic?!Mutual:advanced.Checked && (!Mutual || key=="gain");
            }
            reviewRadius.Parent.Visible=advanced.Checked && !Mutual;
            reviewRadius.Enabled=busy && watch && !video && !stopping;
            applyRadius.Visible=advanced.Checked && !Mutual;
            applyRadius.Enabled=!busy && suggestedRadius.HasValue;
            int referenceRow=settings.GetRow(entries["reference_path"]);
            foreach(Control child in settings.Controls)if(settings.GetRow(child)==referenceRow || settings.GetRow(child)==referenceRow-1)child.Visible=!Mutual;
            referenceFile.Visible=singleFile.Visible=!Mutual;
            images.Visible = visual;
            right.RowStyles[1].SizeType = visual ? SizeType.Absolute : SizeType.Percent;
            right.RowStyles[1].Height = visual ? 105 : 100;
            right.RowStyles[0].SizeType = visual ? SizeType.Percent : SizeType.Absolute;
            right.RowStyles[0].Height = visual ? 100 : 0;
        }

        double? Number(string key)
        {
            string text = entries[key].Text.Trim();
            if (text.Length == 0) return null;
            double value;
            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
                || double.IsNaN(value) || double.IsInfinity(value)) throw new ArgumentException("请检查数值 " + text);
            return value;
        }

        double[] Pair(string x, string y)
        {
            double? a = Number(x), b = Number(y);
            if (a.HasValue != b.HasValue) throw new ArgumentException("请成对填写 " + x + " 和 " + y);
            return a.HasValue ? new[] { a.Value, b.Value } : null;
        }

        internal Dictionary<string, object> Request()
        {
            bool watch = live.Checked;
            string src = entries["source"].Text.Trim(), dest = entries["dest"].Text.Trim(), reference = entries["reference_path"].Text.Trim();
            if (!Directory.Exists(src) && (watch && !SerVideo.IsSer(src) || !File.Exists(src))) throw new ArgumentException("请选择有效的观测目录、单帧 FITS 或 SER 视频。");
            if (dest.Length == 0) throw new ArgumentException("请选择输出目录。");
            ObservationPaths.CheckOutput(src,dest);
            double? idle=watch?Number("idle_stop"):null;
            if(idle<0)throw new ArgumentException("空闲秒数不能为负");if(idle==0)idle=null;
            if(Mutual) {
                if(!Directory.Exists(src))throw new ArgumentException("卫星互掩请使用序列目录。");
                if(mutualConfig==null)throw new ArgumentException("请先点击“手动圈选”，标出合成目标和比较卫星。");
                mutualConfig.Gain=Number("gain");mutualConfig.Validate();
                return new Dictionary<string,object> {{"source",Path.GetFullPath(src)},{"dest",Path.GetFullPath(dest)},{"mutual",mutualConfig},{"q",""},{"live",watch},{"replay",false},
                    {"idle_stop",idle},{"update_seconds",Number("update_seconds")??5},{"r",4.0},{"stack_seconds",0.0},{"max_exposure",null},{"gain",mutualConfig.Gain}};
            }
            if (!watch && reference.Length != 0 && !File.Exists(reference)) throw new ArgumentException("找不到长曝光参考帧。");
            double[] sky = Pair("ra", "dec");
            double? scale = Number("scale"), gain = Number("gain"), exposure = Number("max_exposure");
            double radius = Number("r") ?? 4, group = watch ? Number("stack_seconds") ?? 0 : 0;
            double refresh = watch ? Number("update_seconds") ?? 5 : 5;
            
            if (idle <= 0) throw new ArgumentException("空闲结束时间须大于零，或留空手动结束。");
            if (sky != null && Math.Abs(sky[1]) > 90) throw new ArgumentException("赤纬应在 ±90° 范围内。");
            if (scale <= 0 || gain <= 0 || exposure <= 0 || radius <= 0 || group < 0 || refresh <= 0)
                throw new ArgumentException("角尺度、增益、孔径、曝光和更新间隔须为正数。分组秒数可为 0。");
            return new Dictionary<string, object> {
                { "prediction",planned!=null && (entries["q"].Text.Trim()==planned.Number||entries["q"].Text.Trim()==planned.Body)?planned:null },
                { "source", Path.GetFullPath(src) }, { "dest", Path.GetFullPath(dest) }, { "q", entries["q"].Text.Trim() },
                { "live", watch }, { "reference_path", watch || reference.Length == 0 ? null : Path.GetFullPath(reference) },
                { "make_report", watch || report.Checked }, { "idle_stop", SerVideo.IsSer(src)?null:idle },
                { "ser_fps",SerVideo.IsSer(src)?Number("ser_fps"):null }, { "ser_exposure",SerVideo.IsSer(src)?Number("ser_exposure"):null },
                { "ser_endian",entries["ser_endian"].Text }, { "ser_start_utc",entries["ser_start_utc"].Text },
                { "replay", watch && SerVideo.IsSer(src) }, { "ra", sky == null ? (double?)null : sky[0] },
                { "dec", sky == null ? (double?)null : sky[1] }, { "scale", scale }, { "gain", gain }, { "r", radius }, { "hot_pixels",entries["hot_pixels"].Text.Trim() },
                { "target_pixel", Pair("x", "y") }, { "guide_pixel", watch ? Pair("gx", "gy") : null },
                { "max_exposure", exposure }, { "stack_seconds", group }, { "update_seconds", refresh }
            };
        }

        internal void ApplyPrediction(Prediction p){
            planned=p;feedback.PlanningForecast(p);entries["q"].Text=string.IsNullOrEmpty(p.Number)?p.Body:p.Number;
            log.AppendText("已载入下次观测预报 "+p+Environment.NewLine);
        }
        void StartRun()
        {
            Dictionary<string, object> request;
            try { request = Request(); }
            catch (Exception e) { DesktopDialog.Message(this, Ink, e.Message, "输入参数"); return; }
            finalContacts=null;
            pendingFeedback=null;
            if (feedbackPrompt!=null) feedbackPrompt.Close();
            RememberPaths(true);
            offlineDirectory = !Mutual && !(bool)request["live"] && (Directory.Exists((string)request["source"]) || SerVideo.IsSer((string)request["source"]));
            pixelSequence = SerVideo.IsSer((string)request["source"]) || offlineDirectory && request["target_pixel"] != null && request["reference_path"] == null;
            var running = new EngineSession();
            session = running;
            if (curveForm != null) curveForm.Close();
            curveForm = null;
            lastCurve = null;
            curveShown = false;
            curveMutual = Mutual;curveFolder=null;curveSource=(string)request["source"];curveRadius=(double)request["r"];
            stopping = false;
            stage = "正在准备测光"; processed = total = 0;
            suggestedRadius=null;
            SetDiagnosis("等待读取完整曝光。");
            elapsed.Restart();
            output = null;
            objects.Clear();
            chooser.Items.Clear();
            note.Text = "";
            for (int i = 0; i < 2; ++i) {
                canvases[i].ShowPanel(null);
                details[i].Text = "";
                captions[i].Text = i == 0 ? "单帧" : Mutual?"标记参考图":"累计叠加";
            }
            log.Clear();
            UpdateControls();
            PaintProgress();
            timer.Start();
            Task.Run(delegate {
                EngineEvent terminal = null;
                try
                {
                    running.Run(enginePath, request, msg => {
                        if (msg.kind == "done" || msg.kind == "error") { terminal = msg; return; }
                        lock (inbox)
                        {
                            if (msg.kind == "view") pendingView = msg;
                            else if (msg.kind == "curve") pendingCurve = msg;
                            else if (msg.kind == "progress") pendingProgress = msg;
                            else {
                                if (msg.kind == "log" && messages.Count >= 500) return;
                                messages.Enqueue(msg);
                            }
                        }
                    });
                }
                catch (Exception e) { terminal = new EngineEvent { kind = "error", text = e.Message }; }
                lock (inbox) messages.Enqueue(terminal);
            });
        }

        void Drain()
        {
            EngineEvent view, curve, progress;
            EngineEvent[] batch;
            lock (inbox)
            {
                view = pendingView; pendingView = null;
                curve = pendingCurve; pendingCurve = null;
                progress = pendingProgress; pendingProgress = null;
                batch = messages.ToArray(); messages.Clear();
            }
            if (progress != null) {
                stage = progress.text; processed = progress.completed; total = progress.total;
                SetDiagnosis(progress.diagnosis);
            }
            if (view != null) ShowView(view);
            if (curve != null)
            {
                lastCurve = curve.light;
                openCurve.Enabled = true;
                if (!curveShown && lastCurve.Any(p => Stats.Finite(p.Raw) || Stats.Finite(p.Relative))) ShowCurve();
                else if (curveForm != null && !curveForm.IsDisposed) curveForm.SetPoints(lastCurve);
            }
            foreach (var msg in batch)
            {
                if (msg.kind=="aperture") {
                    suggestedRadius=msg.recommendedRadius;
                    applyRadius.Text="下次整段采用 "+msg.recommendedRadius.ToString("G6",FieldImage.Inv)+" px";
                    log.AppendText(msg.text+Environment.NewLine);
                }
                if (msg.kind == "log" || msg.kind=="live_event") { log.AppendText(msg.text + Environment.NewLine); continue; }
                if (msg.kind == "done" || msg.kind == "output") output = msg.text;
                if(msg.kind=="done"||msg.kind=="output"||msg.kind=="curve_file"){
                    curveFolder=msg.text;
                    if(curveForm!=null&&!curveForm.IsDisposed)curveForm.Source(curveFolder,curveSource,curveRadius,true);
                }
                if (msg.kind == "done" || msg.kind == "error") {
                    session = null;
                    timer.Stop();
                    elapsed.Stop();
                    if (msg.kind == "error" && (diagnosis == "等待读取完整曝光。" || diagnosis == "正在从参考图定位目标。"))
                        SetDiagnosis(msg.text);
                    stage = msg.kind=="error" ? "分析未完成 · "+msg.text : stopping ? "扫描已结束，结果已保存" : "测光完成，结果已保存";
                    progressBar.Percent = msg.kind=="done" ? 100 : 0;
                    log.AppendText((msg.kind == "error" ? "分析未完成 · " : "结果已保存 · ") + msg.text + Environment.NewLine);
                }
                UpdateControls();
                if (session == null && closeWhenSaved) { Close(); return; }
                if (msg.kind=="done" && !curveMutual && FeedbackObservation.HasExposures(output)) {
                    finalContacts=msg.contacts;
                    if(finalContacts!=null){
                        if(curveForm!=null&&!curveForm.IsDisposed)curveForm.FocusContacts(finalContacts);
                        log.AppendText(finalContacts.Caption()+Environment.NewLine);
                    }
                    feedback.OfferResult(output);
                    pendingFeedback=output;
                    ShowFeedbackPrompt();
                }
            }
            PaintProgress();
            if (log.TextLength > 90000) {
                log.Select(0, log.TextLength - 60000);
                log.SelectedText = ""; log.SelectionStart = log.TextLength; log.ScrollToCaret();
            }
        }

        void ShowFeedbackPrompt()
        {
            if (pendingFeedback==null || feedbackPrompt!=null) return;
            Form owner=this;
            if (WindowState==FormWindowState.Minimized) {
                if (curveForm==null || !curveForm.Visible || curveForm.WindowState==FormWindowState.Minimized) return;
                owner=curveForm;
            }
            string folder=pendingFeedback;
            pendingFeedback=null;
            feedbackPrompt=DesktopDialog.FeedbackPrompt(owner,Ink,delegate {
                if (WindowState==FormWindowState.Minimized) WindowState=FormWindowState.Normal;
                feedback.OfferResult(folder);
                if (pages.SelectedIndex==1) feedback.ActivateResult(); else pages.SelectedIndex=1;
                Activate();
            });
            feedbackPrompt.FormClosed+=delegate { feedbackPrompt=null; };
            feedbackPrompt.TopMost=curveForm!=null && curveForm.Visible && curveForm.TopMost;
            feedbackPrompt.Show(owner);
        }

        void SetDiagnosis(string reason)
        {
            if (string.IsNullOrEmpty(reason) || reason == diagnosis) return;
            diagnosis = reason;
            curveLabel.Text = "目标光变 · " + reason;
            if (curveForm != null && !curveForm.IsDisposed) curveForm.SetDiagnosis(reason);
        }

        void PaintProgress()
        {
            progressBar.Active = session != null;
            if (progressBar.Active) progressBar.Percent = total > 0 ? (int)Math.Min(100, 100.0*processed/total) : -1;
            string count = !progressBar.Active ? "" : total > 0 ? " · "+processed+" / "+total+"（"+progressBar.Percent+"%）" : processed > 0 ? " · "+processed : "";
            string clock = elapsed.Elapsed.ToString(@"hh\:mm\:ss");
            stageLabel.Text = (stopping && session != null ? "正在结束扫描 · " : "") + stage + count + " · " + clock;
            progressBar.AccessibleName = stageLabel.Text;
            progressBar.Pulse++; progressBar.Invalidate();
        }

        LightCurveForm savedCurve;
        void OpenSavedCurve(){
            string path=DesktopDialog.Pick(this,Ink,"打开逐帧测光结果",output,"测光结果 (result.json)|result.json");
            if(path==null)return;
            try{var form=LightCurveForm.OpenSaved(path);
                if(savedCurve!=null&&!savedCurve.IsDisposed)savedCurve.Close();
                savedCurve=form;form.SetInk(Ink);form.Show(this);}
            catch(Exception ex){DesktopDialog.Message(this,Ink,ex.Message,"打开已有光变");}
        }
        void ShowCurve()
        {
            if (curveForm == null || curveForm.IsDisposed)
            {
                curveForm = new LightCurveForm(curveMutual);
                curveForm.Resize+=delegate { ShowFeedbackPrompt(); };
                curveForm.SetInk(Ink);
                curveForm.SetDiagnosis(diagnosis);
                curveForm.Source(curveFolder,curveSource,curveRadius);
                curveForm.SetPoints(lastCurve ?? new LightPoint[0]);
                if(finalContacts!=null)curveForm.FocusContacts(finalContacts);
                curveForm.Show();
            }
            else {
                if (curveForm.WindowState == FormWindowState.Minimized)
                    curveForm.WindowState = FormWindowState.Normal;
                curveForm.Activate();
            }
            curveShown = true;
        }

        internal void ShowView(EngineEvent view)
        {
            string previous = chooser.SelectedItem as string;
            Measurement[] pair;
            Measurement prior = previous != null && objects.TryGetValue(previous, out pair) ? pair[1] : null;
            objects = new Dictionary<string, Measurement[]>();
            string target = null, asteroid = null;
            for (int i = 0; i < 2; ++i)
            {
                SkyPanel panel = view.panels[i];
                canvases[i].ShowPanel(panel);
                captions[i].Text = panel.Caption();
                foreach (var row in panel.Rows)
                {
                    if (!objects.TryGetValue(row.Key, out pair)) objects[row.Key] = pair = new Measurement[2];
                    pair[i] = row;
                    if (row.kind == "target") target = row.Key;
                    if (row.Asteroid && asteroid == null) asteroid = row.Key;
                }
            }
            string choice = target ?? asteroid ?? objects.Keys.FirstOrDefault();
            if (previous != null && previous.StartsWith("小行星 ·") && objects.ContainsKey(previous)) choice = previous;
            else if (prior != null && !prior.Asteroid)
            {
                var match = view.panels[1].stars.Where(s => Math.Abs(s.x_px - prior.x_px) <= 2 && Math.Abs(s.y_px - prior.y_px) <= 2)
                    .OrderBy(s => Math.Pow(s.x_px - prior.x_px, 2) + Math.Pow(s.y_px - prior.y_px, 2)).FirstOrDefault();
                if (match != null) choice = match.Key;
            }
            chooser.BeginUpdate();
            try {
                chooser.Items.Clear(); chooser.Items.AddRange(objects.Keys.ToArray());
                chooser.SelectedItem = choice;
            }
            finally { chooser.EndUpdate(); }
            string model = view.panels[0].meta.gain_e_per_adu.HasValue ? "S/N 含源光子噪声" : "S/N 仅计背景噪声";
            note.Text = model + (Mutual?" · 手动孔径测光；背景与增益系统误差另见报告。":" · 叠加 S/N 未校正插值噪声相关性。")+"\n" + view.text;
            ShowDetails();
        }

        void ShowDetails()
        {
            string key = chooser.SelectedItem as string;
            Measurement[] pair = null;
            if (key != null) objects.TryGetValue(key, out pair);
            for (int i = 0; i < 2; ++i) {
                details[i].Text = pair == null || pair[i] == null ? "本图无对应位置" : pair[i].Detail();
                canvases[i].Selection = key; canvases[i].Invalidate();
            }
        }

        void StopRun()
        {
            if (session == null) return;
            stopping = true;
            stop.Enabled = false;
            session.Stop();
            log.AppendText("正在保存已处理的曝光…\r\n");
        }

        void ClosingRun(object sender, FormClosingEventArgs e)
        {
            if (session == null) {
                if (!feedback.FlushChanges() && DesktopDialog.Message(this,Ink,"反馈表还有未能保存的修改，仍要退出吗？","退出",true)!=DialogResult.Yes) {
                    e.Cancel=true; closeWhenSaved=false;
                }
                return;
            }
            e.Cancel = true;
            if (closeWhenSaved) return;
            string prompt = live.Checked ? "结束扫描，保存后退出？" : "等待测光结束后退出？";
            if (DesktopDialog.Message(this, Ink, prompt, "退出", true) == DialogResult.Yes)
            {
                closeWhenSaved = true;
                if (live.Checked || Mutual) StopRun();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) {
                timer.Dispose();
                if (feedbackPrompt!=null) feedbackPrompt.Dispose();
                if (curveForm != null && !curveForm.IsDisposed) curveForm.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    internal static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            if(args.Length>0) return Entry.Run(args);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm());
            return 0;
        }
    }
}
