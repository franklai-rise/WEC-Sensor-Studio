using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace WecStudio
{
    public sealed class SampleSet
    {
        public string[] Names;
        public List<double> Time = new List<double>();
        public List<double[]> Values = new List<double[]>();
        public string Source;
        public SampleSet(string[] names, string source)
        {
            if (names == null || names.Length == 0) throw new ArgumentException("至少需要一个通道。");
            Names = (string[])names.Clone();
            for (int i = 0; i < Names.Length; i++)
                if (String.IsNullOrWhiteSpace(Names[i])) Names[i] = "通道 " + (i + 1);
            Source = source;
        }
        public void Add(double time, double[] values)
        {
            if (Double.IsNaN(time) || Double.IsInfinity(time)) throw new ArgumentException("时间必须是有限数值。");
            if (Time.Count > 0 && time < Time[Time.Count-1]) throw new ArgumentException("时间发生倒退，请检查日期或记录顺序。");
            if (values == null || values.Length != Names.Length) throw new ArgumentException("通道数与表头不符。");
            if (Array.Exists(values, Double.IsInfinity)) throw new ArgumentException("测量值超出数值范围。");
            Values.Add((double[])values.Clone());
            Time.Add(time);
        }
    }

    public static class DataTools
    {
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        public static SampleSet Demo()
        {
            var result = new SampleSet(new[] { "波面 (mm)", "载荷 (N)" }, "模拟演示数据");
            for (int i = 0; i <= 1200; i++)
            {
                double t = i / 20.0;
                double phase = 2 * Math.PI * t / 2.4;
                result.Add(t, new[] { 8 + 35 * Math.Sin(phase), 2 + 6 * Math.Sin(phase - 0.7) + 0.4 * Math.Sin(3 * phase) });
            }
            return result;
        }

        private static string[] SplitLine(string line, char sep)
        {
            var fields = new List<string>();
            var current = new StringBuilder();
            bool quoted = false;
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (c == '"')
                {
                    if (quoted && i + 1 < line.Length && line[i + 1] == '"') { current.Append('"'); i++; }
                    else quoted = !quoted;
                }
                else if (c == sep && !quoted) { fields.Add(current.ToString().Trim()); current.Clear(); }
                else current.Append(c);
            }
            if (quoted) throw new FormatException("引号未闭合，每条记录应占一行。");
            fields.Add(current.ToString().Trim());
            return fields.ToArray();
        }
        private static bool Numeric(string s, out double v)
        {
            return Double.TryParse(s, NumberStyles.Float, Inv, out v) && !Double.IsNaN(v) && !Double.IsInfinity(v);
        }
        private static bool Missing(string s)
        {
            return s.Length == 0 || s == "--" || s == "-" || s.Equals("NaN", StringComparison.OrdinalIgnoreCase)
                || s.Equals("NA", StringComparison.OrdinalIgnoreCase) || s.Equals("N/A", StringComparison.OrdinalIgnoreCase);
        }
        private static bool CalendarTime(string s, out DateTimeOffset date)
        {
            date = default(DateTimeOffset);
            if (s.IndexOf(':') < 0) return false;
            return DateTimeOffset.TryParse(s, Inv, DateTimeStyles.AllowWhiteSpaces, out date)
                || DateTimeOffset.TryParse(s, CultureInfo.GetCultureInfo("zh-CN"), DateTimeStyles.AllowWhiteSpaces, out date);
        }
        private static bool TimeHeader(string header, out double scale)
        {
            string text = header.TrimStart('\uFEFF').Trim().ToLowerInvariant().Replace('（','(').Replace('）',')');
            foreach (string c in new[] { " ", "_", "(", ")", "[", "]", "/" }) text = text.Replace(c, "");
            string[] labels = { "time", "t", "timestamp", "datetime", "elapsed", "elapsedtime", "时间", "时刻", "时间戳", "采集时间", "采样时间", "记录时间", "相对时间", "经过时间", "日期时间" };
            string[][] units = { new[] { "", "s", "sec", "seconds", "秒" }, new[] { "ms", "毫秒" }, new[] { "us", "µs", "μs", "微秒" }, new[] { "min", "分钟" } };
            double[] factors = { 1, .001, .000001, 60 };
            for (int n = 0; n < units.Length; n++)
                foreach (string label in labels)
                    foreach (string unit in units[n])
                        if (text == label + unit) { scale = factors[n]; return true; }
            scale = 1; return false;
        }

        public static SampleSet Load(string path)
        {
            try { return ReadText(path, new UTF8Encoding(false, true)); }
            catch (DecoderFallbackException) { return ReadText(path, Encoding.GetEncoding(936)); }
        }

        private static SampleSet ReadText(string path, Encoding encoding)
        {
            using (var reader = new StreamReader(path, encoding, true))
            {
                SampleSet result = null;
                char separator = ',';
                int lineNo = 0;
                double scale = 1;
                DateTimeOffset? firstDate = null;
                bool? dateMode = null;
                bool anyValid = false;
                string raw;
                while ((raw = reader.ReadLine()) != null)
                {
                    lineNo++;
                    if (String.IsNullOrWhiteSpace(raw)) continue;
                    try
                    {
                        if (result == null)
                        {
                            int max = 1;
                            foreach (char c in new[] { '\t', ',', ';' })
                            {
                                int count = SplitLine(raw, c).Length;
                                if (count > max) { max = count; separator = c; }
                            }
                            if (max < 2) throw new FormatException("至少需要两列，用逗号、制表符或分号分隔。");
                        }
                        string[] fields = SplitLine(raw, separator);
                        if (result == null)
                        {
                            bool hasHeader = TimeHeader(fields[0], out scale);
                            double numeric;
                            DateTimeOffset date;
                            if (!hasHeader && !Numeric(fields[0], out numeric) && !CalendarTime(fields[0], out date))
                                throw new FormatException("第一列应为时间，可用表头 time_s、time_ms、时间(s) 或采集时间。");
                            string[] names = hasHeader ? fields.Skip(1).ToArray() : Enumerable.Range(1, fields.Length - 1).Select(k => "通道 " + k).ToArray();
                            result = new SampleSet(names, Path.GetFileName(path));
                            if (hasHeader) continue;
                        }
                        if (fields.Length != result.Names.Length + 1)
                            throw new FormatException("列数与第一行不一致，缺测值请保留空单元格。");
                        double time;
                        bool isDate = !Numeric(fields[0], out time);
                        if (isDate)
                        {
                            DateTimeOffset stamp;
                            if (!CalendarTime(fields[0], out stamp)) throw new FormatException("无法识别时间：" + fields[0]);
                            if (!firstDate.HasValue) firstDate = stamp;
                            time = (stamp - firstDate.Value).TotalSeconds;
                        }
                        else time *= scale;
                        if (dateMode.HasValue && dateMode.Value != isDate) throw new FormatException("同一列混用了秒数和日期时间。");
                        dateMode = isDate;
                        var values = new double[result.Names.Length];
                        for (int i = 0; i < values.Length; i++)
                        {
                            string token = fields[i + 1];
                            if (Missing(token)) values[i] = Double.NaN;
                            else if (!Numeric(token, out values[i])) throw new FormatException("通道“" + result.Names[i] + "”的值无效：" + token);
                            else anyValid = true;
                        }
                        result.Add(time, values);
                    }
                    catch (Exception err)
                    {
                        if (!(err is ArgumentException) && !(err is FormatException)) throw;
                        throw new InvalidDataException("第 " + lineNo + " 行：" + err.Message, err);
                    }
                }
                if (result == null || result.Time.Count == 0 || !anyValid) throw new InvalidDataException("文件中没有有效测量值。");
                return result;
            }
        }

        private static string Quoted(string value)
        {
            if (value.IndexOfAny(new[] { '\r', '\n' }) >= 0) throw new InvalidDataException("通道名称含换行符，无法写入单行记录。");
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }

        public static void Save(SampleSet data, string path)
        {
            string target = Path.GetFullPath(path);
            string temporary = Path.Combine(Path.GetDirectoryName(target), ".wec-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var writer = new StreamWriter(temporary, false, new UTF8Encoding(true)))
                {
                    writer.WriteLine("time_s," + String.Join(",", data.Names.Select(Quoted)));
                    for (int row = 0; row < data.Time.Count; row++)
                    {
                        writer.Write(data.Time[row].ToString("R", Inv));
                        foreach (double value in data.Values[row])
                        {
                            writer.Write(',');
                            if (!Double.IsNaN(value)) writer.Write(value.ToString("R", Inv));
                        }
                        writer.WriteLine();
                    }
                }
                if (File.Exists(target)) File.Replace(temporary, target, null);
                else File.Move(temporary, target);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }

        public static SampleSet Process(SampleSet source, double start, double end, bool zeroFirst, int smooth)
        {
            if (Double.IsNaN(start) || Double.IsNaN(end) || end < start || smooth < 1)
                throw new ArgumentException("请检查时间区间和滑动平均窗长（至少 1 个样本）。");
            var result = new SampleSet(source.Names, source.Source);
            var baseline = Enumerable.Repeat(Double.NaN, source.Names.Length).ToArray();
            var sum = new double[baseline.Length];
            var queues = source.Names.Select(unused => new Queue<double>()).ToArray();
            for (int row = 0; row < source.Time.Count; row++)
            {
                double time = source.Time[row];
                if (time < start) continue;
                if (time > end) break;
                var values = (double[])source.Values[row].Clone();
                for (int j = 0; j < values.Length; j++)
                {
                    if (Double.IsNaN(values[j])) continue;
                    if (Double.IsNaN(baseline[j])) baseline[j] = values[j];
                    if (zeroFirst) values[j] -= baseline[j];
                    if (smooth == 1) continue;
                    if (queues[j].Count == smooth) sum[j] -= queues[j].Dequeue();
                    queues[j].Enqueue(values[j]);
                    sum[j] += values[j];
                    values[j] = sum[j] / queues[j].Count;
                }
                result.Add(time, values);
            }
            if (result.Time.Count == 0) throw new ArgumentException("所选时间区间内没有记录。");
            return result;
        }

        public static string Statistics(SampleSet data)
        {
            if (data.Time.Count == 0) return "尚无记录。";
            var output = new StringBuilder();
            int repeats = 0;
            for (int i = 1; i < data.Time.Count; i++)
                if (data.Time[i] == data.Time[i - 1]) repeats++;
            output.AppendFormat(Inv, "共 {0} 行  ·  时间 {1:G8} 至 {2:G8} s", data.Time.Count, data.Time[0], data.Time[data.Time.Count - 1]).AppendLine();
            if (repeats > 0) output.Append("相邻时间戳相同的记录有 ").Append(repeats).AppendLine(" 条，已保留。");
            output.AppendLine("逐通道按有效样本统计。RMS 为含均值的均方根。");
            for (int j = 0; j < data.Names.Length; j++)
            {
                int count = 0;
                double min = Double.PositiveInfinity, max = Double.NegativeInfinity, mean = 0, scale = 0, squares = 0;
                foreach (var row in data.Values)
                {
                    double v = row[j];
                    if (Double.IsNaN(v)) continue;
                    count++;
                    min = Math.Min(min, v);
                    max = Math.Max(max, v);
                    mean += (v - mean) / count;
                    // Scaled sum of squares avoids overflow for a large finite value.
                    double abs = Math.Abs(v);
                    if (abs > scale)
                    {
                        double ratio = scale / abs;
                        squares = 1 + squares * ratio * ratio;
                        scale = abs;
                    }
                    else if (abs > 0) { double ratio = abs / scale; squares += ratio * ratio; }
                }
                output.AppendLine().Append(data.Names[j]).Append("  |  ");
                if (count == 0) { output.AppendLine("无有效值"); continue; }
                double rms = scale * Math.Sqrt(squares / count);
                output.AppendFormat(Inv, "N={0}   均值 {1:G7}   RMS {2:G7}   最小 {3:G7}   最大 {4:G7}   峰峰值 {5:G7}",
                    count, mean, rms, min, max, max - min).AppendLine();
            }
            return output.ToString().TrimEnd();
        }
    }
}
