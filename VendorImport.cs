using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace WecStudio
{
    public sealed class MissingSamplePeriodException : Exception
    {
        public MissingSamplePeriodException()
            : base("文件中没有记录时间。请填写已知的固定采样间隔（秒），或取消导入。") { }
    }

    public static class VendorImport
    {
        private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
        private static readonly string[] ClockFormats = {
            "yyyy/M/d H:m:s", "yyyy/M/d H:m:s.FFFFFFF",
            "yyyy-M-d H:m:s", "yyyy-M-d H:m:s.FFFFFFF",
            "yyyy-M-d'T'H:m:s", "yyyy-M-d'T'H:m:s.FFFFFFF"
        };

        public static SampleSet Load(string path) { return LoadCore(path, null); }

        public static SampleSet Load(string path, double periodSeconds)
        {
            if (Double.IsNaN(periodSeconds) || Double.IsInfinity(periodSeconds) || periodSeconds <= 0)
                throw new ArgumentOutOfRangeException("periodSeconds", "采样间隔必须为有限正数。");
            return LoadCore(path, periodSeconds);
        }

        private static SampleSet LoadCore(string path, double? periodSeconds)
        {
            using (var stream = File.OpenRead(path))
            {
                var prefix = new byte[4096];
                int count = stream.Read(prefix, 0, prefix.Length);
                if (count >= 4 && Encoding.ASCII.GetString(prefix, 0, 4) == "TDSm")
                    return VendorTdms.Load(path, periodSeconds);
                if (Path.GetExtension(path).Equals(".tdms", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("文件缺少 TDMS 标识。");
                if (count >= 2 && ((prefix[0] == 0xD0 && prefix[1] == 0xCF)
                                   || (prefix[0] == 0x50 && prefix[1] == 0x4B)))
                    throw new InvalidDataException("这是 Excel 工作簿。请另存为带时间列的 CSV 后再导入。");
                int headerEnd = Array.IndexOf(prefix, (byte)'\n', 0, count);
                if (headerEnd < 0) headerEnd = count;
                var utf8 = new UTF8Encoding(false, true);
                Encoding encoding = utf8;
                try { utf8.GetString(prefix, 0, headerEnd); }
                catch (DecoderFallbackException)
                {
                    encoding = Encoding.GetEncoding("GB18030", EncoderFallback.ExceptionFallback,
                                                    DecoderFallback.ExceptionFallback);
                }
                stream.Position = 0;
                using (var reader = new StreamReader(stream, encoding, true))
                {
                    string header = reader.ReadLine();
                    if (String.IsNullOrWhiteSpace(header)) throw new InvalidDataException("商家记录缺少列标题。");
                    return FromRows(Path.GetFileName(path), header.Split('\t'), ReadRows(reader), periodSeconds);
                }
            }
        }

        private static IEnumerable<string[]> ReadRows(TextReader reader)
        {
            string line;
            while ((line = reader.ReadLine()) != null) yield return line.Split('\t');
        }

        private static bool TryClock(string value, out DateTime stamp)
        {
            return DateTime.TryParseExact(value.Trim(), ClockFormats, Invariant, DateTimeStyles.None, out stamp);
        }

        private static InvalidDataException RowError(int record, string details)
        {
            return new InvalidDataException(String.Format("第 {0} 条数据记录：{1}", record, details));
        }

        internal static SampleSet FromRows(string source, string[] headers, IEnumerable<string[]> rows,
                                           double? periodSeconds)
        {
            using (var iterator = rows.GetEnumerator())
            {
                if (!iterator.MoveNext()) throw new InvalidDataException("文件中没有采样记录。");
                var labels = headers.Select(s => s.Trim()).ToList();
                string[] first = iterator.Current;
                if (first.Length != labels.Count) throw RowError(1, "数据列数与标题不一致。");
                int timeColumn = -1;
                DateTime origin = default(DateTime);
                for (int c = 0; c < first.Length; c++)
                {
                    DateTime stamp;
                    if (TryClock(first[c], out stamp))
                    {
                        if (timeColumn >= 0) throw RowError(1, "出现多个时钟列。");
                        timeColumn = c;
                        origin = stamp;
                    }
                }

                int declared = labels.FindIndex(s => s == "时间" || s == "时间戳"
                                                    || s.Equals("Timestamp", StringComparison.OrdinalIgnoreCase));
                if (timeColumn < 0)
                {
                    if (declared >= 0) throw RowError(1, "时间列缺少可识别的日期时间。");
                    if (!periodSeconds.HasValue) throw new MissingSamplePeriodException();
                    source += " · 手动指定等间隔 " + periodSeconds.Value.ToString("G", Invariant) + " s";
                }
                else
                {
                    // Some legacy XLS headers place the time label before channel 2,
                    // while the corresponding data records place the clock last.
                    if (declared >= 0 && declared != timeColumn)
                    {
                        labels.RemoveAt(declared);
                        labels.Insert(timeColumn, "时间");
                    }
                    source += " · 起始 " + origin.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF", Invariant);
                }

                var names = new List<string>();
                var columns = new List<int>();
                for (int c = 0; c < labels.Count; c++)
                {
                    if (c == timeColumn) continue;
                    string label = labels[c];
                    int sensorNumber;
                    if (Int32.TryParse(label, NumberStyles.None, Invariant, out sensorNumber))
                        label = "通道" + sensorNumber;
                    if (label.Length == 0) label = "通道" + (columns.Count + 1);
                    names.Add(label);
                    columns.Add(c);
                }
                if (names.Count == 0) throw new InvalidDataException("文件中没有测量通道。");
                var data = new SampleSet(names.ToArray(), source);
                double lastTime = 0;
                int record = 0;
                do
                {
                    record++;
                    string[] row = iterator.Current;
                    if (row.Length != labels.Count) throw RowError(record, "列数发生变化。");
                    double time;
                    if (timeColumn >= 0)
                    {
                        DateTime stamp;
                        if (!TryClock(row[timeColumn], out stamp)) throw RowError(record, "时间戳缺失或无效。");
                        time = (stamp - origin).TotalSeconds;
                    }
                    else time = (record - 1) * periodSeconds.Value;
                    if (time < lastTime || Double.IsInfinity(time)) throw RowError(record, "时间倒退或超出范围。");
                    var values = new double[columns.Count];
                    for (int i = 0; i < columns.Count; i++)
                    {
                        string field = row[columns[i]].Trim();
                        if (field.Length == 0) values[i] = Double.NaN;
                        else if (!Double.TryParse(field, NumberStyles.Float, Invariant, out values[i])
                                 || Double.IsNaN(values[i]) || Double.IsInfinity(values[i]))
                            throw RowError(record, "通道「" + names[i] + "」中出现了无效的数值。");
                    }
                    data.Add(time, values);
                    lastTime = time;
                } while (iterator.MoveNext());
                return data;
            }
        }
    }
}
