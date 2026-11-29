using System;
using System.IO;
using System.Linq;
using System.Threading;

namespace WecStudio
{
    internal static class BenchTests
    {
        static void Check(bool ok,string message){if(!ok)throw new Exception(message);}
        static void Reject(Action action,[System.Runtime.CompilerServices.CallerLineNumber]int line=0){bool caught=false;try{action();}catch{caught=true;}Check(caught,"Expected rejected input or existing destination (line "+line+")");}
        [STAThread] internal static int Main(){try{WavePhysicsTests.Run();Console.WriteLine("PASS physics");PortTests.Run();Console.WriteLine("PASS ports and profiles");RoundTrip();Console.WriteLine("PASS simulator recording, channel units, archive and export");NotesAndExport();Console.WriteLine("PASS notes, marking reference and export bundle");return 0;}
            catch(Exception e){Console.Error.WriteLine(e);return 1;}}
        // The acceptance case: a mark at one moment must keep its row, second and age even when samples keep arriving and the save is retried.
        static void NotesAndExport()
        {
            string dir=Path.Combine(Path.GetTempPath(),"WecNotes-test-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(dir);
            try
            {
                string csv=Path.Combine(dir,"run.csv");var b=new BenchBinding();b.Columns[0]=0;var h=new BenchHistory(b,false);
                // Forty-two rows have arrived, the last at 8.003 s. Mark NOW, before more arrive.
                for(int i=0;i<42;i++)h.Add(0,i*0.2,Math.Sin(i));
                long row;double second,since;h.Mark(out row,out second,out since);
                var draft=TrialNotes.Draft.Mark(csv,DateTimeOffset.Parse("2026-11-29T10:00:00+08:00"),12.0,row,second,since);
                Check(row==42&&Math.Abs(second-8.2)<1e-9,"mark must capture the row and second that had really arrived");
                Check(!double.IsNaN(since)&&since>=0,"mark must record how long ago that sample was");
                // Samples keep arriving and time passes while the operator types. The draft must not move.
                for(int i=42;i<400;i++)h.Add(0,i*0.2,Math.Sin(i));h.Mark(out row,out second,out since);
                Check(row==400,"later samples do arrive");
                Check(draft.Note.SampleRow==42&&Math.Abs(draft.Note.SampleSecond-8.2)<1e-9&&draft.Note.MarkedElapsed==12.0,"a draft keeps its original reference while typing");
                // First commit binds the save time. A retry after a failed write must not change it or add a second entry.
                draft.Note.Text="编码器接头有松动";var firstSave=DateTimeOffset.Parse("2026-11-29T10:00:06+08:00");draft.Bind(firstSave);
                var kept=new System.Collections.Generic.List<TrialNote>{draft.Note};
                // A write that cannot succeed (the target "folder" is really a file). The draft and its bound save time must survive it.
                File.WriteAllText(Path.Combine(dir,"occupied"),"not a folder");
                Reject(()=>TrialNotes.Save(Path.Combine(dir,"occupied","y.csv"),kept));
                draft.Bind(DateTimeOffset.Parse("2026-11-29T11:00:00+08:00"));
                Check(draft.Note.Saved==firstSave,"a retry must keep the first save time");
                var secondNote=TrialNotes.Draft.Mark(csv,DateTimeOffset.Parse("2026-11-29T10:00:20+08:00"),32.0,7,1.4,0.01).Note;secondNote.Text="波面突然变大";secondNote.Saved=DateTimeOffset.Parse("2026-11-29T10:00:21+08:00");
                TrialNotes.Save(csv,kept);TrialNotes.Save(csv,kept.Concat(new[]{secondNote}));
                var loaded=TrialNotes.Load(csv);
                Check(loaded.Count==2,"exactly the notes that were written, no duplicates");
                var n0=loaded.Single(n=>n.Text=="编码器接头有松动");
                Check(n0.SampleRow==42&&Math.Abs(n0.SampleSecond-8.2)<1e-9&&n0.MarkedElapsed==12.0&&n0.Saved==firstSave,"round trip keeps mark, reference and save time");
                Check(!File.ReadAllBytes(csv+".notes.xml").Any(x=>x=='\u0000'),"note file is plain XML");
                // Text with quotes, commas and line breaks survives; the original CSV is never touched.
                var tricky="第一行,\"引号\",逗号\n第二行 <tag> & 符号";TrialNotes.Save(csv,kept.Concat(new[]{new TrialNote{Id=Guid.NewGuid().ToString("N"),Text=tricky,Marked=firstSave,Saved=firstSave,SampleRow=1,SampleSecond=0.2,SinceSample=0}}));
                Check(TrialNotes.Load(csv).Any(x=>x.Text==tricky),"quotes, commas and line breaks survive");
                Reject(()=>TrialNotes.Save(csv,new[]{new TrialNote{Id="",Text="x",Marked=firstSave,Saved=firstSave}}));
                Reject(()=>TrialNotes.Save(csv,kept.Concat(kept)));
                // A mark before any sample has a blank reference, never zero.
                long none;double ns,na;new BenchHistory(b,false).Mark(out none,out ns,out na);Check(none==0&&double.IsNaN(ns),"no sample yet means no reference");
                var early=TrialNotes.Draft.Mark(csv,firstSave,0.5,none,ns,na).Note;early.Text="开机前";early.Saved=firstSave;
                TrialNotes.Save(csv,new[]{early});Check(double.IsNaN(TrialNotes.Load(csv)[0].SampleSecond),"early note keeps a blank reference");
                // A damaged log must be reported, not silently emptied, and must not stop the trial's data being read.
                File.WriteAllText(TrialNotes.PathFor(csv),"<WecNotes version='9'><note/></WecNotes>");Reject(()=>TrialNotes.Load(csv));
                // Starting a new trial must refuse to reuse a name whose notes already exist.
                File.WriteAllText(TrialNotes.PathFor(Path.Combine(dir,"fresh.csv")),"<WecNotes version='1'/>");Reject(()=>TrialFile.CheckNew(Path.Combine(dir,"fresh.csv")));
                // Export bundle: publishes only complete sets, never overwrites, and leaves nothing half done.
                var ok=new ExportItem{Name="a",Enabled=true,FileName="a.csv"};var bad=new ExportItem{Name="b",Enabled=true,FileName="b.csv"};
                string parent=Path.Combine(dir,"out");Directory.CreateDirectory(parent);
                string home=ExportRunner.Publish(new[]{new ExportRunner.Entry(ok,p=>File.WriteAllText(p,"1"))},parent,"set1");
                Check(File.ReadAllText(Path.Combine(home,"a.csv"))=="1","a complete set is published");
                Reject(()=>ExportRunner.Publish(new[]{new ExportRunner.Entry(ok,p=>File.WriteAllText(p,"1"))},parent,"set1"));   // same name again
                Reject(()=>ExportRunner.Publish(new[]{new ExportRunner.Entry(ok,p=>File.WriteAllText(p,"1")),new ExportRunner.Entry(bad,p=>{throw new IOException("disk full");})},parent,"set2"));
                Check(!Directory.EnumerateDirectories(parent).Any(d=>d.Contains("set2")||d.Contains(".partial")),"a failed set leaves no half-finished folder");
                Reject(()=>ExportRunner.Publish(new[]{new ExportRunner.Entry(new ExportItem{Name="x",Enabled=false,FileName="x"},p=>{})},parent,"set3"));   // nothing enabled
                Reject(()=>ExportRunner.Publish(new[]{new ExportRunner.Entry(ok,p=>{}),new ExportRunner.Entry(new ExportItem{Name="dup",Enabled=true,FileName="a.csv"},p=>{})},parent,"set4"));   // duplicate name
                // The notes CSV is for people and spreadsheets: a quoted header, the text quoted, and blank sample columns when there was no reference.
                string notesCsv=Path.Combine(home,"notes.csv");TrialNotes.WriteCsv(notesCsv,new[]{early});
                var lines=File.ReadAllLines(notesCsv);
                Check(lines.Length==2&&lines[0]=="marked_local,saved_local,marked_elapsed_s,sample_row,sample_time_s,seconds_since_sample,text","notes CSV header");
                Check(lines[1].Contains("开机前")&&!lines[1].Contains("NaN"),"notes CSV text; a missing reference is blank, not NaN");
                Check(System.Text.RegularExpressions.Regex.IsMatch(lines[1],@"^""[^""]+"",""[^""]+"",0\.5,0,,,"),"the sample time and age cells are empty for a note without a reference");
            }
            finally{try{Directory.Delete(dir,true);}catch(IOException){}}
        }
        static void RoundTrip(){string dir=Path.Combine(Path.GetTempPath(),"WecBench-test-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(dir);
            try{var path=Path.Combine(dir,"test.csv");var o=new WaveOptions();var binding=BenchBinding.Suggest(BenchSimulator.Names);Check(binding.Columns.SequenceEqual(new[]{0,1,2}),"simulator roles");
                TrialFile.Save(path,"test",BenchSimulator.Names,binding,o);var h=new BenchHistory(binding,false);int n=0;using(var c=new CancellationTokenSource()){
                    BenchSimulator.Run(path,true,1.4,(j,t,v)=>{n++;h.Add(j,t,v);if(t>.2)c.Cancel();},c.Token);}
                var raw=DataTools.Load(path);Check(raw.Time.Count==n&&n>=60,"raw callback and csv counts");Check(raw.Values.All(row=>row.Count(v=>!Double.IsNaN(v))==1),"raw rows must remain sparse");
                string source;BenchBinding map;WaveOptions saved;Check(TrialFile.Read(path,raw.Names,out source,out map,out saved)&&source=="test","archive provenance");
                Check(saved.MaxGap==o.MaxGap&&saved.TorqueSign==o.TorqueSign&&!saved.IncidentConfirmed,"no implicit wave confirmation");Reject(()=>TrialFile.CheckNew(path));Reject(()=>TrialFile.Save(path,"test",raw.Names,binding,o));
                var offline=BenchHistory.Import(raw,map);var f=ScopeFrame.Make(offline,saved,0,.2,n);Check(f.Lines[3].Length>0,"aligned power missing");Check(double.IsNaN(f.Result.Rao)&&double.IsNaN(f.Result.Cwr),"unconfirmed wave");
                var q=Path.Combine(dir,"window.csv");f.Export(q);var result=DataTools.Load(q);Check(result.Names.Length==5&&result.Values.Any(row=>!double.IsNaN(row[3])),"derived CSV");Reject(()=>f.Export(q));
                Check(BenchBinding.Suggest(new[]{"angle [rad]","torque [mNm]","surface [mm]"}).Units.SequenceEqual(new[]{1,1,2}),"unit hints");
                var b=new BenchBinding();b.Columns[0]=0;b.Columns[1]=1;b.Columns[2]=2;b.Units[0]=1;b.Units[1]=2;b.Units[2]=2;var data=new SampleSet(new[]{"a","b","c"},"x");data.Add(1,new[]{Math.PI,1200.0,20});
                var scaled=BenchHistory.Import(data,b).Slice(1,1);Check(Math.Abs(scaled[0][0].V-180)<1e-8&&Math.Abs(scaled[1][0].V-1.2)<1e-10&&Math.Abs(scaled[2][0].V-.02)<1e-10,"unit conversion");
                b.Columns[1]=0;Reject(()=>b.Check(3));var h2=new BenchHistory(binding,false);for(int j=0;j<90000;j++)h2.Add(0,j*.002,j);var points=h2.Slice(0,180)[0];Check(points.Length<34000&&points[points.Length-1].V==89999,"bounded live cache");
                Reject(()=>TrialFile.Read(path,new[]{"wrong"},out source,out map,out saved));
                var dense=Enumerable.Range(0,18000).Select(i=>new WavePoint(i*.001+(i>=9000?1:0),i==187?1000:Math.Sin(i*.001))).ToArray();var envelope=ScopeFrame.Envelope(dense,0,20,.25);
                Check(envelope.Length<6500&&envelope.Any(v=>v.V==1000)&&envelope.Any(v=>double.IsNaN(v.V)),"screen envelope must retain peaks and break long gaps");
                o.IncidentConfirmed=true;var angles=Enumerable.Range(0,1501).Select(i=>new WavePoint(i*.01,2*Math.Sin(2*Math.PI*i*.01/o.Period))).ToArray();
                var elev=angles.Select(v=>new WavePoint(v.T,v.V*.01)).ToArray();var late=angles.Where(v=>v.T<14.97).Select(v=>new WavePoint(v.T,.25)).ToArray();
                var asyncWave=WavePhysics.Analyze(angles,late,elev,o);Check(!double.IsNaN(asyncWave.Cwr),"fresh, trailing asynchronous torque gives a common complete window");}
            finally{Directory.Delete(dir,true);}}
    }
}
