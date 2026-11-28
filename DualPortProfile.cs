using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Ports;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace WecStudio
{
    internal static class DualPortProfile
    {
        private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
        private const string RootElement = "WecRtuCapture";
        private static readonly string[] Formats = { "Int16", "UInt16", "Int32", "UInt32", "Float32" };
        private static readonly string[] WordOrders = { "AB", "BA" };
        private static readonly string[] DoubleWordOrders = { "ABCD", "BADC", "CDAB", "DCBA" };

        internal static void Save(CaptureOptions[] buses, string csvPath)
        {
            Validate(buses);
            if (buses.Length == 1)
            {
                CaptureDialog.SaveSettings(buses[0], csvPath);
                return;
            }

            var doc = new XmlDocument();
            XmlElement root = doc.CreateElement(RootElement);
            doc.AppendChild(root);
            // Version 2 is the 1.1 two-port layout and stays byte-compatible with it.
            // Version 3 adds a third independent port; the element layout is otherwise identical.
            root.SetAttribute("version", buses.Length == 2 ? "2" : "3");
            root.SetAttribute("created", DateTimeOffset.Now.ToString("o", Invariant));
            foreach (CaptureOptions bus in buses)
            {
                XmlElement port = doc.CreateElement("port");
                root.AppendChild(port);
                port.SetAttribute("name", bus.Port);
                port.SetAttribute("baud", bus.Baud.ToString(Invariant));
                port.SetAttribute("dataBits", "8");
                port.SetAttribute("parity", bus.Parity.ToString());
                port.SetAttribute("stopBits", bus.Stop.ToString());
                port.SetAttribute("timeoutMs", bus.Timeout.ToString(Invariant));
                port.SetAttribute("scanMs", bus.Period.ToString(Invariant));

                foreach (RtuChannel channel in bus.Channels)
                {
                    XmlElement row = doc.CreateElement("channel");
                    port.AppendChild(row);
                    row.SetAttribute("name", channel.Name);
                    row.SetAttribute("unit", channel.Unit.ToString(Invariant));
                    row.SetAttribute("function", channel.Function.ToString("00", Invariant));
                    row.SetAttribute("pduAddress", channel.Address.ToString(Invariant));
                    row.SetAttribute("format", channel.Format);
                    row.SetAttribute("order", channel.Order);
                    row.SetAttribute("gain", channel.Gain.ToString("R", Invariant));
                    row.SetAttribute("offset", channel.Offset.ToString("R", Invariant));
                }
            }

            var options = new XmlWriterSettings { Indent = true, Encoding = new UTF8Encoding(true) };
            string settingsPath = csvPath + ".settings.txt";
            FileStream stream = null;
            try
            {
                stream = new FileStream(settingsPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
                using (stream)
                using (XmlWriter writer = XmlWriter.Create(stream, options))
                    doc.Save(writer);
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

        internal static CaptureOptions[] Load(string path)
        {
            bool legacy;
            using (var reader = new StreamReader(path, new UTF8Encoding(false, true), true))
                legacy = (reader.ReadLine() ?? "").StartsWith("Modbus RTU / ", StringComparison.Ordinal);
            if (legacy)
            {
                var single = new[] { CaptureDialog.ReadSavedSettings(path) };
                Validate(single);
                return single;
            }

            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                IgnoreComments = true,
                IgnoreWhitespace = true
            };
            var doc = new XmlDocument { XmlResolver = null };
            using (var file = File.OpenRead(path))
            using (XmlReader reader = XmlReader.Create(file, settings))
                doc.Load(reader);
            XmlElement root = doc.DocumentElement;
            string version = root == null ? "" : root.GetAttribute("version");
            if (root == null || root.Name != RootElement || (version != "2" && version != "3"))
                throw new InvalidDataException("请选择 WEC Sensor Studio 生成的采集参数文件。");

            var buses = new List<CaptureOptions>();
            foreach (XmlElement port in Children(root, "port"))
            {
                if (port.GetAttribute("dataBits") != "8")
                    throw new InvalidDataException("本设置格式仅支持 8 数据位。");
                string parityText = port.GetAttribute("parity"), stopText = port.GetAttribute("stopBits");
                if (parityText != "None" && parityText != "Even" && parityText != "Odd")
                    throw new InvalidDataException("串口校验必须是 None、Even 或 Odd。");
                if (stopText != "One" && stopText != "Two")
                    throw new InvalidDataException("串口停止位必须是 One 或 Two。");
                var channels = new List<RtuChannel>();
                foreach (XmlElement row in Children(port, "channel"))
                {
                    if (row.HasChildNodes) throw new InvalidDataException("通道参数应写在 channel 属性中。");
                    channels.Add(new RtuChannel
                    {
                        Name = row.GetAttribute("name"),
                        Unit = Integer(row, "unit"),
                        Function = Integer(row, "function"),
                        Address = Integer(row, "pduAddress"),
                        Format = row.GetAttribute("format"),
                        Order = row.GetAttribute("order"),
                        Gain = Number(row, "gain"),
                        Offset = Number(row, "offset")
                    });
                }
                buses.Add(new CaptureOptions
                {
                    Port = port.GetAttribute("name"),
                    Baud = Integer(port, "baud"),
                    Timeout = Integer(port, "timeoutMs"),
                    Period = Integer(port, "scanMs"),
                    Parity = (Parity)Enum.Parse(typeof(Parity), parityText),
                    Stop = (StopBits)Enum.Parse(typeof(StopBits), stopText),
                    Channels = channels.ToArray()
                });
            }
            if (version == "2" && buses.Count != 2)
                throw new InvalidDataException("双串口参数文件必须包含两个端口。");
            if (buses.Count < 1 || buses.Count > 3)
                throw new InvalidDataException("采集参数文件必须包含一个至三个端口。");
            CaptureOptions[] result = buses.ToArray();
            Validate(result);
            return result;
        }

        private static IEnumerable<XmlElement> Children(XmlElement parent, string expected)
        {
            foreach (XmlNode node in parent.ChildNodes)
            {
                var element = node as XmlElement;
                if (element == null || element.Name != expected)
                    throw new InvalidDataException("参数文件包含未知节点：" + node.Name);
                yield return element;
            }
        }

        private static int Integer(XmlElement element, string key)
        {
            int value;
            if (!Int32.TryParse(element.GetAttribute(key), NumberStyles.None, Invariant, out value))
                throw new InvalidDataException("无效的整数参数：" + key);
            return value;
        }

        private static double Number(XmlElement element, string key)
        {
            double value;
            if (!Double.TryParse(element.GetAttribute(key), NumberStyles.Float, Invariant, out value))
                throw new InvalidDataException("无效的数值参数：" + key);
            return value;
        }

        internal static void Validate(CaptureOptions[] buses)
        {
            if (buses == null || buses.Length < 1 || buses.Length > 3)
                throw new InvalidDataException("请选择一个至三个独立串口。");
            var ports = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (CaptureOptions bus in buses)
            {
                if (bus == null || !Regex.IsMatch(bus.Port ?? "", @"\ACOM[1-9][0-9]*\z") || !ports.Add(bus.Port))
                    throw new InvalidDataException("请为每个转换器填写不同的 COM 端口。");
                if (bus.Baud < 50 || bus.Baud > 4000000 || bus.Timeout < 50 || bus.Timeout > 30000 ||
                    bus.Period < 5 || bus.Period > 60000 ||
                    (bus.Parity != Parity.None && bus.Parity != Parity.Even && bus.Parity != Parity.Odd) ||
                    (bus.Stop != StopBits.One && bus.Stop != StopBits.Two))
                    throw new InvalidDataException(bus.Port + " 的串口参数超出支持范围。");
                if (bus.Channels == null || bus.Channels.Length == 0)
                    throw new InvalidDataException(bus.Port + " 需要至少一个采集通道。");
                foreach (RtuChannel c in bus.Channels)
                {
                    if (c == null || String.IsNullOrWhiteSpace(c.Name) || c.Name.Contains("\r") ||
                        c.Name.Contains("\n") || !names.Add(c.Name))
                        throw new InvalidDataException("通道名称须为非空单行文本，且在本次采集中唯一。");
                    XmlConvert.VerifyXmlChars(c.Name);
                    if ((c.Function != 3 && c.Function != 4) || c.Unit < 1 || c.Unit > 247 ||
                        !Formats.Contains(c.Format) || c.Address < 0 || c.Address > 65536 - c.Words ||
                        !(c.Words == 1 ? WordOrders : DoubleWordOrders).Contains(c.Order) ||
                        Double.IsNaN(c.Gain) || Double.IsInfinity(c.Gain) ||
                        Double.IsNaN(c.Offset) || Double.IsInfinity(c.Offset))
                        throw new InvalidDataException(c.Name + " 的只读寄存器参数无效。");
                }
            }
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
    }
}
