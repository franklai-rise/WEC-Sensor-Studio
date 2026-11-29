using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Xml;

namespace WecStudio
{
    // Values entering the physics engine are always degrees, N·m, and metres, respectively.
    internal sealed class BenchBinding
    {
        internal readonly int[] Columns = { -1, -1, -1 };
        internal readonly int[] Units = { 0, 0, 0 };
        internal static readonly string[][] UnitNames = { new[] { "°", "rad" }, new[] { "N·m", "mN·m", "N·mm" }, new[] { "m", "cm", "mm" } };
        static readonly double[][] Factors = { new[] { 1.0, 180 / Math.PI }, new[] { 1.0, .001, .001 }, new[] { 1.0, .01, .001 } };
        internal double Scale(int role) { return Factors[role][Units[role]]; }
        internal void Check(int n)
        {
            var used = new HashSet<int>();
            for (int i=0; i<3; i++) {
                int c=Columns[i];
                if (c < -1 || c >= n || (c >= 0 && !used.Add(c)) || Units[i] < 0 || Units[i] >= UnitNames[i].Length)
                    throw new FormatException("每个物理量须对应不同的有效通道和正确的单位。");
            }
            if (used.Count == 0) throw new FormatException("请至少指定一个通道，或改用离线工具查看普通多通道记录。");
        }
        internal static BenchBinding Suggest(string[] names)
        {
            var b=new BenchBinding();
            for(int c=0;c<names.Length;c++) {
                string s=names[c].ToLowerInvariant().Replace(" ",""); int r=-1,u=0;
                if (s.Contains("扭矩") || s.Contains("力矩") || s.Contains("torque")) { r=1; if(s.Contains("mn·m")||s.Contains("mnm")||s.Contains("n·mm")||s.Contains("nmm"))u=1; }
                else if (!s.Contains("角速度") && !s.Contains("speed") && (s.Contains("转角")||s.Contains("角度")||s.Contains("铰角")||s.Contains("angle"))) { r=0; if(s.Contains("rad"))u=1; }
                else if (s.Contains("波面") || s.Contains("elevation") || s.Contains("surface") || s.Contains("水位")) { r=2; if(s.Contains("mm"))u=2; else if(s.Contains("cm"))u=1; }
                if(r>=0 && b.Columns[r]<0) { b.Columns[r]=c; b.Units[r]=u; }
            }
            return b;
        }
    }

