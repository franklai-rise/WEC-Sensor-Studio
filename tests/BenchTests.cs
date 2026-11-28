using System;
using System.IO;
using System.Linq;
using System.Threading;

namespace WecStudio
{
    internal static class BenchTests
    {
        static void Check(bool ok,string message){if(!ok)throw new Exception(message);}
        static void Reject(Action action){bool caught=false;try{action();}catch{caught=true;}Check(caught,"Expected rejected input or existing destination");}
        [STAThread] internal static int Main(){try{WavePhysicsTests.Run();Console.WriteLine("PASS physics");PortTests.Run();Console.WriteLine("PASS ports and profiles");RoundTrip();Console.WriteLine("PASS simulator recording, channel units, archive and export");return 0;}
            catch(Exception e){Console.Error.WriteLine(e);return 1;}}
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
