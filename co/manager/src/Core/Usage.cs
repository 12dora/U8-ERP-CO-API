using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8CoManager
{
    public sealed class UsedOperation
    {
        public UsedOperation(string title, string calls)
        {
            Title = title;
            Calls = calls;
        }

        public string Title { get; private set; }
        public string Calls { get; private set; }
    }

    /// <summary>一个调用方在所选期间的调用情况。</summary>
    public sealed class CallerUsage
    {
        public CallerUsage()
        {
            Operations = new List<UsedOperation>();
        }

        /// <summary>null 表示没有通过认证的调用。</summary>
        public string Name { get; set; }

        public string Kind { get; set; }
        public string Calls { get; set; }
        public string Writes { get; set; }
        public string Failures { get; set; }
        public bool HasFailures { get; set; }
        public string LastCall { get; set; }
        public List<UsedOperation> Operations { get; private set; }
    }

    public sealed class FailedCall
    {
        public string Time { get; set; }
        public string Operation { get; set; }
        public string Reason { get; set; }
        public string Account { get; set; }
        public string Details { get; set; }
    }

    public interface IUsageCommands
    {
        /// <summary>没有启用调用记录时抛出代码为 UsageJson.NotConfigured 的错误。</summary>
        IList<CallerUsage> Callers(int days);

        IList<FailedCall> Failures(string caller, int days, int count);

        /// <summary>打开调用记录并重新启动 API 服务。</summary>
        void Enable();
    }

    /// <summary>u8co-api stats 的输出换成界面用的数据，纯函数。</summary>
    public static class UsageJson
    {
        public const string NotConfigured = "stats_not_configured";

        public static List<CallerUsage> Callers(JsonMap map)
        {
            return map.Maps("callers").ConvertAll<CallerUsage>(Caller);
        }

        static CallerUsage Caller(JsonMap map)
        {
            string name = map.Text("name");
            CallerUsage caller = new CallerUsage
            {
                Name = name, Kind = name == null ? "未通过认证" : Kind(map.Text("kind")), Calls = Count(map, "calls"), Writes = Count(map, "writes"),
                Failures = Count(map, "failures"), HasFailures = Count(map, "failures") != "0", LastCall = Hour(map.Time("last_call_at"))
            };
            foreach (JsonMap operation in map.Maps("operations"))
            {
                caller.Operations.Add(new UsedOperation(operation.Text("title") ?? operation.Text("endpoint"), Count(operation, "calls") + " 次"));
            }
            return caller;
        }

        static string Kind(string kind)
        {
            return kind == "key" ? "密钥" : kind == "oidc" ? "统一登录" : "其他";
        }

        static string Count(JsonMap map, string key)
        {
            long value;
            return long.TryParse(map.Text(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out value) ? value.ToString("#,##0", CultureInfo.InvariantCulture) : "0";
        }

        // 调用次数按小时汇总，时间只精确到小时。
        static string Hour(DateTime? utc)
        {
            return utc == null ? "" : utc.Value.ToLocalTime().ToString("yyyy-MM-dd HH", CultureInfo.InvariantCulture) + " 时";
        }

        /// <summary>某个调用方最近的至多 count 条失败；caller 为 null 时是没有通过认证的调用。</summary>
        public static List<FailedCall> Failures(JsonMap map, string caller, int count)
        {
            List<JsonMap> found = map.Maps("failures").FindAll(delegate(JsonMap x) { return x.Text("caller") == caller; });
            return found.GetRange(0, Math.Min(count, found.Count)).ConvertAll<FailedCall>(Failure);
        }

        static FailedCall Failure(JsonMap map)
        {
            DateTime? time = map.Time("time");
            string reason = map.Text("message") ?? ErrorTexts.Code(map.Text("code")) ?? map.Text("code") ?? map.Text("status");
            List<string> details = new List<string> { reason };
            Add(details, "", map.Text("hint"));
            Add(details, "操作员：", string.Join(Texts.Separator, map.List("operators") ?? new string[0]));
            Add(details, "错误代码：", map.Text("code"));
            Add(details, "接口：", map.Text("endpoint"));
            return new FailedCall
            {
                Time = time == null ? map.Text("time") : time.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                Operation = map.Text("title") ?? map.Text("endpoint"), Reason = reason, Account = string.Join(Texts.Separator, map.List("accounts") ?? new string[0]),
                Details = string.Join("\n", details.ToArray())
            };
        }

        static void Add(List<string> lines, string name, string value)
        {
            if (!string.IsNullOrEmpty(value))
            {
                lines.Add(name + value);
            }
        }
    }
}
