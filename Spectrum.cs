using System;
using System.Collections.Generic;
using System.Globalization;
using System.Drawing;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Windows.Forms.DataVisualization.Charting;

namespace WecStudio
{
    internal sealed class AmplitudeSpectrum
    {
        internal double[] Amplitudes;
        internal double SampleRate;
        internal int Count, TransformLength, PeakBin, Missing, InteriorMissing;
        internal string TimeBasis;
        internal double Frequency(int k) { return k * (SampleRate / TransformLength); }
        private static bool Finite(double v) { return !Double.IsNaN(v) && !Double.IsInfinity(v); }

        internal static AmplitudeSpectrum Calculate(SampleSet data, int channel, double? knownRate, bool resample = false)
        {
            if (knownRate.HasValue && resample) throw new ArgumentException("手动采样率与时间戳重采样不能同时使用。");
            if (channel < 0 || channel >= data.Names.Length || data.Time.Count != data.Values.Count)
                throw new ArgumentException("所选通道或数据行无效。");
            if (knownRate.HasValue && (!Finite(knownRate.Value) || knownRate.Value <= 0))
                throw new ArgumentException("请输入经独立确认的正数采样率，单位 Hz。");
            var samples = new List<double>(); var times = new List<double>();
            int first = -1, last = -1;
            for (int i = 0; i < data.Values.Count; i++)
            {
                double[] row = data.Values[i];
                if (row == null || row.Length <= channel || !Finite(row[channel])) continue;
                if (samples.Count >= 1048576)
                    throw new ArgumentException("窗口超过 1,048,576 个有效样本，请先截取分析时段。");
                if (first < 0) first = i;
                last = i; samples.Add(row[channel]); times.Add(data.Time[i]);
            }
            int n = samples.Count;
            if (n < 8) throw new ArgumentException("至少需要 8 个有效样本。");
            int interior = last - first + 1 - n;
            double rate;
            if (knownRate.HasValue)
            {
                if (interior > 0) throw new ArgumentException("段内含空值或交错通道行，无法确认是否漏点。请采用记录时间，或先核实并整理逐点记录。");
                rate = knownRate.Value;
            }
            else if (resample)
            {
                ValidateMissingRows(data, channel, first, last, interior);
                samples = ResampleOnTimestamps(times, samples, out rate);
            }
            else
            {
                double step = (times[n-1] - times[0]) / (n-1);
                if (!Finite(step) || step <= 0) throw new ArgumentException("时间戳无法分辨采样间隔。若硬件确实等间隔且无漏点，可手动指定独立确认的采样率。");
                for (int i = 1; i < n; i++)
                {
                    double interval = times[i] - times[i-1], drift = (times[i] - times[0]) - i * step;
                    if (!Finite(interval) || !Finite(drift) || interval <= 0 ||
                        Math.Abs(interval - step) > step * 0.01 || Math.Abs(drift) > step * 0.05)
                        throw new ArgumentException("时间戳重复、间断或间隔不均。轻微抖动可试“按时间戳线性重采样”。只有硬件等间隔且无漏点时，才可指定独立确认的采样率。");
                }
                rate = 1 / step;
            }
            int size = 1;
            while (size < n) size <<= 1;
            if (!Finite(rate) || rate / size <= 0 || !Finite(1.0 / (rate / size)))
                throw new ArgumentException("采样率超出可计算范围。");
            var real = new double[size]; var imag = new double[size];
            double scale = 0, mean = 0, weightSum = 0;
            foreach (double v in samples) scale = Math.Max(scale, Math.Abs(v));
            if (scale > 0) for (int i = 0; i < n; i++) mean += (samples[i]/scale - mean)/(i+1);
            for (int i = 0; i < n; i++)
            {
                double w = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / n);
                real[i] = scale > 0 ? (samples[i]/scale - mean)*w : 0;
                weightSum += w;
            }
            Transform(real, imag);
            var spectrum = new AmplitudeSpectrum { Count=n, TransformLength=size, Amplitudes=new double[size/2+1],
                SampleRate=rate, PeakBin=-1, Missing=data.Values.Count-n, InteriorMissing=interior,
                TimeBasis=resample ? "linear_resample" : knownRate.HasValue ? "known_uniform_rate" : "recorded_uniform" };
            double max = 0;
            for (int k = 0; k < spectrum.Amplitudes.Length; k++)
            {
                double mag = Math.Sqrt(real[k]*real[k] + imag[k]*imag[k]);
                double sides = (k == 0 || k == size/2) ? 1 : 2;
                double amp = (mag / weightSum * sides) * scale;
                if (!Finite(amp)) throw new ArgumentException("频谱幅值超出可计算范围。");
                spectrum.Amplitudes[k] = amp;
                if (k > 0 && amp > max) { max = amp; spectrum.PeakBin = k; }
            }
            return spectrum;
        }

