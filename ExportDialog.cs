using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace WecStudio
{
    // One thing the export centre can hand over: what it is, what span it covers, and the file it becomes.
    internal sealed class ExportItem
    {
        internal string Name,Scope,Format,Detail,FileName,Reason;
        internal bool Enabled;
    }

    internal static class ExportRunner
    {
        // Each row pairs an item with the writer that produces its file inside a fresh folder.
        internal sealed class Entry
        {
            internal ExportItem Item;internal Action<string> Write;
            internal Entry(ExportItem i,Action<string> w){Item=i;Write=w;}
        }

        // Stages every file in a temporary folder beside the destination and only then publishes the folder.
        // A failure, a duplicate name or a cancel leaves the user's files untouched and no half-finished export behind.
        internal static string Publish(IEnumerable<Entry> entries,string parent,string folderName)
        {
            var work=entries.Where(e=>e.Item.Enabled&&e.Write!=null).ToList();
            if(work.Count==0)throw new InvalidOperationException("没有可导出的内容。");
            var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if(work.Any(w=>!names.Add(w.Item.FileName)))throw new IOException("导出清单里有重复的文件名。");
            string full=Path.GetFullPath(parent);Directory.CreateDirectory(full);
            string dest=Path.Combine(full,folderName);
            if(File.Exists(dest)||Directory.Exists(dest))throw new IOException("目标文件夹已经存在，请换一个名字；现有文件不会被覆盖。");
            string stage=Path.Combine(full,"."+folderName+"."+Guid.NewGuid().ToString("N")+".partial");
            Directory.CreateDirectory(stage);
            try
            {
                foreach(var w in work)w.Write(Path.Combine(stage,w.Item.FileName));
                Directory.Move(stage,dest);
            }
            finally{if(Directory.Exists(stage)){try{Directory.Delete(stage,true);}catch(IOException){}catch(UnauthorizedAccessException){}}}
            return dest;
        }
    }

    // Everything the export centre needs about one moment of one trial. Taken once, so every file of an export describes the same picture.
    internal sealed class ExportSource
    {
        internal string TrialPath,Kind;                                   // kind: test / hardware / import
        internal bool Recording,HasFrame,WholeRecord;
        internal ScopeFrame Frame;internal BenchBinding Binding;internal WaveOptions Options;
        internal Func<Bitmap> Picture;                                   // renders the visible chart exactly as the window shows it
        internal IReadOnlyList<TrialNote> Notes;internal double NoteFrom,NoteTo;   // span of notes to offer
    }

    internal sealed class ExportDialog : Form
    {
        internal ExportDialog(ExportSource s)
        {
            source=s;Text="导出中心";Font=BenchUi.Body;BackColor=BenchUi.Deep;ForeColor=BenchUi.Ink;AutoScaleMode=AutoScaleMode.Dpi;
            StartPosition=FormStartPosition.CenterParent;ClientSize=new Size(780,540);MinimumSize=new Size(660,430);MinimizeBox=false;MaximizeBox=false;
            var shell=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=4,Padding=new Padding(18,14,18,12)};
            shell.RowStyles.Add(new RowStyle(SizeType.AutoSize));shell.RowStyles.Add(new RowStyle(SizeType.Percent,100));shell.RowStyles.Add(new RowStyle(SizeType.Absolute,70));shell.RowStyles.Add(new RowStyle(SizeType.AutoSize));Controls.Add(shell);
            shell.Controls.Add(new Label{Text="选择要带走的内容。每项都写明了是什么、覆盖哪段时间、什么格式。",AutoSize=true,ForeColor=BenchUi.Muted,Margin=new Padding(0,0,0,10)},0,0);
            list=new ListView{View=View.Details,FullRowSelect=true,CheckBoxes=true,HeaderStyle=ColumnHeaderStyle.Nonclickable,HideSelection=false,BackColor=BenchUi.Paper,ForeColor=BenchUi.Ink,BorderStyle=BorderStyle.None,Dock=DockStyle.Fill};
            list.Columns.Add("导出项",180);list.Columns.Add("内容与范围",430);list.Columns.Add("格式",120);
            list.ItemCheck+=delegate(object o,ItemCheckEventArgs e){if(!rows[e.Index].Item.Enabled)e.NewValue=CheckState.Unchecked;};
            list.ItemChecked+=delegate{Summary();};list.SelectedIndexChanged+=delegate{Describe();};shell.Controls.Add(list,0,1);
            detail=new Label{Text="",AutoSize=false,Dock=DockStyle.Fill,ForeColor=BenchUi.Muted,Margin=new Padding(0,8,0,8)};shell.Controls.Add(detail,0,2);
            var bar=BenchUi.Row();bar.Anchor=AnchorStyles.Right;var cancel=BenchUi.Button("取消",()=>DialogResult=DialogResult.Cancel);
            bar.Controls.Add(cancel);bar.Controls.Add(BenchUi.Button("打开所在文件夹",()=>{if(lastFolder!=null)OpenFolder(lastFolder);}));go=BenchUi.Button("导出所选",DoExport,true);bar.Controls.Add(go);shell.Controls.Add(bar,0,3);
            CancelButton=cancel;AcceptButton=go;Populate();Summary();
        }
        readonly ExportSource source;readonly ListView list;readonly Label detail;readonly Button go;readonly List<ExportRunner.Entry> rows=new List<ExportRunner.Entry>();string lastFolder;
        void Add(ExportItem item,Action<string> write)
        {
            rows.Add(new ExportRunner.Entry(item,write));
            string body=item.Enabled?item.Scope+"　"+item.Detail:(String.IsNullOrEmpty(item.Scope)||item.Scope=="—"?item.Reason:item.Scope+"　"+item.Reason);
            list.Items.Add(new ListViewItem(new[]{item.Name,body,item.Format}){Checked=item.Enabled});
        }
        void Populate()
        {
            var s=source;bool ours=s.Kind=="test"||s.Kind=="hardware";
            // 1. The untouched trial files. Never copied while they are still being written.
            if(!ours)Add(new ExportItem{Name="原始试次文件",Scope="—",Format="—",Enabled=false,Reason="当前是导入的记录，原文件不在本软件管理范围内，请直接使用原文件。"},null);
            else if(s.Recording)Add(new ExportItem{Name="原始试次文件",Scope="正在写入",Format="—",Enabled=false,Reason="采集尚未结束，原始 CSV 还在写入。结束试次后可复制完整文件。原件位置："+s.TrialPath},null);
            else if(String.IsNullOrEmpty(s.TrialPath)||!File.Exists(s.TrialPath))Add(new ExportItem{Name="原始试次文件",Scope="—",Format="—",Enabled=false,Reason="这一试次没有留下原始 CSV（例如启动后立即中断）。"},null);
            else
            {
                var parts=new List<string>{"原始通道 CSV","计算参数 .wec.xml"};if(File.Exists(s.TrialPath+".settings.txt"))parts.Add("串口参数 .settings.txt");
                if(File.Exists(TrialNotes.PathFor(s.TrialPath)))parts.Add("实验记录 .notes.xml");
                Add(new ExportItem{Name="原始试次文件",Scope="整场",Format="原样复制",Enabled=true,Detail=String.Join("、",parts),FileName="trial"},p=>CopyTrial(p,s.TrialPath));
            }
            // 2. The window on screen, and a picture of the very same picture.
            if(!s.HasFrame)Add(new ExportItem{Name="窗口时程与指标",Scope="—",Format="—",Enabled=false,Reason="当前画面没有可导出的时间窗。"},null);
            else
            {
                var f=s.Frame;string span=f.Start.ToString("0.00",CultureInfo.InvariantCulture)+" – "+f.End.ToString("0.00",CultureInfo.InvariantCulture)+" s";
                string cols=String.Join("、",new[]{"转角 °","扭矩 N·m","角速度 rad/s","功率 W"}.Concat(s.Binding.Columns[2]>=0?new[]{"波面 m"}:new string[0]));
                Add(new ExportItem{Name="窗口时程与指标",Scope=span,Format="CSV + TXT",Enabled=true,Detail=cols+"；未抽稀的全分辨率时程，空单元格不是零。TXT 写明参数、有效配对时长和指标。",FileName="window"},
                    p=>ExportReports.Window(Path.Combine(p,"window.csv"),Path.Combine(p,"window.csv.txt"),s));
                Add(new ExportItem{Name="当前曲线图",Scope=span,Format="PNG",Enabled=s.Picture!=null,Reason="无法截取当前曲线。",Detail="与上面同一画面的曲线：勾选的通道、排版、时间轴和单位；不是桌面截图。",FileName="chart.png"},
                    s.Picture==null?null:(Action<string>)(p=>{using(var bmp=s.Picture())bmp.Save(p,System.Drawing.Imaging.ImageFormat.Png);}));
            }
            // 3. The operator's own notes.
            var inWindow=s.Notes.Where(n=>!double.IsNaN(n.SampleSecond)&&n.SampleSecond>=s.NoteFrom&&n.SampleSecond<=s.NoteTo).ToList();
            if(s.Notes.Count==0)Add(new ExportItem{Name="实验记录",Scope="—",Format="—",Enabled=false,Reason="这一试次还没有保存过实验记录。"},null);
            else Add(new ExportItem{Name="实验记录",Scope=(s.WholeRecord?"整场":"当前窗口")+"，"+inWindow.Count+" 条",Format="CSV",Enabled=inWindow.Count>0,Reason="当前窗口内没有带样本参照的记录；载入全试次后可导出全部。",Detail="问题文字、打点与提交的本机时刻、对应的最近样本行和采样秒数。",FileName="notes.csv"},
                inWindow.Count==0?null:(Action<string>)(p=>TrialNotes.WriteCsv(p,inWindow)));
            // 4. What the offline tool already does; listed so the user knows where it lives, not duplicated here.
            Add(new ExportItem{Name="处理后数据、频谱、处理记录",Scope="在离线分析工具中",Format="CSV / TXT / PNG",Enabled=false,Reason="标定、裁剪、归零、平滑和频谱在离线工具里完成并导出。"},null);
            foreach(ListViewItem it in list.Items)it.Checked=rows[it.Index].Item.Enabled;
        }
        static void CopyTrial(string folder,string csv)
        {
            Directory.CreateDirectory(folder);
            var names=new List<string>{Path.GetFileName(csv),Path.GetFileName(TrialFile.Meta(csv))};
            if(File.Exists(csv+".settings.txt"))names.Add(Path.GetFileName(csv+".settings.txt"));
            if(File.Exists(TrialNotes.PathFor(csv)))names.Add(Path.GetFileName(TrialNotes.PathFor(csv)));
            foreach(string n in names)File.Copy(Path.Combine(Path.GetDirectoryName(csv),n),Path.Combine(folder,n),false);
        }
        void Summary(){int n=list.CheckedItems.Count;go.Enabled=n>0;detail.Text=n==0?"勾选要导出的项目。不能导出的项写明了原因。":"将导出 "+n+" 项到一个新文件夹。已有文件不会被覆盖。";}
        void Describe(){if(list.SelectedItems.Count>0)detail.Text=list.SelectedItems[0].SubItems[1].Text;}
        void DoExport()
        {
            try
            {
                var chosen=rows.Where((r,i)=>list.Items[i].Checked&&r.Item.Enabled).ToList();
                if(chosen.Count==0)return;
                string folder=(String.IsNullOrEmpty(source.TrialPath)?"WEC":Path.GetFileNameWithoutExtension(source.TrialPath))+"_export_"+DateTime.Now.ToString("yyyyMMdd_HHmmss");
                using(var d=new FolderBrowserDialog{Description="选择导出文件夹放在哪里",SelectedPath=Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)})
                {
                    if(d.ShowDialog(this)!=DialogResult.OK)return;
                    lastFolder=ExportRunner.Publish(chosen,d.SelectedPath,folder);
                }
                MessageBox.Show(this,"已导出到：\n"+lastFolder,"导出完成");DialogResult=DialogResult.OK;Close();
            }catch(Exception e){MessageBox.Show(this,e.Message,"导出未完成",MessageBoxButtons.OK,MessageBoxIcon.Information);}
        }
        static void OpenFolder(string p){try{System.Diagnostics.Process.Start("explorer.exe","\""+p+"\"");}catch(Exception){}}
    }

    internal static class ExportReports
    {
        // The numbers and conditions behind one window. Unavailable metrics are written as unavailable, never as zero.
        internal static void Window(string csv,string txt,ExportSource s)
        {
            var f=s.Frame;var o=s.Options;var b=s.Binding;f.Export(csv);
            using(var w=new StreamWriter(new FileStream(txt,FileMode.CreateNew,FileAccess.Write,FileShare.Read),new UTF8Encoding(true)))
            {
                w.WriteLine("WEC Sensor Studio");w.WriteLine("来源："+(s.Kind=="test"?"模拟测试":s.Kind=="hardware"?"实物采集":"导入记录")+"  "+(s.TrialPath??""));
                w.WriteLine("显示窗口 / s："+TrialFile.Num(f.Start)+" … "+TrialFile.Num(f.End));
                w.WriteLine("列为换算后的工程量和派生量，空单元格不是零。P = "+(o.TorqueSign<0?"−":"+")+"τω；单位 rad/s、W、J。");w.WriteLine("最长间隔 / s："+TrialFile.Num(o.MaxGap));
                for(int i=0;i<3;i++)w.WriteLine(new[]{"角度","扭矩","波面"}[i]+"原列（从 1 起，不含时间）："+(b.Columns[i]<0?"未接":(b.Columns[i]+1).ToString()+"，单位 "+BenchBinding.UnitNames[i][b.Units[i]]));
                w.WriteLine("有效配对秒数："+TrialFile.Num(f.Result.ValidSeconds));w.WriteLine("窗口平均机械功率："+Val(f.Result.MeanPower,"W"));w.WriteLine("窗口机械能："+Val(f.Result.Energy,"J"));
                w.WriteLine("规则入射波确认："+o.IncidentConfirmed+"；周期 / s："+TrialFile.Num(o.Period)+"；整周期数："+o.Cycles+"；水深 / m："+TrialFile.Num(o.Depth)+"；迎浪宽度 / m："+TrialFile.Num(o.Width)+"；密度 / kg/m³："+TrialFile.Num(o.Density));
                w.WriteLine("角度 RAO："+Val(f.Result.Rao,"rad/m")+"；CWR："+Val(f.Result.Cwr*100,"%"));w.WriteLine(f.Result.WaveStatus);
            }
        }
        static string Val(double v,string unit){return double.IsNaN(v)||double.IsInfinity(v)?"未计算（条件不满足，不是 0）":ScopeCanvas.Fmt(v)+" "+unit;}
    }
}
