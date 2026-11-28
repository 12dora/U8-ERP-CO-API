using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace U8Co
{
    // 桥建过、还没确认删掉的结果表名单（运行目录 uap\tables.txt，只有表名）。复制之前先登记，删成功才去掉；
    // 删失败、复制中途进程被杀的表都留在名单里。进程重启后第一次运行时删掉名单里的表（只认 tempdb..u8co_uap_ 格式）。
    // 文件读写与名单快照在同一把锁里，先写临时文件再替换。
    internal static class UapRegistry
    {
        static readonly object Gate = new object();
        static readonly HashSet<string> Tables = new HashSet<string>(StringComparer.Ordinal);
        // 上次进程留下的表（第一次用名单时从文件读入，并入 Tables）。
        static readonly List<string> Old = new List<string>();
        static bool _loaded;
        static int _startupDone;

        // 自检用：不读写名单文件、不起定时器。
        internal static bool Offline;

        static string FilePath
        {
            get { return Path.Combine(Path.Combine(Paths.Root, "uap"), "tables.txt"); }
        }

        public static void Reserve(string table)
        {
            lock (Gate)
            {
                Load();
                if (UapTable.IsOwn(table) && Tables.Add(table))
                {
                    Save();
                }
            }
        }

        public static void Dropped(string table)
        {
            lock (Gate)
            {
                Load();
                if (Tables.Remove(table))
                {
                    Save();
                }
            }
        }

        // 进程里第一次运行时：名单里上次进程留下的表逐张删，删不掉的留在名单里。
        public static void DropLeftovers(object conn)
        {
            if (Interlocked.Exchange(ref _startupDone, 1) != 0)
            {
                return;
            }
            List<string> names;
            lock (Gate)
            {
                Load();
                names = new List<string>(Old);
            }
            for (int i = 0; i < names.Count; i++)
            {
                TryDrop(conn, names[i]);
            }
        }

        // 调用方持有 Gate。只在第一次用名单时读文件。
        static void Load()
        {
            if (_loaded)
            {
                return;
            }
            _loaded = true;
            List<string> names = OrphanNames(Read(), Tables);
            Old.AddRange(names);
            Tables.UnionWith(names);
        }

        static void TryDrop(object conn, string table)
        {
            try
            {
                UapTable.Drop(conn, table);
            }
            catch (Exception)
            {
                return;
            }
            Dropped(table);
        }

        internal static List<string> OrphanNames(string[] listed, HashSet<string> known)
        {
            List<string> names = new List<string>();
            for (int i = 0; i < listed.Length; i++)
            {
                string n = listed[i].Trim();
                if (UapTable.IsOwn(n) && !known.Contains(n) && !names.Contains(n))
                {
                    names.Add(n);
                }
            }
            return names;
        }

        // 调用方持有 Gate。
        static string[] Read()
        {
            try
            {
                return Offline || !File.Exists(FilePath) ? new string[0] : File.ReadAllLines(FilePath);
            }
            catch (Exception)
            {
                return new string[0];
            }
        }

        // 调用方持有 Gate。运行目录不可信时不写。
        static void Save()
        {
            try
            {
                if (Offline || !Paths.RootWritable())
                {
                    return;
                }
                List<string> names = new List<string>(Tables);
                names.Sort(StringComparer.Ordinal);
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                string tmp = FilePath + ".tmp";
                File.WriteAllLines(tmp, names.ToArray());
                if (File.Exists(FilePath))
                {
                    File.Replace(tmp, FilePath, null);
                }
                else
                {
                    File.Move(tmp, FilePath);
                }
            }
            catch (Exception)
            {
            }
        }

        public static int Count
        {
            get
            {
                lock (Gate)
                {
                    return Tables.Count;
                }
            }
        }

        // 自检用：清空内存里的名单（不删表、不写文件）。
        internal static void ResetForTest()
        {
            lock (Gate)
            {
                Tables.Clear();
                Old.Clear();
                _loaded = true;
            }
        }
    }
}