        private static void ValidateMissingRows(SampleSet data, int channel, int first, int last, int interior)
        {
            if (interior == 0) return;
            // Live polling stores one channel value per received frame. In this layout other
            // devices' rows do not imply missing samples from the selected device.
            for (int i = first; i <= last; i++)
            {
                double[] row = data.Values[i];
                int valid = 0;
                if (row != null)
                    foreach (double value in row) if (Finite(value)) valid++;
                if (valid != 1)
                    throw new ArgumentException("段内含空行，或同步通道有缺测值。请截取完整连续段，避免跨缺测插值。");
            }
        }

        private static List<double> ResampleOnTimestamps(List<double> times, List<double> values, out double rate)
        {
            int n = times.Count;
            double[] gaps = new double[n - 1];
            bool onlyWholeSeconds = true;
            for (int i = 1; i < n; i++)
            {
                double gap = times[i] - times[i - 1];
                if (!Finite(gap) || gap <= 0)
                    throw new ArgumentException("重采样需要严格递增的时间戳。重复时间无法确定各点位置。");
                gaps[i - 1] = gap;
                double offset = times[i] - times[0];
                if (Math.Abs(offset - Math.Round(offset)) > 1e-8) onlyWholeSeconds = false;
            }
            if (onlyWholeSeconds)
                throw new ArgumentException("时间戳只分辨到整秒，无法确认秒内采样位置。真实整秒等间隔采样可直接用原始时间轴。");
            Array.Sort(gaps);
            int middle = gaps.Length / 2;
            double median = gaps.Length % 2 == 1 ? gaps[middle] : gaps[middle - 1] + (gaps[middle] - gaps[middle - 1]) / 2;
            if (gaps[gaps.Length - 1] / median > 1.5)
                throw new ArgumentException("存在大于中位采样间隔 1.5 倍的间隙。请截取缺口一侧的连续时段再计算。");

            // Retain both measured endpoints and exactly N values: no extrapolation
            // and no increase in average effective sample rate.
            double step = (times[n-1] - times[0]) / (n-1);
            if (!Finite(step) || step <= 0) throw new ArgumentException("重采样间隔超出可计算范围。");
            rate = 1 / step;
            var output = new List<double>(n);
            output.Add(values[0]);
            int right = 1;
            for (int i = 1; i < n - 1; i++)
            {
                double offset = i * step;
                while (right < n-1 && times[right] - times[0] < offset) right++;
                double fraction = (offset - (times[right-1] - times[0])) / (times[right] - times[right-1]);
                fraction = Math.Max(0, Math.Min(1, fraction));
                double value = (1 - fraction) * values[right-1] + fraction * values[right];
                if (!Finite(value)) throw new ArgumentException("线性插值数值溢出。");
                output.Add(value);
            }
            output.Add(values[n-1]);
            return output;
        }

