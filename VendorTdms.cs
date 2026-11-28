using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace WecStudio
{
    // Vendor profile of NI TDMS: little-endian, one UTF-8 string per channel
    // per chunk. A segment can store many chunks after one metadata block.
    public static class VendorTdms
    {
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        private static readonly Regex ChannelPath = new Regex(
            "^/'((?:[^']|'')+)'/'((?:[^']|'')+)'$", RegexOptions.CultureInvariant);

        private sealed class Layout
        {
            public string[] Paths;
            public string[] Names;
            public readonly Dictionary<string, int> ByteSizes = new Dictionary<string, int>();
        }

        public static SampleSet Load(string path, double? periodSeconds)
        {
            using (var stream = File.OpenRead(path))
            using (var reader = new BinaryReader(stream, Utf8))
            {
                var layout = new Layout();
                long end = ReadSegment(reader, layout);
                return VendorImport.FromRows(Path.GetFileName(path), layout.Names, EnumerateRows(reader, layout, end), periodSeconds);
            }
        }

        private static IEnumerable<string[]> EnumerateRows(BinaryReader reader, Layout layout, long segmentEnd)
        {
            var stream = reader.BaseStream;
            while (true)
            {
                var sizes = layout.Paths.Select(p => layout.ByteSizes[p]).ToArray();
                long rowBytes = sizes.Sum(n => (long)n);
                if ((segmentEnd - stream.Position) % rowBytes != 0)
                    throw Invalid("数据段含不完整的采样行。");
                while (stream.Position < segmentEnd)
                {
                    var row = new string[sizes.Length];
                    for (int column = 0; column < sizes.Length; column++)
                        row[column] = ReadString(reader, segmentEnd, sizes[column] - 4);
                    yield return row;
                }
                if (stream.Position == stream.Length) yield break;
                segmentEnd = ReadSegment(reader, layout);
            }
        }

        private static long ReadSegment(BinaryReader reader, Layout layout)
        {
            var stream = reader.BaseStream;
            if (stream.Length - stream.Position < 28 || reader.ReadUInt32() != 0x6d534454)
                throw Invalid("段标记或文件长度不正确。");
            uint flags = reader.ReadUInt32();
            uint version = reader.ReadUInt32();
            if (version != 4713 || (flags != 10 && flags != 14))
                throw Invalid("仅支持商家软件产生的 TDMS 2.0 小端字符串布局。");
            ulong length = reader.ReadUInt64();
            ulong metadataLength = reader.ReadUInt64();
            long start = stream.Position;
            if (length > (ulong)(stream.Length - start) || metadataLength > length || metadataLength < 4)
                throw Invalid("段长度无效，文件可能未写完。");
            long raw = start + (long)metadataLength;
            bool newList = (flags & 4) != 0;
            if (!newList && layout.Paths == null) throw Invalid("缺少初始通道列表。");
            var active = new List<string>();
            uint objectCount = reader.ReadUInt32();
            for (uint i = 0; i < objectCount; i++)
            {
                string path = ReadString(reader, raw, null);
                uint index = reader.ReadUInt32();
                if (index != UInt32.MaxValue)
                {
                    if (index == 28)
                    {
                        uint type = reader.ReadUInt32();
                        uint dimension = reader.ReadUInt32();
                        ulong values = reader.ReadUInt64();
                        ulong bytes = reader.ReadUInt64();
                        if (type != 32 || dimension != 1 || values != 1 || bytes < 4 || bytes > Int32.MaxValue)
                            throw Invalid("仅支持每个数据块、每个通道一个字符串的商家格式。");
                        layout.ByteSizes[path] = (int)bytes;
                    }
                    else if (index != 0 || !layout.ByteSizes.ContainsKey(path))
                        throw Invalid("通道的原始类型或索引未知。");
                    if (newList) active.Add(path);
                    else if (Array.IndexOf(layout.Paths, path) < 0)
                        throw Invalid("记录过程中新增了通道，请分段导出。");
                }
                else if (!newList && Array.IndexOf(layout.Paths, path) >= 0)
                    throw Invalid("记录过程中停用了通道，请分段导出。");
                ReadProperties(reader, raw);
            }
            if (stream.Position != raw) throw Invalid("元数据长度与原始数据起点不一致。");
            if (newList) SetChannels(layout, active.ToArray());
            return start + (long)length;
        }

        private static void SetChannels(Layout layout, string[] paths)
        {
            if (layout.Paths != null)
            {
                if (!layout.Paths.SequenceEqual(paths))
                    throw Invalid("记录过程中通道列表发生变化，不能按相同采样行合并。");
                return;
            }
            if (paths.Length == 0 || paths.Distinct().Count() != paths.Length)
                throw Invalid("缺少通道或通道重复。");
            var names = new string[paths.Length];
            string group = null;
            for (int i = 0; i < paths.Length; i++)
            {
                Match match = ChannelPath.Match(paths[i]);
                if (!match.Success || (group != null && group != match.Groups[1].Value))
                    throw Invalid("仅支持单组通道数据。");
                group = match.Groups[1].Value;
                names[i] = match.Groups[2].Value.Replace("''", "'");
            }
            layout.Names = names;
            layout.Paths = paths;
        }

        private static void ReadProperties(BinaryReader reader, long limit)
        {
            uint count = reader.ReadUInt32();
            for (uint p = 0; p < count; p++)
            {
                ReadString(reader, limit, null);
                uint type = reader.ReadUInt32();
                if (type == 3) reader.ReadInt32();
                else if (type == 32) ReadString(reader, limit, null);
                else throw Invalid("存在未支持的 TDMS 属性类型 " + type + "。");
            }
        }

        private static string ReadString(BinaryReader reader, long limit, int? expected)
        {
            if (limit - reader.BaseStream.Position < 4) throw Invalid("字符串长度缺失。");
            uint length = reader.ReadUInt32();
            if (length > Int32.MaxValue || length > limit - reader.BaseStream.Position ||
                (expected.HasValue && length != expected.Value))
                throw Invalid("字符串长度与通道描述不匹配。");
            return Utf8.GetString(reader.ReadBytes((int)length));
        }

        private static InvalidDataException Invalid(string message)
        {
            return new InvalidDataException("TDMS：" + message);
        }
    }
}
