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

        const string LockHint = " WITH (UPDLOCK, HOLDLOCK)";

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
            Attach(lines, LineCap.QueryAll(conn, Sql(spec), new object[] { id }), spec.BodyKey);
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

        // 修改事务里读序列号之前调：按表头、表体、序列号明细（Old）的固定次序加更新锁并留到事务结束，读到之后别的会话换不了序列号
        // （换序列号要改表体的 iInvSNCount，个数和表头 ufts 都可能不变，核对不出来）。count 里取列，锁到数据行而不只是索引。
        internal static void Lock(object conn, VoucherKind kind, StockSnSpec spec, int id)
        {
            foreach (string sql in LockSql(kind, spec))
            {
                Rows.Scalar(conn, sql, new object[] { id });
            }
        }

        internal static string[] LockSql(VoucherKind kind, StockSnSpec spec)
        {
            return new string[]
            {
                "SELECT count(nullif(cMaker,N'')) FROM " + kind.HeadTable + LockHint + " WHERE " + kind.IdColumn + "=?",
                "SELECT count(nullif(cInvCode,N'')) FROM " + spec.BodyTable + LockHint + " WHERE " + spec.BodyFk + "=?"
            };
        }

        // 单据的仓库（调拨单为调出 / 调入），用来判断修改有没有换仓库。
        internal static string Warehouse(object conn, VoucherKind kind, StockSnSpec spec, int id)
        {
            string cols = spec.Transfer ? "isnull(cOWhCode,N'')+N'/'+isnull(cIWhCode,N'')" : "isnull(cWhCode,N'')";
            string wh = Rows.Scalar(conn, "SELECT " + cols + " FROM " + kind.HeadTable + " WHERE " + kind.IdColumn + "=?", new object[] { id });
            return (wh ?? "").Trim().ToUpperInvariant();
        }

        // 单据现有的序列号，按明细表主键排序；连同要原样写回的列。明细行加更新锁留到事务结束。读到的个数须与总数一致，不能少写回。
        internal static List<StockSnOld> Old(object conn, StockSnSpec spec, int id)
        {
            int count = Count(conn, spec, id);
            if (count == 0)
            {
                return new List<StockSnOld>();
            }
            List<string> cols = new List<string>(spec.Transfer ? new string[] { "cOutPosition", "cINPosition" } : new string[] { "cPosition" });
            cols.Add("csnmemo");
            for (int n = 1; n <= 10; n++)
            {
                cols.Add("cSNDefine" + n.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
            string sql = "SELECT iVouchsID AS line_id, cInvSN AS sn, " + string.Join(", ", cols.ToArray()) + " FROM " + spec.Detail
                + LockHint + " WHERE iVouchID=? ORDER BY AutoID";
            List<Dictionary<string, object>> rows = Rows.Query(conn, sql, new object[] { id }, count + 1);
            if (rows.Count != count)
            {
                throw new BridgeException(409, "state_mismatch", "单据的序列号正在变化，请重新读取后再改");
            }
            return rows.ConvertAll(delegate(Dictionary<string, object> row) { return OldOf(row, cols); });
        }

        // 写回的列原样保留，包括空白和空串；NULL 不写回（查询结果里没有这一列）。
        internal static StockSnOld OldOf(Dictionary<string, object> row, List<string> cols)
        {
            StockSnOld old = new StockSnOld();
            old.Line = CoRows.AsId(CoRows.Col(row, "line_id"));
            old.Sn = Values.Text(MfgReq.Raw(row, "sn"));
            old.Cells = new Dictionary<string, string>();
            foreach (string col in cols)
            {
                object value = MfgReq.Raw(row, col);
                if (value != null)
                {
                    old.Cells[col] = Values.Text(value);
                }
            }
            return old;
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
