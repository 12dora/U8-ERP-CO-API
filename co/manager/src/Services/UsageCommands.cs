using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Web.Script.Serialization;

namespace U8CoManager
{
    /// <summary>u8co-api stats：各调用方的调用次数和最近的失败。</summary>
    public sealed class UsageCommands : IUsageCommands
    {
        const string StatsKey = "U8CO_STATS_DB";
        const int AllFailures = 500;
        const string AuditKey = "U8CO_AUDIT_DIR";
        readonly Installation _place;
        readonly ApiCommands _api;
        readonly IServiceControl _services;

        public UsageCommands(Installation place, ApiCommands api, IServiceControl services)
        {
            _place = place;
            _api = api;
            _services = services;
        }

        JsonMap Stats(string report, int days, params string[] more)
        {
            List<string> args = new List<string> { "stats", report, "--days", Number(days), "--json" };
            args.AddRange(more);
            return ApiCommands.Good(_api.Call(args, null));
        }

        static string Number(int value)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }

        public IList<CallerUsage> Callers(int days)
        {
            return UsageJson.Callers(Stats("callers", days));
        }

        public IList<FailedCall> Failures(string caller, int days, int count)
        {
            if (caller != null)
            {
                return UsageJson.Failures(Stats("recent", days, "--limit", Number(count), "--caller=" + caller), caller, count);
            }
            // 没有通过认证的调用没有名称可查，取全部失败再挑出来。
            return UsageJson.Failures(Stats("recent", days, "--limit", Number(AllFailures)), null, count);
        }

        // 只补缺少的设置；服务不能用新设置启动时放回。
        public void Enable()
        {
            JsonMap now = _api.Settings();
            Dictionary<string, object> added = new Dictionary<string, object>();
            Dictionary<string, object> undo = new Dictionary<string, object>();
            Add(now, StatsKey, Path.Combine(_place.ApiRoot, "data", "stats.db"), added, undo);
            Add(now, AuditKey, Path.Combine(_place.ApiRoot, "logs", "audit"), added, undo);
            _api.Set(new JavaScriptSerializer().Serialize(added));
            try
            {
                _services.Restart(ServiceKind.Api);
            }
            catch (ToolException)
            {
                _api.Set(new JavaScriptSerializer().Serialize(undo));
                _services.Restart(ServiceKind.Api);
                throw;
            }
        }

        static void Add(JsonMap now, string key, string value, Dictionary<string, object> added, Dictionary<string, object> undo)
        {
            if (string.IsNullOrEmpty(now.Text(key)))
            {
                added[key] = value;
                undo[key] = null;
            }
        }
    }
}
