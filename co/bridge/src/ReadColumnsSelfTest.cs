using System;
using System.Collections.Generic;
using System.Text;

namespace U8Co
{
    // --selftest 的读取字段与水位部分：生产订单列表的行版本（ListSince）和读取语句（SqlRead.LineSql）、组件视图不带的主表列
    // （LoadColumns）、质量单据的扩展自定义项表（SaleExtraRead.Find）。只跑纯函数，不连库。
    internal static class ReadColumnsSelfTest
    {
        const string Newer = " > CONVERT(binary(8), CONVERT(bigint, ?))";
        const string Plan = "mom_morder x WHERE x.MoId = h.MoId";
        const string Alloc = "mom_orderdetail d3 INNER JOIN mom_moallocate x ON x.MoDId = d3.MoDId WHERE d3.MoId = h.MoId";

        public static void Run()
        {
            CheckSince();
            CheckMoLines();
            CheckColumns();
            CheckExtra();
            CheckStable();
        }

        // 读取途中单据变了要整张重读；一直在变时带读取之前的版本。
        static void CheckStable()
        {
            Expect("unchanged", Stable(new string[] { "1", "1" }) == "read 1 version r1");
            Expect("changed once", Stable(new string[] { "1", "2", "2" }) == "read 2 version r2");
            Expect("always changing", Stable(new string[] { "1", "2", "3", "4" }) == "read 3 version 3");
        }

        // versions 依次是每次查到的行版本；返回读了几次和结果行上的版本（r<n> 是第 n 次读取带出的原值）。
        static string Stable(string[] versions)
        {
            int asked = 0;
            int reads = 0;
            ApiResult result = LoadColumns.Stable(
                delegate { return new List<Dictionary<string, object>> { Line("AutoID", "1", "rowufts", versions[asked++]) }; },
                delegate
                {
                    reads++;
                    Dictionary<string, object> body = new Dictionary<string, object>();
                    body["lines"] = new List<object>
                    {
                        Line("autoid", "1", "rowufts", "r" + reads), Line("autoid", "2", "rowufts", "r" + reads)
                    };
                    return ApiResult.Ok(body);
                }, "AutoID");
            List<object> lines = (List<object>)result.Body["lines"];
            bool last = asked == 4;
            Expect("new line", ((Dictionary<string, object>)lines[1]).ContainsKey("rowufts") != last);
            return "read " + reads + " version " + ((Dictionary<string, object>)lines[0])["rowufts"];
        }

        static Dictionary<string, object> Line(string key, string id, string column, string value)
        {
            Dictionary<string, object> row = new Dictionary<string, object>();
            row[key] = id;
            row[column] = value;
            return row;
        }

        static void CheckSince()
        {
            List<object> ps = new List<object>();
            string sql = List("{\"type\":\"production_order\",\"changed_since\":\"123\"}", ps);
            Expect("mo since params", Count(sql, '?') == ps.Count && ps.Count == 6);
            Expect("mo since detail", sql.Contains("d2.Ufts" + Newer));
            Expect("mo since plan", sql.Contains("OR EXISTS (SELECT 1 FROM " + Plan + " AND x.Ufts" + Newer + ")"));
            Expect("mo since alloc", sql.Contains("OR EXISTS (SELECT 1 FROM " + Alloc + " AND x.Ufts" + Newer + ")"));
            Expect("mo ufts", sql.Contains("(SELECT MAX(v.u) FROM (VALUES (CASE WHEN b.bu > h.Ufts THEN b.bu ELSE h.Ufts END), "
                + "((SELECT MAX(x.Ufts) FROM " + Plan + ")), ((SELECT MAX(x.Ufts) FROM " + Alloc + "))) v(u))"));
            List<object> kp = new List<object>();
            string keys = List("{\"type\":\"production_order\",\"keys_only\":true}", kp);
            Expect("mo keys ufts", keys.Contains("VALUES (") && !keys.Contains("EXISTS") && Count(keys, '?') == kp.Count);
            string other = List("{\"type\":\"sale_order\",\"changed_since\":\"123\"}", new List<object>());
            Expect("other kinds unchanged", !other.Contains("VALUES") && !other.Contains(" x WHERE"));
        }

        static void CheckMoLines()
        {
            string mo = SqlRead.LineSql(Kinds.Find("production_order"));
            Expect("mo lines", mo == "SELECT d.*, m.StartDate, m.DueDate FROM mom_orderdetail d LEFT JOIN mom_morder m "
                + "ON m.MoDId = d.MoDId WHERE d.MoId=? ORDER BY d.MoDId");
            string invoice = SqlRead.LineSql(Kinds.Find("purchase_invoice"));
            Expect("invoice lines", invoice.StartsWith("SELECT * FROM PurBillVouchs WHERE ", StringComparison.Ordinal));
        }

        static void CheckColumns()
        {
            string[] head;
            string[] line;
            Expect("po columns", LoadColumns.Of(Kinds.Find("purchase_order"), out head, out line)
                && head.Length == 0 && Array.IndexOf(line, "dUfts") == 0 && Array.IndexOf(line, "freceivedqty") > 0);
            Expect("rd columns", LoadColumns.Of(Kinds.Find("purchase_in"), out head, out line)
                && head[0] == "cPZID" && Array.IndexOf(line, "rowufts") >= 0 && Array.IndexOf(line, "chVencode") >= 0);
            Expect("sale out columns", LoadColumns.Of(Kinds.Find("sale_out"), out head, out line));
            Expect("no columns", !LoadColumns.Of(Kinds.Find("arrival"), out head, out line)
                && !LoadColumns.Of(Kinds.Find("transfer"), out head, out line)
                && !LoadColumns.Of(Kinds.Find("sale_order"), out head, out line));
            HashSet<string> have = new HashSet<string>(StringComparer.Ordinal);
            string[] ask = new string[] { "rowufts", "chVencode" };
            Expect("none present", LoadColumns.Select("rdrecords01", "AutoID", "ID", ask, have) == null);
            have.Add("rowufts");
            Expect("present only", LoadColumns.Select("rdrecords01", "AutoID", "ID", ask, have)
                == "SELECT [AutoID], CONVERT(varchar(20), CONVERT(bigint, [rowufts])) AS [rowufts] FROM [rdrecords01]"
                + " WHERE [ID]=?");
        }

        static void CheckExtra()
        {
            string[] t = SaleExtraRead.Find(Kinds.Find("qm_incoming_check"));
            Expect("qm extra", t != null && t[1] == "QMCHECKVOUCHER_extradefine" && t[2] == "ID"
                && t[3] == "QMCHECKVOUCHERS" && t[4] == "QMCHECKVOUCHERS_extradefine" && t[5] == "AUTOID" && t[6] == "ID");
            string[] names = new string[] { "qm_incoming_inspect", "qm_product_inspect", "qm_other_inspect",
                "qm_product_check", "qm_other_check", "qm_incoming_reject", "qm_product_reject" };
            for (int i = 0; i < names.Length; i++)
            {
                Expect("qm extra " + names[i], SaleExtraRead.Find(Kinds.Find(names[i])) != null);
            }
            Expect("no extra", SaleExtraRead.Find(Kinds.Find("purchase_order")) == null);
        }

        static string List(string json, List<object> ps)
        {
            return ListSql.Vouchers(ListArgs.Vouchers(Json.Parse(Encoding.UTF8.GetBytes(json))), ps, null);
        }

        static int Count(string text, char c)
        {
            int n = 0;
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] == c)
                {
                    n++;
                }
            }
            return n;
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException(name);
            }
        }
    }
}
