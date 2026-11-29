using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace WecStudio
{
    internal static class BenchUi
    {
        // Plain neutral palette. Dark is the default; the user can switch to light and the choice is remembered.
        // Order: Deep Paper Wash Panel Raised Rule Ink Muted Accent AccentInk Measured Derived.
        static readonly Color[] Dark={Color.FromArgb(27,27,30),Color.FromArgb(35,35,38),Color.FromArgb(32,32,35),Color.FromArgb(38,38,42),
            Color.FromArgb(45,45,49),Color.FromArgb(60,60,66),Color.FromArgb(231,231,228),Color.FromArgb(150,150,144),
            Color.FromArgb(216,216,212),Color.FromArgb(22,22,26),Color.FromArgb(93,155,208),Color.FromArgb(217,160,91)};
        static readonly Color[] Light={Color.FromArgb(244,244,242),Color.FromArgb(255,255,255),Color.FromArgb(236,236,234),Color.FromArgb(248,248,246),
            Color.FromArgb(251,251,249),Color.FromArgb(217,217,214),Color.FromArgb(36,36,34),Color.FromArgb(118,118,112),
            Color.FromArgb(30,30,28),Color.FromArgb(255,255,255),Color.FromArgb(43,111,179),Color.FromArgb(185,122,44)};
        internal static readonly Dictionary<Color,string> Roles=new Dictionary<Color,string>();
        static readonly string[] RoleNames={"Deep","Paper","Wash","Panel","Raised","Rule","Ink","Muted","Accent","AccentInk","Measured","Derived"};
        internal static Color Deep,Paper,Wash,Panel,Raised,Rule,Ink,Muted,Accent,AccentInk,Measured,Derived;
        static BenchUi()
        {
            // Both palettes are registered once, so a control can be recognised whichever theme painted it.
            for(int i=0;i<RoleNames.Length;i++){Roles[Dark[i]]=RoleNames[i];Roles[Light[i]]=RoleNames[i];}
            Apply(true);
        }
        internal static void Apply(bool dark)
        {
            var t=dark?Dark:Light;Deep=t[0];Paper=t[1];Wash=t[2];Panel=t[3];Raised=t[4];Rule=t[5];
            Ink=t[6];Muted=t[7];Accent=t[8];AccentInk=t[9];Measured=t[10];Derived=t[11];
        }
        // Called by the workbench when the theme changes: every control that wears a theme role gets the same role in the new theme.
        internal static Color Retint(Color current,Color fallback)
        {
            string role;if(current==Color.Empty || !Roles.TryGetValue(current,out role))return fallback;
            switch(role){case "Deep":return Deep;case "Paper":return Paper;case "Wash":return Wash;case "Panel":return Panel;case "Raised":return Raised;case "Rule":return Rule;
                case "Ink":return Ink;case "Muted":return Muted;case "Accent":return Accent;case "AccentInk":return AccentInk;case "Measured":return Measured;case "Derived":return Derived;default:return fallback;}
        }
        internal static readonly Font Body=new Font("Microsoft YaHei UI",9f), Bold=new Font("Microsoft YaHei UI",9f,FontStyle.Bold),
            Heading=new Font("Microsoft YaHei UI",12f,FontStyle.Bold), Small=new Font("Microsoft YaHei UI",8.5f), Brand=new Font("Segoe UI Semibold",17f), Number=new Font("Segoe UI Semibold",10.5f);
        // Controls keep their native classes (keyboard, accessibility and UI automation stay intact); only the paint is ours.
        internal static Button Button(string text,Action click,bool primary=false)
        {
            var b=new Button{Text=text,AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,FlatStyle=FlatStyle.Flat,Padding=new Padding(10,4,10,4),Margin=new Padding(3,2,3,2),Height=28,
                BackColor=primary?Accent:Raised,ForeColor=primary?AccentInk:Ink,Font=Body,Cursor=Cursors.Hand,UseVisualStyleBackColor=false,Tag=primary?"primary":"normal"};
            b.FlatAppearance.BorderColor=primary?Accent:Rule;
            b.FlatAppearance.MouseOverBackColor=primary?ControlPaint.Light(Accent,.14f):ControlPaint.Light(Raised,.14f);
            b.FlatAppearance.MouseDownBackColor=primary?ControlPaint.Dark(Accent,.10f):ControlPaint.Dark(Raised,.10f);
            b.Click+=delegate{click();};return b;
        }
        internal static Label Text(string value,bool bold=false){return new Label{Text=value,AutoSize=true,Anchor=AnchorStyles.Left,ForeColor=bold?Ink:Muted,Font=bold?Bold:Body,Margin=new Padding(2,4,2,4)};}
        internal static ComboBox List(params string[] labels)
        {
            // Width follows the widest item, so no label is ever cut to an ellipsis at any font size or DPI.
            var c=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,IntegralHeight=true,Font=Body,BackColor=Panel,ForeColor=Ink,FlatStyle=FlatStyle.Popup,DrawMode=DrawMode.OwnerDrawFixed,ItemHeight=18};
            c.DrawItem+=delegate(object s,DrawItemEventArgs e){
                // ComboBoxEdit marks the closed field: it shows the selected item and is never drawn as a highlighted row.
                bool closed=(e.State&DrawItemState.ComboBoxEdit)!=0;bool selected=!closed && (e.State&DrawItemState.Selected)!=0;
                int index=e.Index>=0?e.Index:(closed?c.SelectedIndex:-1);
                using(var b=new SolidBrush(selected?AccentInk:closed?Wash:Panel))e.Graphics.FillRectangle(b,e.Bounds);
                if(index>=0){var r=new Rectangle(e.Bounds.Left+4,e.Bounds.Top,Math.Max(1,e.Bounds.Width-(closed?17:8)),e.Bounds.Height);
                    var f=TextFormatFlags.Left|TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|TextFormatFlags.NoPrefix;
                    TextRenderer.DrawText(e.Graphics,c.Items[index].ToString(),c.Font,r,selected?Accent:Ink,f);}
                if(selected)using(var p=new Pen(Accent,2))e.Graphics.DrawLine(p,e.Bounds.Left,e.Bounds.Top+2,e.Bounds.Left,e.Bounds.Bottom-2);};
            c.Items.AddRange(labels);if(labels.Length>0)c.SelectedIndex=0;
            int widest=0;foreach(var item in c.Items){widest=Math.Max(widest,TextRenderer.MeasureText(item.ToString(),Body,Size.Empty,TextFormatFlags.SingleLine|TextFormatFlags.NoPadding).Width);}
            c.Width=widest+SystemInformation.VerticalScrollBarWidth+12;   // text + arrow + padding
            return c;
        }
        // A pair of mutually exclusive options shown in full, replacing a drop-down that hid one of them.
        internal sealed class Segmented : Control
        {
            readonly string[] labels;int selected;readonly Font font;int hoverIndex=-1;
            public event EventHandler SelectedChanged=delegate{};
            public int Selected{get{return selected;}set{if(value<0||value>=labels.Length||value==selected)return;selected=value;Invalidate();SelectedChanged(this,EventArgs.Empty);}}
            public Segmented(Font f,params string[] items){labels=items;font=f;SetStyle(ControlStyles.UserPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.AllPaintingInWmPaint|ControlStyles.ResizeRedraw|ControlStyles.Selectable|ControlStyles.SupportsTransparentBackColor,true);
                Cursor=Cursors.Hand;BackColor=Color.Transparent;TabStop=true;Height=Math.Max(f.Height+10,26);AccessibleName=String.Join(" / ",items);}
            public override Size MinimumSize{get{return GetPreferredSize(Size.Empty);}}
            int[] Cols(){var w=new int[labels.Length];for(int i=0;i<labels.Length;i++)w[i]=TextRenderer.MeasureText(labels[i],font,Size.Empty,TextFormatFlags.SingleLine|TextFormatFlags.NoPadding).Width+22;return w;}
            protected override void OnPaint(PaintEventArgs e){base.OnPaint(e);var g=e.Graphics;var w=Cols();int x=0;
                using(var bg=new SolidBrush(Panel))using(var on=new SolidBrush(Accent)){for(int i=0;i<labels.Length;i++){
                    g.FillRectangle(i==selected?on:bg,x,0,w[i],Height);x+=w[i];}}
                x=0;using(var p=new Pen(Rule)){for(int i=0;i<labels.Length;i++){g.DrawRectangle(p,x,0,w[i]-1,Height-1);x+=w[i];}}
                x=0;for(int i=0;i<labels.Length;i++){var f=TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|TextFormatFlags.NoPadding;
                    TextRenderer.DrawText(g,labels[i],font,new Rectangle(x,0,w[i],Height),i==selected?AccentInk:Ink,f);x+=w[i];}
                if(Focused){int fx=0;for(int i=0;i<selected;i++)fx+=w[i];ControlPaint.DrawFocusRectangle(g,new Rectangle(fx+2,2,w[selected]-4,Height-4),selected==0?Ink:AccentInk,Accent);}}
            public override Size GetPreferredSize(Size proposed){var w=Cols();return new Size(w.Sum(),Math.Max(font.Height+10,26));}
            int Hit(int px){var w=Cols();int x=0;for(int i=0;i<w.Length;i++){if(px<x+w[i])return i;x+=w[i];}return -1;}
            protected override void OnMouseDown(MouseEventArgs e){base.OnMouseDown(e);if(e.Button==MouseButtons.Left){Focus();int i=Hit(e.X);if(i>=0)Selected=i;}}
            protected override bool IsInputKey(Keys k){return k==Keys.Left||k==Keys.Right||k==Keys.Up||k==Keys.Down||base.IsInputKey(k);}
            protected override void OnKeyDown(KeyEventArgs e){base.OnKeyDown(e);
                // Arrow keys move the choice; unlike a radio group the focus does not jump away.
                int step=e.KeyCode==Keys.Left||e.KeyCode==Keys.Up?-1:e.KeyCode==Keys.Right||e.KeyCode==Keys.Down?1:0;
                if(step==0)return;Selected=(selected+step+labels.Length)%labels.Length;e.Handled=true;e.SuppressKeyPress=true;}
            protected override void OnGotFocus(EventArgs e){base.OnGotFocus(e);Invalidate();}
            protected override void OnLostFocus(EventArgs e){base.OnLostFocus(e);Invalidate();}
            protected override void OnMouseMove(MouseEventArgs e){base.OnMouseMove(e);hoverIndex=Hit(e.X);}
            protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);hoverIndex=-1;}
            protected override AccessibleObject CreateAccessibilityInstance(){return new SegmentedAccessible(this,labels);}
            sealed class SegmentedAccessible:Control.ControlAccessibleObject
            {
                readonly Segmented owner;readonly string[] labels;
                public SegmentedAccessible(Segmented c,string[] l):base(c){owner=c;labels=l;}
                public override AccessibleRole Role{get{return AccessibleRole.Grouping;}}
                public override string Name{get{return String.Join(" / ",labels);}}
                public override int GetChildCount(){return labels.Length;}
                public override AccessibleObject GetChild(int index){if(index<0||index>=labels.Length)return null;return new OptionAccessible(owner,index,labels[index]);}
            }
            sealed class OptionAccessible:AccessibleObject
            {
                readonly Segmented owner;readonly int index;readonly string label;
                public OptionAccessible(Segmented o,int i,string l){owner=o;index=i;label=l;}
                public override string Name{get{return label;}}
                public override AccessibleRole Role{get{return AccessibleRole.RadioButton;}}
                public override AccessibleStates State{get{return owner.Selected==index?AccessibleStates.Checked:AccessibleStates.None;}}
                public override void DoDefaultAction(){owner.Selected=index;}
            }
        }
        internal static CheckBox Check(string text,bool check)
        {
            var c=new CheckBox{Text=text,AutoSize=true,Checked=check,ForeColor=check?Ink:Muted,Font=Body,Cursor=Cursors.Hand,Margin=new Padding(0,4,0,4)};
            // Read the colours at paint time so a theme change is picked up without recreating the control.
            c.CheckedChanged+=delegate{c.ForeColor=c.Checked?BenchUi.Ink:BenchUi.Muted;c.Invalidate();};return c;
        }
        // A slim custom slider. It mirrors TrackBar's Minimum/Maximum/Value/ValueChanged so callers do not change.
        internal sealed class Seek : Control
        {
            int min=0,max=100,value=0;bool dragging;
            public event EventHandler ValueChanged=delegate{};
            public int Minimum{get{return min;}set{min=value;Clamp();}}
            public int Maximum{get{return max;}set{max=value;Clamp();}}
            public int Value{get{return value;}set{int next=Math.Max(min,Math.Min(max,value));if(next==this.value)return;this.value=next;Invalidate();ValueChanged(this,EventArgs.Empty);}}
            public Seek(){SetStyle(ControlStyles.UserPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.AllPaintingInWmPaint|ControlStyles.ResizeRedraw|ControlStyles.Selectable|ControlStyles.SupportsTransparentBackColor,true);
                Height=30;Cursor=Cursors.Hand;BackColor=Color.Transparent;TabStop=true;}
            void Clamp(){int next=Math.Max(min,Math.Min(max,value));if(next==value){Invalidate();return;}value=next;Invalidate();ValueChanged(this,EventArgs.Empty);}
            float Ratio{get{return max==min?0:(float)(value-min)/(max-min);}}
            Rectangle Track{get{return new Rectangle(8,Height/2-2,Math.Max(1,Width-16),4);}}
            Rectangle Thumb{get{var t=Track;return new Rectangle(t.Left+(int)(t.Width*Ratio)-5,Height/2-9,10,18);}}
            protected override void OnPaint(PaintEventArgs e){base.OnPaint(e);var g=e.Graphics;var t=Track;
                using(var cap=new System.Drawing.Drawing2D.GraphicsPath()){cap.AddArc(t.Left,t.Top,t.Height,t.Height,90,180);cap.AddArc(t.Right-t.Height,t.Top,t.Height,t.Height,0,180);cap.CloseFigure();
                    using(var b=new SolidBrush(Rule))g.FillPath(b,cap);if(t.Width*Ratio>t.Height){var state=g.Save();g.SetClip(cap);using(var lb=new SolidBrush(Accent))g.FillRectangle(lb,t.Left,t.Top,(int)(t.Width*Ratio),t.Height);g.Restore(state);}}
                var th=Thumb;using(var cap=new System.Drawing.Drawing2D.GraphicsPath()){cap.AddArc(th.Left,th.Top,th.Height,th.Height,90,180);cap.AddArc(th.Right-th.Height,th.Top,th.Height,th.Height,0,180);cap.CloseFigure();
                    using(var b=new SolidBrush(Enabled?Ink:Muted))g.FillPath(b,cap);}
                if(Focused)ControlPaint.DrawFocusRectangle(g,Rectangle.Inflate(ClientRectangle,-2,-2),Accent,BackColor);}
            void Set(Point at){var t=Track;Value=min+(int)Math.Round(Math.Max(0,Math.Min(1,(at.X-t.Left)/(double)t.Width))*(max-min));}
            protected override void OnMouseDown(MouseEventArgs e){base.OnMouseDown(e);if(e.Button==MouseButtons.Left){Focus();dragging=true;Capture=true;Set(e.Location);}}
            protected override void OnMouseMove(MouseEventArgs e){base.OnMouseMove(e);if(dragging)Set(e.Location);}
            protected override void OnMouseUp(MouseEventArgs e){base.OnMouseUp(e);dragging=false;Capture=false;}
            protected override void OnMouseCaptureChanged(EventArgs e){base.OnMouseCaptureChanged(e);if(!Capture)dragging=false;}
            protected override void OnMouseWheel(MouseEventArgs e){base.OnMouseWheel(e);Value=value-Math.Sign(e.Delta)*Math.Max(1,(max-min)/50);}
            protected override bool IsInputKey(Keys k){return k==Keys.Left||k==Keys.Right||k==Keys.Up||k==Keys.Down||k==Keys.Home||k==Keys.End||base.IsInputKey(k);}
            protected override void OnKeyDown(KeyEventArgs e){base.OnKeyDown(e);int step=Math.Max(1,(max-min)/50);
                if(e.KeyCode==Keys.Left||e.KeyCode==Keys.Down)Value=value-step;else if(e.KeyCode==Keys.Right||e.KeyCode==Keys.Up)Value=value+step;
                else if(e.KeyCode==Keys.Home)Value=min;else if(e.KeyCode==Keys.End)Value=max;else return;e.Handled=true;e.SuppressKeyPress=true;}
            protected override void OnEnabledChanged(EventArgs e){base.OnEnabledChanged(e);Invalidate();}
        }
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
            names=sourceNames;Text=caption;Font=BenchUi.Body;BackColor=BenchUi.Deep;ForeColor=BenchUi.Ink;AutoScaleMode=AutoScaleMode.Dpi;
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
            }else{Heading(grid,"无硬件测试");testWave=BenchUi.Check("同时生成已知的入射规则波",simulateWave);Field(grid,"模拟设备",testWave);}
            Heading(grid,"时间配对与功率");sign=BenchUi.List("阻力矩作用于关节：P = −τ ω","测得轴对外输出：P = +τ ω");sign.Width=295;sign.SelectedIndex=config.TorqueSign<0?0:1;Field(grid,"扭矩正方向",sign);
            gap=Spin(.001M,5,config.MaxGap,3,.01M);Field(grid,"最长配对间隔 / s",gap);
            Heading(grid,"规则波指标");period=Spin(.1M,30,config.Period,3,.05M);cycles=Spin(2,20,config.Cycles,0,1);
            var time=BenchUi.Row();time.Controls.Add(period);time.Controls.Add(BenchUi.Text("s，分析"));time.Controls.Add(cycles);time.Controls.Add(BenchUi.Text("个整周期"));Field(grid,"已知入射波周期",time);
            depth=Spin(.01M,1000,config.Depth,3,.01M);width=Spin(.001M,1000,config.Width,3,.01M);density=Spin(1,2000,config.Density,1,1);
            Field(grid,"试验水深 / m",depth);Field(grid,"装置迎浪宽度 / m",width);Field(grid,"水密度 / kg·m⁻³",density);
            confirm=BenchUi.Check("已核对入射波、周期、水深和实物迎浪宽度",config.IncidentConfirmed);
            if(names!=null){Field(grid,"用于 RAO / CWR",confirm);channels[2].SelectedIndexChanged+=delegate{confirm.Enabled=channels[2].SelectedIndex>0;};confirm.Enabled=channels[2].SelectedIndex>0;}
            Note(grid,names==null?"这些数值用于测试或新设备的初值。实物计算须重新确认入射波；不使用槽宽替代迎浪宽度。":"测点须代表入射自由液面，不能把峰峰波高、反射混合波或无共同时间基准的记录直接代入。");
            var actions=BenchUi.Row();actions.Anchor=AnchorStyles.Right;var cancel=BenchUi.Button("取消",()=>DialogResult=DialogResult.Cancel);
            var ok=BenchUi.Button("应用设置",Commit,true);actions.Controls.Add(cancel);actions.Controls.Add(ok);shell.Controls.Add(actions,0,1);CancelButton=cancel;AcceptButton=ok;
        }
        void Commit(){try{Options=new WaveOptions{Period=(double)period.Value,Depth=(double)depth.Value,Width=(double)width.Value,Density=(double)density.Value,
            MaxGap=(double)gap.Value,Cycles=(int)cycles.Value,TorqueSign=sign.SelectedIndex==0?-1:1,IncidentConfirmed=names!=null&&channels[2].SelectedIndex>0&&confirm.Checked};TrialFile.CheckOptions(Options);
            if(names!=null){Binding=new BenchBinding();for(int i=0;i<3;i++){Binding.Columns[i]=channels[i].SelectedIndex-1;Binding.Units[i]=units[i].SelectedIndex;}Binding.Check(names.Length);}
            TestWave=testWave!=null&&testWave.Checked;DialogResult=DialogResult.OK;}catch(Exception e){MessageBox.Show(this,e.Message,Text);}}
        static NumericUpDown Spin(decimal lo,decimal hi,double x,int places,decimal inc){var n=new NumericUpDown{Minimum=lo,Maximum=hi,DecimalPlaces=places,Increment=inc,Value=Math.Max(lo,Math.Min(hi,(decimal)x)),Width=92,BackColor=BenchUi.Panel,ForeColor=BenchUi.Ink,Font=BenchUi.Body,BorderStyle=BorderStyle.FixedSingle};return n;}
        static int Next(TableLayoutPanel t){int i=t.RowCount++;t.RowStyles.Add(new RowStyle(SizeType.AutoSize));return i;}
        static void Field(TableLayoutPanel t,string name,Control value){int i=Next(t);t.Controls.Add(BenchUi.Text(name),0,i);value.Anchor=AnchorStyles.Left;value.Margin=new Padding(3,3,1,3);t.Controls.Add(value,1,i);}
        static void Heading(TableLayoutPanel t,string text){var l=BenchUi.Text(text,true);l.Font=BenchUi.Heading;l.Margin=new Padding(1,11,1,3);int i=Next(t);t.Controls.Add(l,0,i);t.SetColumnSpan(l,2);}
        static void Note(TableLayoutPanel t,string text){var l=BenchUi.Text(text);l.MaximumSize=new Size(545,0);l.Font=BenchUi.Small;int i=Next(t);t.Controls.Add(l,0,i);t.SetColumnSpan(l,2);}
    }
}
