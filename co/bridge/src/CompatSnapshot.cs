using System.Collections.Generic;
using System.Globalization;
using System.Web.Script.Serialization;

namespace U8Co
{
    // 一次评估的不可变结果：健康检查片段、meta 的 summary、状态 JSON 的各部分都已算好。CompatState 在锁里只换这个引用，
    // 健康检查、meta、compat/status 直接读，不等任何 I/O。各部分发布后不再修改（响应体每次新建外层字典）。
    internal sealed class CompatSnapshot
    {
        public CompatEval Eval;
        public CompatInventory Latest;
        public CompatInventory Baseline;
        public bool ServerDone;
        public string ServerError;
        public string Summary;
        public string Health;
        object _baseline;
        List<object> _sections;
        List<object> _databases;
        List<object> _changes;
        bool _truncated;

        public static CompatSnapshot Empty()
        {
            return Build(new CompatEval(), new CompatInventory(), null, false, null);
        }

        public static CompatSnapshot Build(CompatEval eval, CompatInventory latest, CompatInventory baseline, bool serverDone,
            string serverError)
        {
            CompatSnapshot s = new CompatSnapshot();
            s.Eval = eval;
            s.Latest = latest;
            s.Baseline = baseline;
            s.ServerDone = serverDone;
            s.ServerError = serverError;
            s.Summary = eval.Summary;
            s.Health = HealthOf(eval, latest.CheckedAt);
            s._baseline = CompatView.BaselineOf(baseline);
            s._sections = CompatView.Sections(eval);
            s._databases = CompatView.Databases(eval);
            s._changes = CompatView.Changes(eval);
            s._truncated = eval.Changes.Count > CompatView.MaxChanges;
            return s;
        }

        // ,"compat":"…","compat_changes":n,"compat_checked_at":"…"|null。值经 JSON 序列化，不含账套信息。
        internal static string HealthOf(CompatEval eval, string checkedAt)
        {
            JavaScriptSerializer ser = new JavaScriptSerializer();
            return ",\"compat\":" + ser.Serialize(eval.Summary) + ",\"compat_changes\":"
                + eval.Changes.Count.ToString(CultureInfo.InvariantCulture)
                + ",\"compat_checked_at\":" + ser.Serialize(checkedAt);
        }

        public Dictionary<string, object> Status(bool detail)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["ok"] = true;
            body["summary"] = Summary;
            body["checked_at"] = Latest.CheckedAt;
            body["baseline"] = _baseline;
            body["sections"] = _sections;
            body["databases"] = _databases;
            body["changes"] = _changes;
            body["changes_truncated"] = _truncated;
            if (detail)
            {
                body["inventory"] = CompatView.Inventory(Eval);
            }
            return body;
        }
    }
}
