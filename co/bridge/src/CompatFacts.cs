using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;

namespace U8Co
{
    // 兼容性自检里一个文件的事实：{path, file_version, size, mtime_utc, sha256}（EAI 报文文件不带 path、file_version）；
    // 文件不在为 {missing: 原因}，读不了为 {error: 异常类型名}。只读：FileShare.ReadWrite | Delete 打开，不锁 U8 的文件。
    // SHA-256 按（路径、大小、修改时间）在进程内缓存，文件没变就不再读。
    internal static class CompatFacts
    {
        const int MaxCache = 4096;
        static readonly object Gate = new object();
        static readonly Dictionary<string, string> Hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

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
                value.Clear();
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
