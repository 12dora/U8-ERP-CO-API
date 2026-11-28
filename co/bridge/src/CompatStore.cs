using System;
using System.IO;
using System.Text;

namespace U8Co
{
    // <运行目录>\compat\ 下的两个文件：latest.json（当前清单）、baseline.json（接受的基线）。UTF-8 无 BOM，不含口令和连接串。
    // 写入先写同目录的临时文件再替换，读到一半的文件不会出现。运行目录的上级不可信（Paths.RootWritable 为 false）时不写。
    internal static class CompatStore
    {
        public const string LatestName = "latest.json";
        public const string BaselineName = "baseline.json";

        public static string Dir
        {
            get { return Path.Combine(Paths.Root, "compat"); }
        }

        static string FileOf(string name)
        {
            return Paths.UnderRoot(Path.Combine(Dir, name));
        }

        // 文件不在返回 null（error、warning 都为 null）；其余见 CompatJson.Parse。
        public static CompatInventory Read(string name, bool baseline, out string error, out string warning)
        {
            return Read(name, baseline, false, out error, out warning);
        }

        // serverOnly 见 CompatJson.Parse。
        public static CompatInventory Read(string name, bool baseline, bool serverOnly, out string error, out string warning)
        {
            error = null;
            warning = null;
            string text;
            try
            {
                string path = FileOf(name);
                if (!File.Exists(path))
                {
                    return null;
                }
                text = File.ReadAllText(path, new UTF8Encoding(false));
            }
            catch (Exception ex)
            {
                error = name + " 无法读取（" + ex.GetType().Name + "）";
                return null;
            }
            return CompatJson.Parse(name, text, baseline, serverOnly, out error, out warning);
        }

        // 文件的修改时间（UTC）；不存在为 DateTime.MinValue。
        public static DateTime Mtime(string name)
        {
            try
            {
                FileInfo file = new FileInfo(FileOf(name));
                return file.Exists ? file.LastWriteTimeUtc : DateTime.MinValue;
            }
            catch (Exception)
            {
                return DateTime.MinValue;
            }
        }

        // 写成功返回 true。
        public static bool Write(string name, CompatInventory inv, bool baseline)
        {
            if (!Paths.RootWritable())
            {
                return false;
            }
            string text = CompatJson.Serialize(inv, baseline);
            string dir = Paths.UnderRoot(Dir);
            Directory.CreateDirectory(dir);
            string target = FileOf(name);
            string temp = FileOf(name + "." + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.WriteAllText(temp, text, new UTF8Encoding(false));
                if (File.Exists(target))
                {
                    File.Replace(temp, target, null);
                }
                else
                {
                    File.Move(temp, target);
                }
                return true;
            }
            finally
            {
                if (File.Exists(temp))
                {
                    File.Delete(temp);
                }
            }
        }
    }
}
