using System;
using System.IO;
using System.IO.Ports;
using System.Globalization;
using System.Text;
using System.Linq;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace WecStudio
{
    internal sealed class RtuChannel
    {
        public string Name, Format, Order;
        public int Unit, Function, Address;
        public double Gain, Offset;
        public int Words
        {
            get
            {
                return Format.EndsWith("16") ? 1 : 2;
            }
        }
    }

    internal static class RtuReader
    {
        internal static ushort Crc(byte[] b, int n)
        {
            ushort v = 65535;
            for (int i = 0; i < n; i++)
            {
                v ^= b[i];
                for (int j = 0; j < 8; j++)
                    v = (ushort)((v & 1) == 0 ? v >> 1 : (v >> 1) ^ 0xA001);
            }

            return v;
        }

        internal static byte[] Query(RtuChannel c)
        {
            if ((c.Function != 3 && c.Function != 4) || c.Unit < 1 || c.Unit > 247 || c.Address < 0 || c.Address + c.Words > 65536)
                throw new ArgumentException("从站、功能码或读取范围无效。");
            byte[] f =
            {
                (byte)c.Unit,
                (byte)c.Function,
                (byte)(c.Address >> 8),
                (byte)c.Address,
                0,
                (byte)c.Words,
                0,
                0
            };
            ushort crc = Crc(f, 6);
            f[6] = (byte)crc;
            f[7] = (byte)(crc >> 8);
            return f;
        }

        internal static double Decode(RtuChannel c, byte[] f)
        {
            if (f.Length < 5 || Crc(f, f.Length - 2) != (f[f.Length - 2] | (f[f.Length - 1] << 8)))
                throw new InvalidDataException("响应 CRC 错误。");
            if (f[0] != c.Unit)
                throw new InvalidDataException("响应地址错误。");
            if (f[1] == (c.Function | 128) && f.Length == 5)
                throw new InvalidDataException("Modbus 异常码 0x" + f[2].ToString("X2"));
            if (f[1] != c.Function || f[2] != 2 * c.Words || f.Length != 5 + 2 * c.Words)
                throw new InvalidDataException("响应功能码或长度不匹配。");
            // A through D denote bytes from most to least significant; Order gives the wire sequence.
            byte[] b = new byte[c.Words * 2];
            for (int i = 0; i < b.Length; i++)
                b[c.Order[i] - 'A'] = f[i + 3];
            if (BitConverter.IsLittleEndian)
                Array.Reverse(b);
            double raw;
            switch (c.Format)
            {
                case "Int16":
                    raw = BitConverter.ToInt16(b, 0);
                    break;
                case "UInt16":
                    raw = BitConverter.ToUInt16(b, 0);
                    break;
                case "Int32":
                    raw = BitConverter.ToInt32(b, 0);
                    break;
                case "UInt32":
                    raw = BitConverter.ToUInt32(b, 0);
                    break;
                case "Float32":
                    raw = BitConverter.ToSingle(b, 0);
                    break;
                default:
                    throw new InvalidDataException("未知数据类型。");
            }

            double value = raw * c.Gain + c.Offset;
            if (Double.IsNaN(value) || Double.IsInfinity(value))
                throw new InvalidDataException("解码值无效，请核对字节序和寄存器。");
            return value;
        }

        internal static double Read(SerialPort port, RtuChannel c, int timeout, CancellationToken token)
        {
            byte[] query = Query(c);
            port.Write(query, 0, query.Length);
            Stopwatch timer = Stopwatch.StartNew();
            byte[] f = new byte[3];
            int n = 0;
            while (n < f.Length)
            {
                token.ThrowIfCancellationRequested();
                int left = timeout - (int)timer.ElapsedMilliseconds;
                if (left <= 0)
                    throw new TimeoutException("等待完整响应超时。");
                port.ReadTimeout = Math.Min(150, left);
                try
                {
                    n += port.Read(f, n, f.Length - n);
                }
                catch (TimeoutException)
                {
                    continue;
                }

                if (n == 3 && f.Length == 3)
                {
                    if (f[0] != c.Unit || (f[1] != c.Function && f[1] != (c.Function | 128)))
                        throw new InvalidDataException("响应地址或功能码不符，请检查回显、接线和地址冲突。");
                    bool exception = (f[1] & 128) != 0;
                    if (!exception && f[2] != 2 * c.Words)
                        throw new InvalidDataException("返回寄存器数不符。");
                    Array.Resize(ref f, exception ? 5 : 5 + f[2]);
                }
            }

            return Decode(c, f);
        }

        // One explicit read-only probe for the configuration dialog. It opens the port
        // only when the user asks for it and never writes to the device.
        internal static double TestRead(CaptureOptions bus, RtuChannel channel, CancellationToken token)
        {
            if (bus == null) throw new ArgumentNullException("bus");
            if (channel == null) throw new ArgumentNullException("channel");
            token.ThrowIfCancellationRequested();
            int timeout = Math.Min(bus.Timeout, 2000);
            using (var port = new SerialPort(bus.Port, bus.Baud, bus.Parity, 8, bus.Stop))
            {
                port.Handshake = Handshake.None;
                port.ReadTimeout = 150;
                port.WriteTimeout = timeout;
                port.Open();
                port.DiscardInBuffer();
                return Read(port, channel, timeout, token);
            }
        }
    }

    internal sealed class CaptureOptions
    {
        public string Port;
        public int Baud, Timeout, Period;
        public Parity Parity;
        public StopBits Stop;
        public RtuChannel[] Channels;
    }

    internal struct TracePoint
    {
        internal readonly double T, V;
        internal TracePoint(double time, double value)
        {
            T = time;
            V = value;
        }
    }

    internal sealed class LiveTrace : Panel
    {
        private TracePoint[] points = new TracePoint[0];
        private double requestedInterval = 0.1;
        public LiveTrace()
        {
            DoubleBuffered = true;
            BackColor = Color.FromArgb(245, 249, 251);
            ResizeRedraw = true;
        }

        internal void SetPoints(TracePoint[] sample, double periodSeconds)
        {
            points = sample;
            requestedInterval = periodSeconds;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            var inv = CultureInfo.InvariantCulture;
            const float left = 73, top = 10;
            float right = ClientSize.Width - 12, bottom = ClientSize.Height - 24;
            if (right <= left || bottom <= top)
                return;
            using (var axis = new Pen(Color.FromArgb(190, 205, 213)))
            {
                g.DrawLine(axis, left, top, left, bottom);
                g.DrawLine(axis, left, bottom, right, bottom);
            }

            if (points.Length == 0)
            {
                g.DrawString("等待有效回复", Font, Brushes.SlateGray, left + 10, top + 8);
                return;
            }

            double min = points.Min(p => p.V), max = points.Max(p => p.V);
            double first = points[0].T, last = points[points.Length - 1].T;
            string topLabel = max.ToString("G5", inv), lowLabel = min.ToString("G5", inv);
            g.DrawString(topLabel, Font, Brushes.SlateGray, 1, 0);
            if (min != max)
                g.DrawString(lowLabel, Font, Brushes.SlateGray, 1, bottom - Font.Height);
            string start = first.ToString("0.000", inv) + " s", end = last.ToString("0.000", inv) + " s";
            g.DrawString(start, Font, Brushes.SlateGray, left, bottom + 1);
            if (last > first)
                g.DrawString(end, Font, Brushes.SlateGray, right - g.MeasureString(end, Font).Width, bottom + 1);
            double[] intervals = points.Skip(1).Select((p, i) => p.T - points[i].T).Where(v => v > 0).OrderBy(v => v).ToArray();
            double typical = intervals.Length > 1 ? intervals[(intervals.Length - 1) / 2] : requestedInterval;
            // Break the trace across long response gaps. The CSV stores the actual times.
            double gapLimit = 3 * Math.Max(requestedInterval, typical);
            double mag = Math.Max(Math.Abs(min), Math.Abs(max));
            if (mag == 0)
                mag = 1;
            double ymin = min / mag, ymax = max / mag;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using (var pen = new Pen(Color.FromArgb(19, 105, 139), 1.8f))
            using (var dot = new SolidBrush(pen.Color))
            {
                PointF previous = PointF.Empty;
                for (int i = 0; i < points.Length; i++)
                {
                    var p = points[i];
                    float x = last == first ? left : (float)(left + (p.T - first) / (last - first) * (right - left));
                    float y = ymin == ymax ? (top + bottom) / 2 : (float)(bottom - (p.V / mag - ymin) / (ymax - ymin) * (bottom - top));
                    if (i > 0 && p.T - points[i - 1].T <= gapLimit)
                        g.DrawLine(pen, previous, new PointF(x, y));
                    else
                        g.FillEllipse(dot, x - 2, y - 2, 4, 4);
                    previous = new PointF(x, y);
                }
            }
        }
    }

    public sealed class CaptureDialog : Form
    {
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        private readonly ComboBox ports = new ComboBox(), baud = new ComboBox(), parity = new ComboBox(), stopBits = new ComboBox();
        private readonly ComboBox portsB = new ComboBox(), baudB = new ComboBox(), parityB = new ComboBox(), stopBitsB = new ComboBox();
        private readonly ComboBox portsC = new ComboBox(), baudC = new ComboBox(), parityC = new ComboBox(), stopBitsC = new ComboBox();
        private readonly NumericUpDown waitB = new NumericUpDown(), periodB = new NumericUpDown();
        private readonly NumericUpDown waitC = new NumericUpDown(), periodC = new NumericUpDown();
        private readonly CheckBox dual = new CheckBox(), third = new CheckBox();
        private readonly FlowLayoutPanel firstPort = new FlowLayoutPanel(), secondPort = new FlowLayoutPanel(), thirdPort = new FlowLayoutPanel();
        private readonly NumericUpDown waitMs = new NumericUpDown(), period = new NumericUpDown();
        private readonly DataGridView grid = new DataGridView();
        private readonly Label status = new Label();
        private readonly Button start = new Button(), stop = new Button(), finish = new Button(), cancelSetup = new Button();
        private readonly FlowLayoutPanel settings = new FlowLayoutPanel(), channelButtons = new FlowLayoutPanel();
        private readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        private readonly object readingLock = new object ();
        private CancellationTokenSource cancel;
        private readonly LiveTrace trace = new LiveTrace();
        private readonly ComboBox preview = new ComboBox();
        private Queue<TracePoint>[] history;
        private double[] previewIntervals;
        private int[] viewRows;
        private string[] portStatus;
        private long sampleCount;
        private double[] latest;
        private bool closeWhenStopped;
        private readonly bool setupOnly;
        private bool loadingOptions;
        private CaptureOptions[] configuredBuses;
        public SampleSet Result { get; private set; }
        internal CaptureOptions[] ConfiguredBuses { get { return configuredBuses; } }

        public CaptureDialog() : this(false)
        {
        }

        internal CaptureDialog(bool setupOnly)
        {
            this.setupOnly = setupOnly;
            Text = setupOnly ? "WEC Sensor Studio · Modbus RTU 只读采集配置" : "WEC Sensor Studio · Modbus RTU 只读采集";
            Font = new Font("Microsoft YaHei UI", 9F);
            StartPosition = FormStartPosition.CenterParent;
            Size = setupOnly ? new Size(980, 600) : new Size(1020, 690);
            MinimumSize = setupOnly ? new Size(840, 520) : new Size(850, 650);
            AutoScaleMode = AutoScaleMode.Dpi;
            var layout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                Padding = new Padding(15),
                ColumnCount = 1,
                RowCount = 8
            };
            foreach (var size in new[]
            {
                SizeType.AutoSize,
                SizeType.AutoSize,
                SizeType.AutoSize,
                SizeType.Percent,
                SizeType.AutoSize,
                SizeType.Absolute,
                SizeType.Absolute,
                SizeType.AutoSize
            }

            )
                layout.RowStyles.Add(new RowStyle(size, size == SizeType.Percent ? 100 : 50));
            layout.RowStyles[5].Height = setupOnly ? 0 : 140;
            Controls.Add(layout);
            layout.Controls.Add(new Label
            {
                AutoSize = true,
                MaximumSize = new Size(setupOnly ? 920 : 900, 0),
                Margin = new Padding(3, 3, 3, 12),
                Text = setupOnly
                    ? "通用 Modbus RTU 只读配置（8 数据位，仅功能码 03/04）。本窗口只保存端口与通道参数，不打开串口、不写入设备。请按各变送器说明书填写站号、PDU 地址、类型、字节序和换算；软件不猜测寄存器映射。端口 A、B、C 相互独立，允许不同参数或相同站号。示例名称“扭矩”“角度”仅为占位，请按实际接线和说明书修改。"
                    : "通用 Modbus RTU（8 数据位）。两个独立 USB 转换器可使用不同参数和相同站号。各端口独立轮询，共用电脑时钟按有效回复记点。"
            }, 0, 0);
            settings.AutoSize = true;
            settings.Dock = DockStyle.Fill;
            layout.Controls.Add(settings, 0, 1);
            settings.FlowDirection = FlowDirection.TopDown;
            settings.WrapContents = false;
            dual.AutoSize = true;
            dual.Text = setupOnly ? "启用端口 B（可选）" : "启用第二个 USB 转串口（端口 B）";
            dual.Checked = true;
            settings.Controls.Add(dual);
            if (setupOnly)
            {
                third.AutoSize = true;
                third.Text = "启用端口 C（可选，兼容波高仪）";
                third.Checked = false;
                settings.Controls.Add(third);
            }
            ConfigurePortRow(firstPort, "A", ports, baud, parity, stopBits, waitMs, period);
            ConfigurePortRow(secondPort, "B", portsB, baudB, parityB, stopBitsB, waitB, periodB);
            if (setupOnly)
            {
                ConfigurePortRow(thirdPort, "C", portsC, baudC, parityC, stopBitsC, waitC, periodC);
                thirdPort.Visible = false;
            }
            dual.CheckedChanged += delegate
            {
                secondPort.Visible = dual.Checked;
                grid.Columns["bus"].ReadOnly = !dual.Checked;
                if (setupOnly)
                {
                    third.Enabled = dual.Checked;
                    if (!dual.Checked && third.Checked)
                        third.Checked = false;
                }
                if (loadingOptions)
                    return;
                if (!dual.Checked)
                    foreach (DataGridViewRow row in grid.Rows)
                        if (Cell(row, "bus") != "A")
                            row.Cells["bus"].Value = "A";
            };
            if (setupOnly)
            {
                third.CheckedChanged += delegate
                {
                    thirdPort.Visible = dual.Checked && third.Checked;
                    if (loadingOptions)
                        return;
                    if (third.Checked && !dual.Checked)
                    {
                        third.Checked = false;
                        return;
                    }
                    if (third.Checked && !HasBusRow("C"))
                        grid.Rows.Add("波面高程", "C", "", null, "", null, null, "1", "0");
                    if (!third.Checked)
                        foreach (DataGridViewRow row in grid.Rows)
                            if (Cell(row, "bus") == "C")
                                row.Cells["bus"].Value = "A";
                };
            }
            channelButtons.AutoSize = true;
            channelButtons.Dock = DockStyle.Fill;
            layout.Controls.Add(channelButtons, 0, 2);
            var add = new Button
            {
                Text = "添加通道",
                AutoSize = true
            };
            var remove = new Button
            {
                Text = "移除选中行",
                AutoSize = true
            };
            add.Click += delegate
            {
                AddRow();
            };
            remove.Click += delegate
            {
                if (grid.CurrentRow != null)
                    grid.Rows.RemoveAt(grid.CurrentRow.Index);
            };
            var loadConfig = new Button
            {
                Text = "载入采集参数",
                AutoSize = true
            };
            loadConfig.Click += delegate
            {
                LoadSettings();
            };
            channelButtons.Controls.Add(loadConfig);
            channelButtons.Controls.Add(add);
            channelButtons.Controls.Add(remove);
            if (setupOnly)
            {
                var test = new Button
                {
                    Text = "测试选中行（只读）…",
                    AutoSize = true
                };
                test.Click += delegate
                {
                    TestConnection();
                };
                channelButtons.Controls.Add(test);
            }
            channelButtons.Controls.Add(new Label
            {
                AutoSize = true,
                Margin = new Padding(9, 9, 0, 0),
                Text = setupOnly
                    ? "测量值 = 寄存器值 × 系数 + 偏移；单位可写在名称中。不猜测寄存器。"
                    : "测量值 = 寄存器值 × 系数 + 偏移；单位可写在通道名中"
            });
            SetupGrid();
            layout.Controls.Add(grid, 0, 3);
            status.Dock = DockStyle.Fill;
            status.TextAlign = ContentAlignment.MiddleLeft;
            status.Text = setupOnly
                ? "就绪。填写端口与只读寄存器后按“确定”；本窗口不会打开串口。"
                : "就绪。填写寄存器表后选择新文件开始。";
            if (!setupOnly)
            {
                var traceBar = new FlowLayoutPanel
                {
                    Dock = DockStyle.Fill,
                    AutoSize = true,
                    WrapContents = false
                };
                traceBar.Controls.Add(new Label { AutoSize = true, Text = "实时曲线", Margin = new Padding(3, 8, 6, 0) });
                preview.DropDownStyle = ComboBoxStyle.DropDownList;
                preview.Width = 190;
                traceBar.Controls.Add(preview);
                traceBar.Controls.Add(new Label { AutoSize = true, Text = "最近 600 个有效读数 · 横轴为实际收帧时间 (s)", Margin = new Padding(9, 8, 0, 0) });
                preview.SelectedIndexChanged += delegate
                {
                    RefreshPreview();
                };
                trace.Dock = DockStyle.Fill;
                layout.Controls.Add(traceBar, 0, 4);
                layout.Controls.Add(trace, 0, 5);
            }
            layout.Controls.Add(status, 0, 6);
            var buttons = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true
            };
            layout.Controls.Add(buttons, 0, 7);
            start.Text = "选择 CSV 并开始";
            stop.Text = "停止采集";
            finish.Text = setupOnly ? "确定" : "关闭";
            cancelSetup.Text = "取消";
            foreach (var btn in new[]
            {
                start,
                stop,
                finish,
                cancelSetup
            }

            )
            {
                btn.AutoSize = true;
                buttons.Controls.Add(btn);
            }

            start.Visible = stop.Visible = !setupOnly;
            cancelSetup.Visible = setupOnly;
            stop.Enabled = false;
            start.Click += delegate
            {
                StartCapture();
            };
            stop.Click += delegate
            {
                StopCapture();
            };
            finish.Click += delegate
            {
                if (setupOnly)
                {
                    if (!AcceptSetup())
                        return;
                    DialogResult = DialogResult.OK;
                    Close();
                    return;
                }
                DialogResult = Result != null ? DialogResult.OK : DialogResult.Cancel;
                Close();
            };
            cancelSetup.Click += delegate
            {
                DialogResult = DialogResult.Cancel;
                Close();
            };
            if (setupOnly)
                CancelButton = cancelSetup;
            timer.Interval = 200;
            timer.Tick += delegate
            {
                if (cancel != null && !cancel.IsCancellationRequested)
                    Display();
            };
            FormClosing += delegate (object sender, FormClosingEventArgs e)
            {
                if (cancel != null)
                {
                    e.Cancel = true;
                    closeWhenStopped = true;
                    StopCapture();
                }
            };
            FormClosed += delegate
            {
                timer.Dispose();
            };
        }

        private static void Combo(ComboBox box, string[] items, string selected, bool editable)
        {
            box.Width = 88;
            box.DropDownStyle = editable ? ComboBoxStyle.DropDown : ComboBoxStyle.DropDownList;
            box.Items.AddRange(items);
            box.SelectedItem = selected;
        }

        private static void NumberBox(NumericUpDown box, int min, int max, int value)
        {
            box.Width = 95;
            box.Minimum = min;
            box.Maximum = max;
            box.Value = value;
        }

        private void ConfigurePortRow(FlowLayoutPanel row, string slot, ComboBox port, ComboBox speed,
            ComboBox parityBox, ComboBox stopBox, NumericUpDown timeoutBox, NumericUpDown periodBox)
        {
            row.AutoSize = true;
            row.WrapContents = false;
            row.Margin = Padding.Empty;
            settings.Controls.Add(row);
            port.Width = 90;
            port.DropDown += delegate { RefreshPorts(port); };
            RefreshPorts(port);
            AddField(row, "端口 " + slot, port);
            Combo(speed, new[] { "4800", "9600", "19200", "38400", "57600", "115200" }, "9600", true);
            Combo(parityBox, new[] { "None", "Even", "Odd" }, "None", false);
            Combo(stopBox, new[] { "One", "Two" }, "One", false);
            NumberBox(timeoutBox, 50, 30000, 1000);
            NumberBox(periodBox, 5, 60000, 100);
            AddField(row, "波特率", speed);
            AddField(row, "校验", parityBox);
            AddField(row, "停止位", stopBox);
            AddField(row, "超时 ms", timeoutBox);
            AddField(row, "目标扫描周期 ms", periodBox);
        }

        private static void AddField(Control row, string caption, Control box)
        {
            var pair = new FlowLayoutPanel
            {
                AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false,
                Margin = new Padding(2, 0, 7, 0)
            };
            pair.Controls.Add(new Label { AutoSize = true, Text = caption });
            pair.Controls.Add(box);
            row.Controls.Add(pair);
        }

        private static void RefreshPorts(ComboBox picker)
        {
            string selected = picker.Text;
            try
            {
                picker.Items.Clear();
                picker.Items.AddRange(SerialPort.GetPortNames().OrderBy(s => s).ToArray());
            }
            catch (IOException) { /* Manual COM entry is available. */ }
            catch (UnauthorizedAccessException) { }
            picker.Text = selected;
        }

        private void SetupGrid()
        {
            grid.Dock = DockStyle.Fill;
            grid.AllowUserToAddRows = false;
            grid.AllowUserToDeleteRows = false;
            grid.RowHeadersVisible = false;
            grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            grid.BackgroundColor = Color.White;
            grid.Columns.Add("name", "名称 / 单位");
            if (setupOnly)
                Choice("bus", "端口", "A", "B", "C");
            else
                Choice("bus", "端口", "A", "B");
            grid.Columns["bus"].FillWeight = 56;
            grid.Columns.Add("unit", "从站 ID");
            Choice("fc", "功能码", "03", "04");
            grid.Columns.Add("address", "PDU 地址");
            Choice("format", "类型", "Int16", "UInt16", "Int32", "UInt32", "Float32");
            Choice("order", "字节序", "AB", "BA", "ABCD", "CDAB", "BADC", "DCBA");
            grid.Columns.Add("gain", "系数");
            grid.Columns.Add("offset", "偏移");
            if (!setupOnly)
            {
                grid.Columns.Add("latest", "最近读数");
                grid.Columns["latest"].ReadOnly = true;
                grid.Columns["latest"].DefaultCellStyle.BackColor = Color.AliceBlue;
            }
            grid.Columns["name"].FillWeight = 150;
            foreach (string key in new[]
            {
                "unit",
                "fc",
                "gain",
                "offset"
            }

            )
                grid.Columns[key].FillWeight = 70;
            foreach (DataGridViewColumn col in grid.Columns)
                col.SortMode = DataGridViewColumnSortMode.NotSortable;
            if (setupOnly)
            {
                // Example names only: real sensor roles, units and register maps must be
                // confirmed from the transmitter documentation and actual wiring.
                grid.Rows.Add("扭矩", "A", "", null, "", null, null, "1", "0");
                grid.Rows.Add("角度", "B", "", null, "", null, null, "1", "0");
            }
            else
            {
                AddRow();
                AddRow();
            }
        }

        private void Choice(string key, string title, params string[] opts)
        {
            var col = new DataGridViewComboBoxColumn
            {
                Name = key,
                HeaderText = title,
                FlatStyle = FlatStyle.Flat
            };
            col.Items.AddRange(opts);
            grid.Columns.Add(col);
        }

        private void AddRow()
        {
            string bus = "A";
            if (setupOnly && grid.CurrentRow != null)
                bus = Cell(grid.CurrentRow, "bus");
            else if (!setupOnly && dual.Checked && grid.Rows.Count == 1)
                bus = "B";
            if (bus != "A" && bus != "B" && bus != "C")
                bus = "A";
            if (!setupOnly && bus == "C")
                bus = "A";
            grid.Rows.Add("传感器 " + (grid.Rows.Count + 1), bus, "", null, "", null, null, "1", "0");
        }

        private bool HasBusRow(string bus)
        {
            foreach (DataGridViewRow row in grid.Rows)
                if (Cell(row, "bus") == bus)
                    return true;
            return false;
        }

        private static string Cell(DataGridViewRow row, string id)
        {
            return Convert.ToString(row.Cells[id].Value, Inv).Trim();
        }

        private static int Whole(string text, int min, int max, string name)
        {
            bool hex = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
            int value;
            if (!Int32.TryParse(hex ? text.Substring(2) : text, hex ? NumberStyles.AllowHexSpecifier : NumberStyles.Integer, Inv, out value) || value < min || value > max)
                throw new FormatException(name + "须为 " + min + " 至 " + max + " 的整数。");
            return value;
        }

        private static double Number(string text, string name)
        {
            double v;
            if (!Double.TryParse(text, NumberStyles.Float, Inv, out v) || Double.IsNaN(v) || Double.IsInfinity(v))
                throw new FormatException(name + "须为有限数值。");
            return v;
        }

        private static CaptureOptions PortOptions(string slot, ComboBox portBox, ComboBox speedBox, ComboBox parityBox,
            ComboBox stopBox, NumericUpDown timeoutBox, NumericUpDown periodBox)
        {
            string port = portBox.Text.Trim().ToUpperInvariant();
            if (!System.Text.RegularExpressions.Regex.IsMatch(port, @"^COM[1-9][0-9]*$"))
                throw new FormatException("端口 " + slot + " 需要 Windows 串口名，例如 COM3。");
            return new CaptureOptions
            {
                Port = port, Baud = Whole(speedBox.Text, 50, 4000000, "波特率"),
                Parity = (Parity)Enum.Parse(typeof(Parity), parityBox.Text),
                Stop = (StopBits)Enum.Parse(typeof(StopBits), stopBox.Text),
                Timeout = (int)timeoutBox.Value, Period = (int)periodBox.Value
            };
        }

        private static RtuChannel ParseRow(DataGridViewRow row, int busCount, out int busIndex, HashSet<string> names)
        {
            var c = new RtuChannel
            {
                Name = Cell(row, "name"),
                Format = Cell(row, "format"),
                Order = Cell(row, "order")
            };
            if (c.Name.Length == 0 || c.Name.Contains("\n") || c.Name.Contains("\r") || !names.Add(c.Name))
                throw new FormatException("通道名不能为空、换行或重复。");
            c.Unit = Whole(Cell(row, "unit"), 1, 247, "站号");
            c.Function = Whole(Cell(row, "fc"), 3, 4, "功能码");
            if (c.Format.Length == 0)
                throw new FormatException("请选择数据类型。");
            if (c.Format != "Int16" && c.Format != "UInt16" && c.Format != "Int32" &&
                c.Format != "UInt32" && c.Format != "Float32")
                throw new FormatException("数据类型无效。");
            string[] orders = c.Words == 1
                ? new[] { "AB", "BA" }
                : new[] { "ABCD", "BADC", "CDAB", "DCBA" };
            if (Array.IndexOf(orders, c.Order) < 0)
                throw new FormatException("16 位请选择 AB 或 BA，32 位请选择四字节字序。");
            c.Address = Whole(Cell(row, "address"), 0, 65536 - c.Words, "PDU 地址");
            c.Gain = Number(Cell(row, "gain"), "系数");
            c.Offset = Number(Cell(row, "offset"), "偏移");
            string busText = Cell(row, "bus");
            if (busText == "A")
                busIndex = 0;
            else if (busText == "B")
                busIndex = 1;
            else if (busText == "C")
                busIndex = 2;
            else
                throw new FormatException("请选择端口 A、B 或 C。");
            if (busIndex >= busCount)
                throw new FormatException("当前未启用端口 " + busText + "，请先勾选对应端口。");
            return c;
        }

        private CaptureOptions[] ReadOptions()
        {
            grid.EndEdit();
            if (setupOnly && third.Checked && !dual.Checked)
                throw new FormatException("启用端口 C 前需要先启用端口 B。");
            var buses = new List<CaptureOptions>();
            buses.Add(PortOptions("A", ports, baud, parity, stopBits, waitMs, period));
            if (dual.Checked)
                buses.Add(PortOptions("B", portsB, baudB, parityB, stopBitsB, waitB, periodB));
            if (setupOnly && third.Checked)
                buses.Add(PortOptions("C", portsC, baudC, parityC, stopBitsC, waitC, periodC));
            var usedPorts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (CaptureOptions bus in buses)
                if (!usedPorts.Add(bus.Port))
                    throw new FormatException("端口 A、B、C 需要不同的 COM 号。共用一个转换器时请关闭多余端口。");

            var channels = buses.Select(bus => new List<RtuChannel>()).ToArray();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (DataGridViewRow row in grid.Rows)
            {
                try
                {
                    int busIndex;
                    RtuChannel channel = ParseRow(row, buses.Count, out busIndex, names);
                    channels[busIndex].Add(channel);
                }
                catch (FormatException ex)
                {
                    throw new FormatException("第 " + (row.Index + 1) + " 行：" + ex.Message);
                }
            }

            for (int i = 0; i < buses.Count; i++)
            {
                if (channels[i].Count == 0)
                    throw new FormatException("端口 " + (char)('A' + i) + " 至少需要一行通道。");
                buses[i].Channels = channels[i].ToArray();
            }
            return buses.ToArray();
        }

        internal static CaptureOptions ReadSavedSettings(string path)
        {
            string[] lines = File.ReadAllLines(path, new UTF8Encoding(false, true));
            if (lines.Length < 5 || !lines[0].StartsWith("Modbus RTU / ", StringComparison.Ordinal) || lines[3] != "name,unit_id,function,pdu_address,type,wire_order,gain,offset")
                throw new InvalidDataException("请使用本软件采集时生成的 .settings.txt 参数文件。");
            var match = System.Text.RegularExpressions.Regex.Match(lines[1], @"^(COM[1-9]\d*) baud=(\d+) data=8 parity=(None|Odd|Even) stop=(One|Two) timeout_ms=(\d+) target_scan_ms=(\d+)$");
            if (!match.Success)
                throw new InvalidDataException("串口参数格式无效。");
            var options = new CaptureOptions
            {
                Port = match.Groups[1].Value,
                Baud = Whole(match.Groups[2].Value, 50, 4000000, "波特率"),
                Parity = (Parity)Enum.Parse(typeof(Parity), match.Groups[3].Value),
                Stop = (StopBits)Enum.Parse(typeof(StopBits), match.Groups[4].Value),
                Timeout = Whole(match.Groups[5].Value, 50, 30000, "超时"),
                Period = Whole(match.Groups[6].Value, 5, 60000, "周期")
            };
            var list = new List<RtuChannel>();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int row = 4; row < lines.Length; row++)
            {
                var m = System.Text.RegularExpressions.Regex.Match(lines[row], @"^""((?:[^""]|"""")*)"",(\d+),(03|04),(\d+),(Int16|UInt16|Int32|UInt32|Float32),(AB|BA|ABCD|BADC|CDAB|DCBA),([^,]+),([^,]+)$");
                if (!m.Success)
                    throw new InvalidDataException("第 " + (row + 1) + " 行参数无效。");
                var c = new RtuChannel
                {
                    Name = m.Groups[1].Value.Replace("\"\"", "\""),
                    Unit = Whole(m.Groups[2].Value, 1, 247, "站号"),
                    Function = Whole(m.Groups[3].Value, 3, 4, "功能码"),
                    Format = m.Groups[5].Value,
                    Order = m.Groups[6].Value,
                    Gain = Number(m.Groups[7].Value, "系数"),
                    Offset = Number(m.Groups[8].Value, "偏移")
                };
                c.Address = Whole(m.Groups[4].Value, 0, 65536 - c.Words, "PDU 地址");
                if (String.IsNullOrWhiteSpace(c.Name) || !names.Add(c.Name) || c.Order.Length != c.Words * 2)
                    throw new InvalidDataException("通道名称或字节序无效。");
                list.Add(c);
            }

            options.Channels = list.ToArray();
            return options;
        }

        private void LoadSettings()
        {
            using (var pick = new OpenFileDialog
            {
                Filter = "采集参数|*.settings.txt|文本文件|*.txt",
                Title = "载入上次采集参数"
            }

            )
            {
                if (pick.ShowDialog(this) != DialogResult.OK)
                    return;
                try
                {
                    var buses = DualPortProfile.Load(pick.FileName);
                    if (!setupOnly && buses.Length > 2)
                    {
                        MessageBox.Show(this, "该参数包含三个端口。请在支持端口 C 的采集配置窗口中使用。", "参数载入",
                            MessageBoxButtons.OK, MessageBoxIcon.Information);
                        return;
                    }
                    loadingOptions = true;
                    try
                    {
                        grid.Rows.Clear();
                        dual.Checked = buses.Length >= 2;
                        if (setupOnly)
                            third.Checked = buses.Length >= 3;
                        for (int i = 0; i < buses.Length; i++)
                        {
                            var o = buses[i];
                            ComboBox speed = i == 0 ? baud : (i == 1 ? baudB : baudC);
                            ComboBox parityBox = i == 0 ? parity : (i == 1 ? parityB : parityC);
                            ComboBox stopBox = i == 0 ? stopBits : (i == 1 ? stopBitsB : stopBitsC);
                            NumericUpDown timeoutBox = i == 0 ? waitMs : (i == 1 ? waitB : waitC);
                            NumericUpDown periodBox = i == 0 ? period : (i == 1 ? periodB : periodC);
                            string slot = ((char)('A' + i)).ToString();
                            speed.Text = o.Baud.ToString(Inv);
                            parityBox.SelectedItem = o.Parity.ToString();
                            stopBox.SelectedItem = o.Stop.ToString();
                            timeoutBox.Value = o.Timeout;
                            periodBox.Value = o.Period;
                            foreach (var c in o.Channels)
                                grid.Rows.Add(c.Name, slot, c.Unit.ToString(Inv), c.Function.ToString("00"),
                                    c.Address.ToString(Inv), c.Format, c.Order, c.Gain.ToString("R", Inv), c.Offset.ToString("R", Inv));
                        }
                    }
                    finally
                    {
                        loadingOptions = false;
                    }
                    status.Text = "已载入通道参数。原记录使用 " + String.Join(" / ", buses.Select(o => o.Port))
                        + (setupOnly ? "。请核对本机 COM 号与只读寄存器后按“确定”。" : "。请核对本机 A、B 的 COM 号后开始。");
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, ex.Message, "参数载入失败", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            }
        }

        private void StartCapture()
        {
            if (setupOnly)
                return;
            CaptureOptions[] options;
            try
            {
                options = ReadOptions();
            }
            catch (FormatException ex)
            {
                MessageBox.Show(this, ex.Message, "检查参数");
                return;
            }

            string path;
            using (var save = new SaveFileDialog
            {
                Filter = "测量记录|*.csv",
                DefaultExt = "csv",
                AddExtension = true,
                FileName = "WEC_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"),
                Title = "选择新文件保存测量值"
            }

            )
            {
                if (save.ShowDialog(this) != DialogResult.OK)
                    return;
                path = save.FileName;
                if (File.Exists(path) || File.Exists(path + ".settings.txt"))
                {
                    MessageBox.Show(this, "试次文件已存在，请使用新的文件名。");
                    return;
                }
            }

            cancel = new CancellationTokenSource();
            var token = cancel.Token;
            Result = null;
            sampleCount = 0;
            var ordered = options.SelectMany(bus => bus.Channels).ToArray();
            var uiRows = grid.Rows.Cast<DataGridViewRow>().ToDictionary(row => Cell(row, "name"), row => row.Index);
            viewRows = ordered.Select(c => uiRows[c.Name]).ToArray();
            latest = Enumerable.Repeat(Double.NaN, ordered.Length).ToArray();
            portStatus = options.Select(o => o.Port + " 准备").ToArray();
            history = ordered.Select(c => new Queue<TracePoint>(600)).ToArray();
            previewIntervals = options.SelectMany(bus => bus.Channels.Select(c => bus.Period / 1000.0)).ToArray();
            preview.Items.Clear();
            preview.Items.AddRange(options.SelectMany(o => o.Channels.Select(c => o.Port + " · " + c.Name)).ToArray());
            preview.SelectedIndex = 0;
            closeWhenStopped = false;
            foreach (DataGridViewRow row in grid.Rows)
                row.Cells["latest"].Value = "";
            Running(true);
            timer.Start();
            Task.Factory.StartNew(delegate
            {
                Acquire(options, path, token);
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }

        private static string Csv(string s)
        {
            return "\"" + s.Replace("\"", "\"\"") + "\"";
        }

        private bool AcceptSetup()
        {
            try
            {
                grid.EndEdit();
                CaptureOptions[] buses = ReadOptions();
                DualPortProfile.Validate(buses);
                configuredBuses = buses;
                status.Text = "配置有效：" + String.Join(" / ", buses.Select(b => b.Port)) + "，共 "
                    + buses.Sum(b => b.Channels.Length) + " 个通道。";
                return true;
            }
            catch (Exception ex)
            {
                status.Text = ex.Message;
                MessageBox.Show(this, ex.Message, "检查采集配置", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return false;
            }
        }

        // Nothing here opens a COM port. The single read-only probe starts only after
        // the user explicitly clicks the test button.
        private void TestConnection()
        {
            if (grid.CurrentRow == null)
            {
                MessageBox.Show(this, "请先选择要测试的通道行。", "只读连接测试");
                return;
            }
            grid.EndEdit();
            CaptureOptions bus;
            RtuChannel channel;
            try
            {
                int enabled = 1 + (dual.Checked ? 1 : 0) + (setupOnly && third.Checked ? 1 : 0);
                int busIndex;
                channel = ParseRow(grid.CurrentRow, enabled, out busIndex, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
                if (busIndex == 0)
                    bus = PortOptions("A", ports, baud, parity, stopBits, waitMs, period);
                else if (busIndex == 1)
                    bus = PortOptions("B", portsB, baudB, parityB, stopBitsB, waitB, periodB);
                else
                    bus = PortOptions("C", portsC, baudC, parityC, stopBitsC, waitC, periodC);
                bus.Channels = new[] { channel };
                DualPortProfile.Validate(new[] { bus });
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "只读连接测试", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            int timeout = Math.Min(bus.Timeout, 2000);
            using (var cts = new CancellationTokenSource())
            using (var probe = new Form
            {
                Text = "只读连接测试（不会写入设备）",
                Font = Font,
                StartPosition = FormStartPosition.CenterParent,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                MinimizeBox = false,
                MaximizeBox = false,
                ShowInTaskbar = false,
                ClientSize = new Size(540, 158)
            })
            {
                var note = new Label
                {
                    Bounds = new Rectangle(16, 14, 508, 72),
                    Text = "正在打开 " + bus.Port + "，站号 " + channel.Unit + "，功能码 0x" +
                        channel.Function.ToString("00", Inv) + "，PDU 地址 " + channel.Address +
                        "。只发送一次 Modbus 读取请求，超时 " + timeout + " ms。测试期间请勿用其他软件打开同一端口。"
                };
                var cancelTest = new Button
                {
                    Text = "取消",
                    Bounds = new Rectangle(444, 112, 80, 30)
                };
                probe.Controls.Add(note);
                probe.Controls.Add(cancelTest);
                probe.CancelButton = cancelTest;
                Task<double> task = null;
                probe.FormClosing += delegate (object sender, FormClosingEventArgs e)
                {
                    if (task == null || task.IsCompleted)
                        return;
                    cts.Cancel();
                    cancelTest.Enabled = false;
                    note.Text = "正在取消并关闭串口…";
                    if (e.CloseReason == CloseReason.UserClosing)
                        e.Cancel = true;
                };
                cancelTest.Click += delegate
                {
                    cts.Cancel();
                    cancelTest.Enabled = false;
                    note.Text = "正在取消并关闭串口…";
                };
                task = Task.Factory.StartNew(
                    delegate { return RtuReader.TestRead(bus, channel, cts.Token); },
                    CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
                task.ContinueWith(delegate(Task<double> t)
                {
                    if (t.Exception != null) { /* observe exceptions after an early cancel */ }
                }, TaskContinuationOptions.OnlyOnFaulted);
                var poll = new System.Windows.Forms.Timer { Interval = 100 };
                poll.Tick += delegate
                {
                    if (!task.IsCompleted)
                        return;
                    poll.Stop();
                    if (probe.IsDisposed || !probe.Visible)
                        return;
                    probe.DialogResult = cts.IsCancellationRequested
                        ? DialogResult.Cancel
                        : (task.IsFaulted ? DialogResult.Abort : DialogResult.OK);
                    probe.Close();
                };
                probe.Shown += delegate { poll.Start(); };
                probe.FormClosed += delegate { poll.Dispose(); };
                probe.ShowDialog(this);

                if (cts.IsCancellationRequested)
                {
                    status.Text = "只读测试已取消。";
                }
                else if (task.IsFaulted)
                {
                    Exception failure = task.Exception == null ? null : task.Exception.GetBaseException();
                    string message = failure == null ? "未知错误。" : failure.Message;
                    status.Text = "只读测试失败：" + message;
                    MessageBox.Show(this, message, "只读连接测试", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                else if (task.IsCompleted)
                {
                    status.Text = "只读测试成功：端口 " + bus.Port + "，站号 " + channel.Unit + "，" + channel.Name +
                        " = " + task.Result.ToString("R", Inv) + "。请用已知物理量核对。";
                }
                else
                {
                    status.Text = "只读测试已取消。";
                }
            }
        }

        internal static void SaveSettings(CaptureOptions o, string path)
        {
            string settingsPath = path + ".settings.txt";
            FileStream stream = null;
            try
            {
                stream = new FileStream(settingsPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
                using (var log = new StreamWriter(stream, new UTF8Encoding(true)))
                {
                    log.WriteLine("Modbus RTU / " + DateTimeOffset.Now.ToString("o", Inv));
                    log.WriteLine("{0} baud={1} data=8 parity={2} stop={3} timeout_ms={4} target_scan_ms={5}", o.Port, o.Baud, o.Parity, o.Stop, o.Timeout, o.Period);
                    log.WriteLine("time_s = monotonic PC time at each validated response, relative to start of polling. Each row holds one channel.");
                    log.WriteLine("name,unit_id,function,pdu_address,type,wire_order,gain,offset");
                    foreach (RtuChannel c in o.Channels)
                        log.WriteLine(String.Join(",", Csv(c.Name), c.Unit.ToString(Inv), c.Function.ToString("00"), c.Address.ToString(Inv), c.Format, c.Order, c.Gain.ToString("R", Inv), c.Offset.ToString("R", Inv)));
                }
            }
            catch
            {
                if (stream != null)
                {
                    try { stream.Dispose(); }
                    catch (Exception) { }
                    TryDelete(settingsPath);
                }
                throw;
            }
        }

        // Streaming, disk-first API for the workbench. Every accepted sample is written and
        // flushed to a sparse raw CSV before onReading sees it. No unbounded history is kept.
        // Cancellation stops cleanly; poll failures and callback failures propagate.
        internal static void RecordLive(CaptureOptions[] buses, string path, CancellationToken token,
            Action<int, double, double> onReading, Action<int, string> onStatus)
        {
            RecordToDisk(buses, path, token, onReading, onStatus, null);
        }

        // Same engine with injected polling, used by deterministic tests without serial hardware.
        internal static void RecordLive(CaptureOptions[] buses, string path, CancellationToken token,
            Action<int, double, double> onReading, Action<int, string> onStatus,
            Action<CaptureOptions, Action<int, double>, CancellationToken> poll)
        {
            RecordToDisk(buses, path, token, onReading, onStatus, poll);
        }

        private static void RecordToDisk(CaptureOptions[] buses, string path, CancellationToken token,
            Action<int, double, double> onReading, Action<int, string> onStatus,
            Action<CaptureOptions, Action<int, double>, CancellationToken> poll)
        {
            if (buses == null)
                throw new ArgumentNullException("buses");
            DualPortProfile.Validate(buses);
            if (String.IsNullOrWhiteSpace(path))
                throw new ArgumentException("记录文件路径不能为空。", "path");
            if (onReading == null)
                throw new ArgumentNullException("onReading");
            if (onStatus == null)
                throw new ArgumentNullException("onStatus");

            string[] names = FlattenNames(buses);
            int[] offsets = new int[buses.Length];
            for (int i = 1; i < offsets.Length; i++)
                offsets[i] = offsets[i - 1] + buses[i - 1].Channels.Length;

            string settingsPath = path + ".settings.txt";
            if (File.Exists(path))
                throw new IOException("记录文件已存在，请换用新的记录文件名：" + path);
            if (File.Exists(settingsPath))
                throw new IOException("采集参数文件已存在，请换用新的记录文件名：" + settingsPath);

            bool csvCreated = false;
            bool settingsSaved = false;
            int samplesArchived = 0;
            try
            {
                var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
                csvCreated = true;
                using (var log = new StreamWriter(stream, new UTF8Encoding(true)))
                {
                    log.AutoFlush = true;
                    log.WriteLine("time_s," + String.Join(",", names.Select(Csv)));
                    DualPortProfile.Save(buses, path);
                    settingsSaved = true;
                    Action<int, int, double, double> accept = delegate(int busIndex, int localIndex, double seconds, double value)
                    {
                        if (busIndex < 0 || busIndex >= buses.Length)
                            throw new InvalidOperationException("轮询返回了无效的端口索引。");
                        if (localIndex < 0 || localIndex >= buses[busIndex].Channels.Length)
                            throw new InvalidOperationException("轮询返回了无效的通道索引。");
                        int index = offsets[busIndex] + localIndex;
                        if (index < 0 || index >= names.Length)
                            throw new InvalidOperationException("轮询返回的通道索引超出记录范围。");
                        var cells = new string[names.Length + 1];
                        cells[0] = seconds.ToString("R", Inv);
                        cells[index + 1] = value.ToString("R", Inv);
                        log.WriteLine(String.Join(",", cells));
                        samplesArchived++;
                        onReading(index, seconds, value);
                    };
                    if (poll == null)
                        DualPortPolling.Run(buses, accept, onStatus, token);
                    else
                        DualPortPolling.Run(buses, accept, onStatus, token, poll);
                }
            }
            catch
            {
                // A failed settings write leaves only a header, so remove it. If every port
                // failed to open before the first sample, remove the empty run and settings
                // instead of leaving a misleading partial capture. Once any sample exists the
                // CSV and settings are durable and are kept even if another port faults.
                if (csvCreated && (!settingsSaved || samplesArchived == 0))
                {
                    TryDelete(path);
                    if (settingsSaved)
                        TryDelete(settingsPath);
                }
                throw;
            }
        }

        private static string[] FlattenNames(CaptureOptions[] buses)
        {
            var names = new List<string>();
            foreach (CaptureOptions bus in buses)
                foreach (RtuChannel channel in bus.Channels)
                    names.Add(channel.Name);
            return names.ToArray();
        }

        private static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        // Legacy in-memory capture. It shares the same disk writer as RecordLive, so the CSV,
        // settings, timestamps and flattened channel columns behave identically.
        internal static SampleSet Record(CaptureOptions[] buses, string path, CancellationToken token,
            Action<int, double, double> onReading, Action<int, string> onStatus, out string error)
        {
            var names = buses.SelectMany(o => o.Channels.Select(c => c.Name)).ToArray();
            var data = new SampleSet(names, path);
            error = null;
            try
            {
                RecordToDisk(buses, path, token, delegate(int index, double seconds, double value)
                {
                    var row = Enumerable.Repeat(Double.NaN, names.Length).ToArray();
                    row[index] = value;
                    data.Add(seconds, row);
                    if (onReading != null)
                        onReading(index, seconds, value);
                }, onStatus, null);
            }
            catch (Exception ex) { error = ex.Message; }
            return data;
        }

        private void Acquire(CaptureOptions[] buses, string path, CancellationToken token)
        {
            string error;
            var data = Record(buses, path, token, delegate(int index, double seconds, double value)
            {
                lock (readingLock)
                {
                    sampleCount++;
                    latest[index] = value;
                    var series = history[index];
                    if (series.Count == 600) series.Dequeue();
                    series.Enqueue(new TracePoint(seconds, value));
                }
            }, delegate(int index, string message)
            {
                lock (readingLock) portStatus[index] = buses[index].Port + " " + message;
            }, out error);
            BeginInvoke(new Action(delegate { Complete(data, path, data.Time.Count, error); }));
        }

        private void Running(bool active)
        {
            settings.Enabled = channelButtons.Enabled = !active;
            grid.ReadOnly = active;
            if (grid.Columns["latest"] != null)
                grid.Columns["latest"].ReadOnly = true;
            start.Enabled = !active;
            stop.Enabled = active;
            finish.Enabled = !active;
            finish.Text = Result == null ? "关闭" : "打开本次数据";
        }

        private void Display()
        {
            lock (readingLock)
            {
                status.Text = String.Join("　|　", portStatus) + "   ·   已记录 " + sampleCount + " 个有效回复";
                for (int i = 0; i < latest.Length; i++)
                    if (!Double.IsNaN(latest[i]))
                        grid.Rows[viewRows[i]].Cells["latest"].Value = latest[i].ToString("G9", Inv);
            }

            RefreshPreview();
        }

        private void RefreshPreview()
        {
            int index = preview.SelectedIndex;
            if (history == null || index < 0 || index >= history.Length)
                return;
            TracePoint[] points;
            lock (readingLock)
                points = history[index].ToArray();
            trace.SetPoints(points, previewIntervals[index]);
        }

        private void StopCapture()
        {
            if (cancel != null)
            {
                cancel.Cancel();
                stop.Enabled = false;
                status.Text = "正在停止并关闭记录…";
            }
        }

        private void Complete(SampleSet data, string path, long count, string error)
        {
            timer.Stop();
            Display();
            cancel.Dispose();
            cancel = null;
            Result = count > 0 ? data : null;
            Running(false);
            status.Text = (error == null ? "采集已停止。" : "采集中断：" + error + " ") + (count == 0 ? "未取得有效读数。" : "已记录 " + count + " 个回复：" + path);
            if (error != null)
                MessageBox.Show(this, status.Text, "串口采集", MessageBoxButtons.OK, MessageBoxIcon.Information);
            if (closeWhenStopped)
            {
                DialogResult = Result != null ? DialogResult.OK : DialogResult.Cancel;
                Close();
            }
        }
    }
}
