using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace WecStudio
{
    internal sealed class FloatMark : Control
    {
        internal FloatMark(){Size=new Size(45,38);Margin=new Padding(0,0,8,0);SetStyle(ControlStyles.OptimizedDoubleBuffer|ControlStyles.UserPaint,true);}
        protected override void OnPaint(PaintEventArgs e){base.OnPaint(e);var g=e.Graphics;float s=Math.Min(Width/45f,Height/38f);g.TranslateTransform(0,(Height-38*s)/2f);g.ScaleTransform(s,s);g.SmoothingMode=SmoothingMode.AntiAlias;DrawMonitor(g);}
        // One drawing routine serves the header mark, the app icon and the empty-chart placeholder.
        internal static void DrawMonitor(Graphics g)
        {
            // A monitor showing the measured (blue) and derived (amber) traces. Coordinates are in a 45x38 design space.
            using(var screen=new System.Drawing.Drawing2D.GraphicsPath()){float r=2.5f;var box=new RectangleF(4,3,37,25);
                screen.AddArc(box.Left,box.Top,r*2,r*2,180,90);screen.AddArc(box.Right-r*2,box.Top,r*2,r*2,270,90);screen.AddArc(box.Right-r*2,box.Bottom-r*2,r*2,r*2,0,90);screen.AddArc(box.Left,box.Bottom-r*2,r*2,r*2,90,90);screen.CloseFigure();
                using(var b=new SolidBrush(BenchUi.Wash))g.FillPath(b,screen);using(var p=new Pen(BenchUi.Accent,2f))g.DrawPath(p,screen);}
            using(var p=new Pen(BenchUi.Measured,1.6f)){var pts=new List<PointF>();for(float x=9;x<=36;x+=1.1f)pts.Add(new PointF(x,15.5f+3.4f*(float)Math.Sin((x-9)/27*4*Math.PI)));g.DrawLines(p,pts.ToArray());}
            using(var p=new Pen(BenchUi.Derived,1.6f)){var pts=new List<PointF>();for(float x=9;x<=36;x+=1.1f)pts.Add(new PointF(x,15.5f+2.6f*(float)Math.Sin((x-9)/27*4*Math.PI+1.1f)));g.DrawLines(p,pts.ToArray());}
            using(var p=new Pen(BenchUi.Accent,2f)){p.LineJoin=System.Drawing.Drawing2D.LineJoin.Round;g.DrawLine(p,21,28,21,32);g.DrawLine(p,17,32,28,32);}
        }
    }

    internal sealed class Workbench : Form
    {
        readonly ScopeCanvas scope=new ScopeCanvas();readonly System.Windows.Forms.Timer paintClock=new System.Windows.Forms.Timer();
        readonly Label mode=new Label(),waveNote=new Label(),foot=new Label(),clockLabel=new Label();readonly Label[] latest=new Label[5],metrics=new Label[4];
        readonly ComboBox window=BenchUi.List("6 s","12 s","20 s","40 s","60 s"),layout=BenchUi.List("双列","纵列");
        readonly BenchUi.Seek scrub=new BenchUi.Seek();readonly Label scrubValue=new Label();readonly FlowLayoutPanel seekBar=BenchUi.Row();
        readonly Button test,hardware,open,stop,pause,export,parameters,reviewParams,full,legacy,themeBtn;
        readonly CheckBox[] checks=new CheckBox[5];readonly ToolTip tips=new ToolTip();readonly int[] windows={6,12,20,40,60};
        BenchHistory history;BenchBinding binding;WaveOptions defaults=new WaveOptions(),opts=new WaveOptions();ScopeFrame frame;
        CancellationTokenSource capturing;SampleSet archiveData;string trialPath,kind="",portText="",outcome="",readError="";string[] busesStatus;
        readonly object statusLock=new object();bool testWave=true,frozen,dirty=true,calculating,opening,closing,closeAfterStop,darkTheme=true;int revision;
        internal Workbench(string initial)
        {
            darkTheme=LoadTheme();BenchUi.Apply(darkTheme);
            Text="WEC Sensor Studio 1.2  |  水槽试验工作台";Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath);Font=BenchUi.Body;BackColor=BenchUi.Deep;ForeColor=BenchUi.Ink;AutoScaleMode=AutoScaleMode.Dpi;
            StartPosition=FormStartPosition.CenterScreen;Size=new Size(1210,770);MinimumSize=new Size(950,660);KeyPreview=true;
            var shell=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=3,Margin=Padding.Empty};
            shell.RowStyles.Add(new RowStyle(SizeType.Absolute,64));shell.RowStyles.Add(new RowStyle(SizeType.Percent,100));shell.RowStyles.Add(new RowStyle(SizeType.Absolute,34));Controls.Add(shell);
            var header=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=4,RowCount=1,Padding=new Padding(16,0,14,0),BackColor=BenchUi.Paper,Margin=Padding.Empty};
            // Brand and state take their natural width first; a spring column absorbs the rest so action buttons are never clipped.
            header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));shell.Controls.Add(header,0,0);
            var brand=BenchUi.Row();var mark=new FloatMark();mark.Anchor=AnchorStyles.Left;brand.Controls.Add(mark);var name=BenchUi.Text("WEC Sensor Studio",true);name.Font=BenchUi.Brand;brand.Controls.Add(name);header.Controls.Add(brand,0,0);
            SetupLabel(mode,"未开始",BenchUi.Muted);mode.Dock=DockStyle.None;mode.AutoSize=true;mode.Anchor=AnchorStyles.Left;mode.Margin=new Padding(12,0,12,0);header.Controls.Add(mode,1,0);
            var controls=BenchUi.Row();controls.Anchor=AnchorStyles.Right;themeBtn=Btn(darkTheme?"浅色模式":"深色模式",ToggleTheme,"themeToggle");test=Btn("开始测试",StartTest,"startTest",true);hardware=Btn("连接设备…",Connect,"connect");open=Btn("打开记录…",PickFile,"openRecord");stop=Btn("结束试次",StopRun,"stopRun",true);
            controls.Controls.AddRange(new Control[]{themeBtn,test,hardware,stop,open});header.Controls.Add(controls,3,0);
            var body=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=1,Margin=Padding.Empty,Padding=new Padding(10,8,10,7)};
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,267));body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));shell.Controls.Add(body,0,1);
            var rail=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=5,Margin=new Padding(0,0,7,0),Padding=new Padding(12,9,10,8),BackColor=BenchUi.Paper};
            rail.RowStyles.Add(new RowStyle(SizeType.AutoSize));rail.RowStyles.Add(new RowStyle(SizeType.AutoSize));rail.RowStyles.Add(new RowStyle(SizeType.AutoSize));rail.RowStyles.Add(new RowStyle(SizeType.Percent,100));rail.RowStyles.Add(new RowStyle(SizeType.AutoSize));body.Controls.Add(rail,0,0);
            rail.Controls.Add(Section("信号通道"),0,0);var signals=Pairs();rail.Controls.Add(signals,0,1);
            for(int i=0;i<5;i++){int id=i;var c=BenchUi.Check(ScopeFrame.Names[id],scope.VisibleLines[i]);c.Name="line"+i;
                latest[i]=ValueLabel();signals.Controls.Add(c,0,i);signals.Controls.Add(latest[i],1,i);checks[i]=c;c.CheckedChanged+=delegate{scope.VisibleLines[id]=c.Checked;scope.Invalidate();};tips.SetToolTip(c,"显示或隐藏曲线，不改变记录与计算。单位："+ScopeFrame.Units[id]);}
            var values=new TableLayoutPanel{AutoSize=true,Dock=DockStyle.Top,ColumnCount=1,Margin=new Padding(0,14,0,0)};rail.Controls.Add(values,0,2);values.Controls.Add(Section("窗口指标"),0,0);var table=Pairs();values.Controls.Add(table,0,1);
            string[] captions={"平均功率","机械能","角度 RAO","CWR"},hints={"有效配对时段的有符号机械能 / 有效秒数（W）","显示窗口内有效配对的机械能，不是整场累计（J）","规则波末段，转角基频单边幅值 / 入射波幅（rad/m）","同段平均机械功率 / (单位波峰宽波功率 × 装置迎浪宽度)，按百分比显示"};
            for(int i=0;i<4;i++){var l=BenchUi.Text(captions[i]);l.Margin=new Padding(0,6,1,6);metrics[i]=ValueLabel();table.Controls.Add(l,0,i);table.Controls.Add(metrics[i],1,i);tips.SetToolTip(l,hints[i]);tips.SetToolTip(metrics[i],hints[i]);}
            var railActions=new FlowLayoutPanel{Dock=DockStyle.Bottom,AutoSize=true,FlowDirection=FlowDirection.TopDown,WrapContents=false,Margin=Padding.Empty};
            parameters=Btn("新试次设置…",Settings,"settings");reviewParams=Btn("当前记录参数…",()=>{if(archiveData!=null)EditArchive();else if(trialPath!=null)OpenRecord(trialPath,true);},"reviewParams");legacy=Btn("离线分析工具…",OfflineTools,"offlineTools");railActions.Controls.Add(parameters);railActions.Controls.Add(reviewParams);railActions.Controls.Add(legacy);rail.Controls.Add(railActions,0,4);
            var plot=new TableLayoutPanel{ColumnCount=1,RowCount=4,Dock=DockStyle.Fill,Margin=Padding.Empty};
            plot.RowStyles.Add(new RowStyle(SizeType.Absolute,48));plot.RowStyles.Add(new RowStyle(SizeType.Percent,100));plot.RowStyles.Add(new RowStyle(SizeType.AutoSize));plot.RowStyles.Add(new RowStyle(SizeType.Absolute,32));body.Controls.Add(plot,1,0);
            var toolbar=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,BackColor=BenchUi.Paper,Margin=new Padding(0,0,0,5),Padding=new Padding(10,0,5,0)};
            toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));plot.Controls.Add(toolbar,0,0);toolbar.Controls.Add(Section("时程曲线"),0,0);
            var tools=BenchUi.Row();tools.Anchor=AnchorStyles.Right;layout.Width=78;layout.Name="layout";window.Width=78;window.Name="timeWindow";window.SelectedIndex=2;
            layout.SelectedIndexChanged+=delegate{scope.LayoutMode(layout.SelectedIndex==0);};window.SelectedIndexChanged+=delegate{ChangeWindow();};
            tools.Controls.Add(BenchUi.Text("排版"));tools.Controls.Add(layout);tools.Controls.Add(BenchUi.Text("窗口"));tools.Controls.Add(window);
            pause=Btn("暂停显示",ToggleFreeze,"freeze");export=Btn("导出窗口…",Export,"exportWindow");tools.Controls.Add(pause);tools.Controls.Add(export);toolbar.Controls.Add(tools,1,0);
            scope.Dock=DockStyle.Fill;scope.Margin=Padding.Empty;plot.Controls.Add(scope,0,1);tips.SetToolTip(layout,"拖动曲线标题交换位置；拖动两图间的分隔线调整大小。");tips.SetToolTip(pause,"只冻结屏幕；原始数据仍持续写盘。");
            seekBar.Controls.Add(BenchUi.Text("回看终点"));scrub.Minimum=0;scrub.Maximum=1000;scrub.Value=1000;scrub.Width=230;scrub.Name="reviewPosition";seekBar.Controls.Add(scrub);
            scrub.ValueChanged+=delegate{dirty=true;revision++;};SetupLabel(scrubValue,"",BenchUi.Muted);scrubValue.AutoSize=true;seekBar.Controls.Add(scrubValue);plot.Controls.Add(seekBar,0,2);
            var note=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,Margin=Padding.Empty};note.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));note.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            SetupLabel(waveNote,"",BenchUi.Muted);tips.SetToolTip(waveNote,"点击查看当前画面的计算依据与缺数原因。");waveNote.Cursor=Cursors.Hand;waveNote.Click+=delegate{if(frame!=null)MessageBox.Show(this,frame.Result.WaveStatus,"当前计算依据");};note.Controls.Add(waveNote,0,0);full=Btn("回看完整试次",ReviewFull,"reviewFull");full.Padding=Padding.Empty;note.Controls.Add(full,1,0);plot.Controls.Add(note,0,3);
            var footer=new TableLayoutPanel{ColumnCount=2,Dock=DockStyle.Fill,Margin=Padding.Empty,Padding=new Padding(14,0,14,0),BackColor=BenchUi.Panel};
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));SetupLabel(foot,"",BenchUi.Ink);SetupLabel(clockLabel,"",BenchUi.Muted);clockLabel.AutoSize=true;footer.Controls.Add(foot,0,0);footer.Controls.Add(clockLabel,1,0);shell.Controls.Add(footer,0,2);
            AllowDrop=true;DragEnter+=delegate(object s,DragEventArgs e){if(capturing==null&&!opening&&e.Data.GetDataPresent(DataFormats.FileDrop))e.Effect=DragDropEffects.Copy;};
            DragDrop+=delegate(object s,DragEventArgs e){var a=e.Data.GetData(DataFormats.FileDrop) as string[];if(a!=null&&a.Length==1)OpenRecord(a[0]);};
            KeyDown+=delegate(object s,KeyEventArgs e){if(e.Control&&e.KeyCode==Keys.O&&open.Enabled){PickFile();e.SuppressKeyPress=true;}else if(e.KeyCode==Keys.F6&&pause.Enabled){ToggleFreeze();e.SuppressKeyPress=true;}};
            paintClock.Interval=100;paintClock.Tick+=delegate{RefreshFrame();};FormClosing+=OnClosing;
            FormClosed+=delegate{closing=true;paintClock.Dispose();tips.Dispose();};SetAvailability();ClearValues();foot.Text="开始测试无需硬件，也不会打开任何串口。";
            mode.Name="trialState";foot.Name="trialFile";clockLabel.Name="rowCount";waveNote.Name="waveStatus";scope.Name="scopeCanvas";for(int i=0;i<metrics.Length;i++)metrics[i].Name="metric"+i;
            Shown+=delegate{paintClock.Start();if(!String.IsNullOrEmpty(initial))OpenRecord(initial);};
        }
        Button Btn(string text,Action action,string id,bool primary=false){var b=BenchUi.Button(text,()=>{try{action();}catch(Exception e){ShowError(e);}},primary);b.Name=id;return b;}
        static bool LoadTheme(){try{var line=File.ReadAllLines(ThemePath());return line.Length==0||!line[0].Trim().Equals("light",StringComparison.OrdinalIgnoreCase);}catch{return true;}}
        static string ThemePath(){return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"WEC Sensor Studio","theme.txt");}
        void ToggleTheme(){ApplyTheme(!darkTheme);}
        void ApplyTheme(bool dark){BenchUi.Apply(dark);darkTheme=dark;themeBtn.Text=dark?"浅色模式":"深色模式";
            try{var p=ThemePath();Directory.CreateDirectory(Path.GetDirectoryName(p));File.WriteAllText(p,dark?"dark":"light");}catch(IOException){}catch(UnauthorizedAccessException){}
            Recolor(this);scope.BackColor=BenchUi.Wash;scope.Invalidate();}
        // Repaint by role: read the role from the colour the control wears now, then take that role's colour in the new theme.
        void Recolor(Control c){var Roles=BenchUi.Roles;Color oldBack=c.BackColor,oldFore=c.ForeColor;string roleBack,roleFore;
            if(Roles.TryGetValue(oldBack,out roleBack))c.BackColor=RoleColor(roleBack);
            if(Roles.TryGetValue(oldFore,out roleFore))c.ForeColor=RoleColor(roleFore);
            var b=c as Button;if(b!=null&&b.FlatStyle==FlatStyle.Flat){bool primary=(string)b.Tag=="primary";b.BackColor=primary?BenchUi.Accent:BenchUi.Raised;b.ForeColor=primary?BenchUi.AccentInk:BenchUi.Ink;
                b.FlatAppearance.BorderColor=primary?BenchUi.Accent:BenchUi.Rule;
                b.FlatAppearance.MouseOverBackColor=primary?ControlPaint.Light(BenchUi.Accent,.14f):ControlPaint.Light(BenchUi.Raised,.14f);
                b.FlatAppearance.MouseDownBackColor=primary?ControlPaint.Dark(BenchUi.Accent,.10f):ControlPaint.Dark(BenchUi.Raised,.10f);}
            var k=c as ComboBox;if(k!=null){k.BackColor=BenchUi.Panel;k.ForeColor=BenchUi.Ink;}
            var chk=c as CheckBox;if(chk!=null)chk.ForeColor=chk.Checked?BenchUi.Ink:BenchUi.Muted;
            var n=c as NumericUpDown;if(n!=null){n.BackColor=BenchUi.Panel;n.ForeColor=BenchUi.Ink;}
            foreach(Control child in c.Controls)Recolor(child);}
        static Color RoleColor(string role){switch(role){case "Deep":return BenchUi.Deep;case "Paper":return BenchUi.Paper;case "Wash":return BenchUi.Wash;case "Panel":return BenchUi.Panel;
            case "Raised":return BenchUi.Raised;case "Rule":return BenchUi.Rule;case "Muted":return BenchUi.Muted;case "Accent":return BenchUi.Accent;case "AccentInk":return BenchUi.AccentInk;
            case "Measured":return BenchUi.Measured;case "Derived":return BenchUi.Derived;default:return BenchUi.Ink;}}
        void ShowError(Exception e){MessageBox.Show(this,e.Message,"WEC Sensor Studio",MessageBoxButtons.OK,MessageBoxIcon.Information);}
        static Label Section(string text){var l=BenchUi.Text(text,true);l.Font=BenchUi.Heading;l.Margin=new Padding(0,2,0,6);return l;}
        static TableLayoutPanel Pairs(){var t=new TableLayoutPanel{Dock=DockStyle.Top,AutoSize=true,ColumnCount=2,Margin=Padding.Empty};t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));return t;}
        static Label ValueLabel(){return new Label{Text="—",AutoSize=false,Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleRight,Font=BenchUi.Number,ForeColor=BenchUi.Ink,Margin=Padding.Empty,AutoEllipsis=true};}
        static void SetupLabel(Label l,string text,Color c){l.Text=text;l.Dock=DockStyle.Fill;l.TextAlign=ContentAlignment.MiddleLeft;l.AutoEllipsis=true;l.ForeColor=c;l.Margin=Padding.Empty;}
        void ClearValues(){foreach(var l in latest.Concat(metrics))l.Text="—";waveNote.Text="转角、扭矩即可计算功率；波浪指标另需入射波面。";}
        void SetAvailability(){bool run=capturing!=null,arch=archiveData!=null;test.Visible=hardware.Visible=!run;stop.Visible=run;stop.Enabled=run&&!capturing.IsCancellationRequested;
            test.Enabled=hardware.Enabled=open.Enabled=parameters.Enabled=!run&&!opening;pause.Enabled=run || frozen;pause.Text=frozen?"恢复显示":"暂停显示";export.Enabled=frame!=null&&!opening;
            double first,last,lag;long n=0;if(!run&&!arch&&history!=null)history.Limits(out first,out last,out n,out lag);
            full.Visible=!run&&!arch&&n>0&&trialPath!=null&&File.Exists(trialPath);reviewParams.Visible=arch||full.Visible;reviewParams.Enabled=!opening;seekBar.Visible=arch;legacy.Enabled=!run&&!opening;window.Enabled=!frozen;
            if(arch&&window.Items.Count==windows.Length)window.Items.Add("全试次");else if(!arch&&window.Items.Count>windows.Length){if(window.SelectedIndex==windows.Length)window.SelectedIndex=2;window.Items.RemoveAt(windows.Length);}
            scrub.Enabled=arch&&window.SelectedIndex!=windows.Length;}
        void InvalidateTrial(){revision++;dirty=true;frozen=false;frame=null;readError="";scope.ShowFrame(null);ClearValues();clockLabel.Text="";}
        void StartTest(){if(capturing!=null||opening)return;string dir=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"WEC Sensor Studio","TestRuns");Directory.CreateDirectory(dir);
            string path=Path.Combine(dir,"TEST_"+DateTime.Now.ToString("yyyyMMdd_HHmmss_fff")+"_"+Guid.NewGuid().ToString("N").Substring(0,6)+".csv");var o=TrialFile.Copy(defaults);o.IncidentConfirmed=testWave;
            var names=BenchSimulator.Names.Take(testWave?3:2).ToArray();var map=BenchBinding.Suggest(names);bool include=testWave;
            StartRun("test",path,names,map,o,0,(read,status,token)=>BenchSimulator.Run(path,include,o.Period,read,token));}
        void Connect(){if(capturing!=null||opening)return;CaptureOptions[] buses;using(var d=new CaptureDialog(true)){if(d.ShowDialog(this)!=DialogResult.OK)return;buses=d.ConfiguredBuses;}
            var names=buses.SelectMany(b=>b.Channels.Select(c=>c.Name)).ToArray();var initial=TrialFile.Copy(defaults);initial.IncidentConfirmed=false;
            using(var m=new BenchSettings(names,BenchBinding.Suggest(names),initial,false,"设备通道与计算参数")){if(m.ShowDialog(this)!=DialogResult.OK)return;
                using(var s=new SaveFileDialog{Filter="原始测量记录 (*.csv)|*.csv",DefaultExt="csv",FileName="WEC_"+DateTime.Now.ToString("yyyyMMdd_HHmmss"),Title="为本次采集选择新文件"}){
                    if(s.ShowDialog(this)!=DialogResult.OK)return;string path=s.FileName;StartRun("hardware",path,names,m.Binding,m.Options,buses.Length,(read,status,token)=>CaptureDialog.RecordLive(buses,path,token,read,status));}}}
        delegate void RunSource(Action<int,double,double> read,Action<int,string> status,CancellationToken token);
        async void StartRun(string source,string path,string[] names,BenchBinding map,WaveOptions options,int ports,RunSource sourceRun){
            try{TrialFile.CheckNew(path);TrialFile.CheckOptions(options);TrialFile.Save(path,source,names,map,options);}catch(Exception e){ShowError(e);return;}
            InvalidateTrial();archiveData=null;history=new BenchHistory(map,false);binding=map;opts=options;trialPath=path;kind=source;outcome="";portText="";busesStatus=new string[ports];var log=history;
            var cts=new CancellationTokenSource();capturing=cts;mode.Text=kind=="test"?"模拟测试 · 正在记录":"实物采集 · 正在记录";foot.Text=Path.GetFileName(path);SetAvailability();
            try{await Task.Run(()=>sourceRun(log.Add,delegate(int i,string s){lock(statusLock){busesStatus[i]=((char)('A'+i))+"："+s;portText=String.Join("   ",busesStatus.Where(x=>x!=null));}},cts.Token));}
            catch(Exception ex){outcome="采集中断："+ex.Message;
                // This call created the trial metadata. If no raw record survived, do not strand it or block a retry.
                if(!File.Exists(path)){try{File.Delete(TrialFile.Meta(path));}catch(IOException){}catch(UnauthorizedAccessException){}}}
            finally{capturing=null;cts.Dispose();if(!closing){frozen=false;revision++;dirty=true;if(outcome=="")outcome="记录已结束";mode.Text=(kind=="test"?"模拟测试":"实物采集")+" · 已结束";
                    foot.Text=outcome+"   |   "+(File.Exists(path)?path:"未生成原始记录");tips.SetToolTip(foot,foot.Text);SetAvailability();if(closeAfterStop)Close();}}
        }
        void StopRun(){if(capturing==null)return;capturing.Cancel();stop.Enabled=false;mode.Text="正在结束 · 等待写盘";}
        void OnClosing(object sender,FormClosingEventArgs e){if(capturing!=null){e.Cancel=true;if(closeAfterStop)return;
            if(MessageBox.Show(this,"结束当前试次并关闭？已采数据将保存在原始 CSV。","正在记录",MessageBoxButtons.YesNo,MessageBoxIcon.Question)!=DialogResult.Yes)return;closeAfterStop=true;StopRun();}else{closing=true;paintClock.Stop();}}
        void ToggleFreeze(){if(frame==null)return;frozen=!frozen;revision++;dirty=true;SetAvailability();}
        void ChangeWindow(){dirty=true;revision++;}
        async void RefreshFrame(){if(closing||opening||history==null)return;double first,last,silence;long count;history.Limits(out first,out last,out count,out silence);bool live=capturing!=null,archive=archiveData!=null;
            if(live){string state;lock(statusLock){state=portText;}foot.Text=(frozen?"画面暂停，记录继续":"正在写入 "+(kind=="test"?"模拟 CSV":"原始 CSV"))+"   |   "+(state==""?Path.GetFileName(trialPath):state);tips.SetToolTip(foot,trialPath);
                if(count>0&&silence>Math.Max(1,opts.MaxGap*3))foot.Text+="   |   正在等待新回复";}
            clockLabel.Text=String.Format(TrialFile.Inv,"{0:N0} 行    {1:0.0} s",count,count==0?0:last-first);
            if(count==0||frozen||calculating||(!dirty&&!live))return;dirty=false;
            bool all=archive&&window.SelectedIndex==windows.Length;double span=all?Math.Max(.000001,last-first):windows[Math.Max(0,Math.Min(windows.Length-1,window.SelectedIndex))],end=last;
            if(archive){end=first+Math.Min(last-first,span)+Math.Max(0,last-first-span)*scrub.Value/1000.0;scrubValue.Text=end.ToString("0.00",TrialFile.Inv)+" s";}
            else if(live)end=last+silence;
            double a=Math.Max(first,end-span),b=archive?Math.Max(a+.000001,end):Math.Max(first+span,end);var h=history;var o=opts;int rev=revision;calculating=true;
            try{var f=await Task.Run(()=>ScopeFrame.Make(h,o,a,b,count,live?(double?)end:null));if(closing||rev!=revision||frozen||opening)return;
                frame=f;scope.ShowFrame(f);if(f.Result==null)return;UpdateValues(f,end,live);SetAvailability();}
            catch(Exception ex){if(!closing && rev==revision){readError="本窗口无法计算："+ex.Message;ClearValues();scope.ShowFrame(null);frame=null;waveNote.Text=readError;SetAvailability();}}
            finally{calculating=false;}
        }
        void UpdateValues(ScopeFrame f,double t,bool live){var r=f.Result;bool[] fresh=new bool[5];for(int i=0;i<5;i++){
                var a=f.Lines[i];int j=a.Length-1;while(j>=0&&double.IsNaN(a[j].V)&&a[a.Length-1].T-a[j].T<=f.Gap)j--;
                fresh[i]=j>=0&&!double.IsNaN(a[j].V)&&a[a.Length-1].T-a[j].T<=f.Gap&&(!live||t-a[j].T<=f.Gap*1.5);latest[i].Text=fresh[i]?ScopeCanvas.Fmt(a[j].V)+" "+ScopeFrame.Units[i]:"—";}
            metrics[0].Text=WithUnit(r.MeanPower,"W");metrics[1].Text=WithUnit(r.Energy,"J");bool waveFresh=!live||(fresh[0]&&fresh[4]);
            metrics[2].Text=WithUnit(waveFresh?r.Rao:double.NaN,"rad/m");metrics[3].Text=WithUnit(waveFresh&&(!live||fresh[1])?r.Cwr*100:double.NaN,"%");
            string ws;
            if(!opts.IncidentConfirmed)ws="未启用波浪指标：未确认入射波面";
            else if(!waveFresh)ws="等待新的角度与入射波面";
            else if(!double.IsNaN(r.Cwr))ws="规则波指标取末 "+opts.Cycles+" 个整周期，T = "+opts.Period.ToString("0.###",TrialFile.Inv)+" s";
            else if(!double.IsNaN(r.Rao))ws="RAO 已就绪；CWR 需要同窗有效扭矩和入射波功率";
            else {int cut=r.WaveStatus.LastIndexOf("未计算 RAO/CWR：",StringComparison.Ordinal);ws=cut>=0?r.WaveStatus.Substring(cut+"未计算 RAO/CWR：".Length):"等待连续的入射波和转角";}
            waveNote.Text="有效配对 "+r.ValidSeconds.ToString("0.00",TrialFile.Inv)+" s   |   "+ws;}
        static string WithUnit(double v,string unit){return double.IsNaN(v)||double.IsInfinity(v)?"—":ScopeCanvas.Fmt(v)+" "+unit;}
        void PickFile(){using(var f=new OpenFileDialog{Title="打开试次记录",Filter="试次和厂家记录|*.csv;*.tsv;*.txt;*.tdms;*.xls|所有文件|*.*"})if(f.ShowDialog(this)==DialogResult.OK)OpenRecord(f.FileName);}
        void ReviewFull(){if(trialPath!=null)OpenRecord(trialPath);}
        void OfflineTools(){var f=new StudioForm(trialPath!=null&&File.Exists(trialPath)?trialPath:null);f.Show(this);}
        void Settings(){if(capturing!=null||opening)return;
            using(var s=new BenchSettings(null,null,defaults,testWave,"新试次参数与测试源")){if(s.ShowDialog(this)==DialogResult.OK){defaults=s.Options;testWave=s.TestWave;foot.Text="新试次将使用这些参数。模拟源：转角、扭矩"+(testWave?"及入射波面。":"。");}}}
        async void EditArchive(){var data=archiveData;BenchBinding m;WaveOptions o;using(var s=new BenchSettings(data.Names,binding,opts,false,"回看计算参数（不修改原始试次）")){if(s.ShowDialog(this)!=DialogResult.OK)return;m=s.Binding;o=s.Options;}
            opening=true;SetAvailability();try{var h=await Task.Run(()=>BenchHistory.Import(data,m));if(!closing){history=h;binding=m;opts=o;InvalidateTrial();mode.Text="回看 · 参数已调整";}}
            catch(Exception e){if(!closing)ShowError(e);}finally{opening=false;if(!closing)SetAvailability();}}
        async void OpenRecord(string path,bool configure=false){if(opening||capturing!=null)return;string ext=Path.GetExtension(path).ToLowerInvariant();
            if(ext==".xls"||ext==".tdms"){var f=new StudioForm(path);f.Show(this);return;}opening=true;SetAvailability();string old=mode.Text;mode.Text="正在读取记录…";
            try{var data=await Task.Run(()=>DataTools.Load(path));if(closing)return;string source;BenchBinding m;WaveOptions o;bool known;
                try{known=TrialFile.Read(path,data.Names,out source,out m,out o);}catch(Exception ex){if(MessageBox.Show(this,ex.Message+"\n手动指定通道、单位和计算参数？","无法使用试次参数",MessageBoxButtons.YesNo,MessageBoxIcon.Warning)!=DialogResult.Yes)return;
                    known=false;source="import";m=BenchBinding.Suggest(data.Names);o=new WaveOptions();}
                if(!known||configure){if(!known)o=TrialFile.Copy(defaults);using(var s=new BenchSettings(data.Names,m,o,false,"回看：确认通道、单位与入射波")){if(s.ShowDialog(this)!=DialogResult.OK)return;m=s.Binding;o=s.Options;}}
                var h=await Task.Run(()=>BenchHistory.Import(data,m));if(closing)return;InvalidateTrial();archiveData=data;history=h;binding=m;opts=o;kind=source;trialPath=path;outcome="";scrub.Value=1000;
                old="回看 · "+(source=="test"?"模拟测试":source=="hardware"?"实物采集":"导入记录");foot.Text=path;tips.SetToolTip(foot,path);
            }catch(Exception e){if(!closing)ShowError(e);}finally{opening=false;if(!closing){mode.Text=old;SetAvailability();}}}
        void Export(){var f=frame;if(f==null)return;using(var s=new SaveFileDialog{Filter="当前窗口数据|*.csv",DefaultExt="csv",FileName=Path.GetFileNameWithoutExtension(trialPath)+"_window",Title="导出当前画面及指标（新文件）"}){
            if(s.ShowDialog(this)!=DialogResult.OK)return;string path=s.FileName;if(File.Exists(path)||File.Exists(path+".txt"))throw new IOException("请使用新文件名，原始试次和既有导出不会被覆盖。");
            f.Export(path);using(var w=new StreamWriter(new FileStream(path+".txt",FileMode.CreateNew,FileAccess.Write,FileShare.Read),new UTF8Encoding(true))){w.WriteLine("WEC Sensor Studio 1.2");w.WriteLine("来源："+kind+"  "+trialPath);w.WriteLine("显示窗口 / s："+TrialFile.Num(f.Start)+" … "+TrialFile.Num(f.End));
                w.WriteLine("列为换算后的工程量和派生量，空单元格不是零。P = "+(opts.TorqueSign<0?"−":"+")+"τω；单位 rad/s、W、J。");w.WriteLine("最长间隔 / s："+TrialFile.Num(opts.MaxGap));
                for(int i=0;i<3;i++)w.WriteLine(new[]{"角度","扭矩","波面"}[i]+"原列（从 1 起，不含时间）："+(binding.Columns[i]<0?"未接":(binding.Columns[i]+1).ToString()+"，单位 "+BenchBinding.UnitNames[i][binding.Units[i]]));
                w.WriteLine("有效配对秒数："+TrialFile.Num(f.Result.ValidSeconds));w.WriteLine("窗口平均机械功率："+WithUnit(f.Result.MeanPower,"W"));w.WriteLine("窗口机械能："+WithUnit(f.Result.Energy,"J"));
                w.WriteLine("规则入射波确认："+opts.IncidentConfirmed+"；周期 / s："+TrialFile.Num(opts.Period)+"；整周期数："+opts.Cycles+"；水深 / m："+TrialFile.Num(opts.Depth)+"；迎浪宽度 / m："+TrialFile.Num(opts.Width)+"；密度 / kg/m³："+TrialFile.Num(opts.Density));
                w.WriteLine("角度 RAO："+WithUnit(f.Result.Rao,"rad/m")+"；CWR："+WithUnit(f.Result.Cwr*100,"%"));w.WriteLine(f.Result.WaveStatus);}
            MessageBox.Show(this,"已保存窗口 CSV 和同名 .txt 指标说明。","导出完成");}}
    }
}
