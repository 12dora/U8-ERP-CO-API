using System;
using System.Collections;
using System.Collections.Generic;

namespace U8Co
{
    // vouchers/load 的库存单据：每行并入 serials（该行在 ST_SNDetail_* 的序列号，按明细表主键排序）；没有序列号的行是空数组。
    // 表名只来自 StockSn 的登记，id 走参数。账套没有该明细表时什么也不加。
    internal static class StockSnRead
    {
        const string ExistsSql = "SELECT CASE WHEN OBJECT_ID(N'dbo.{0}', N'U') IS NULL THEN '0' ELSE '1' END AS ok";

        internal static ApiResult MergeLoad(object conn, VoucherKind kind, int id, ApiResult result)
        {
            Merge(conn, kind, id, result == null || result.Body == null ? null : result.Body["lines"] as IList);
            return result;
        }

        // 也用于预演的回滚前预览（DryRunPreview.Doc）：行上要有表体主键列。
        internal static void Merge(object conn, VoucherKind kind, int id, IList lines)
        {
            StockSnSpec spec = StockSn.Find(kind);
            if (spec == null || lines == null || lines.Count == 0 || !Exists(conn, spec))
            {
                return;
            }
            Attach(lines, Rows.Query(conn, Sql(spec), new object[] { id }, 100000), spec.BodyKey);
        }

        static bool Exists(object conn, StockSnSpec spec)
        {
            string ok = Rows.Scalar(conn, string.Format(ExistsSql, spec.Detail), new object[0]);
            return ok != null && ok.Trim() == "1";
        }

        // 单据的序列号明细行数（删除、修改的闸门用）。没有明细表为 0。
        internal static int Count(object conn, StockSnSpec spec, int id)
        {
            if (!Exists(conn, spec))
            {
                return 0;
            }
            string n = Rows.Scalar(conn, "SELECT count(*) FROM " + spec.Detail + " WHERE iVouchID=?", new object[] { id });
            return CoRows.AsId(n);
        }

        static string Sql(StockSnSpec spec)
        {
            string cols = spec.Transfer
                ? "cOutPosition AS position, cINPosition AS in_position"
                : "cPosition AS position";
            return "SELECT iVouchsID AS line_id, cInvSN AS sn, cBatch AS batch, " + cols + ", csnmemo AS memo FROM "
                + spec.Detail + " WITH (NOLOCK) WHERE iVouchID=? ORDER BY AutoID";
        }

        // 纯函数（--selftest 用）：rows 按 line_id 分到 lines（行主键列名 key，不分大小写）；每行都有 serials。
        internal static void Attach(IList lines, List<Dictionary<string, object>> rows, string key)
        {
            Dictionary<int, List<object>> byLine = new Dictionary<int, List<object>>();
            for (int i = 0; rows != null && i < rows.Count; i++)
            {
                int line = CoRows.AsId(CoRows.Col(rows[i], "line_id"));
                List<object> list;
                if (!byLine.TryGetValue(line, out list))
                {
                    list = new List<object>();
                    byLine[line] = list;
                }
                list.Add(Item(rows[i]));
            }
            for (int i = 0; i < lines.Count; i++)
            {
                Dictionary<string, object> line = lines[i] as Dictionary<string, object>;
                if (line == null)
                {
                    continue;
                }
                List<object> found;
                line[StockSn.Key] = byLine.TryGetValue(CoRows.AsId(CoRows.Col(line, key)), out found)
                    ? found : new List<object>();
            }
        }

        // 每个序列号：sn，另带非空的 batch、position（调拨另有 in_position）、memo。
        static Dictionary<string, object> Item(Dictionary<string, object> row)
        {
            Dictionary<string, object> item = new Dictionary<string, object>(StringComparer.Ordinal);
            item["sn"] = CoRows.Col(row, "sn");
            string[] extra = new string[] { "batch", "position", "in_position", "memo" };
            for (int i = 0; i < extra.Length; i++)
            {
                string value = CoRows.Col(row, extra[i]);
                if (value.Length > 0)
                {
                    item[extra[i]] = value;
                }
            }
            return item;
        }
    }
}
