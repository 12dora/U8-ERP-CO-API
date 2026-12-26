using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Web.Script.Serialization;

namespace U8Co
{
    // 命令行读审计日志。服务同时在写：打开时不能挡住写入方。
    internal static class AuditLogFiles
    {
        // 按日期从新到旧。
        public static List<string> NewestFirst(string dir)
        {
            List<string> files = new List<string>();
            if (!Directory.Exists(dir))
            {
                return files;
            }
            foreach (string path in Directory.GetFiles(dir))
            {
                if (AuditLogCompression.DayFile(Path.GetFileName(path)))
                {
                    files.Add(path);
                }
            }
            files.Sort(StringComparer.OrdinalIgnoreCase);
            files.Reverse();
            return files;
        }

        // 文件里经 pick 换算后非空的行，只留最后 max 条（保持文件内顺序）。
        public static List<T> Tail<T>(string path, int max, Func<string, T> pick)
            where T : class
        {
            Queue<T> kept = new Queue<T>();
            Each(path, long.MaxValue, delegate(string line)
            {
                T value = pick(line);
                if (value == null)
                {
                    return;
                }
                kept.Enqueue(value);
                if (kept.Count > max)
                {
                    kept.Dequeue();
                }
            });
            return new List<T>(kept);
        }

        // 逐行交给 use，返回读过的文件字节数。未压缩的文件超过 maxBytes 时只读最后这么多，从下一个整行开始。
        public static long Each(string path, long maxBytes, Action<string> use)
        {
            bool packed = path.EndsWith(".gz", StringComparison.OrdinalIgnoreCase);
            using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                long skip = packed ? 0 : Math.Max(0, fs.Length - maxBytes);
                fs.Seek(skip, SeekOrigin.Begin);
                using (Stream data = packed ? (Stream)new GZipStream(fs, CompressionMode.Decompress) : fs)
                using (StreamReader reader = new StreamReader(data, Encoding.UTF8, true))
                {
                    if (skip > 0)
                    {
                        reader.ReadLine();
                    }
                    for (string line = reader.ReadLine(); line != null; line = reader.ReadLine())
                    {
                        use(line);
                    }
                    return packed ? 0 : fs.Length - skip;
                }
            }
        }

        // 一行审计日志；不是 JSON 对象（例如写到一半）返回 null。
        public static Dictionary<string, object> Row(string line)
        {
            try
            {
                return new JavaScriptSerializer().DeserializeObject(line.TrimStart('\uFEFF')) as Dictionary<string, object>;
            }
            catch (Exception)
            {
                return null;
            }
        }
    }

    // --errors：最近的失败请求和启动错误，给管理工具显示。不带消息、明细和单据号。
    internal static class RecentErrors
    {
        public const int MaxLast = 500;
        const int MaxStartText = 2000;

        static readonly string[] Fields = new string[]
        {
            "ts", "path", "outcome", "action", "op", "acc", "operator", "ip", "duration_ms"
        };

        public static AdminResult Run(BridgeArgs opts)
        {
            int last = Count(opts.Value("--last"));
            AdminRoot.Require(opts);
            string dir = AdminRoot.LogDir(AdminRoot.TryReadConfig());
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["ok"] = true;
            try
            {
                body["start_error"] = StartError();
                body["errors"] = Collect(dir, last);
            }
            catch (IOException ex)
            {
                throw new AdminRefusal("read_failed", "日志读取失败（" + ex.GetType().Name + "）");
            }
            return AdminResult.Done(body, Text(body));
        }

        internal static int Count(string text)
        {
            int last;
            if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out last) || last < 1 || last > MaxLast)
            {
                throw new AdminRefusal("bad_request", "--last 必须是 1 到 " + MaxLast + " 的整数");
            }
            return last;
        }

        // 失败的请求行返回要输出的字段；事件行、成功的请求和读不出的行返回 null。
        internal static Dictionary<string, object> Pick(string line)
        {
            Dictionary<string, object> row = AuditLogFiles.Row(line);
            object outcome;
            if (row == null || row.ContainsKey("event") || !row.ContainsKey("path")
                || !row.TryGetValue("outcome", out outcome) || "ok".Equals(outcome))
            {
                return null;
            }
            Dictionary<string, object> picked = new Dictionary<string, object>();
            foreach (string field in Fields)
            {
                object value;
                picked[field] = row.TryGetValue(field, out value) ? value : "";
            }
            return picked;
        }

        static List<object> Collect(string dir, int last)
        {
            List<object> found = new List<object>();
            foreach (string path in AuditLogFiles.NewestFirst(dir))
            {
                List<Dictionary<string, object>> rows =
                    AuditLogFiles.Tail<Dictionary<string, object>>(path, last - found.Count, Pick);
                rows.Reverse();
                foreach (Dictionary<string, object> row in rows)
                {
                    found.Add(row);
                }
                if (found.Count >= last)
                {
                    break;
                }
            }
            return found;
        }

        // startup-error.txt 是配置和启动校验的提示，服务启动成功后删除。
        static Dictionary<string, object> StartError()
        {
            if (!File.Exists(Paths.StartupError))
            {
                return null;
            }
            string text = File.ReadAllText(Paths.StartupError, Encoding.UTF8).Trim();
            Dictionary<string, object> error = new Dictionary<string, object>();
            error["time"] = File.GetLastWriteTimeUtc(Paths.StartupError)
                .ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
            error["message"] = text.Length > MaxStartText ? text.Substring(0, MaxStartText) : text;
            return error;
        }

        static string Text(Dictionary<string, object> body)
        {
            StringBuilder text = new StringBuilder();
            Dictionary<string, object> start = body["start_error"] as Dictionary<string, object>;
            if (start != null)
            {
                text.Append("启动错误 ").Append(start["time"]).Append(": ").Append(start["message"]).Append("\r\n");
            }
            List<object> errors = (List<object>)body["errors"];
            text.Append("失败请求 ").Append(errors.Count).Append(" 条");
            foreach (Dictionary<string, object> row in errors)
            {
                text.Append("\r\n").Append(row["ts"]).Append(' ').Append(row["path"]).Append(' ').Append(row["outcome"]);
            }
            return text.ToString();
        }
    }
}