        // Iterative radix-2 transform of real-valued, zero-padded input.
        private static void Transform(double[] r, double[] im)
        {
            int n = r.Length;
            for (int i=1, j=0; i<n; i++)
            {
                int bit = n >> 1;
                for (; (j & bit) != 0; bit >>= 1) j ^= bit;
                j ^= bit;
                if (i<j) { double tmp=r[i]; r[i]=r[j]; r[j]=tmp; }
            }
            for (int len=2; len<=n; len<<=1)
            {
                double c=Math.Cos(-2*Math.PI/len), s=Math.Sin(-2*Math.PI/len);
                int half=len/2;
                for (int start=0; start<n; start+=len)
                {
                    double wr=1, wi=0;
                    for (int j=start; j<start+half; j++)
                    {
                        int k=j+half;
                        double tr=wr*r[k]-wi*im[k], ti=wr*im[k]+wi*r[k];
                        r[k]=r[j]-tr; im[k]=im[j]-ti; r[j]+=tr; im[j]+=ti;
                        double next=wr*c-wi*s;
                        wi=wr*s+wi*c; wr=next;
                    }
                }
            }
        }
    }

    public sealed class SpectrumDialog : Form
    {
        readonly SampleSet data;
        readonly ComboBox channel = new ComboBox();
        readonly ComboBox timeMode = new ComboBox();
        readonly TextBox sampleRate = new TextBox();
        readonly Button compute = new Button(), export = new Button();
        readonly Label status = new Label();
        readonly Chart chart = new Chart();
        AmplitudeSpectrum result;
        static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

        public SpectrumDialog(SampleSet data)
        {
            this.data = data; Text = "频谱分析";
            Font = new Font("Microsoft YaHei UI", 9F);
            BackColor = Color.White; StartPosition = FormStartPosition.CenterParent;
            Size = new Size(945,620); MinimumSize = new Size(800,530);
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount=4, ColumnCount=1, Padding=new Padding(12) };
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize)); layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent,100)); layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            Controls.Add(layout);
            var bar = new FlowLayoutPanel { Dock=DockStyle.Fill, WrapContents=true, AutoSize=true, Padding=new Padding(0,0,0,6) };
            layout.Controls.Add(bar,0,0);
            bar.Controls.Add(new Label { Text="分析通道", AutoSize=true, Margin=new Padding(0,8,6,2) });
            channel.DropDownStyle=ComboBoxStyle.DropDownList; channel.Width=145;
            foreach (string name in data.Names) channel.Items.Add(name);
            if (channel.Items.Count>0) channel.SelectedIndex=0;
            bar.Controls.Add(channel);
            timeMode.DropDownStyle=ComboBoxStyle.DropDownList; timeMode.Width=165;
            timeMode.Items.AddRange(new object[] { "原始时间轴（等间隔）", "按时间戳线性重采样", "指定已知采样率 (Hz)" });
            timeMode.SelectedIndex=0; bar.Controls.Add(timeMode);
            sampleRate.Width=70; sampleRate.Enabled=false; bar.Controls.Add(sampleRate);
            compute.Text="计算频谱"; compute.AutoSize=true; bar.Controls.Add(compute);
            export.Text="导出频谱 CSV"; export.AutoSize=true; export.Enabled=false; bar.Controls.Add(export);
            status.AutoSize=true; status.Dock=DockStyle.Fill; status.Padding=new Padding(3,4,3,8);
            status.Text="按记录时间估计采样率。手动指定前，请独立确认硬件等间隔采样且没有漏点。";
            layout.Controls.Add(status,0,1);
            chart.Dock=DockStyle.Fill; var area=new ChartArea("Frequency"); chart.ChartAreas.Add(area);
            area.AxisX.Title="频率 (Hz)"; area.AxisY.Title="单边幅值（通道原单位）";
            area.AxisX.Minimum=area.AxisY.Minimum=0; area.AxisX.LabelStyle.Format=area.AxisY.LabelStyle.Format="G4";
            area.AxisX.MajorGrid.LineColor=area.AxisY.MajorGrid.LineColor=Color.FromArgb(226,232,237);
            layout.Controls.Add(chart,0,2);
            layout.Controls.Add(new Label {AutoSize=true,Dock=DockStyle.Fill,Padding=new Padding(2,6,2,0),
                Text="去均值 · 周期 Hann 窗 · 按窗增益校正幅值 · 主峰取最大非零频点。导出保留全部频点。"},0,3);
            channel.SelectedIndexChanged += delegate { ResetView(); };
            timeMode.SelectedIndexChanged += delegate { sampleRate.Enabled=timeMode.SelectedIndex==2; ResetView(); };
            sampleRate.TextChanged += delegate { ResetView(); };
            compute.Click += async delegate { await Compute(); };
            export.Click += delegate { SaveCsv(); };
        }

        private void ResetView()
        {
            result=null; export.Enabled=false; chart.Series.Clear();
            if (timeMode.SelectedIndex==2) status.Text="输入独立确认的硬件采样率，再点击计算。此模式按样点顺序重建时间。";
            else if (timeMode.SelectedIndex==1) status.Text="按实际时标在原时段内线性插值。若有重复时间或超过中位间隔 1.5 倍的缺口，请先截取连续段。";
            else status.Text="点击计算，使用当前通道有效点的记录时间。";
        }

        private async Task Compute()
        {
            ResetView(); double? hz=null;
            if (timeMode.SelectedIndex==2)
            {
                double value;
                if (!Double.TryParse(sampleRate.Text.Trim(),NumberStyles.Float,Invariant,out value))
                { status.Text="请输入有效的采样率（Hz）。"; return; }
                hz=value;
            }
            int selected=channel.SelectedIndex;
            bool resample=timeMode.SelectedIndex==1;
            compute.Enabled=timeMode.Enabled=channel.Enabled=sampleRate.Enabled=false;
            status.Text="正在计算频谱…";
            try
            {
                AmplitudeSpectrum next=await Task.Run(() => AmplitudeSpectrum.Calculate(data,selected,hz,resample));
                if (IsDisposed || Disposing) return;
                Plot(next);
                string peak=next.PeakBin<0 ? "无非零频率成分" : String.Format("主峰 {0:G6} Hz · 对应周期 {1:G6} s · 幅值 {2:G6}",
                    next.Frequency(next.PeakBin),1/next.Frequency(next.PeakBin),next.Amplitudes[next.PeakBin]);
                status.Text=String.Format("{0}。{1} {2:G6} Hz，有效 {3:N0} 点，略去空行 {4:N0} 个（段内 {5:N0}）。\n原记录频率尺度 {6:G5} Hz，FFT 频点间隔 {7:G5} Hz。",
                    peak,resample?"线性重采样网格":hz.HasValue?"手动采样率":"按数据时间轴估算",next.SampleRate,next.Count,next.Missing,next.InteriorMissing,next.SampleRate/next.Count,next.Frequency(1));
                if (resample) status.Text += " 线性插值可能衰减高频幅值。";
                result=next; export.Enabled=true;
            }
            catch (Exception ex) { if (!IsDisposed && !Disposing) status.Text=ex.Message; }
            finally { if (!IsDisposed && !Disposing) { compute.Enabled=timeMode.Enabled=channel.Enabled=true; sampleRate.Enabled=timeMode.SelectedIndex==2; } }
        }

        private void Plot(AmplitudeSpectrum spectrum)
        {
            var line=new Series("Amplitude") {ChartType=SeriesChartType.FastLine,Color=Color.FromArgb(10,109,134),BorderWidth=2};
            int count=spectrum.Amplitudes.Length, stride=Math.Max(1,(count+1499)/1500);
            for (int i=0; i<count; i+=stride)
            {
                int lo=i,hi=i;
                for (int j=i+1; j<Math.Min(i+stride,count); j++)
                {
                    if (spectrum.Amplitudes[j]<spectrum.Amplitudes[lo]) lo=j;
                    if (spectrum.Amplitudes[j]>spectrum.Amplitudes[hi]) hi=j;
                }
                int first=Math.Min(lo,hi),last=Math.Max(lo,hi);
                line.Points.AddXY(spectrum.Frequency(first),spectrum.Amplitudes[first]);
                if (last!=first) line.Points.AddXY(spectrum.Frequency(last),spectrum.Amplitudes[last]);
            }
            chart.Series.Add(line); chart.ChartAreas[0].AxisX.Maximum=spectrum.SampleRate/2;
            chart.ChartAreas[0].RecalculateAxesScale();
        }

        private void SaveCsv()
        {
            if (result==null) return;
            using (var dialog=new SaveFileDialog {Filter="CSV 文件 (*.csv)|*.csv",FileName=result.TimeBasis=="linear_resample"?"WEC_spectrum_resampled.csv":"WEC_spectrum.csv",DefaultExt="csv",AddExtension=true})
            {
                if (dialog.ShowDialog(this)!=DialogResult.OK) return;
                string path=dialog.FileName;
                string tmp=Path.Combine(Path.GetDirectoryName(path),Guid.NewGuid().ToString("N")+".tmp");
                try
                {
                    using (var writer=new StreamWriter(tmp,false,new UTF8Encoding(true)))
                    {
                        writer.WriteLine("frequency_Hz,amplitude,sample_rate_Hz,time_basis");
                        for (int k=0;k<result.Amplitudes.Length;k++)
                            writer.WriteLine(result.Frequency(k).ToString("R",Invariant)+","+result.Amplitudes[k].ToString("R",Invariant)+","+result.SampleRate.ToString("R",Invariant)+","+result.TimeBasis);
                    }
                    if (File.Exists(path)) File.Replace(tmp,path,null); else File.Move(tmp,path);
                    MessageBox.Show(this,"频谱已导出。","频谱分析");
                }
                catch (Exception ex) { MessageBox.Show(this,ex.Message,"频谱导出失败"); }
                finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
            }
        }
    }
}
