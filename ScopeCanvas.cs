using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace WecStudio
{
    // A single buffered surface keeps all time axes, splitters and the inspection cursor in sync.
    internal sealed class ScopeCanvas : Control
    {
        internal readonly bool[] VisibleLines={true,true,true,true,false};
        readonly List<int> order=new List<int>{0,1,2,3,4};
        readonly List<Lane> lanes=new List<Lane>(); readonly List<Divider> dividers=new List<Divider>();
        sealed class Lane {internal int Id;internal RectangleF Box,Plot;}
        sealed class Divider {internal bool Vertical;internal int Index;internal RectangleF Hit;}
        internal bool TwoColumns=true;
        ScopeFrame frame; double split=.5;double[] weights={1,1,1,1,1};int rowCount;
        Divider resizing;int picked=-1;Point down,mouse;bool dragging,hover;float u=1;
        internal ScopeCanvas(){SetStyle(ControlStyles.UserPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.AllPaintingInWmPaint|ControlStyles.ResizeRedraw|ControlStyles.Selectable,true);
            DoubleBuffered=true;BackColor=BenchUi.Wash;TabStop=true;AccessibleName="共享时间轴的曲线，右键标题移动，拖动分隔线缩放";}
        internal void ShowFrame(ScopeFrame f){frame=f;Invalidate();}
        internal void LayoutMode(bool two){TwoColumns=two;weights=new double[]{1,1,1,1,1};Invalidate();}
        internal void ResetLayout(){order.Clear();order.AddRange(new[]{0,1,2,3,4});split=.5;weights=new double[]{1,1,1,1,1};Invalidate();}
        void Geometry(){lanes.Clear();dividers.Clear();var ids=order.Where(i=>VisibleLines[i]).ToArray();if(ids.Length==0 || Width<3 || Height<3)return;
            int cols=TwoColumns&&ids.Length>1?2:1;rowCount=(ids.Length+cols-1)/cols;float gap=7*u;
            float freeW=Width-gap*(cols-1),freeH=Height-gap*(rowCount-1);if(freeW<5||freeH<5)return;
            float col1=cols==1?Width:(float)(freeW*split);double sum=weights.Take(rowCount).Sum();float y=0;
            for(int r=0;r<rowCount;r++){float h=(r==rowCount-1?Height-y:(float)(freeH*weights[r]/sum));
                for(int c=0;c<cols && r*cols+c<ids.Length;c++){bool lastWide=(c==0&&r*cols+1==ids.Length);float x=c==0?0:col1+gap,w=lastWide?Width:c==0?col1:Width-x;
                    var b=new RectangleF(x,y,w,h);float l=61*u,rr=15*u,top=Math.Min(30*u,h*.34f),bot=Math.Min(25*u,h*.24f);
                    lanes.Add(new Lane{Id=ids[r*cols+c],Box=b,Plot=new RectangleF(x+l,y+top,Math.Max(1,w-l-rr),Math.Max(1,h-top-bot))});}
                if(r<rowCount-1)dividers.Add(new Divider{Vertical=false,Index=r,Hit=new RectangleF(0,y+h,Width,gap)});y+=h+gap;}
            if(cols==2)dividers.Add(new Divider{Vertical=true,Hit=new RectangleF(col1,0,gap,ids.Length%2==0?Height:lanes[lanes.Count-1].Box.Top-gap)});
        }
        protected override void OnPaint(PaintEventArgs e){base.OnPaint(e);var g=e.Graphics;u=g.DpiX/96f;Geometry();g.SmoothingMode=SmoothingMode.AntiAlias;
            if(frame==null){g.Clear(BenchUi.Paper);float x=Width/2f,y=Height*.43f;
                using(var outline=new Pen(BenchUi.Accent,2*u)){outline.LineJoin=LineJoin.Round;g.DrawLines(outline,new[]{new PointF(x-62*u,y-6*u),new PointF(x-5*u,y-6*u),new PointF(x-7*u,y+8*u),new PointF(x-46*u,y+8*u),new PointF(x-62*u,y-6*u)});g.DrawLines(outline,new[]{new PointF(x+5*u,y-6*u),new PointF(x+62*u,y-12*u),new PointF(x+49*u,y+5*u),new PointF(x+9*u,y+9*u),new PointF(x+5*u,y-6*u)});g.DrawLine(outline,x-6*u,y-8*u,x+6*u,y-8*u);g.DrawEllipse(outline,x-3*u,y-13*u,6*u,6*u);}
                using(var water=new Pen(BenchUi.Rule,1.4f*u))g.DrawLine(water,x-75*u,y+17*u,x+75*u,y+17*u);
                TextAt(g,"等待试次信号",BenchUi.Heading,BenchUi.Ink,new RectangleF(0,y+32*u,Width,28*u),ContentAlignment.MiddleCenter);
                TextAt(g,"开始测试可预览转角、扭矩和机械功率，无需连接设备。",BenchUi.Body,BenchUi.Muted,new RectangleF(8*u,y+66*u,Width-16*u,28*u),ContentAlignment.MiddleCenter);return;}
            if(lanes.Count==0){TextAt(g,"在左侧勾选要显示的信号",BenchUi.Body,BenchUi.Muted,new RectangleF(0,0,Width,Height),ContentAlignment.MiddleCenter);return;}
            var under=hover?lanes.FirstOrDefault(k=>k.Plot.Contains(mouse)):null;double inspect=under!=null&&frame!=null?frame.Start+(mouse.X-under.Plot.X)/under.Plot.Width*(frame.End-frame.Start):double.NaN;
            foreach(var lane in lanes)PaintLane(g,lane,inspect);
            if(dragging){var dest=lanes.FirstOrDefault(k=>k.Box.Contains(mouse));if(dest!=null)using(var pen=new Pen(BenchUi.Accent,2*u))g.DrawRectangle(pen, dest.Box.X+1,dest.Box.Y+1,dest.Box.Width-3,dest.Box.Height-3);}
            if(Focused)ControlPaint.DrawFocusRectangle(g,new Rectangle(1,1,Math.Max(1,Width-3),Math.Max(1,Height-3)),BenchUi.Muted,BackColor);
        }
        static void TextAt(Graphics g,string text,Font f,Color color,RectangleF rect,ContentAlignment align){if(rect.Width<1||rect.Height<1)return;
            var flags=TextFormatFlags.SingleLine|TextFormatFlags.NoPadding|TextFormatFlags.EndEllipsis|TextFormatFlags.VerticalCenter|TextFormatFlags.PreserveGraphicsClipping;
            if(align==ContentAlignment.MiddleRight)flags|=TextFormatFlags.Right;else if(align==ContentAlignment.MiddleCenter)flags|=TextFormatFlags.HorizontalCenter;
            TextRenderer.DrawText(g,text,f,Rectangle.Round(rect),color,flags);}
        internal static string Fmt(double v){if(double.IsNaN(v)||double.IsInfinity(v))return "—";double m=Math.Abs(v);return v.ToString(m!=0&&(m<.0001||m>=10000)?"0.##E+0":m<1?"0.####":m<100?"0.###":"0.#",CultureInfo.InvariantCulture);}
        void PaintLane(Graphics g,Lane lane,double at){var b=lane.Box;var p=lane.Plot;int id=lane.Id;Color tint=id==2||id==3?BenchUi.Derived:BenchUi.Measured;
            using(var bg=new SolidBrush(BenchUi.Paper))g.FillRectangle(bg,b);
            using(var pen=new Pen(tint,2.5f*u))g.DrawLine(pen,b.Left+12*u,b.Top+15*u,b.Left+25*u,b.Top+15*u);
            string unit=ScopeFrame.Units[id];TextAt(g,ScopeFrame.Names[id]+"  /  "+unit,BenchUi.Bold,BenchUi.Ink,new RectangleF(b.X+32*u,b.Y+u,b.Width*.67f-30*u,28*u),ContentAlignment.MiddleLeft);
            var a=frame.Display[id];var full=frame.Lines[id];bool cursor=!double.IsNaN(at);double value=full.Length>0?(cursor?Nearest(full,at,frame.Gap):full[full.Length-1].V):double.NaN;
            TextAt(g,cursor?Fmt(value)+"  @ "+at.ToString("0.00")+" s":id==2||id==3?"计算":"采样",BenchUi.Small,BenchUi.Muted,new RectangleF(b.X+b.Width*.54f,b.Y+1,b.Width*.46f-9*u,26*u),ContentAlignment.MiddleRight);
            if(p.Height<8*u||p.Width<15*u)return;
            using(var grid=new Pen(BenchUi.Rule,u)){for(int i=0;i<=2;i++){float y=p.Top+p.Height*i/2;g.DrawLine(grid,p.Left,y,p.Right,y);}for(int i=0;i<=4;i++){float x=p.Left+p.Width*i/4;g.DrawLine(grid,x,p.Top,x,p.Bottom);}}
            double xmin=frame==null?0:frame.Start,xmax=frame==null?20:frame.End,xrange=Math.Max(1e-9,xmax-xmin);
            for(int i=0;i<=4;i++){if(p.Width<240*u && i%2==1)continue;float x=p.Left+p.Width*i/4;string s=(xmin+xrange*i/4).ToString(xrange>=6?"0.#":"0.##",CultureInfo.InvariantCulture)+(i==4?" s":"");
                float tw=i==4?70*u:54*u;float xx=i==0?x:i==4?x-tw:x-tw/2;
                TextAt(g,s,BenchUi.Small,BenchUi.Muted,new RectangleF(xx,p.Bottom+u,tw,Math.Min(22*u,b.Bottom-p.Bottom)),i==0?ContentAlignment.MiddleLeft:i==4?ContentAlignment.MiddleRight:ContentAlignment.MiddleCenter);}
            double min=double.PositiveInfinity,max=double.NegativeInfinity;
            if(a!=null)foreach(var item in a){if(!double.IsNaN(item.V)&&!double.IsInfinity(item.V)){min=Math.Min(min,item.V);max=Math.Max(max,item.V);}}
            if(double.IsPositiveInfinity(min)){string msg=frame==null?"尚未开始":id==2?"等待连续转角":id==3?"等待角度与扭矩配对":id==4?"等待波面通道":"等待有效样本";
                TextAt(g,msg,BenchUi.Small,BenchUi.Muted,p,ContentAlignment.MiddleCenter);return;}
            double mag=Math.Max(Math.Abs(min),Math.Abs(max));if(mag==0)mag=1;double lo=min/mag,hi=max/mag,pad=Math.Max(.0001,(hi-lo)*.12);
            if(lo==hi)pad=.1;lo-=pad;hi+=pad;
            for(int j=0;j<=2;j++){if(j==1 && p.Height<62*u)continue;double fraction=hi-(hi-lo)*j/2;double v=Math.Abs(fraction)<.0001?0:fraction*mag;TextAt(g,v.ToString("G3",CultureInfo.InvariantCulture),BenchUi.Small,BenchUi.Muted,new RectangleF(b.Left+u,p.Top+p.Height*j/2-10*u,55*u,20*u),ContentAlignment.MiddleRight);}
            var clip=g.Save();g.SetClip(p);using(var pen=new Pen(tint,1.9f*u))using(var brush=new SolidBrush(tint)){
                DrawSeries(g,pen,brush,a,p,xmin,xrange,lo,hi,mag,Object.ReferenceEquals(a,full)?frame.Gap:double.PositiveInfinity);
                if(cursor){float x=(float)(p.Left+(at-xmin)/xrange*p.Width);using(var cc=new Pen(BenchUi.Muted,u){DashStyle=DashStyle.Dash})g.DrawLine(cc,x,p.Top,x,p.Bottom);
                    if(!double.IsNaN(value)){float y=(float)(p.Bottom-(value/mag-lo)/(hi-lo)*p.Height);g.FillEllipse(brush,x-3*u,y-3*u,6*u,6*u);}}
            }g.Restore(clip);
        }
        // First/min/max/last for each pixel column, in acquisition order; never bridge a gap.
        static void DrawSeries(Graphics g,Pen pen,Brush dot,WavePoint[] a,RectangleF p,double start,double span,double lo,double hi,double mag,double gap){
            int i=0;PointF previous=PointF.Empty;bool connected=false;var line=new List<PointF>(Math.Min(a.Length,(int)p.Width*4+8));
            Action flush=delegate{if(line.Count>1)g.DrawLines(pen,line.ToArray());else if(line.Count==1)g.FillEllipse(dot,line[0].X-1.5f,line[0].Y-1.5f,3,3);line.Clear();connected=false;};
            while(i<a.Length){if(double.IsNaN(a[i].V)||double.IsNaN(a[i].T)){flush();i++;continue;}
                if(i>0 && (a[i].T-a[i-1].T>gap || a[i].T<=a[i-1].T))flush();
                int begin=i,mn=i,mx=i,col=(int)((a[i].T-start)/span*p.Width);i++;
                while(i<a.Length && !double.IsNaN(a[i].V) && a[i].T>a[i-1].T&&a[i].T-a[i-1].T<=gap &&(int)((a[i].T-start)/span*p.Width)==col){if(a[i].V<a[mn].V)mn=i;if(a[i].V>a[mx].V)mx=i;i++;}
                int aa=Math.Min(mn,mx),bb=Math.Max(mn,mx);for(int k=0;k<4;k++){int j=k==0?begin:k==1?aa:k==2?bb:i-1;
                    PointF next=new PointF((float)(p.Left+(a[j].T-start)/span*p.Width),(float)(p.Bottom-(a[j].V/mag-lo)/(hi-lo)*p.Height));if(!connected||next!=previous)line.Add(next);previous=next;connected=true;}}
            flush();}
        static double Nearest(WavePoint[] a,double t,double gap){int lo=0,hi=a.Length;while(lo<hi){int m=lo+(hi-lo)/2;if(a[m].T<t)lo=m+1;else hi=m;}
            int j=lo;if(j>=a.Length || (j>0 && t-a[j-1].T<a[j].T-t))j--;if(j<0||Math.Abs(t-a[j].T)>gap/2)return double.NaN;return a[j].V;}
        protected override void OnMouseDown(MouseEventArgs e){base.OnMouseDown(e);if(e.Button!=MouseButtons.Left)return;Focus();down=mouse=e.Location;
            resizing=dividers.FirstOrDefault(d=>d.Hit.Contains(e.Location));var h=lanes.FirstOrDefault(l=>l.Box.Contains(e.Location)&&e.Y<l.Plot.Top);picked=resizing==null&&h!=null?h.Id:-1;if(resizing!=null||picked>=0)Capture=true;}
        protected override void OnMouseMove(MouseEventArgs e){base.OnMouseMove(e);mouse=e.Location;hover=true;
            if(resizing!=null){if(resizing.Vertical){double usable=Math.Max(1,Width-7*u);split=Math.Max(.23,Math.Min(.77,e.X/usable));}
                else{int r=resizing.Index;double total=weights.Take(rowCount).Sum(),space=Math.Max(1,Height-(rowCount-1)*7*u),top=weights.Take(r).Sum()/total*space+r*7*u;
                    double both=weights[r]+weights[r+1],limit=Math.Min(both*.44,Math.Max(.13,46*u/space*total));weights[r]=Math.Max(limit,Math.Min(both-limit,(e.Y-top)/space*total));weights[r+1]=both-weights[r];}Invalidate();return;}
            if(picked>=0 && Math.Abs(e.X-down.X)+Math.Abs(e.Y-down.Y)>7*u)dragging=true;var div=dividers.FirstOrDefault(d=>d.Hit.Contains(mouse));var l0=lanes.FirstOrDefault(l=>l.Box.Contains(mouse));
            Cursor=dragging?Cursors.SizeAll:div!=null?(div.Vertical?Cursors.VSplit:Cursors.HSplit):l0!=null&&mouse.Y<l0.Plot.Top?Cursors.Hand:Cursors.Cross;Invalidate();}
        protected override void OnMouseUp(MouseEventArgs e){base.OnMouseUp(e);var dest=lanes.FirstOrDefault(l=>l.Box.Contains(e.Location));
            if(e.Button==MouseButtons.Left){if(dragging&&dest!=null&&picked>=0)Swap(picked,dest.Id);picked=-1;dragging=false;resizing=null;Capture=false;Invalidate();}
            else if(e.Button==MouseButtons.Right && dest!=null){var menu=new ContextMenuStrip();int id=dest.Id,idx=lanes.IndexOf(dest);
                menu.Items.Add("往前移动",null,delegate{if(idx>0)Swap(id,lanes[idx-1].Id);}).Enabled=idx>0;
                menu.Items.Add("往后移动",null,delegate{if(idx+1<lanes.Count)Swap(id,lanes[idx+1].Id);}).Enabled=idx+1<lanes.Count;menu.Items.Add("恢复默认排版",null,delegate{ResetLayout();});menu.Closed+=delegate{menu.Dispose();};menu.Show(this,e.Location);}}
        void Swap(int a,int b){int i=order.IndexOf(a),j=order.IndexOf(b);order[i]=b;order[j]=a;Invalidate();}
        protected override void OnMouseCaptureChanged(EventArgs e){base.OnMouseCaptureChanged(e);if(!Capture){resizing=null;picked=-1;dragging=false;}}
        protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);hover=false;Invalidate();}
    }
}
