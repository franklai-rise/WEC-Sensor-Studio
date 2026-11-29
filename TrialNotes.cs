using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;

namespace WecStudio
{
    // One hand-written observation made while a trial was running or being reviewed.
    internal sealed class TrialNote
    {
        internal string Id,Text;
        internal DateTimeOffset Marked,Saved;      // wall-clock, with offset, as written by the operator's PC
        internal double MarkedElapsed;              // monotonic seconds since the trial's workbench clock started
        internal long SampleRow;                    // last row the workbench had accepted when marked; 0 = none yet
        internal double SampleSecond;               // that row's time_s; NaN = none yet
        internal double SinceSample;                // seconds between that row and the mark
    }

    internal static class TrialNotes
    {
        internal const string Extension=".notes.xml";
        internal static string PathFor(string csv){return csv+Extension;}
        internal const int MaxText=4000;

        // A draft keeps everything that was captured at the moment of marking, so a slow typist or a failed write never moves it.
        internal sealed class Draft
        {
            internal TrialNote Note;
            internal string Trial;
            internal bool Bound;                    // Marked/Saved are final once the first commit is attempted
            internal static Draft Mark(string trial,DateTimeOffset now,double elapsed,long row,double second,double since)
            {
                return new Draft{Trial=trial,Note=new TrialNote{Id=Guid.NewGuid().ToString("N"),Marked=now,MarkedElapsed=elapsed,SampleRow=row,SampleSecond=row>0?second:double.NaN,SinceSample=row>0?since:double.NaN}};
            }
            internal void Bind(DateTimeOffset now){if(!Bound){Note.Saved=now;Bound=true;}}
        }

        internal static List<TrialNote> Load(string csv)
        {
            var list=new List<TrialNote>();string path=PathFor(csv);if(!File.Exists(path))return list;
            var doc=new XmlDocument{XmlResolver=null};
            using(var r=XmlReader.Create(path,new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=16*1024*1024}))
                doc.Load(r);
            var root=doc.DocumentElement;
            if(root==null||root.Name!="WecNotes"||root.GetAttribute("version")!="1")throw new InvalidDataException("实验记录文件的格式无法识别。");
            foreach(XmlElement n in root.SelectNodes("note"))
            {
                var text=n.SelectSingleNode("text") as XmlElement;
                // Only plain text is accepted, so a hand-edited file can never smuggle markup or nested elements into the list.
                if(text==null||text.HasChildNodes&&text.ChildNodes.Cast<XmlNode>().Any(c=>!(c is XmlText)))
                    throw new InvalidDataException("实验记录含有无法识别的内容。");
                list.Add(new TrialNote{Id=n.GetAttribute("id"),Text=text==null?"":text.InnerText,
                    Marked=DateTimeOffset.Parse(n.GetAttribute("marked"),CultureInfo.InvariantCulture,DateTimeStyles.RoundtripKind),
                    Saved=DateTimeOffset.Parse(n.GetAttribute("saved"),CultureInfo.InvariantCulture,DateTimeStyles.RoundtripKind),
                    MarkedElapsed=Double.Parse(n.GetAttribute("markedElapsed"),CultureInfo.InvariantCulture),
                    SampleRow=Int64.Parse(n.GetAttribute("sampleRow"),CultureInfo.InvariantCulture),
                    SampleSecond=n.HasAttribute("sampleSecond")?Double.Parse(n.GetAttribute("sampleSecond"),CultureInfo.InvariantCulture):double.NaN,
                    SinceSample=n.HasAttribute("sinceSample")?Double.Parse(n.GetAttribute("sinceSample"),CultureInfo.InvariantCulture):double.NaN});
            }
            return list.OrderBy(n=>n.Marked).ThenBy(n=>n.Id,StringComparer.Ordinal).ToList();
        }

        // Rewrites the whole log from the kept list. The temporary file is written beside the target and swapped in,
        // so a failure leaves the previous log intact rather than a truncated one.
        internal static void Save(string csv,IEnumerable<TrialNote> notes)
        {
            var path=PathFor(csv);var dir=Path.GetDirectoryName(Path.GetFullPath(path));if(dir.Length>0)Directory.CreateDirectory(dir);
            var kept=notes.OrderBy(x=>x.Marked).ThenBy(x=>x.Id,StringComparer.Ordinal).ToList();
            if(kept.Any(n=>n.Text==null||n.Text.Length>MaxText))throw new ArgumentException("单条实验记录不能超过 "+MaxText+" 个字符。");
            var seen=new HashSet<string>(StringComparer.Ordinal);
            if(kept.Any(n=>String.IsNullOrEmpty(n.Id)||!seen.Add(n.Id)))throw new ArgumentException("实验记录的标识重复或缺失。");
            var tmp=Path.Combine(dir,"."+Path.GetFileName(path)+"."+Guid.NewGuid().ToString("N")+".tmp");
            try
            {
                var settings=new XmlWriterSettings{Indent=true,Encoding=new UTF8Encoding(true)};
                using(var fs=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                using(var w=XmlWriter.Create(fs,settings))
                {
                    w.WriteStartElement("WecNotes");w.WriteAttributeString("version","1");w.WriteAttributeString("trial",Path.GetFileName(csv));
                    foreach(var n in kept)
                    {
                        w.WriteStartElement("note");w.WriteAttributeString("id",n.Id);
                        w.WriteAttributeString("marked",n.Marked.ToString("o",CultureInfo.InvariantCulture));w.WriteAttributeString("saved",n.Saved.ToString("o",CultureInfo.InvariantCulture));
                        w.WriteAttributeString("markedElapsed",Num(n.MarkedElapsed));w.WriteAttributeString("sampleRow",n.SampleRow.ToString(CultureInfo.InvariantCulture));
                        if(n.SampleRow>0){w.WriteAttributeString("sampleSecond",Num(n.SampleSecond));w.WriteAttributeString("sinceSample",Num(n.SinceSample));}
                        w.WriteElementString("text",n.Text);w.WriteEndElement();
                    }
                    w.WriteEndElement();
                }
                if(File.Exists(path))File.Replace(tmp,path,null);else File.Move(tmp,path);
            }
            finally{if(File.Exists(tmp)){try{File.Delete(tmp);}catch(IOException){}catch(UnauthorizedAccessException){}}}
        }

        internal static void WriteCsv(string path,IEnumerable<TrialNote> notes)
        {
            using(var w=new StreamWriter(new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.Read),new UTF8Encoding(true)))
            {
                w.WriteLine("marked_local,saved_local,marked_elapsed_s,sample_row,sample_time_s,seconds_since_sample,text");
                foreach(var n in notes.OrderBy(x=>x.Marked))
                    w.WriteLine(string.Join(",",new[]{Quote(n.Marked.ToString("yyyy-MM-dd HH:mm:ss.fff zzz")),Quote(n.Saved.ToString("yyyy-MM-dd HH:mm:ss.fff zzz")),Num(n.MarkedElapsed),
                        n.SampleRow.ToString(CultureInfo.InvariantCulture),n.SampleRow>0?Num(n.SampleSecond):"",n.SampleRow>0?Num(n.SinceSample):"",Quote(n.Text)}));
            }
        }
        static string Quote(string s){return "\""+s.Replace("\"","\"\"")+"\"";}
        static string Num(double v){return v.ToString("R",CultureInfo.InvariantCulture);}
    }
}
