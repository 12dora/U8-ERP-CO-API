using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace U8CoManager
{
    /// <summary>事件推送服务的配置、状态和脚本参数，纯函数。</summary>
    public static class EventsJson
    {
        public const string NoResult = "事件推送服务程序未返回结果。";
        const string HeadProblem = "出箱首条事件";
        const string FailedMark = " 次：";
        // 0.4.0 及更早的服务写「没有成功轮询」，之后写「未成功轮询」。
        const string Stale = "成功轮询";
        const int TypesShown = 2;

        // 状态里的问题以「账套/类型 」开头时，是某种单据的读取问题。
        static readonly Regex Named = new Regex("^([0-9]{3})/(\\S+) (.+)\\z", RegexOptions.CultureInvariant | RegexOptions.Singleline);

        /// <summary>config.json 的内容；operatorOf 按操作员文件的路径给出操作员编码。</summary>
        public static EventSettings Settings(JsonMap config, Func<string, string> operatorOf)
        {
            JsonMap publisher = config.Map("publisher");
            JsonMap push = config.Map("push");
            EventSettings settings = new EventSettings
            {
                Http = publisher != null && publisher.Text("kind") == "http", Url = push == null ? null : push.Text("url")
            };
            foreach (JsonMap account in config.Maps("accounts"))
            {
                settings.Accounts.Add(new EventAccount { Account = account.Text("acc"), Operator = operatorOf(account.Text("operator_file")) });
            }
            return settings;
        }

        /// <summary>是否开了状态地址：health.listen 没有写时用缺省地址，写成空的是关闭。配置读不出来时按开着处理。</summary>
        public static bool Listens(JsonMap config)
        {
            JsonMap health = config == null ? null : config.Map("health");
            string listen = health == null ? null : health.Text("listen");
            return listen == null || listen.Trim().Length > 0;
        }

        /// <summary>开了状态地址时 --health 的输出。没有得到服务的状态时，Failure 是原因。</summary>
        public static EventReport Live(string output, string error)
        {
            string text = (output ?? "").Trim();
            JsonMap map = JsonMap.Parse(text);
            if (IsReport(map))
            {
                return Report(map);
            }
            string[] problems = map == null ? null : map.List("problems");
            string reason = text.Length == 0 ? LastLine(error) ?? "服务正在运行，但状态地址无应答"
                : problems != null && problems.Length > 0 ? problems[0] : "状态地址未返回事件推送服务的状态，端口可能被其他程序占用";
            return new EventReport { Failure = reason };
        }

        /// <summary>status 命令的结果，内容取自状态库。live 是运行中的服务没有给出的状态，见 Live；没有运行或没有开状态地址为 null。</summary>
        public static EventReport Saved(string output, string error, bool running, EventReport live)
        {
            JsonMap map = JsonMap.Parse(output);
            if (!IsReport(map))
            {
                return new EventReport { Failure = LastLine(error) ?? NoResult };
            }
            EventReport report = Report(map);
            report.LiveFailure = live == null ? null : live.Failure;
            report.Stored = running ? map.Time("now") : null;
            return report;
        }

        static bool IsReport(JsonMap map)
        {
            return map != null && map.Integer("outbox_size") != null && map.List("problems") != null;
        }

        /// <summary>错误输出的最后一行；没有为 null。</summary>
        public static string LastLine(string text)
        {
            string[] lines = (text ?? "").Trim().Split('\n');
            string last = lines[lines.Length - 1].Trim();
            return last.Length == 0 ? null : last;
        }

        /// <summary>/healthz 或 status 命令的正文。</summary>
        public static EventReport Report(JsonMap map)
        {
            EventReport report = new EventReport { Waiting = map.Integer("outbox_size") ?? 0 };
            // 有 outbox_head 时以它为准：problems 里的文字可能说的是刚送达的上一个事件。
            bool structured = map.Keys.Contains("outbox_head");
            JsonMap head = map.Map("outbox_head");
            if (head != null)
            {
                report.Head = Head(head);
                report.PushError = (head.Integer("failures") ?? 0) > 0 ? head.Text("error") ?? "" : null;
            }
            ErrorList errors = new ErrorList();
            HashSet<string> failing = ReadTypes(map, report, errors);
            foreach (string problem in map.List("problems") ?? new string[0])
            {
                if (problem.StartsWith(HeadProblem, StringComparison.Ordinal))
                {
                    report.PushError = structured ? report.PushError : HeadError(problem);
                    continue;
                }
                report.HasProblems = true;
                AddProblem(errors, failing, problem);
            }
            report.HasProblems |= failing.Count > 0;
            report.Errors.AddRange(errors.Merge(TypesShown));
            return report;
        }

        static string HeadError(string problem)
        {
            int at = problem.IndexOf(FailedMark, StringComparison.Ordinal);
            return at < 0 ? problem : problem.Substring(at + FailedMark.Length);
        }

        static EventHead Head(JsonMap map)
        {
            return new EventHead
            {
                Account = map.Text("account"), Type = map.Text("type"), Code = map.Text("code"), Id = map.Text("id"), Kind = map.Text("kind"),
                Since = map.Time("created_at")
            };
        }

        // 返回最近一次读取失败的「账套/类型」。
        static HashSet<string> ReadTypes(JsonMap map, EventReport report, ErrorList errors)
        {
            HashSet<string> failing = new HashSet<string>();
            foreach (JsonMap row in map.Maps("types"))
            {
                string account = row.Text("account") ?? "";
                DateTime? read = row.Time("last_ok_at");
                DateTime known;
                if (read != null && (!report.LastRead.TryGetValue(account, out known) || known < read.Value))
                {
                    report.LastRead[account] = read.Value;
                }
                string error = row.Text("last_error");
                if (!string.IsNullOrEmpty(error))
                {
                    failing.Add(account + "/" + row.Text("type"));
                    errors.Add(account, row.Text("type"), EventTexts.ReadError(error), row.Time("last_poll_at"));
                }
            }
            return failing;
        }

        static void AddProblem(ErrorList errors, ICollection<string> failing, string problem)
        {
            Match match = Named.Match(problem);
            if (!match.Success)
            {
                errors.Add(null, null, problem, null);
                return;
            }
            // 已经列出读取失败的原因时，不再列「多久没有成功」。
            string name = match.Groups[1].Value + "/" + match.Groups[2].Value;
            if (!(failing.Contains(name) && problem.EndsWith(Stale, StringComparison.Ordinal)))
            {
                errors.Add(match.Groups[1].Value, match.Groups[2].Value, match.Groups[3].Value, null);
            }
        }

        /// <summary>按账套和原因合并，保持先后。</summary>
        sealed class ErrorList
        {
            sealed class Entry
            {
                public string Account;
                public string Text;
                public DateTime? Time;
                public readonly List<string> Types = new List<string>();
            }

            readonly List<Entry> _entries = new List<Entry>();

            public void Add(string account, string type, string text, DateTime? time)
            {
                Entry entry = _entries.Find(delegate(Entry x) { return x.Account == account && x.Text == text; });
                if (entry == null)
                {
                    entry = new Entry { Account = account, Text = text };
                    _entries.Add(entry);
                }
                if (type != null)
                {
                    entry.Types.Add(EventTexts.Type(type));
                }
                entry.Time = entry.Time == null || time > entry.Time ? time ?? entry.Time : entry.Time;
            }

            public List<EventError> Merge(int shown)
            {
                return _entries.ConvertAll<EventError>(delegate(Entry x)
                {
                    string all = string.Join(Texts.Separator, x.Types.ToArray());
                    return new EventError
                    {
                        Account = x.Account, Text = x.Text, AllTypes = all.Length == 0 ? null : all, Time = EventTexts.Time(x.Time),
                        Types = x.Types.Count <= shown ? all : x.Types[0] + "等 " + x.Types.Count + " 种"
                    };
                });
            }
        }

        /// <summary>服务程序的参数：运行 u8co-events 的一个命令。</summary>
        public static List<string> Run(Installation place, string command)
        {
            return new List<string> { "--root", place.EventsRoot, "--service-name", place.EventsService, "--run", command };
        }

        public static List<string> Health(Installation place)
        {
            return new List<string> { "--root", place.EventsRoot, "--service-name", place.EventsService, "--health" };
        }

        /// <summary>set-events.ps1 的参数；change 是要改的内容。</summary>
        public static List<string> Set(Installation place, params string[] change)
        {
            List<string> args = new List<string>(change);
            args.AddRange(new string[] { "-Root", place.EventsRoot, "-ServiceName", place.EventsService, "-BridgeRoot", place.HasBridge ? place.BridgeRoot : "none", "-Json" });
            return args;
        }

        /// <summary>设置文件的内容，经标准输入交给脚本：地址可能带令牌，不放在命令行。</summary>
        public static string Url(string url)
        {
            return JsonText.Write(new Dictionary<string, object> { { "push_url", (url ?? "").Trim() } });
        }

        public static string Account(EventLogin login)
        {
            Dictionary<string, object> row = new Dictionary<string, object>
            {
                { "acc", (login.Account ?? "").Trim() }, { "operator", (login.Operator ?? "").Trim() }, { "password", login.Password ?? "" }
            };
            string year = (login.Year ?? "").Trim();
            if (year.Length > 0)
            {
                row["year"] = year;
            }
            return JsonText.Write(new Dictionary<string, object> { { "accounts", new object[] { row } } });
        }
    }
}
