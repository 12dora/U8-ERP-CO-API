using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // reports/uap/run 的响应体：列名原样用 U8 结果表的列名，行按列对齐。
    internal static class UapRunJson
    {
        public static Dictionary<string, object> Body(UapEntry e, UapPage page, bool cacheHit)
        {
            Dictionary<string, object> body = Reports.Body();
            Dictionary<string, object> report = new Dictionary<string, object>();
            report["id"] = e.Report.Id;
            report["menu"] = e.Report.Menu;
            report["sub"] = e.Report.Sub;
            report["name"] = e.Report.Name;
            report["function_id"] = e.FunctionId;
            body["report"] = report;
            body["view"] = e.ViewId;
            body["columns"] = Columns(e.Columns);
            List<object> rows = new List<object>(page.Rows.Count);
            for (int i = 0; i < page.Rows.Count; i++)
            {
                rows.Add(page.Rows[i]);
            }
            body["rows"] = rows;
            body["total"] = e.Total;
            body["cache_hit"] = cacheHit;
            body["expires_at"] = new DateTime(e.Expires, DateTimeKind.Utc).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
            if (e.Masked != null && e.Masked.Count > 0)
            {
                body[PermMask.Key] = new List<object>(e.Masked.ToArray());
            }
            return body;
        }

        static List<object> Columns(List<UapColumn> cols)
        {
            List<object> list = new List<object>(cols.Count);
            for (int i = 0; i < cols.Count; i++)
            {
                Dictionary<string, object> m = new Dictionary<string, object>();
                m["name"] = cols[i].Name;
                m["type"] = cols[i].Type;
                if (cols[i].Caption != null)
                {
                    m["caption"] = cols[i].Caption;
                }
                list.Add(m);
            }
            return list;
        }

        public static Dictionary<string, object> TimingJson(long loginWait, long getSql, long read)
        {
            Dictionary<string, object> m = new Dictionary<string, object>();
            m["login_wait_ms"] = Math.Max(0L, loginWait);
            m["getsql_ms"] = getSql;
            m["read_ms"] = read;
            return m;
        }

        // where 只在 debugWhere 打开时给；readonly_check 只在 verify_readonly 时给。
        public static void Extras(Dictionary<string, object> body, string where, Dictionary<string, object> readonlyCheck)
        {
            if (UapConfig.Current.DebugWhere && where != null)
            {
                body["where"] = where;
            }
            if (readonlyCheck != null)
            {
                body["readonly_check"] = readonlyCheck;
            }
        }
    }
}
