using System;
using System.Drawing;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using System.Windows.Forms.DataVisualization.Charting;

[assembly: System.Reflection.AssemblyTitle("WEC Sensor Studio")]
[assembly: System.Reflection.AssemblyProduct("WEC Sensor Studio")]
[assembly: System.Reflection.AssemblyDescription("水槽试验传感器数据采集与分析")]
[assembly: System.Reflection.AssemblyVersion("1.2.0.0")]

namespace WecStudio
{
    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new Workbench(args.Length == 1 ? args[0] : null));
        }
    }
    public sealed class StudioForm : Form
    {
        static readonly Color Navy=Color.FromArgb(25,49,66), Teal=Color.FromArgb(7,112,115), Line=Color.FromArgb(221,230,234);
        static readonly Color[] Palette={Teal,Color.FromArgb(190,85,40),Color.SteelBlue,Color.Purple,Color.OliveDrab,
            Color.IndianRed,Color.DarkCyan,Color.RoyalBlue,Color.OrangeRed,Color.DarkGoldenrod,Color.Brown,Color.SlateBlue};
        readonly CheckedListBox channels=new CheckedListBox();
        readonly Chart chart=new Chart();
        readonly TextBox summary=new TextBox(), startBox=new TextBox(), endBox=new TextBox();
        readonly Label title=new Label(), status=new Label();
        readonly CheckBox zero=new CheckBox();
        readonly NumericUpDown smooth=new NumericUpDown();
        readonly TabControl tabs=new TabControl();
        SampleSet raw, calibrated, view;
        string path;
        string[] names;
        double[] gains, offsets;
        bool changingChecks;
        double appliedStart,appliedEnd;bool appliedZero;int appliedWindow;

        public StudioForm(string initialFile)
        {
            Text="WEC Sensor Studio · 水槽试验采集与分析";
            Font=new Font("Microsoft YaHei UI",9F); ForeColor=Navy; BackColor=Color.FromArgb(244,248,249);
            MinimumSize=new Size(950,660); Size=new Size(1160,760); StartPosition=FormStartPosition.CenterScreen;
            AutoScaleMode=AutoScaleMode.Dpi;
            var root=Rows(70,0,36); Controls.Add(root);
            var top=new TableLayoutPanel { Dock=DockStyle.Fill,ColumnCount=2,Margin=Padding.Empty,BackColor=Navy,Padding=new Padding(18,0,12,0) };
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100)); top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            top.Controls.Add(new Label{Text="WEC Sensor Studio",ForeColor=Color.White,Font=new Font("Segoe UI",20,FontStyle.Bold),
                Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleLeft},0,0);
            var actions=Bar(); actions.Anchor=AnchorStyles.Right;
            actions.Controls.Add(Btn("打开记录…",Open,true)); actions.Controls.Add(Btn("串口采集…",StartCaptureDialog,false));
            actions.Controls.Add(Btn("演示数据",()=>SetData(DataTools.Demo(),null),false));
            top.Controls.Add(actions,1,0); root.Controls.Add(top,0,0);
            var body=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,Margin=new Padding(12)};
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,248)); body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100)); root.Controls.Add(body,0,1);
            var rail=Rows(35,0,40,35,58,31,36,40);
            rail.Padding=new Padding(12,4,12,7); rail.Margin=new Padding(0,0,8,0); rail.BackColor=Color.White; body.Controls.Add(rail,0,0);
            rail.Controls.Add(LabelText("显示通道",true),0,0); channels.Dock=DockStyle.Fill;channels.CheckOnClick=true;channels.HorizontalScrollbar=true;
            channels.IntegralHeight=false; channels.BorderStyle=BorderStyle.None; rail.Controls.Add(channels,0,1);
            channels.ItemCheck+=delegate{if(!changingChecks && IsHandleCreated)BeginInvoke((Action)(()=>Safe(Draw)));};
            rail.Controls.Add(Btn("名称、单位与标定…",Calibrate,false),0,2);
            rail.Controls.Add(LabelText("处理区间 · 可在图中拖选",true),0,3);
            var times=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=2,Margin=Padding.Empty};
            times.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));times.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));
            times.Controls.Add(LabelText("起点 / s",false),0,0);times.Controls.Add(LabelText("终点 / s",false),1,0);
            startBox.Dock=endBox.Dock=DockStyle.Fill;times.Controls.Add(startBox,0,1);times.Controls.Add(endBox,1,1);rail.Controls.Add(times,0,4);
            zero.Text="以区间首个有效值归零";zero.Dock=DockStyle.Fill;rail.Controls.Add(zero,0,5);
            var win=Bar();win.Controls.Add(new Label{Text="移动平均 / 点",AutoSize=true,Margin=new Padding(1,6,12,0)});
            smooth.Minimum=1;smooth.Maximum=100000;smooth.Value=1;smooth.Width=78;win.Controls.Add(smooth);rail.Controls.Add(win,0,6);
            var edits=Bar();edits.Controls.Add(Btn("应用",Apply,true));edits.Controls.Add(Btn("复原",ResetData,false));rail.Controls.Add(edits,0,7);
            var right=Rows(43,0,49);right.BackColor=Color.White;right.Padding=new Padding(12,3,12,6);body.Controls.Add(right,1,0);
            title.TextAlign=ContentAlignment.MiddleLeft;title.Font=new Font(Font,FontStyle.Bold);title.Dock=DockStyle.Fill;title.AutoEllipsis=true;right.Controls.Add(title,0,0);
            tabs.Dock=DockStyle.Fill;var ts=new TabPage("时程曲线");var stats=new TabPage("通道统计");tabs.TabPages.Add(ts);tabs.TabPages.Add(stats);right.Controls.Add(tabs,0,1);
            chart.Dock=DockStyle.Fill;var area=new ChartArea("Time");area.AxisX.Title="时间 / s";area.AxisY.Title="通道读数";
            area.AxisX.IsMarginVisible=false;area.AxisY.IsStartedFromZero=false;
            foreach(var ax in new[]{area.AxisX,area.AxisY}){ax.MajorGrid.LineColor=Line;ax.LineColor=Color.SlateGray;ax.MajorTickMark.LineColor=Line;ax.LabelStyle.Format="G5";}
            area.CursorX.IsUserEnabled=true;area.CursorX.IsUserSelectionEnabled=true;area.CursorX.Interval=0;
            area.CursorX.SelectionColor=Color.FromArgb(184,223,222);area.AxisX.ScaleView.Zoomable=false;
            chart.SelectionRangeChanged+=delegate(object sender,CursorEventArgs e){
                if(view==null || e.Axis!=area.AxisX || double.IsNaN(e.NewSelectionStart) || double.IsNaN(e.NewSelectionEnd))return;
                double left=Math.Max(view.Time.First(),Math.Min(e.NewSelectionStart,e.NewSelectionEnd));
                double rightTime=Math.Min(view.Time.Last(),Math.Max(e.NewSelectionStart,e.NewSelectionEnd));
                if(rightTime<=left)return;
                startBox.Text=left.ToString("R",CultureInfo.InvariantCulture);endBox.Text=rightTime.ToString("R",CultureInfo.InvariantCulture);
            };
            chart.ChartAreas.Add(area);chart.Legends.Add(new Legend{Docking=Docking.Bottom,Alignment=StringAlignment.Center});ts.Controls.Add(chart);
            summary.Dock=DockStyle.Fill;summary.ReadOnly=true;summary.Multiline=true;summary.WordWrap=false;summary.ScrollBars=ScrollBars.Both;
            summary.BackColor=Color.White;summary.BorderStyle=BorderStyle.None;stats.Padding=new Padding(12);stats.Controls.Add(summary);
            var exports=Bar();exports.Controls.Add(Btn("频谱与主周期…",Spectrum,false));exports.Controls.Add(Btn("导出当前数据…",Export,false));exports.Controls.Add(Btn("保存曲线 PNG…",ExportImage,false));exports.Controls.Add(Btn("导出处理记录…",ExportLog,false));right.Controls.Add(exports,0,2);
            status.Dock=DockStyle.Fill;status.TextAlign=ContentAlignment.MiddleLeft;status.AutoEllipsis=true;status.Padding=new Padding(16,0,0,0);
            status.BackColor=Color.FromArgb(228,238,239);root.Controls.Add(status,0,2);
            AllowDrop=true;DragEnter+=delegate(object s,DragEventArgs e){if(e.Data.GetDataPresent(DataFormats.FileDrop))e.Effect=DragDropEffects.Copy;};
            DragDrop+=delegate(object s,DragEventArgs e){var files=e.Data.GetData(DataFormats.FileDrop) as string[];if(files!=null && files.Length==1)Safe(()=>LoadPath(files[0]));};
            SetData(DataTools.Demo(),null);
            if(initialFile!=null)Shown+=delegate{Safe(()=>LoadPath(initialFile));};
        }
        static TableLayoutPanel Rows(params int[] heights)
        {
            var t=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=heights.Length,Margin=Padding.Empty};
            foreach(int h in heights)t.RowStyles.Add(h==0?new RowStyle(SizeType.Percent,100):new RowStyle(SizeType.Absolute,h));
            return t;
        }
        FlowLayoutPanel Bar(){return new FlowLayoutPanel{AutoSize=true,WrapContents=false,Margin=Padding.Empty,Anchor=AnchorStyles.Left};}
        Label LabelText(string s,bool bold){return new Label{Text=s,Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleLeft,Font=bold?new Font(Font,FontStyle.Bold):Font};}
        Button Btn(string text,Action action,bool primary)
        {
            var b=new Button{Text=text,AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,Padding=new Padding(7,2,7,2),Margin=new Padding(2,2,4,2),
                FlatStyle=FlatStyle.Flat,ForeColor=primary?Color.White:Navy,BackColor=primary?Teal:Color.White};
            b.FlatAppearance.BorderColor=primary?Teal:Line;b.Click+=delegate{Safe(action);};return b;
        }
        void Safe(Action a){try{a();}catch(Exception e){MessageBox.Show(this,e.Message,"WEC Sensor Studio",MessageBoxButtons.OK,MessageBoxIcon.Information);}}
        void Open()
        {
            using(var d=new OpenFileDialog{Filter="记录文件|*.xls;*.tdms;*.csv;*.tsv;*.txt|所有文件|*.*"})
                if(d.ShowDialog(this)==DialogResult.OK)LoadPath(d.FileName);
        }
        public void LoadPath(string file)
        {
            string ext=Path.GetExtension(file).ToLowerInvariant();SampleSet data;
            if(ext==".xls" || ext==".tdms"){
                try{data=VendorImport.Load(file);}
                catch(MissingSamplePeriodException){
                    double? dt=IntervalDialog();if(!dt.HasValue)return;data=VendorImport.Load(file,dt.Value);}
            }else data=DataTools.Load(file);
            SetData(data,file);
        }
        double? IntervalDialog()
        {
            using(var f=new Form{Text="原始记录缺少时间列",Size=new Size(460,196),Font=Font,StartPosition=FormStartPosition.CenterParent,FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false}){
                var l=new Label{Text="请输入本次试验已知的采样间隔（秒/点）。无法确认时请取消。",Bounds=new Rectangle(16,12,408,46)};
                var box=new TextBox{Bounds=new Rectangle(16,59,200,30)};
                var ok=new Button{Text="按此间隔导入",Bounds=new Rectangle(193,112,112,30),DialogResult=DialogResult.OK};
                var cancel=new Button{Text="取消",Bounds=new Rectangle(320,112,84,30),DialogResult=DialogResult.Cancel};
                f.Controls.AddRange(new Control[]{l,box,ok,cancel});f.CancelButton=cancel;f.AcceptButton=ok;
                if(f.ShowDialog(this)!=DialogResult.OK)return null;double x=Number(box.Text);if(x<=0)throw new FormatException("间隔必须大于零。");return x;
            }
        }
        internal static double Number(string s)
        {
            double x;if(!double.TryParse(s,NumberStyles.Float,CultureInfo.InvariantCulture,out x) || double.IsNaN(x) || double.IsInfinity(x))
                throw new FormatException("请输入有限数值，小数点用 .");return x;
        }
        void StartCaptureDialog(){using(var d=new CaptureDialog())if(d.ShowDialog(this)==DialogResult.OK && d.Result!=null)SetData(d.Result,File.Exists(d.Result.Source)?d.Result.Source:null);}
        void Spectrum(){using(var d=new SpectrumDialog(view))d.ShowDialog(this);}

        void SetData(SampleSet d,string file)
        {
            if(d==null || d.Time.Count==0 || d.Names.Length==0)throw new InvalidDataException("记录为空。");
            raw=calibrated=view=d;path=file;names=(string[])raw.Names.Clone();
            gains=Enumerable.Repeat(1.0,names.Length).ToArray();offsets=new double[names.Length];
            Populate(null);FullRange();title.Text=file==null?d.Source:Path.GetFileName(file);RefreshData();
        }
        void Populate(HashSet<int> selected)
        {
            changingChecks=true;try{channels.Items.Clear();for(int i=0;i<names.Length;i++)channels.Items.Add(names[i],selected==null?i<2:selected.Contains(i));}finally{changingChecks=false;}
        }
        void FullRange()
        {
            startBox.Text=raw.Time.First().ToString("R",CultureInfo.InvariantCulture);endBox.Text=raw.Time.Last().ToString("R",CultureInfo.InvariantCulture);
            zero.Checked=false;smooth.Value=1;RememberSettings();
        }
        void ResetData()
        {
            var checkedIds=new HashSet<int>(channels.CheckedIndices.Cast<int>());SetData(raw,path);Populate(checkedIds);Draw();
        }
        SampleSet Process(SampleSet source)
        {
            var result=DataTools.Process(source,Number(startBox.Text),Number(endBox.Text),zero.Checked,(int)smooth.Value);
            if(result.Time.Count==0)throw new InvalidDataException("区间内没有数据。");return result;
        }
        void RememberSettings(){appliedStart=Number(startBox.Text);appliedEnd=Number(endBox.Text);appliedZero=zero.Checked;appliedWindow=(int)smooth.Value;}
        void Apply(){var d=Process(calibrated);view=d;RememberSettings();RefreshData();}
        void Calibrate()
        {
            using(var f=new ScaleDialog(raw.Names,names,gains,offsets)){
                if(f.ShowDialog(this)!=DialogResult.OK)return;
                var d=new SampleSet(f.Labels,raw.Source);
                for(int r=0;r<raw.Time.Count;r++){
                    var row=new double[names.Length];
                    for(int c=0;c<row.Length;c++){row[c]=raw.Values[r][c]*f.Gains[c]+f.Offsets[c];if(double.IsInfinity(row[c]))throw new FormatException("标定超出数值范围。");}
                    d.Add(raw.Time[r],row);
                }
                var processed=Process(d);calibrated=d;view=processed;RememberSettings();names=f.Labels;gains=f.Gains;offsets=f.Offsets;
                Populate(new HashSet<int>(channels.CheckedIndices.Cast<int>()));RefreshData();
            }
        }
        void RefreshData()
        {
            summary.Text=DataTools.Statistics(view).Replace("\r\n","\n").Replace("\n",Environment.NewLine);
            status.Text=string.Format("{0:N0} 行  ·  {1} 通道  ·  {2:G7} 至 {3:G7} s   |   {4}",view.Time.Count,names.Length,view.Time.First(),view.Time.Last(),view.Source);
            Draw();
        }
        void Draw()
        {
            chart.ChartAreas[0].CursorX.SelectionStart=double.NaN;chart.ChartAreas[0].CursorX.SelectionEnd=double.NaN;chart.Series.Clear();chart.Titles.Clear();
            foreach(int c in channels.CheckedIndices){
                var s=new Series("channel"+c){LegendText=names[c],ChartType=SeriesChartType.FastLine,Color=Palette[c%Palette.Length],BorderWidth=2};
                chart.Series.Add(s);Envelope(s,c);
                if(s.Points.Count==1){s.ChartType=SeriesChartType.Point;s.MarkerSize=6;}
            }
            if(chart.Series.Count==0)chart.Titles.Add("请勾选要显示的通道");
            chart.ChartAreas[0].RecalculateAxesScale();chart.Invalidate();
        }
        // Display bounded point counts while retaining local extrema in acquisition order.
        void Envelope(Series series,int c)
        {
            int n=view.Time.Count,step=Math.Max(1,(int)Math.Ceiling(n/2000.0));
            for(int k=0;k<n;k+=step){
                int first=-1,last=-1,lo=-1,hi=-1;
                for(int i=k;i<Math.Min(k+step,n);i++){
                    double x=view.Values[i][c];if(double.IsNaN(x))continue;
                    if(first<0)first=i;last=i;
                    if(lo<0 || x<view.Values[lo][c])lo=i;
                    if(hi<0 || x>view.Values[hi][c])hi=i;
                }
                if(first<0)continue;
                int previous=-1;
                foreach(int i in new[]{first,Math.Min(lo,hi),Math.Max(lo,hi),last}){
                    if(i!=previous)series.Points.AddXY(view.Time[i],view.Values[i][c]);previous=i;
                }
            }
        }
        void SaveResult(string extension,Action<string> write)
        {
            using(var d=new SaveFileDialog{Filter=extension.ToUpperInvariant()+"|*."+extension,DefaultExt=extension,
                FileName=(path==null?"WEC":Path.GetFileNameWithoutExtension(path))+"_processed."+extension}){
                if(d.ShowDialog(this)!=DialogResult.OK)return;
                if(path!=null && string.Equals(Path.GetFullPath(path),Path.GetFullPath(d.FileName),StringComparison.OrdinalIgnoreCase))
                    throw new IOException("请选择新的文件名以保留原始记录。");
                var tmp=Path.Combine(Path.GetDirectoryName(d.FileName),"."+Guid.NewGuid().ToString("N")+".tmp");
                try {write(tmp);if(File.Exists(d.FileName))File.Replace(tmp,d.FileName,null);else File.Move(tmp,d.FileName);}
                finally{if(File.Exists(tmp))File.Delete(tmp);}
            }
        }
        void ExportLog()
        {
            SaveResult("txt",dest=>{
                using(var w=new StreamWriter(dest,false,new System.Text.UTF8Encoding(true))){
                    w.WriteLine("WEC Sensor Studio / 数据处理记录");w.WriteLine("原始记录  "+(path??raw.Source));w.WriteLine(raw.Source);
                    w.WriteLine(string.Format(CultureInfo.InvariantCulture,"处理区间  {0:R} 至 {1:R} s",appliedStart,appliedEnd));
                    w.WriteLine("以区间首个有效读数归零  "+(appliedZero?"是":"否"));w.WriteLine("尾部移动平均窗口（每通道有效样本）  "+appliedWindow);
                    w.WriteLine("工程值 = 原值 × 系数 + 偏移");for(int i=0;i<names.Length;i++)
                        w.WriteLine(string.Format(CultureInfo.InvariantCulture,"{0} → {1}   系数 {2:R}   偏移 {3:R}",raw.Names[i],names[i],gains[i],offsets[i]));
                    w.WriteLine();w.WriteLine(DataTools.Statistics(view));
                }
            });
        }
        void Export(){SaveResult("csv",p=>DataTools.Save(view,p));}
        void ExportImage(){if(channels.CheckedIndices.Count==0)throw new InvalidOperationException("请先选择要绘制的通道。");
            tabs.SelectedIndex=0;chart.Update();SaveResult("png",p=>chart.SaveImage(p,ChartImageFormat.Png));}
    }
    sealed class ScaleDialog : Form
    {
        public string[] Labels;public double[] Gains,Offsets;
        readonly DataGridView grid=new DataGridView();
        public ScaleDialog(string[] original,string[] names,double[] gains,double[] offsets)
        {
            Text="通道名称、单位与标定";Size=new Size(740,450);StartPosition=FormStartPosition.CenterParent;Font=new Font("Microsoft YaHei UI",9F);
            var panel=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=3,Padding=new Padding(12)};
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute,40));panel.RowStyles.Add(new RowStyle(SizeType.Percent,100));panel.RowStyles.Add(new RowStyle(SizeType.Absolute,44));Controls.Add(panel);
            panel.Controls.Add(new Label{Dock=DockStyle.Fill,Text="工程值 = 原始读数 × 系数 + 偏移。名称中可以写单位，例如“系泊张力 [N]” 。"},0,0);
            grid.Dock=DockStyle.Fill;grid.AllowUserToAddRows=false;grid.AllowUserToDeleteRows=false;grid.RowHeadersVisible=false;grid.AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill;
            foreach(string h in new[]{"原始通道","名称与单位","系数","偏移"})grid.Columns.Add("c"+grid.Columns.Count,h);
            foreach(DataGridViewColumn c in grid.Columns)c.SortMode=DataGridViewColumnSortMode.NotSortable;grid.Columns[0].ReadOnly=true;
            for(int i=0;i<names.Length;i++)grid.Rows.Add(original[i],names[i],gains[i].ToString("R",CultureInfo.InvariantCulture),offsets[i].ToString("R",CultureInfo.InvariantCulture));
            panel.Controls.Add(grid,0,1);var actions=new FlowLayoutPanel{Dock=DockStyle.Fill,FlowDirection=FlowDirection.RightToLeft};
            var ok=new Button{Text="应用"};var cancel=new Button{Text="取消",DialogResult=DialogResult.Cancel};
            actions.Controls.Add(ok);actions.Controls.Add(cancel);panel.Controls.Add(actions,0,2);CancelButton=cancel;
            ok.Click+=delegate{try{
                grid.EndEdit();int count=grid.Rows.Count;Labels=new string[count];Gains=new double[count];Offsets=new double[count];var used=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for(int i=0;i<count;i++){var cells=grid.Rows[i].Cells;Labels[i]=Convert.ToString(cells[1].Value).Trim();
                    if(Labels[i].Length==0 || !used.Add(Labels[i]))throw new FormatException("通道名称必须非空且唯一。");
                    Gains[i]=StudioForm.Number(Convert.ToString(cells[2].Value));Offsets[i]=StudioForm.Number(Convert.ToString(cells[3].Value));}
                DialogResult=DialogResult.OK;
            }catch(Exception e){MessageBox.Show(this,e.Message,Text);}};
        }
    }
}
