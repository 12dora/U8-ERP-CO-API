using System;
using System.IO;
using System.Text;

namespace U8Co
{
    // <运行目录>\compat\ 下的两个文件：baseline.json（接受的基线，只由 --compat-accept 写）和
    // state.json（最近一次观测与自动记录，只由服务写）。UTF-8 无 BOM，不含口令和连接串。
    // 写入先写同目录的临时文件再替换，读到一半的文件不会出现。运行目录的上级不可信（Paths.RootWritable 为 false）时不写。
    internal static class CompatStore
    {
        public const string BaselineName = "baseline.json";
        public const string StateName = "state.json";

        public static string Dir
        {
            get { return Path.Combine(Paths.Root, "compat"); }
        }

        static string FileOf(string name)
        {
            return Paths.UnderRoot(Path.Combine(Dir, name));
        }

        // 文件不在返回 null（error、note 都为 null）；读不了时 error 为原因；其余见 CompatJson.Parse。
        public static CompatInventory Read(bool baseline, bool serverOnly, out string error, out string note)
        {
            note = null;
            string name = baseline ? BaselineName : StateName;
            string text = Text(name, delegate { return File.ReadAllText(FileOf(name), new UTF8Encoding(false)); }, out error);
            return text == null ? null : CompatJson.Parse(text, baseline, serverOnly, out error, out note);
        }

        // 直接读，只有系统明确说文件或目录不存在才算没有：File.Exists 在没有访问权限时也返回 false。
        internal static string Text(string name, Func<string> read, out string error)
        {
            error = null;
            try
            {
                return read();
            }
            catch (Exception ex)
            {
                error = Absent(ex) ? null : name + " 无法读取（" + ex.GetType().Name + "）";
                return null;
            }
        }

        static bool Absent(Exception ex)
        {
            return ex is FileNotFoundException || ex is DirectoryNotFoundException;
        }

        // baseline.json 的修改时间（UTC）；不存在为 DateTime.MinValue。
        public static DateTime BaselineMtime()
        {
            try
            {
                FileInfo file = new FileInfo(FileOf(BaselineName));
                return file.Exists ? file.LastWriteTimeUtc : DateTime.MinValue;
            }
            catch (Exception)
            {
                return DateTime.MinValue;
            }
        }

        // 返回写不进去的原因；写成功为 null。
        public static string Write(CompatInventory inv, bool baseline)
        {
            string name = baseline ? BaselineName : StateName;
            if (!Paths.RootWritable())
            {
                return name + " 写入失败（运行目录不可写）";
            }
            try
            {
                Replace(name, CompatJson.Serialize(inv, baseline));
                return null;
            }
            catch (Exception ex)
            {
                return name + " 写入失败（" + ex.GetType().Name + "）";
            }
        }

        static void Replace(string name, string text)
        {
            Directory.CreateDirectory(Paths.UnderRoot(Dir));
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
            }
            finally
            {
                if (File.Exists(temp))
                {
                    File.Delete(temp);
                }
            }
        }

        // 接受基线后把读不了的 state.json 改名留存，服务随后从空的开始。返回失败的原因；成功为 null。
        public static string SetAside()
        {
            try
            {
                File.Move(FileOf(StateName), FileOf("state-" + DateTime.UtcNow.ToString("yyyyMMddHHmmssfff") + ".bad"));
                return null;
            }
            catch (Exception ex)
            {
                return Absent(ex) ? null : StateName + " 无法改名（" + ex.GetType().Name + "）";
            }
        }
    }
}
