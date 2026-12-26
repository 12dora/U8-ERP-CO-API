using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace U8Co
{
    // 只写不读的最小 ZIP：deflate、ASCII 文件名、单卷、总量远小于 4 GB。
    // 用 System.dll 里的 DeflateStream，不用另加 System.IO.Compression.dll 引用。
    internal static class ZipWriter
    {
        static readonly uint[] Table = CrcTable();

        public static byte[] Build(IList<KeyValuePair<string, byte[]>> entries, DateTime stamp)
        {
            MemoryStream zip = new MemoryStream();
            MemoryStream directory = new MemoryStream();
            BinaryWriter body = new BinaryWriter(zip);
            BinaryWriter index = new BinaryWriter(directory);
            uint time = DosTime(stamp);
            foreach (KeyValuePair<string, byte[]> entry in entries)
            {
                byte[] name = Encoding.ASCII.GetBytes(entry.Key);
                byte[] packed = Deflate(entry.Value);
                uint crc = Crc32(entry.Value);
                uint offset = (uint)zip.Position;
                body.Write(0x04034b50u);
                Common(body, time, crc, packed.Length, entry.Value.Length, name.Length);
                body.Write(name);
                body.Write(packed);
                index.Write(0x02014b50u);
                index.Write((ushort)20);
                Common(index, time, crc, packed.Length, entry.Value.Length, name.Length);
                // 注释长度、卷号、内部属性、外部属性。
                index.Write((ushort)0);
                index.Write((ushort)0);
                index.Write((ushort)0);
                index.Write(0u);
                index.Write(offset);
                index.Write(name);
            }
            uint start = (uint)zip.Position;
            body.Write(directory.ToArray());
            body.Write(0x06054b50u);
            body.Write(0u);
            body.Write((ushort)entries.Count);
            body.Write((ushort)entries.Count);
            body.Write((uint)directory.Length);
            body.Write(start);
            body.Write((ushort)0);
            body.Flush();
            return zip.ToArray();
        }

        // 本地头和目录项共有的部分：版本、标志、压缩方式、时间、校验、大小、名字长度、扩展区长度。
        static void Common(BinaryWriter w, uint time, uint crc, int packed, int size, int name)
        {
            w.Write((ushort)20);
            w.Write((ushort)0);
            w.Write((ushort)8);
            w.Write(time);
            w.Write(crc);
            w.Write((uint)packed);
            w.Write((uint)size);
            w.Write((ushort)name);
            w.Write((ushort)0);
        }

        static uint DosTime(DateTime t)
        {
            int date = ((Math.Max(t.Year, 1980) - 1980) << 9) | (t.Month << 5) | t.Day;
            int time = (t.Hour << 11) | (t.Minute << 5) | (t.Second / 2);
            return ((uint)date << 16) | (uint)time;
        }

        static byte[] Deflate(byte[] data)
        {
            MemoryStream packed = new MemoryStream();
            using (DeflateStream deflate = new DeflateStream(packed, CompressionMode.Compress, true))
            {
                deflate.Write(data, 0, data.Length);
            }
            return packed.ToArray();
        }

        internal static uint Crc32(byte[] data)
        {
            uint crc = 0xFFFFFFFFu;
            for (int i = 0; i < data.Length; i++)
            {
                crc = Table[(crc ^ data[i]) & 0xFF] ^ (crc >> 8);
            }
            return crc ^ 0xFFFFFFFFu;
        }

        static uint[] CrcTable()
        {
            uint[] table = new uint[256];
            for (uint n = 0; n < 256; n++)
            {
                uint c = n;
                for (int k = 0; k < 8; k++)
                {
                    c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
                }
                table[n] = c;
            }
            return table;
        }
    }
}