    internal static class TrialFile
    {
        internal static readonly CultureInfo Inv=CultureInfo.InvariantCulture;
        internal static string Meta(string csv) { return csv+".wec.xml"; }
        internal static void CheckNew(string csv)
        {
            if(File.Exists(csv)||File.Exists(Meta(csv))||File.Exists(csv+".settings.txt")||File.Exists(TrialNotes.PathFor(csv))) throw new IOException("试次或它的参数文件已经存在，请换一个新文件名。");
        }
        internal static string Num(double x) { return x.ToString("R",Inv); }
        internal static void Save(string path,string source,string[] names,BenchBinding b,WaveOptions o)
        {
            b.Check(names.Length);
            using(var fs=new FileStream(Meta(path),FileMode.CreateNew,FileAccess.Write,FileShare.Read))
            using(var w=XmlWriter.Create(fs,new XmlWriterSettings{Indent=true,Encoding=new UTF8Encoding(true)})) {
                w.WriteStartElement("WecTrial"); w.WriteAttributeString("version","1");w.WriteAttributeString("source",source);
                w.WriteAttributeString("created",DateTimeOffset.Now.ToString("o",Inv)); w.WriteStartElement("channels");
                foreach(string n in names)w.WriteElementString("channel",n);w.WriteEndElement();
                for(int i=0;i<3;i++){w.WriteStartElement("role");w.WriteAttributeString("column",b.Columns[i].ToString(Inv));w.WriteAttributeString("unit",b.Units[i].ToString(Inv));w.WriteEndElement();}
                w.WriteStartElement("physics");w.WriteAttributeString("period_s",Num(o.Period));w.WriteAttributeString("depth_m",Num(o.Depth));
                w.WriteAttributeString("width_m",Num(o.Width));w.WriteAttributeString("density_kg_m3",Num(o.Density));w.WriteAttributeString("max_gap_s",Num(o.MaxGap));
                w.WriteAttributeString("cycles",o.Cycles.ToString(Inv));w.WriteAttributeString("torque_sign",Num(o.TorqueSign));w.WriteAttributeString("incident_confirmed",XmlConvert.ToString(o.IncidentConfirmed));
                w.WriteEndElement();w.WriteEndElement();
            }
        }
        internal static bool Read(string csv,string[] names,out string source,out BenchBinding binding,out WaveOptions options)
        {
            source="import";binding=BenchBinding.Suggest(names);options=new WaveOptions();if(!File.Exists(Meta(csv)))return false;
            var doc=new XmlDocument{XmlResolver=null};using(var r=XmlReader.Create(Meta(csv),new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=262144}))doc.Load(r);
            var root=doc.DocumentElement;
            if(root==null||root.Name!="WecTrial"||root.GetAttribute("version")!="1"||!root.SelectNodes("channels/channel").Cast<XmlNode>().Select(n=>n.InnerText).SequenceEqual(names))
                throw new InvalidDataException("试次参数与当前 CSV 表头不匹配。");
            var roles=root.SelectNodes("role");if(roles.Count!=3)throw new InvalidDataException("试次参数缺少通道映射。");
            for(int i=0;i<3;i++){var n=(XmlElement)roles[i];binding.Columns[i]=XmlConvert.ToInt32(n.GetAttribute("column"));binding.Units[i]=XmlConvert.ToInt32(n.GetAttribute("unit"));}binding.Check(names.Length);
            var p=(XmlElement)root.SelectSingleNode("physics");if(p==null)throw new InvalidDataException("缺少计算参数。");
            options=new WaveOptions{Period=XmlConvert.ToDouble(p.GetAttribute("period_s")),Depth=XmlConvert.ToDouble(p.GetAttribute("depth_m")),Width=XmlConvert.ToDouble(p.GetAttribute("width_m")),
                Density=XmlConvert.ToDouble(p.GetAttribute("density_kg_m3")),MaxGap=XmlConvert.ToDouble(p.GetAttribute("max_gap_s")),Cycles=XmlConvert.ToInt32(p.GetAttribute("cycles")),
                TorqueSign=XmlConvert.ToDouble(p.GetAttribute("torque_sign")),IncidentConfirmed=XmlConvert.ToBoolean(p.GetAttribute("incident_confirmed"))};
            CheckOptions(options);source=root.GetAttribute("source");if(source!="test" && source!="hardware")throw new InvalidDataException("试次来源未知。");return true;
        }
        internal static WaveOptions Copy(WaveOptions o) {return new WaveOptions{Period=o.Period,Depth=o.Depth,Width=o.Width,Density=o.Density,MaxGap=o.MaxGap,Cycles=o.Cycles,TorqueSign=o.TorqueSign,IncidentConfirmed=o.IncidentConfirmed};}
        internal static void CheckOptions(WaveOptions o)
        {
            if(!(o.Period>=.1 && o.Period<=30 && o.Depth>=.01 && o.Depth<=1000 && o.Width>=.001 && o.Width<=1000 && o.Density>=1 && o.Density<=2000 && o.MaxGap>=.001 && o.MaxGap<=5 && o.Cycles>=2 && o.Cycles<=20 && Math.Abs(o.TorqueSign)==1))
                throw new ArgumentException("请检查周期、水深、迎浪宽度、密度、配对间隔和扭矩方向。");
        }
    }

    // Hardware and test sources use the same bounded display cache. Raw recording is independent.
    internal sealed class BenchHistory
    {
        const int MaxPoints=32768;
        const double KeepSeconds=65;
        readonly List<WavePoint>[] series={new List<WavePoint>(),new List<WavePoint>(),new List<WavePoint>()};
        readonly object gate=new object();
        readonly BenchBinding binding;
        readonly bool archive;
        double end,first;long count,lastClock;
        internal BenchHistory(BenchBinding b,bool isArchive){binding=b;archive=isArchive;}
        internal void Add(int column,double t,double v)
        {
            lock(gate){NoteTime(t);for(int r=0;r<3;r++)if(binding.Columns[r]==column)AddValue(r,t,v);}
        }
        void NoteTime(double t){if(count==0)first=t;end=t;count++;lastClock=Stopwatch.GetTimestamp();}
        void AddValue(int r,double t,double v)
        {
            if(double.IsNaN(v))return;
            double x=v*binding.Scale(r);if(double.IsInfinity(x))throw new InvalidDataException("工程值换算溢出，请核对单位或寄存器。");
            var list=series[r];list.Add(new WavePoint(t,x));
            if(!archive && (list.Count>MaxPoints+512 || (list.Count>512 && t-list[511].T>KeepSeconds))){int k=Math.Max(list.Count-MaxPoints,Lower(list,t-KeepSeconds));if(k>0)list.RemoveRange(0,k);}
        }
        internal static BenchHistory Import(SampleSet data,BenchBinding binding)
        {
            binding.Check(data.Names.Length);var h=new BenchHistory(binding,true);
            for(int i=0;i<data.Time.Count;i++){double t=data.Time[i];h.NoteTime(t);for(int r=0;r<3;r++){int c=binding.Columns[r];if(c>=0)h.AddValue(r,t,data.Values[i][c]);}}
            return h;
        }
        internal void Limits(out double start,out double last,out long total,out double silence)
        {lock(gate){start=first;last=end;total=count;silence=count==0?0:(Stopwatch.GetTimestamp()-lastClock)/(double)Stopwatch.Frequency;}}
        // What the workbench had accepted at this instant. Read under the same lock as the writers, so row, second and age agree with each other.
        internal void Mark(out long row,out double second,out double since)
        {lock(gate){row=count;second=count==0?double.NaN:end;since=count==0?double.NaN:(Stopwatch.GetTimestamp()-lastClock)/(double)Stopwatch.Frequency;}}
        static int Lower(List<WavePoint> a,double t){int l=0,r=a.Count;while(l<r){int m=l+(r-l)/2;if(a[m].T<t)l=m+1;else r=m;}return l;}
        static int Upper(List<WavePoint> a,double t){int l=0,r=a.Count;while(l<r){int m=l+(r-l)/2;if(a[m].T<=t)l=m+1;else r=m;}return l;}
        internal WavePoint[][] Slice(double a,double b)
        {
            lock(gate){var values=new WavePoint[3][];for(int r=0;r<3;r++){var s=series[r];int lo=Lower(s,a),n=Upper(s,b)-lo;values[r]=new WavePoint[n];s.CopyTo(lo,values[r],0,n);}return values;}
        }
    }

    internal sealed class ScopeFrame
    {
        internal double Start,End,Gap;internal WavePoint[][] Lines,Display;internal WaveResult Result;internal long Count;
        internal static ScopeFrame Make(BenchHistory history,WaveOptions options,double start,double end,long total,double? liveEnd=null)
        {
            var raw=history.Slice(start,liveEnd.HasValue?Math.Min(end,liveEnd.Value):end);var r=WavePhysics.Analyze(raw[0],raw[1],raw[2],options);
            if(liveEnd.HasValue && options.IncidentConfirmed){
                bool waveFresh=new[]{0,2}.All(i=>raw[i].Length>0&&liveEnd.Value-raw[i][raw[i].Length-1].T<=options.MaxGap);
                if(!waveFresh){r.Rao=r.Cwr=double.NaN;r.WaveStatus="等待新的转角与入射波面";}
                else if(raw[1].Length==0||liveEnd.Value-raw[1][raw[1].Length-1].T>options.MaxGap){r.Cwr=double.NaN;r.WaveStatus+="；等待同步扭矩";}
            }
            var lines=new[]{raw[0],raw[1],r.Speed,r.Power,raw[2]};
            return new ScopeFrame{Start=start,End=end,Gap=options.MaxGap,Count=total,Result=r,Lines=lines,Display=lines.Select(v=>Envelope(v,start,end,options.MaxGap)).ToArray()};
        }
        // Large archive windows are reduced on the worker, never on mouse-move. Full data stays available for export/cursor.
        internal static WavePoint[] Envelope(WavePoint[] a,double start,double end,double gap){
            if(a.Length<=6144)return a;var dest=new List<WavePoint>(6144);double bin=Math.Max((end-start)/1400,1e-12);int i=0;
            while(i<a.Length){if(double.IsNaN(a[i].V)){if(dest.Count>0&&!double.IsNaN(dest[dest.Count-1].V))dest.Add(a[i]);i++;continue;}
                if(i>0&&!double.IsNaN(a[i-1].V)&&(a[i].T-a[i-1].T>gap||a[i].T<=a[i-1].T))dest.Add(new WavePoint(a[i].T,double.NaN));
                int first=i,mn=i,mx=i;double bucket=Math.Floor((a[i].T-start)/bin);i++;
                while(i<a.Length&&!double.IsNaN(a[i].V)&&a[i].T>a[i-1].T&&a[i].T-a[i-1].T<=gap&&Math.Floor((a[i].T-start)/bin)==bucket){if(a[i].V<a[mn].V)mn=i;if(a[i].V>a[mx].V)mx=i;i++;}
                int low=Math.Min(mn,mx),high=Math.Max(mn,mx);dest.Add(a[first]);if(low>first)dest.Add(a[low]);if(high>low)dest.Add(a[high]);if(i-1>high)dest.Add(a[i-1]);}
            return dest.ToArray();
        }
        internal static readonly string[] Names={"相对转角","轴上扭矩","角速度","机械功率","波面高程"};
        internal static readonly string[] Units={"°","N·m","rad/s","W","m"};
        internal const string Columns="time_s,angle_deg,torque_Nm,omega_rad_s,power_W,elevation_m";
        internal void Export(string path)
        {
            using(var w=new StreamWriter(new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.Read),new UTF8Encoding(true))) {
                w.WriteLine(Columns);var idx=new int[Lines.Length];
                while(true){double t=double.PositiveInfinity;for(int j=0;j<idx.Length;j++){var a=Lines[j];while(idx[j]<a.Length&&(double.IsNaN(a[idx[j]].V)||double.IsNaN(a[idx[j]].T)))idx[j]++;if(idx[j]<a.Length)t=Math.Min(t,a[idx[j]].T);}if(double.IsPositiveInfinity(t))break;
                    w.Write(TrialFile.Num(t));for(int j=0;j<idx.Length;j++){w.Write(',');var a=Lines[j];if(idx[j]<a.Length&&a[idx[j]].T==t)w.Write(TrialFile.Num(a[idx[j]++].V));}w.WriteLine();}
            }
        }
    }

    internal static class BenchSimulator
    {
        internal static readonly string[] Names={"相对转角 [°]","轴上扭矩 [N·m]","模拟入射波面 [m]"};
        // Two noncoincident streams exercise the exact same alignment path as two independent adapters.
        internal static void Run(string path,bool wave,double period,Action<int,double,double> read,CancellationToken token)
        {
            var clock=Stopwatch.StartNew();double w=2*Math.PI/period,amp=2*Math.PI/180.0;
            using(var writer=new StreamWriter(new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.Read),new UTF8Encoding(true))) {
                writer.WriteLine("time_s,"+String.Join(",",Names.Take(wave?3:2)));long i=0;
                while(!token.IsCancellationRequested){double due=clock.Elapsed.TotalSeconds;
                    while((i*.01+.006)<=due&&!token.IsCancellationRequested){double t=i++*.01;
                        Emit(writer,read,wave,0,t,2*Math.Sin(w*t));double tt=t+.003;
                        Emit(writer,read,wave,1,tt,-2*amp*w*Math.Cos(w*tt));if(wave)Emit(writer,read,true,2,t+.006,.02*Math.Sin(w*(t+.006)+.38));}
                    writer.Flush();if(token.WaitHandle.WaitOne(16))break;
                }
            }
        }
        static void Emit(StreamWriter log,Action<int,double,double> cb,bool wave,int c,double t,double v){log.Write(TrialFile.Num(t));for(int i=0;i<(wave?3:2);i++){log.Write(',');if(i==c)log.Write(TrialFile.Num(v));}log.WriteLine();cb(c,t,v);}
    }
}
