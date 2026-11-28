using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace WecStudio
{
    internal static class BenchUi
    {
        internal static readonly Color Paper=Color.FromArgb(252,252,251), Wash=Color.FromArgb(240,245,247), Ink=Color.FromArgb(24,46,64),
            Muted=Color.FromArgb(74,98,113), Rule=Color.FromArgb(211,223,229), Accent=Color.FromArgb(22,87,110),
            Measured=Color.FromArgb(42,120,214), Derived=Color.FromArgb(200,94,48);
        internal static readonly Font Body=new Font("Microsoft YaHei UI",9f), Bold=new Font("Microsoft YaHei UI",9f,FontStyle.Bold),
            Heading=new Font("Microsoft YaHei UI",12f,FontStyle.Bold), Small=new Font("Microsoft YaHei UI",8.5f), Brand=new Font("Segoe UI Semibold",17f), Number=new Font("Segoe UI Semibold",10.5f);
        internal static Button Button(string text,Action click,bool primary=false)
        {
            var b=new Button{Text=text,AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,FlatStyle=FlatStyle.Flat,Padding=new Padding(9,3,9,3),Margin=new Padding(3,2,3,2),
                BackColor=primary?Accent:Paper,ForeColor=primary?Color.White:Ink,Font=Body,Cursor=Cursors.Hand,UseVisualStyleBackColor=false};b.FlatAppearance.BorderColor=primary?Accent:Rule;
            b.Click+=delegate{click();};return b;
        }
        internal static Label Text(string value,bool bold=false){return new Label{Text=value,AutoSize=true,Anchor=AnchorStyles.Left,ForeColor=bold?Ink:Muted,Font=bold?Bold:Body,Margin=new Padding(2,4,2,4)};}
        internal static ComboBox List(params string[] labels){var c=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,IntegralHeight=true,Font=Body};c.Items.AddRange(labels);if(labels.Length>0)c.SelectedIndex=0;return c;}
        internal static FlowLayoutPanel Row(){return new FlowLayoutPanel{AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,WrapContents=false,Margin=Padding.Empty,Anchor=AnchorStyles.Left};}
    }

    internal sealed class BenchSettings : Form
    {
        internal BenchBinding Binding;internal WaveOptions Options;internal bool TestWave;
        readonly ComboBox[] channels=new ComboBox[3],units=new ComboBox[3];readonly ComboBox sign;
        readonly NumericUpDown period,depth,width,density,gap,cycles;
        readonly CheckBox confirm,testWave;readonly string[] names;
        public BenchSettings(string[] sourceNames,BenchBinding previous,WaveOptions config,bool simulateWave,string caption)
        {
            names=sourceNames;Text=caption;Font=BenchUi.Body;BackColor=BenchUi.Paper;ForeColor=BenchUi.Ink;AutoScaleMode=AutoScaleMode.Dpi;
            StartPosition=FormStartPosition.CenterParent;MinimumSize=new Size(590,520);Size=new Size(664,names==null?545:660);MaximizeBox=false;MinimizeBox=false;
            var shell=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=2,Padding=new Padding(16,12,16,10)};
            shell.RowStyles.Add(new RowStyle(SizeType.Percent,100));shell.RowStyles.Add(new RowStyle(SizeType.AutoSize));Controls.Add(shell);
            var scroll=new Panel{Dock=DockStyle.Fill,AutoScroll=true};shell.Controls.Add(scroll,0,0);
            var grid=new TableLayoutPanel{Dock=DockStyle.Top,AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,ColumnCount=2,Padding=new Padding(2,0,14,6)};
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,146));grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));scroll.Controls.Add(grid);
            if(names!=null){Heading(grid,"通道对应");Note(grid,"选择已标定的工程量及其原单位。未接的设备选“不使用”，不以零值替代。");
                for(int i=0;i<3;i++){var picks=BenchUi.Row();channels[i]=BenchUi.List(new[]{"不使用"}.Concat(names).ToArray());channels[i].Width=228;channels[i].SelectedIndex=previous.Columns[i]+1;
                    units[i]=BenchUi.List(BenchBinding.UnitNames[i]);units[i].Width=82;units[i].SelectedIndex=previous.Units[i];picks.Controls.Add(channels[i]);picks.Controls.Add(units[i]);
                    Field(grid,new[]{"铰链相对转角","有符号轴扭矩","波面高程（非波高）"}[i],picks);}
            }else{Heading(grid,"无硬件测试");testWave=new CheckBox{AutoSize=true,Text="同时生成已知的入射规则波",Checked=simulateWave};Field(grid,"模拟设备",testWave);}
            Heading(grid,"时间配对与功率");sign=BenchUi.List("阻力矩作用于关节：P = −τ ω","测得轴对外输出：P = +τ ω");sign.Width=295;sign.SelectedIndex=config.TorqueSign<0?0:1;Field(grid,"扭矩正方向",sign);
            gap=Spin(.001M,5,config.MaxGap,3,.01M);Field(grid,"最长配对间隔 / s",gap);
            Heading(grid,"规则波指标");period=Spin(.1M,30,config.Period,3,.05M);cycles=Spin(2,20,config.Cycles,0,1);
            var time=BenchUi.Row();time.Controls.Add(period);time.Controls.Add(BenchUi.Text("s，分析"));time.Controls.Add(cycles);time.Controls.Add(BenchUi.Text("个整周期"));Field(grid,"已知入射波周期",time);
            depth=Spin(.01M,1000,config.Depth,3,.01M);width=Spin(.001M,1000,config.Width,3,.01M);density=Spin(1,2000,config.Density,1,1);
            Field(grid,"试验水深 / m",depth);Field(grid,"装置迎浪宽度 / m",width);Field(grid,"水密度 / kg·m⁻³",density);
            confirm=new CheckBox{Text="已核对入射波、周期、水深和实物迎浪宽度",Checked=config.IncidentConfirmed,AutoSize=true};
            if(names!=null){Field(grid,"用于 RAO / CWR",confirm);channels[2].SelectedIndexChanged+=delegate{confirm.Enabled=channels[2].SelectedIndex>0;};confirm.Enabled=channels[2].SelectedIndex>0;}
            Note(grid,names==null?"这些数值用于测试或新设备的初值。实物计算须重新确认入射波；不使用槽宽替代迎浪宽度。":"测点须代表入射自由液面，不能把峰峰波高、反射混合波或无共同时间基准的记录直接代入。");
            var actions=BenchUi.Row();actions.Anchor=AnchorStyles.Right;var cancel=BenchUi.Button("取消",()=>DialogResult=DialogResult.Cancel);
            var ok=BenchUi.Button("应用设置",Commit,true);actions.Controls.Add(cancel);actions.Controls.Add(ok);shell.Controls.Add(actions,0,1);CancelButton=cancel;AcceptButton=ok;
        }
        void Commit(){try{Options=new WaveOptions{Period=(double)period.Value,Depth=(double)depth.Value,Width=(double)width.Value,Density=(double)density.Value,
            MaxGap=(double)gap.Value,Cycles=(int)cycles.Value,TorqueSign=sign.SelectedIndex==0?-1:1,IncidentConfirmed=names!=null&&channels[2].SelectedIndex>0&&confirm.Checked};TrialFile.CheckOptions(Options);
            if(names!=null){Binding=new BenchBinding();for(int i=0;i<3;i++){Binding.Columns[i]=channels[i].SelectedIndex-1;Binding.Units[i]=units[i].SelectedIndex;}Binding.Check(names.Length);}
            TestWave=testWave!=null&&testWave.Checked;DialogResult=DialogResult.OK;}catch(Exception e){MessageBox.Show(this,e.Message,Text);}}
        static NumericUpDown Spin(decimal lo,decimal hi,double x,int places,decimal inc){return new NumericUpDown{Minimum=lo,Maximum=hi,DecimalPlaces=places,Increment=inc,Value=Math.Max(lo,Math.Min(hi,(decimal)x)),Width=84};}
        static int Next(TableLayoutPanel t){int i=t.RowCount++;t.RowStyles.Add(new RowStyle(SizeType.AutoSize));return i;}
        static void Field(TableLayoutPanel t,string name,Control value){int i=Next(t);t.Controls.Add(BenchUi.Text(name),0,i);value.Anchor=AnchorStyles.Left;value.Margin=new Padding(3,3,1,3);t.Controls.Add(value,1,i);}
        static void Heading(TableLayoutPanel t,string text){var l=BenchUi.Text(text,true);l.Font=BenchUi.Heading;l.Margin=new Padding(1,11,1,3);int i=Next(t);t.Controls.Add(l,0,i);t.SetColumnSpan(l,2);}
        static void Note(TableLayoutPanel t,string text){var l=BenchUi.Text(text);l.MaximumSize=new Size(545,0);l.Font=BenchUi.Small;int i=Next(t);t.Controls.Add(l,0,i);t.SetColumnSpan(l,2);}
    }
}
