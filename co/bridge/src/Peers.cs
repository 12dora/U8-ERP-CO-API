using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace U8Co
{
    // --peers：最近 24 小时各台计算机与本服务的连接情况，取自审计日志。只读；结论由调用方按时间判断。
    internal static class Peers
    {
        public const string Mode = "--peers";
        const int Hours = 24;
        // 合计最多读这么多，大日志也在 2 秒以内；超出时只看较新的部分。
        const long MaxBytes = 32L * 1024 * 1024;
        const int MaxStrangers = 20;
        const string TimeFormat = "yyyy-MM-ddTHH:mm:ssZ";

        public static AdminResult Run(BridgeArgs opts)
        {
            AdminRoot.Require(opts);
            Dictionary<string, object> config = AdminRoot.ReadConfig();
            object clients;
            config.TryGetValue("allowedClients", out clients);
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["ok"] = true;
            try
            {
                PeerScan scan = new PeerScan(AdminRoot.List(clients), DateTime.UtcNow.AddHours(-Hours).ToString(TimeFormat, CultureInfo.InvariantCulture));
                Read(AdminRoot.LogDir(config), DateTime.Now.AddHours(-Hours), scan);
                body["peers"] = scan.Result(MaxStrangers);
            }
            catch (IOException ex)
            {
                throw new AdminRefusal("read_failed", "日志读取失败（" + ex.GetType().Name + "）");
            }
            return AdminResult.Done(body, Text((List<object>)body["peers"]));
        }

        // 从新到旧读按日文件。压缩只处理更早的日期，24 小时内的文件都未压缩。
        static void Read(string dir, DateTime since, PeerScan scan)
        {
            string oldest = "u8co-" + since.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".log";
            long left = MaxBytes;
            foreach (string path in AuditLogFiles.NewestFirst(dir))
            {
                string name = Path.GetFileName(path);
                if (string.Compare(name, oldest, StringComparison.OrdinalIgnoreCase) < 0 || left <= 0)
                {
                    return;
                }
                if (name.EndsWith(".log", StringComparison.OrdinalIgnoreCase))
                {
                    left -= AuditLogFiles.Each(path, left, scan.Take);
                    scan.NextFile();
                }
            }
        }

        static string Text(List<object> peers)
        {
            StringBuilder text = new StringBuilder("计算机 " + peers.Count + " 台");
            foreach (Dictionary<string, object> peer in peers)
            {
                Dictionary<string, object> problem = peer["problem"] as Dictionary<string, object>;
                text.Append("\r\n").Append(peer["address"]).Append((bool)peer["allowed"] ? "" : "（不在允许名单）");
                text.Append(" 最近请求 ").Append(peer["last_contact"] ?? "无").Append("，最近通过 ").Append(peer["last_accepted"] ?? "无");
                if (problem != null)
                {
                    text.Append("，最近未通过 ").Append(problem["time"]).Append(' ').Append(problem["kind"]);
                }
            }
            return text.ToString();
        }
    }

    // 按来源地址留下各类最近一行，扫完再解析：日志再大也只解析几行。
    internal sealed class PeerScan
    {
        // 定时探测的程序名后缀（api/u8co_api/co_client.py 的 WATCH_NAME）。
        const string WatchSuffix = "/watch";

        sealed class Lines
        {
            public string Contact;
            public string Accepted;
            public string Problem;
            public string Client;
            // u8co-api 的定时探测（不含别人临时触发的健康检查）。
            public string Probe;

            public void Merge(Lines older)
            {
                Contact = Contact ?? older.Contact;
                Accepted = Accepted ?? older.Accepted;
                Problem = Problem ?? older.Problem;
                Client = Client ?? older.Client;
                Probe = Probe ?? older.Probe;
            }
        }

        readonly List<string> _allowed = new List<string>();
        readonly string _since;
        // 已读完的较新文件，和正在读的文件。
        readonly Dictionary<string, Lines> _done = new Dictionary<string, Lines>(StringComparer.Ordinal);
        Dictionary<string, Lines> _file = new Dictionary<string, Lines>(StringComparer.Ordinal);

        public PeerScan(IList allowed, string since)
        {
            _since = since;
            foreach (object item in allowed)
            {
                string address = item as string;
                if (address != null && !_allowed.Contains(address))
                {
                    _allowed.Add(address);
                }
            }
        }

        // 完整的一行、在时间范围内、能归到一台计算机，而且说明与本服务的连接（账套维护路由用另一把密钥和名单，不算）。
        bool Counts(string line, string address, string auth)
        {
            if (!line.EndsWith("}", StringComparison.Ordinal) || address.Length == 0 || string.CompareOrdinal(Value(line, "ts"), _since) < 0)
            {
                return false;
            }
            string path = Value(line, "path");
            return (auth.Length > 0 || _allowed.Contains(address)) && !AccountOpsRoute.OwnsGet(path) && !AccountOpsRoute.OwnsPost(path);
        }

        // 文件内从旧到新，后来的行覆盖先来的。引号在 JSON 文本里都转义，"键":" 不会出现在字符串值中。
        public void Take(string line)
        {
            string address = Value(line, "ip");
            string auth = Value(line, "auth");
            if (!Counts(line, address, auth))
            {
                return;
            }
            Lines lines;
            if (!_file.TryGetValue(address, out lines))
            {
                lines = new Lines();
                _file[address] = lines;
            }
            lines.Contact = line;
            lines.Client = Value(line, "client").Length > 0 ? line : lines.Client;
            lines.Probe = IsProbe(line, auth) ? line : lines.Probe;
            lines.Accepted = auth == AuthCheck.Passed ? line : lines.Accepted;
            lines.Problem = auth.Length > 0 && auth != AuthCheck.Passed ? line : lines.Problem;
        }

        static bool IsProbe(string line, string auth)
        {
            return auth.Length > 0 && Value(line, "path") == "/u8co/v1/health"
                && Value(line, "client").EndsWith(WatchSuffix, StringComparison.Ordinal);
        }

        public void NextFile()
        {
            foreach (KeyValuePair<string, Lines> pair in _file)
            {
                Lines newer;
                if (_done.TryGetValue(pair.Key, out newer))
                {
                    newer.Merge(pair.Value);
                }
                else
                {
                    _done[pair.Key] = pair.Value;
                }
            }
            _file = new Dictionary<string, Lines>(StringComparer.Ordinal);
        }

        static string Value(string line, string key)
        {
            string mark = "\"" + key + "\":\"";
            int start = line.IndexOf(mark, StringComparison.Ordinal);
            if (start < 0)
            {
                return "";
            }
            start += mark.Length;
            int end = line.IndexOf('"', start);
            return end < 0 ? "" : line.Substring(start, end - start);
        }

        // 允许名单里的按名单顺序，没有请求的也列出；其余按最近请求从新到旧，最多 strangers 个。
        public List<object> Result(int strangers)
        {
            List<object> found = new List<object>();
            foreach (string address in _allowed)
            {
                Lines lines;
                found.Add(Peer(address, true, _done.TryGetValue(address, out lines) ? lines : new Lines()));
            }
            List<Dictionary<string, object>> others = new List<Dictionary<string, object>>();
            foreach (KeyValuePair<string, Lines> pair in _done)
            {
                if (!_allowed.Contains(pair.Key))
                {
                    others.Add(Peer(pair.Key, false, pair.Value));
                }
            }
            others.Sort(delegate(Dictionary<string, object> a, Dictionary<string, object> b)
            {
                return string.CompareOrdinal((string)b["last_contact"], (string)a["last_contact"]);
            });
            for (int i = 0; i < others.Count && i < strangers; i++)
            {
                found.Add(others[i]);
            }
            return found;
        }

        static Dictionary<string, object> Peer(string address, bool allowed, Lines lines)
        {
            Dictionary<string, object> peer = new Dictionary<string, object>();
            peer["address"] = address;
            peer["allowed"] = allowed;
            peer["last_contact"] = Field(lines.Contact, "ts");
            peer["last_accepted"] = Field(lines.Accepted, "ts");
            peer["last_probe"] = Field(lines.Probe, "ts");
            string client = Field(lines.Client, "client") as string;
            peer["client"] = client != null && client.EndsWith(WatchSuffix, StringComparison.Ordinal) ? client.Substring(0, client.Length - WatchSuffix.Length) : client;
            peer["problem"] = null;
            if (lines.Problem != null)
            {
                Dictionary<string, object> problem = new Dictionary<string, object>();
                problem["kind"] = Field(lines.Problem, "auth");
                problem["time"] = Field(lines.Problem, "ts");
                problem["skew"] = Field(lines.Problem, "skew");
                peer["problem"] = problem;
            }
            return peer;
        }

        static object Field(string line, string key)
        {
            Dictionary<string, object> row = line == null ? null : AuditLogFiles.Row(line);
            object value;
            return row != null && row.TryGetValue(key, out value) ? value : null;
        }
    }
}
