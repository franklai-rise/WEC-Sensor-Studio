using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace WecStudio
{
    internal struct WavePoint
    {
        internal readonly double T, V;
        internal WavePoint(double t, double v)
        {
            T = t;
            V = v;
        }
    }

    internal sealed class WaveOptions
    {
        public double Period = 1.4;
        public double Depth = 1;
        public double Width = 0.42;
        public double Density = 1000;
        public double MaxGap = .25;
        public double TorqueSign = -1;
        public int Cycles = 4;
        public bool IncidentConfirmed = false;
    }

    internal sealed class WaveResult
    {
        internal WavePoint[] Speed = new WavePoint[0];
        internal WavePoint[] Power = new WavePoint[0];
        internal double Energy = double.NaN;
        internal double MeanPower = double.NaN;
        internal double ValidSeconds = 0;
        internal double Rao = double.NaN;
        internal double Cwr = double.NaN;
        internal string WaveStatus = "尚未分析。";
    }

    internal static class WavePhysics
    {
        private const double Gravity = 9.81;
        private const double DegreesToRadians = Math.PI / 180.0;
        private const int MinimumSamplesPerCycle = 8;

        /// <summary>
        /// Pure batch/window analysis of an angle channel, a torque channel and an
        /// optional incident surface-elevation channel. Invalid input is rejected with
        /// a Chinese status message instead of throwing or inventing denominators.
        /// Speed is rad/s, torque is N.m, elevation is m, angle input is degrees.
        /// Power sign: TorqueSign * torque * omega.
        /// </summary>
        internal static WaveResult Analyze(WavePoint[] angleDeg, WavePoint[] torqueNm,
            WavePoint[] elevationM, WaveOptions options)
        {
            WaveResult result = new WaveResult();
            if (options == null)
            {
                result.WaveStatus = "分析参数无效：未提供 WaveOptions。";
                return result;
            }

            string optionError = ValidateCoreOptions(options);
            if (optionError != null)
            {
                result.WaveStatus = "分析参数无效：" + optionError;
                return result;
            }

            int angleBad, angleDuplicates, torqueBad, torqueDuplicates, elevationBad, elevationDuplicates;
            bool angleReordered, torqueReordered, elevationReordered;
            Prepared angle = Prepare(angleDeg, options.MaxGap, true,
                out angleBad, out angleDuplicates, out angleReordered);
            Prepared torque = Prepare(torqueNm, options.MaxGap, false,
                out torqueBad, out torqueDuplicates, out torqueReordered);
            Prepared elevation = Prepare(elevationM, options.MaxGap, false,
                out elevationBad, out elevationDuplicates, out elevationReordered);

            List<Interval> intervals = ComputeIntervals(angle, torque, options);
            int speedCount, powerCount;
            bool integrationOverflow;
            BuildPlots(intervals, torque.Count > 0, result, out speedCount);
            Integrate(intervals, result, out powerCount, out integrationOverflow);

            List<string> notes = new List<string>();
            notes.Add(PowerSummary(speedCount, powerCount, torque.Count > 0, integrationOverflow, result));
            AppendPreparationNotes(notes, "角度", angleBad, angleDuplicates, angleReordered);
            AppendPreparationNotes(notes, "力矩/扭矩", torqueBad, torqueDuplicates, torqueReordered);
            AppendPreparationNotes(notes, "波面", elevationBad, elevationDuplicates, elevationReordered);
            ComputeWaveMetrics(angle, elevation, torque, intervals, options, result, notes);

            result.WaveStatus = JoinNotes(notes);
            return result;
        }

        private static string ValidateCoreOptions(WaveOptions options)
        {
            if (!IsFinite(options.Period) || options.Period <= 0)
                return "周期 T 必须为有限正数。";
            if (!IsFinite(options.MaxGap) || options.MaxGap <= 0)
                return "最大允许时间间隔 MaxGap 必须为有限正数。";
            if (options.Cycles < 1)
                return "完整周期数 Cycles 至少为 1。";
            if (options.TorqueSign != 1.0 && options.TorqueSign != -1.0)
                return "力矩/扭矩符号 TorqueSign 只能为 +1 或 -1。";
            return null;
        }

        // ------------------------------------------------------------------
        // Input preparation
        // ------------------------------------------------------------------

        private struct InputEntry
        {
            internal double T;
            internal double V;
            internal int Order;
        }

        private sealed class Prepared
        {
            internal double[] T = new double[0];
            internal double[] X = new double[0];
            internal int[] Seg = new int[0];
            internal int Count;
            internal bool Reordered;
        }

        private static Prepared Prepare(WavePoint[] input, double maxGap, bool unwrapAngle,
            out int rejected, out int duplicates, out bool reordered)
        {
            rejected = 0;
            duplicates = 0;
            reordered = false;
            Prepared result = new Prepared();
            if (input == null || input.Length == 0) return result;

            List<InputEntry> entries = new List<InputEntry>(input.Length);
            double lastFiniteTime = double.NegativeInfinity;
            for (int i = 0; i < input.Length; i++)
            {
                WavePoint point = input[i];
                if (!IsFinite(point.T))
                {
                    rejected++;
                    continue;
                }
                if (point.T < lastFiniteTime) reordered = true;
                lastFiniteTime = point.T;
                InputEntry entry = new InputEntry();
                entry.T = point.T;
                entry.V = point.V;
                entry.Order = i;
                entries.Add(entry);
            }
            if (entries.Count == 0)
            {
                result.Reordered = reordered;
                return result;
            }

            if (reordered)
            {
                InputEntry[] sorted = entries.ToArray();
                Array.Sort(sorted, delegate(InputEntry a, InputEntry b)
                {
                    int order = a.T.CompareTo(b.T);
                    return order != 0 ? order : a.Order.CompareTo(b.Order);
                });
                entries = new List<InputEntry>(sorted);
            }

            List<double> times = new List<double>(entries.Count);
            List<double> values = new List<double>(entries.Count);
            List<int> segments = new List<int>(entries.Count);
            int segment = 0;
            bool havePrevious = false;
            double previousTime = 0;
            double previousRaw = 0;
            double previousUnwrapped = 0;

            int index = 0;
            while (index < entries.Count)
            {
                int groupEnd = index + 1;
                while (groupEnd < entries.Count && entries[groupEnd].T == entries[index].T)
                    groupEnd++;
                if (groupEnd - index > 1)
                {
                    // Equal timestamps make a derivative and an interpolation ambiguous.
                    // Drop the whole group and break both neighbouring segments.
                    duplicates += groupEnd - index;
                    segment++;
                    havePrevious = false;
                    index = groupEnd;
                    continue;
                }

                InputEntry entry = entries[index];
                if (!IsFinite(entry.V))
                {
                    rejected++;
                    segment++;
                    havePrevious = false;
                    index++;
                    continue;
                }

                bool reset = !havePrevious;
                if (havePrevious && GapExceeds(entry.T - previousTime, maxGap, entry.T))
                {
                    segment++;
                    reset = true;
                }

                double raw = unwrapAngle ? entry.V * DegreesToRadians : entry.V;
                double value;
                if (unwrapAngle && !reset)
                    value = previousUnwrapped + WrapToPi(raw - previousRaw);
                else
                    value = raw;

                times.Add(entry.T);
                values.Add(value);
                segments.Add(segment);

                previousTime = entry.T;
                previousRaw = raw;
                previousUnwrapped = value;
                havePrevious = true;
                index++;
            }

            result.T = times.ToArray();
            result.X = values.ToArray();
            result.Seg = segments.ToArray();
            result.Count = result.T.Length;
            result.Reordered = reordered;
            return result;
        }

        private static bool GapExceeds(double gap, double maxGap, double laterTime)
        {
            // Allow for the timestamp rounding of a large time origin; never allow a
            // genuinely larger gap to be silently bridged.
            double tolerance = Math.Max(maxGap * 1e-9, Math.Abs(laterTime) * 1e-15);
            return gap > maxGap + tolerance;
        }

        private static double WrapToPi(double radians)
        {
            if (!IsFinite(radians)) return radians;
            double wrapped = radians % (2.0 * Math.PI);
            if (wrapped > Math.PI) wrapped -= 2.0 * Math.PI;
            else if (wrapped < -Math.PI) wrapped += 2.0 * Math.PI;
            return wrapped;
        }

        // ------------------------------------------------------------------
        // Angular speed and instantaneous power
        // ------------------------------------------------------------------

        private struct Interval
        {
            internal double Start;
            internal double End;
            internal double Mid;
            internal double Omega;
            internal double Power;
            internal bool HasSpeed;
            internal bool HasPower;
            internal int Seg;
        }

        private static List<Interval> ComputeIntervals(Prepared angle, Prepared torque, WaveOptions options)
        {
            List<Interval> intervals = new List<Interval>();
            if (angle.Count < 2) return intervals;

            int torqueIndex = 0;
            for (int i = 0; i + 1 < angle.Count; i++)
            {
                if (angle.Seg[i] != angle.Seg[i + 1]) continue;

                Interval item = new Interval();
                item.Start = angle.T[i];
                item.End = angle.T[i + 1];
                item.Seg = angle.Seg[i];
                double span = item.End - item.Start;
                item.Mid = item.Start + span * 0.5;

                if (span > 0 && IsFinite(span) && IsFinite(item.Mid))
                {
                    double omega = (angle.X[i + 1] - angle.X[i]) / span;
                    if (IsFinite(omega))
                    {
                        item.HasSpeed = true;
                        item.Omega = omega;
                        if (torque.Count > 0)
                        {
                            double torqueValue;
                            if (InterpolateTorque(torque, ref torqueIndex, item.Mid, out torqueValue))
                            {
                                double power = options.TorqueSign * torqueValue * omega;
                                if (power == 0.0) power = 0.0;
                                if (IsFinite(power))
                                {
                                    item.HasPower = true;
                                    item.Power = power;
                                }
                            }
                        }
                    }
                }
                intervals.Add(item);
            }
            return intervals;
        }

        private static bool InterpolateTorque(Prepared torque, ref int index, double time, out double value)
        {
            value = double.NaN;
            if (torque.Count == 0 || !IsFinite(time)) return false;
            if (index < 0) index = 0;

            while (index + 1 < torque.Count && torque.T[index + 1] <= time) index++;

            if (torque.T[index] == time)
            {
                value = torque.X[index];
                return IsFinite(value);
            }
            if (index + 1 < torque.Count &&
                torque.T[index] < time && torque.T[index + 1] > time &&
                torque.Seg[index] == torque.Seg[index + 1])
            {
                double span = torque.T[index + 1] - torque.T[index];
                if (span > 0 && IsFinite(span))
                {
                    double fraction = (time - torque.T[index]) / span;
                    if (fraction > 0 && fraction < 1)
                    {
                        value = torque.X[index] + (torque.X[index + 1] - torque.X[index]) * fraction;
                        return IsFinite(value);
                    }
                }
            }
            return false;
        }

        private static void BuildPlots(List<Interval> intervals, bool haveTorque,
            WaveResult result, out int speedCount)
        {
            List<WavePoint> speed = new List<WavePoint>();
            List<WavePoint> power = haveTorque ? new List<WavePoint>() : null;
            bool havePrevious = false;
            bool pendingBreak = false;
            int previousSegment = 0;
            double previousMid = 0;
            int count = 0;

            for (int i = 0; i < intervals.Count; i++)
            {
                Interval item = intervals[i];
                if (!item.HasSpeed)
                {
                    if (havePrevious) pendingBreak = true;
                    continue;
                }

                bool needBreak = havePrevious &&
                    (pendingBreak || item.Seg != previousSegment || !(item.Mid > previousMid));
                if (needBreak)
                {
                    double separator = previousMid + (item.Mid - previousMid) * 0.5;
                    if (!(separator > previousMid && separator < item.Mid)) separator = item.Mid;
                    speed.Add(new WavePoint(separator, double.NaN));
                    if (power != null) power.Add(new WavePoint(separator, double.NaN));
                }

                speed.Add(new WavePoint(item.Mid, item.Omega));
                if (power != null)
                    power.Add(new WavePoint(item.Mid, item.HasPower ? item.Power : double.NaN));

                count++;
                havePrevious = true;
                pendingBreak = false;
                previousSegment = item.Seg;
                previousMid = item.Mid;
            }

            result.Speed = speed.ToArray();
            result.Power = power != null ? power.ToArray() : new WavePoint[0];
            speedCount = count;
        }

        private static void Integrate(List<Interval> intervals, WaveResult result,
            out int powerCount, out bool overflow)
        {
            double energy = 0;
            double duration = 0;
            int count = 0;
            overflow = false;

            for (int i = 0; i < intervals.Count; i++)
            {
                Interval item = intervals[i];
                if (!item.HasSpeed || !item.HasPower) continue;
                double span = item.End - item.Start;
                if (!(span > 0) || !IsFinite(span)) continue;

                // Each power sample represents the angle interval [Start, End]. Work is
                // P * span, i.e. torque * angular displacement for a constant torque.
                // This midpoint work integral is well defined for asynchronous samples
                // and never bridges a missing interval.
                double work = item.Power * span;
                double nextEnergy = energy + work;
                double nextDuration = duration + span;
                if (!IsFinite(work) || !IsFinite(nextEnergy) || !IsFinite(nextDuration))
                {
                    overflow = true;
                    continue;
                }
                energy = nextEnergy;
                duration = nextDuration;
                count++;
            }

            powerCount = count;
            if (count == 0)
            {
                result.Energy = double.NaN;
                result.MeanPower = double.NaN;
                result.ValidSeconds = 0;
                return;
            }

            result.ValidSeconds = duration;
            if (overflow)
            {
                result.Energy = double.NaN;
                result.MeanPower = double.NaN;
            }
            else
            {
                result.Energy = energy;
                result.MeanPower = duration > 0 ? energy / duration : double.NaN;
            }
        }

        private static string PowerSummary(int speedCount, int powerCount, bool haveTorque,
            bool overflow, WaveResult result)
        {
            if (speedCount == 0)
                return "未得到有效角速度：角度数据为空、样本不足，或相邻样本间隔超过 MaxGap。";

            StringBuilder text = new StringBuilder();
            text.AppendFormat(CultureInfo.InvariantCulture, "转速 {0} 点", speedCount);
            if (!haveTorque)
            {
                text.Append("；未提供有效力矩/扭矩数据，功率、能量与平均功率不可用");
            }
            else if (overflow)
            {
                text.Append("；功率积分数值溢出，未给出能量与平均功率");
            }
            else if (powerCount == 0)
            {
                text.Append("；角度与力矩没有有效配对，功率、能量与平均功率不可用");
            }
            else
            {
                text.AppendFormat(CultureInfo.InvariantCulture,
                    "；有效功率时长 {0:G6} s，能量 {1:G6} J，平均功率 {2:G6} W",
                    result.ValidSeconds, result.Energy, result.MeanPower);
            }
            text.Append("。");
            return text.ToString();
        }

        private static void AppendPreparationNotes(List<string> notes, string label,
            int rejected, int duplicates, bool reordered)
        {
            if (reordered)
                notes.Add(label + "时间戳存在倒退，已按时间排序。");
            if (duplicates > 0)
                notes.Add(label + "中 " + duplicates.ToString(CultureInfo.InvariantCulture) +
                    " 个重复时间戳样本已剔除并断开分段。");
            if (rejected > 0)
                notes.Add(label + "中 " + rejected.ToString(CultureInfo.InvariantCulture) +
                    " 个非有限时间戳或数值已剔除并断开分段。");
        }

        // ------------------------------------------------------------------
        // RAO and CWR on the last complete regular-wave window
        // ------------------------------------------------------------------

        private sealed class WindowInfo
        {
            internal bool Ok;
            internal string Reason;
            internal int FirstInside;
            internal int LastInside;
            internal int SampleCount;
        }

        private static void ComputeWaveMetrics(Prepared angle, Prepared elevation, Prepared torque,
            List<Interval> intervals, WaveOptions options, WaveResult result, List<string> notes)
        {
            if (!options.IncidentConfirmed)
            {
                notes.Add("未计算 RAO/CWR：入射波面高程未确认（需显式勾选确认）。");
                return;
            }
            if (elevation.Count == 0)
            {
                notes.Add("未计算 RAO/CWR：缺少入射波面高程数据。");
                return;
            }
            if (angle.Count == 0)
            {
                notes.Add("未计算 RAO/CWR：缺少有效的铰链角度数据。");
                return;
            }

            double end = Math.Min(angle.T[angle.Count - 1], elevation.T[elevation.Count - 1]);
            // Asynchronous arrivals: when the last angle midpoint is still waiting for a torque bracket,
            // end BOTH wave metrics at the latest supported interval. Never retreat across a dropout.
            if (torque.Count > 0 && end - torque.T[torque.Count - 1] <= options.MaxGap)
                for (int i = intervals.Count - 1; i >= 0; --i)
                {
                    Interval tail = intervals[i];
                    if (tail.End < end - options.MaxGap) break;
                    if (tail.HasPower && tail.Start < end) { end = Math.Min(end, tail.End); break; }
                }
            double windowLength = (double)options.Cycles * options.Period;
            if (!IsFinite(end) || !IsFinite(windowLength) || windowLength <= 0)
            {
                notes.Add("未计算 RAO/CWR：末段 Cycles×T 窗口长度无效。");
                return;
            }
            double start = end - windowLength;
            if (!IsFinite(start) || !(start < end))
            {
                notes.Add("未计算 RAO/CWR：末段 Cycles×T 窗口时间范围无效。");
                return;
            }

            // The wave metrics describe the freshest common window. If any channel
            // continued for more than one wave period after this window, do not present
            // the old window as a current result.
            double freshest = end;
            if (torque.Count > 0) freshest = Math.Max(freshest, torque.T[torque.Count - 1]);
            freshest = Math.Max(freshest, angle.T[angle.Count - 1]);
            freshest = Math.Max(freshest, elevation.T[elevation.Count - 1]);
            double lag = freshest - end;
            double lagLimit = Math.Max(options.Period, options.MaxGap);
            double lagTolerance = Math.Max(lagLimit * 1e-9, Math.Abs(freshest) * 1e-15);
            if (lag > lagLimit + lagTolerance)
            {
                notes.Add(String.Format(CultureInfo.InvariantCulture,
                    "未计算 RAO/CWR：末段波浪窗口已陈旧，最新通道比窗口末端晚 {0:G6} s（超过一个波周期），不返回当前波浪指标。",
                    lag));
                return;
            }

            WindowInfo angleWindow = CheckWindow(angle, start, end, options.Cycles);
            if (!angleWindow.Ok)
            {
                notes.Add("未计算 RAO/CWR：角度窗口不合格——" + angleWindow.Reason + "。");
                return;
            }
            WindowInfo elevationWindow = CheckWindow(elevation, start, end, options.Cycles);
            if (!elevationWindow.Ok)
            {
                notes.Add("未计算 RAO/CWR：入射波面窗口不合格——" + elevationWindow.Reason + "。");
                return;
            }

            double angleAmplitude, angleMaxAbs, waveAmplitude, waveMaxAbs;
            string fitReason;
            if (!FitFundamental(angle, start, end, options.Period,
                out angleAmplitude, out angleMaxAbs, out fitReason))
            {
                notes.Add("未计算 RAO/CWR：角度基频拟合失败——" + fitReason + "。");
                return;
            }
            if (!FitFundamental(elevation, start, end, options.Period,
                out waveAmplitude, out waveMaxAbs, out fitReason))
            {
                notes.Add("未计算 RAO/CWR：入射波面基频拟合失败——" + fitReason + "。");
                return;
            }

            double waveFloor = 1e-9;
            if (waveMaxAbs > 1.0) waveFloor = Math.Max(waveFloor, waveMaxAbs * 1e-9);
            if (!(waveAmplitude > waveFloor))
            {
                notes.Add(String.Format(CultureInfo.InvariantCulture,
                    "未计算 RAO/CWR：入射波面在周期 {0:G6} s 的基频单幅值 {1:G3} m 过小（平波或静水），不能作为分母。",
                    options.Period, waveAmplitude));
                return;
            }

            result.Rao = angleAmplitude / waveAmplitude;
            if (!IsFinite(result.Rao))
            {
                result.Rao = double.NaN;
                notes.Add("未计算 RAO/CWR：RAO 数值溢出。");
                return;
            }
            notes.Add(String.Format(CultureInfo.InvariantCulture,
                "RAO {0:G6} rad/m（末段 {1}×T 公共窗口，截止 {2:G8} s）。",
                result.Rao, options.Cycles, end));

            if (torque.Count == 0)
            {
                notes.Add("未计算 CWR：缺少有效力矩/扭矩/功率数据，无法得到同一窗口的平均功率。");
                return;
            }
            if (!IsFinite(options.Depth) || options.Depth <= 0 ||
                !IsFinite(options.Width) || options.Width <= 0 ||
                !IsFinite(options.Density) || options.Density <= 0)
            {
                notes.Add("未计算 CWR：水深 Depth、宽度 Width 与密度 Density 必须为有限正数。");
                return;
            }

            double windowMeanPower;
            string cwrReason;
            if (!WindowMeanPower(intervals, start, end, out windowMeanPower, out cwrReason))
            {
                notes.Add("未计算 CWR：" + cwrReason);
                return;
            }

            double groupVelocity;
            if (!GroupVelocity(options.Period, options.Depth, out groupVelocity, out cwrReason))
            {
                notes.Add("未计算 CWR：" + cwrReason);
                return;
            }

            double incidentPower = options.Width *
                (options.Density * Gravity * waveAmplitude * waveAmplitude / 2.0) *
                groupVelocity;
            if (!IsFinite(incidentPower) || incidentPower <= 0)
            {
                notes.Add("未计算 CWR：入射波能通量分母无效。");
                return;
            }

            result.Cwr = windowMeanPower / incidentPower;
            if (!IsFinite(result.Cwr))
            {
                result.Cwr = double.NaN;
                notes.Add("未计算 CWR：结果数值溢出。");
                return;
            }
            notes.Add(String.Format(CultureInfo.InvariantCulture,
                "CWR {0:G6}（同一末段窗口平均功率除以 B·ρg a²/2·cg，比值非百分比）。",
                result.Cwr));
        }

        private static WindowInfo CheckWindow(Prepared series, double start, double end, int cycles)
        {
            WindowInfo info = new WindowInfo();
            if (series.Count == 0)
            {
                info.Reason = "没有有效样本";
                return info;
            }

            int left = LastAtOrBefore(series.T, series.Count, start);
            int right = FirstAtOrAfter(series.T, series.Count, end);
            if (left < 0)
            {
                info.Reason = "窗口起点之前缺少支撑样本";
                return info;
            }
            if (right < 0)
            {
                info.Reason = "窗口终点之后缺少支撑样本";
                return info;
            }
            if (left >= right)
            {
                info.Reason = "窗口内没有可用的完整样本覆盖";
                return info;
            }
            if (series.Seg[left] != series.Seg[right])
            {
                info.Reason = "窗口内存在超过 MaxGap 的缺口、重复时间戳或无效值，时间覆盖不连续";
                return info;
            }

            int firstInside = FirstAtOrAfter(series.T, series.Count, start);
            int lastInside = LastAtOrBefore(series.T, series.Count, end);
            if (firstInside < 0 || lastInside < 0 || lastInside < firstInside)
            {
                info.Reason = "窗口内没有有效样本";
                return info;
            }

            int count = lastInside - firstInside + 1;
            long required = (long)MinimumSamplesPerCycle * (long)cycles;
            if (count < required)
            {
                info.Reason = String.Format(CultureInfo.InvariantCulture,
                    "每周期有效样本不足（窗口内 {0} 点，至少需要 {1} 点，即每周期 {2} 点）",
                    count, required, MinimumSamplesPerCycle);
                return info;
            }

            info.Ok = true;
            info.FirstInside = firstInside;
            info.LastInside = lastInside;
            info.SampleCount = count;
            return info;
        }

        private static bool FitFundamental(Prepared series, double start, double end,
            double period, out double amplitude, out double maxAbs, out string reason)
        {
            amplitude = double.NaN;
            maxAbs = 0;
            reason = null;

            int first = FirstAtOrAfter(series.T, series.Count, start);
            int last = LastAtOrBefore(series.T, series.Count, end);
            if (first < 0 || last < 0 || last < first)
            {
                reason = "窗口内没有有效样本";
                return false;
            }
            int count = last - first + 1;
            if (count < 3)
            {
                reason = "窗口内样本过少";
                return false;
            }

            double omega = 2.0 * Math.PI / period;
            if (!IsFinite(omega) || omega <= 0)
            {
                reason = "周期无效";
                return false;
            }
            double center = start + (end - start) * 0.5;
            if (!IsFinite(center))
            {
                reason = "窗口时间中心无效";
                return false;
            }

            double mean = 0;
            int seen = 0;
            for (int i = first; i <= last; i++)
            {
                double value = series.X[i];
                if (!IsFinite(value))
                {
                    reason = "含非有限测量值";
                    return false;
                }
                seen++;
                mean += (value - mean) / seen;
                maxAbs = Math.Max(maxAbs, Math.Abs(value));
            }

            // Least-squares fundamental plus a constant term at the specified regular
            // period. Time is centred on the window so a large absolute timestamp keeps
            // its precision. The constant term matters: omitting it biases the
            // amplitude whenever the sampled window is not exactly orthogonal.
            double sumC = 0, sumS = 0, sumCC = 0, sumSS = 0, sumCS = 0;
            double sumY = 0, sumCY = 0, sumSY = 0;
            for (int i = first; i <= last; i++)
            {
                double phase = omega * (series.T[i] - center);
                double c = Math.Cos(phase);
                double s = Math.Sin(phase);
                double y = series.X[i] - mean;
                sumC += c;
                sumS += s;
                sumCC += c * c;
                sumSS += s * s;
                sumCS += c * s;
                sumY += y;
                sumCY += c * y;
                sumSY += s * y;
            }

            double[,] augmented = new double[3, 4];
            augmented[0, 0] = count;
            augmented[0, 1] = sumC;
            augmented[0, 2] = sumS;
            augmented[0, 3] = sumY;
            augmented[1, 0] = sumC;
            augmented[1, 1] = sumCC;
            augmented[1, 2] = sumCS;
            augmented[1, 3] = sumCY;
            augmented[2, 0] = sumS;
            augmented[2, 1] = sumCS;
            augmented[2, 2] = sumSS;
            augmented[2, 3] = sumSY;

            double[] solution;
            if (!Solve3(augmented, out solution))
            {
                reason = "基频拟合数值不适定";
                return false;
            }

            double cosine = solution[1];
            double sine = solution[2];
            amplitude = Math.Sqrt(cosine * cosine + sine * sine);
            if (!IsFinite(amplitude))
            {
                reason = "基频幅值溢出";
                return false;
            }
            return true;
        }

        private static bool Solve3(double[,] augmented, out double[] solution)
        {
            solution = new double[3];
            double scale = 0;
            for (int row = 0; row < 3; row++)
                for (int column = 0; column < 3; column++)
                    scale = Math.Max(scale, Math.Abs(augmented[row, column]));
            if (!IsFinite(scale) || scale <= 0) return false;

            for (int column = 0; column < 3; column++)
            {
                int pivot = column;
                double best = Math.Abs(augmented[column, column]);
                for (int row = column + 1; row < 3; row++)
                {
                    double value = Math.Abs(augmented[row, column]);
                    if (value > best)
                    {
                        best = value;
                        pivot = row;
                    }
                }
                if (!IsFinite(best) || best <= 1e-12 * scale) return false;
                if (pivot != column)
                {
                    for (int k = column; k < 4; k++)
                    {
                        double swap = augmented[column, k];
                        augmented[column, k] = augmented[pivot, k];
                        augmented[pivot, k] = swap;
                    }
                }

                double diagonal = augmented[column, column];
                if (!IsFinite(diagonal) || diagonal == 0) return false;
                for (int row = column + 1; row < 3; row++)
                {
                    double factor = augmented[row, column] / diagonal;
                    if (factor == 0) continue;
                    for (int k = column; k < 4; k++)
                        augmented[row, k] -= factor * augmented[column, k];
                }
            }

            for (int row = 2; row >= 0; row--)
            {
                double sum = augmented[row, 3];
                for (int column = row + 1; column < 3; column++)
                    sum -= augmented[row, column] * solution[column];
                double diagonal = augmented[row, row];
                if (!IsFinite(diagonal) || diagonal == 0) return false;
                solution[row] = sum / diagonal;
                if (!IsFinite(solution[row])) return false;
            }
            return true;
        }

        private static bool WindowMeanPower(List<Interval> intervals, double start, double end,
            out double meanPower, out string reason)
        {
            meanPower = double.NaN;
            reason = null;
            double covered = start;
            double energy = 0;
            bool any = false;
            double length = end - start;
            if (!(length > 0) || !IsFinite(length))
            {
                reason = "末段窗口长度无效。";
                return false;
            }
            double tolerance = Math.Max(length * 1e-9, Math.Abs(end) * 1e-15);

            for (int i = 0; i < intervals.Count; i++)
            {
                Interval item = intervals[i];
                if (!item.HasSpeed || !item.HasPower) continue;

                double clippedStart = Math.Max(item.Start, start);
                double clippedEnd = Math.Min(item.End, end);
                if (!(clippedEnd > clippedStart)) continue;
                if (clippedStart > covered + tolerance)
                {
                    reason = "末段窗口内功率不连续（缺口未跨越）。";
                    return false;
                }

                double from = Math.Max(clippedStart, covered);
                double overlap = clippedEnd - from;
                if (overlap > 0)
                {
                    double work = item.Power * overlap;
                    double nextEnergy = energy + work;
                    if (!IsFinite(work) || !IsFinite(nextEnergy))
                    {
                        reason = "功率积分数值溢出。";
                        return false;
                    }
                    energy = nextEnergy;
                    covered = Math.Max(covered, clippedEnd);
                    any = true;
                }
                if (covered >= end - tolerance) break;
            }

            if (!any)
            {
                reason = "末段窗口内没有有效功率。";
                return false;
            }
            if (covered < end - tolerance)
            {
                reason = "末段窗口未被有效功率完整覆盖。";
                return false;
            }

            meanPower = energy / length;
            if (!IsFinite(meanPower))
            {
                reason = "窗口平均功率数值溢出。";
                return false;
            }
            return true;
        }

        private static bool GroupVelocity(double period, double depth, out double groupVelocity, out string reason)
        {
            groupVelocity = double.NaN;
            reason = null;
            double omega = 2.0 * Math.PI / period;
            if (!IsFinite(omega) || omega <= 0)
            {
                reason = "周期无效，无法求解色散关系。";
                return false;
            }

            // Finite-depth dispersion: omega^2 = g k tanh(k d). Solve x tanh(x) = mu
            // for x = k d, then cg = c/2 * (1 + 2x/sinh(2x)).
            double mu = omega * omega * depth / Gravity;
            if (!IsFinite(mu) || mu <= 0)
            {
                reason = "水深或周期无效，无法求解群速度。";
                return false;
            }

            double high = Math.Max(1.0, mu);
            if (mu > 1.0) high = mu * 1.0000001;
            if (!IsFinite(high)) high = mu;
            int guard = 0;
            while (high * Math.Tanh(high) < mu)
            {
                high *= 2.0;
                guard++;
                if (!IsFinite(high) || guard > 200)
                {
                    reason = "有限水深色散关系求解失败。";
                    return false;
                }
            }
            double low = 0;
            double x = mu < 1.0 ? Math.Sqrt(mu) : mu;
            if (!(x > low && x < high)) x = (low + high) * 0.5;

            for (int iteration = 0; iteration < 120; iteration++)
            {
                double tanh = Math.Tanh(x);
                double value = x * tanh - mu;
                if (value > 0) high = x;
                else low = x;

                double derivative = tanh + x * (1.0 - tanh * tanh);
                double next = IsFinite(derivative) && derivative > 0
                    ? x - value / derivative
                    : (low + high) * 0.5;
                if (!(next > low && next < high) || !IsFinite(next))
                    next = (low + high) * 0.5;
                if (Math.Abs(next - x) <= 1e-14 * Math.Max(1.0, x))
                {
                    x = next;
                    break;
                }
                x = next;
            }

            if (!IsFinite(x) || x <= 0)
            {
                reason = "有限水深色散关系求解失败。";
                return false;
            }
            double residual = Math.Abs(x * Math.Tanh(x) - mu);
            if (!(residual <= 1e-9 * Math.Max(1.0, mu)))
            {
                reason = "有限水深色散关系未收敛。";
                return false;
            }

            double celerity = omega * depth / x;
            double factor;
            double twoX = 2.0 * x;
            if (twoX > 40.0) factor = 0;
            else factor = twoX / Math.Sinh(twoX);
            groupVelocity = 0.5 * celerity * (1.0 + factor);
            if (!IsFinite(groupVelocity) || groupVelocity <= 0)
            {
                reason = "群速度计算结果无效。";
                return false;
            }
            return true;
        }

        // ------------------------------------------------------------------
        // Small numeric and collection helpers
        // ------------------------------------------------------------------

        private static bool IsFinite(double value)
        {
            return !Double.IsNaN(value) && !Double.IsInfinity(value);
        }

        private static int LastAtOrBefore(double[] values, int count, double target)
        {
            int low = 0, high = count - 1, answer = -1;
            while (low <= high)
            {
                int middle = low + ((high - low) >> 1);
                if (values[middle] <= target)
                {
                    answer = middle;
                    low = middle + 1;
                }
                else high = middle - 1;
            }
            return answer;
        }

        private static int FirstAtOrAfter(double[] values, int count, double target)
        {
            int low = 0, high = count - 1, answer = -1;
            while (low <= high)
            {
                int middle = low + ((high - low) >> 1);
                if (values[middle] >= target)
                {
                    answer = middle;
                    high = middle - 1;
                }
                else low = middle + 1;
            }
            return answer;
        }

        private static string JoinNotes(List<string> notes)
        {
            StringBuilder text = new StringBuilder();
            for (int i = 0; i < notes.Count; i++)
            {
                string note = notes[i];
                if (String.IsNullOrEmpty(note)) continue;
                if (text.Length > 0) text.Append(' ');
                text.Append(note);
            }
            if (text.Length == 0) text.Append("未产生可用结果。");
            return text.ToString();
        }
    }
}
