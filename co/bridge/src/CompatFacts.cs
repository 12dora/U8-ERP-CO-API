using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;

namespace U8Co
{
    // 兼容性自检里一个文件的事实：{path, file_version, size, mtime_utc, sha256}（EAI 报文文件不带 path、file_version）；
    // 文件不在为 {missing: 原因}，读不了的带 error（异常类型名）和已经读到的字段。只读：FileShare.ReadWrite | Delete 打开，不锁 U8 的文件。
    // SHA-256 按（路径、大小、修改时间）在进程内缓存，文件没变就不再读。
    internal static class CompatFacts
    {
        const int MaxCache = 4096;
        static readonly object Gate = new object();
        static readonly Dictionary<string, string> Hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        // 知道会被 U8 自己改写、不比较的内容：与任何值都算相同，也不当作参照（CompatAdopt.Merge）。
        public const string NotCompared = "not compared";

        // 只供查看、不参与比较的字段：修改时间、这次没读到的原因。
        static readonly string[] Shown = new string[] { "mtime_utc", "error" };

        // 这一项没有读全（文件读不了、类型库打不开），也没有可沿用的内容：不能当作参照。
        public static bool Unread(object value)
        {
            Dictionary<string, object> facts = value as Dictionary<string, object>;
            if (facts == null)
            {
                return "unknown".Equals(value);
            }
            return facts.ContainsKey("error") && !facts.ContainsKey("sha256") && !facts.ContainsKey("missing")
                && !facts.ContainsKey("unresolved");
        }

        // 最近一次没有读到（全）：读不了的文件（沿用了上次内容的也算）、打不开的类型库。
        public static bool Failed(object value)
        {
            Dictionary<string, object> facts = value as Dictionary<string, object>;
            return facts == null ? Unread(value) : facts.ContainsKey("error");
        }

        // 文本不区分大小写，数字按值（文件里读回的 int 与探测得到的 long 相同），对象逐项比较。
        public static bool Same(object a, object b)
        {
            if (a == null || b == null)
            {
                return a == b;
            }
            if (NotCompared.Equals(a) || NotCompared.Equals(b))
            {
                return true;
            }
            Dictionary<string, object> x = a as Dictionary<string, object>;
            Dictionary<string, object> y = b as Dictionary<string, object>;
            if (x != null && y != null)
            {
                return Differing(x, y).Count == 0;
            }
            return x == null && y == null && CompatNames.Comparer.Equals(Convert.ToString(a, CultureInfo.InvariantCulture),
                Convert.ToString(b, CultureInfo.InvariantCulture));
        }

        // 两个对象里不同的项。只有一边有的算不同；没有的那边带 error 时是没读到，不算。
        public static List<string> Differing(Dictionary<string, object> a, Dictionary<string, object> b)
        {
            List<string> names = new List<string>();
            foreach (string key in CompatNames.Set(a.Keys, b.Keys))
            {
                object x;
                object y;
                bool left = a.TryGetValue(key, out x);
                bool right = b.TryGetValue(key, out y);
                bool same = left && right ? Same(x, y) : (left ? b : a).ContainsKey("error");
                if (!same && Array.IndexOf(Shown, key) < 0)
                {
                    names.Add(key);
                }
            }
            return names;
        }

        public static Dictionary<string, object> Pick(Dictionary<string, object> value, List<string> names)
        {
            Dictionary<string, object> kept = new Dictionary<string, object>();
            for (int i = 0; i < names.Count; i++)
            {
                object one;
                if (value.TryGetValue(names[i], out one))
                {
                    kept[names[i]] = one;
                }
            }
            return kept;
        }

        // 没读全的一项接上上次读到的内容：这次读到的字段用这次的，没读到的沿用，另带这次的 error。
        public static object Carry(object unread, object good)
        {
            Dictionary<string, object> facts = good as Dictionary<string, object>;
            Dictionary<string, object> now = unread as Dictionary<string, object>;
            if (facts == null || now == null)
            {
                return good;
            }
            Dictionary<string, object> kept = new Dictionary<string, object>(facts);
            if (now.Count > 1)
            {
                kept.Remove("missing");
                kept.Remove("unresolved");
            }
            foreach (KeyValuePair<string, object> pair in now)
            {
                kept[pair.Key] = pair.Value;
            }
            return kept;
        }

        public static Dictionary<string, object> Missing(string reason)
        {
            Dictionary<string, object> value = new Dictionary<string, object>();
            value["missing"] = reason;
            return value;
        }

        // 组件、程序集、本机 DLL。
        public static Dictionary<string, object> OfBinary(string path)
        {
            return Describe(path, true);
        }

        // EAI 报文文件。
        public static Dictionary<string, object> OfPlain(string path)
        {
            return Describe(path, false);
        }

        static Dictionary<string, object> Describe(string path, bool binary)
        {
            Dictionary<string, object> value = new Dictionary<string, object>();
            try
            {
                FileInfo file = new FileInfo(path);
                if (!file.Exists)
                {
                    return Missing("文件不存在");
                }
                if (binary)
                {
                    value["path"] = Display(file.FullName);
                    value["file_version"] = FileVersion(file.FullName);
                }
                value["size"] = file.Length;
                value["mtime_utc"] = CompatTime.Format(file.LastWriteTimeUtc);
                value["sha256"] = Sha256(file);
            }
            catch (Exception ex)
            {
                value["error"] = ex.GetType().Name;
            }
            return value;
        }

        // U8 安装目录下的文件写成相对 u8Home 的路径（换安装盘不算差异），别处的写完整路径。
        public static string Display(string full)
        {
            string home = Paths.U8Home.TrimEnd('\\') + "\\";
            if (full.StartsWith(home, StringComparison.OrdinalIgnoreCase))
            {
                return full.Substring(home.Length);
            }
            return full;
        }

        static string FileVersion(string path)
        {
            string text = FileVersionInfo.GetVersionInfo(path).FileVersion;
            return text == null ? "" : text.Trim();
        }

        static string Sha256(FileInfo file)
        {
            string key = file.FullName + "|" + file.Length.ToString(CultureInfo.InvariantCulture) + "|"
                + file.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture);
            lock (Gate)
            {
                string cached;
                if (Hashes.TryGetValue(key, out cached))
                {
                    return cached;
                }
            }
            string hash = HashFile(file.FullName);
            lock (Gate)
            {
                if (Hashes.Count >= MaxCache)
                {
                    Hashes.Clear();
                }
                Hashes[key] = hash;
            }
            return hash;
        }

        static string HashFile(string path)
        {
            using (FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete))
            using (SHA256 sha = SHA256.Create())
            {
                return Crypto.Hex(sha.ComputeHash(stream));
            }
        }
    }
}
