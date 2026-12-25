using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的序列号状态（ListSnState）与单据历史（ListSnHistory）。不连库。
    internal static class ListSnSelfTest
    {
        public static void Run()
        {
            CheckStates();
            CheckStateSql();
            CheckStateFilters();
            CheckArgs();
            CheckHistorySql();
            CheckSources();
            CheckHistoryPaging();
            CheckDocSql();
            CheckHistoryPerm();
            CheckDocPerm();
            CheckDocType();
            CheckRoutes();
        }

        static void CheckStates()
        {
            Expect("state count", ListSnState.StateNames.Length == 16);
            Expect("state names", ListSnState.NameOf("0") == "不存在" && ListSnState.NameOf("2 ") == "在库"
                && ListSnState.NameOf("15") == "返工");
            Expect("state unknown", ListSnState.NameOf("16") == null && ListSnState.NameOf("-1") == null
                && ListSnState.NameOf(null) == null);
        }

        static void CheckStateSql()
        {
            List<object> ps = new List<object>();
            string sql = ListSnState.Build(ListSn.State(Body()), ps, null);
            Expect("state plain", sql.EndsWith("WHERE s.AutoID > ? ORDER BY s.AutoID", StringComparison.Ordinal));
            Expect("state page", ps.Count == 2 && (int)ps[0] == 101 && (int)ps[1] == 0);
            ps = new List<object>();
            sql = ListSnState.Build(ListSn.State(Body("sn", "SN1")), ps, null);
            Expect("state exact", sql.Contains(" AND s.cInvSN = ?") && !sql.Contains("LIKE") && (string)ps[2] == "SN1");
        }

        static void CheckStateFilters()
        {
            Dictionary<string, object> body = Body("sn_prefix", "A_%", "inv", "I0001", "wh", "W01", "position", "P1",
                "batch", "B1", "state", 0, "after", 7, "limit", 5);
            List<object> ps = new List<object>();
            string sql = ListSnState.Build(ListSn.State(body), ps, null);
            string[] parts = new string[]
            {
                " AND s.cInvSN LIKE ? ESCAPE '\\'", " AND s.cInvCode = ?", " AND s.cWhCode = ?",
                " AND s.cPosition LIKE ? ESCAPE '\\'", " AND s.cBatch = ?", " AND s.iSNState = ?"
            };
            foreach (string part in parts)
            {
                Expect("state filter" + part, sql.Contains(part));
            }
            Expect("state params", Count(sql) == ps.Count && ps.Count == 8 && (int)ps[0] == 6 && (int)ps[1] == 7);
            Expect("state values", (string)ps[2] == "A\\_\\%%" && (int)ps[7] == 0);
        }

        static void CheckArgs()
        {
            Refused("sn both", delegate { ListSn.State(Body("sn", "A", "sn_prefix", "A")); });
            Refused("state range", delegate { ListSn.State(Body("state", 16)); });
            Refused("state text", delegate { ListSn.State(Body("state", "2")); });
            Refused("limit", delegate { ListSn.State(Body("limit", 501)); });
            Refused("history without sn", delegate { ListSn.History(Body("inv", "I0001")); });
            Refused("history empty sn", delegate { ListSn.History(Body("sn", "")); });
            Refused("history after number", delegate { ListSn.History(Body("sn", "A", "after", 1)); });
            Refused("history after short", delegate { ListSn.History(Body("sn", "A", "after", "123")); });
            Refused("history after text", delegate { ListSn.History(Body("sn", "A", "after", new string('x', 41))); });
            Refused("history limit", delegate { ListSn.History(Body("sn", "A", "limit", 501)); });
            Refused("history limit type", delegate { ListSn.History(Body("sn", "A", "limit", true)); });
        }

        static readonly HashSet<string> StockTables = new HashSet<string> { "st_sndetail_otherin", "rdrecord08",
            "st_sndetail_tran", "transvouch", "st_sndetail_invposajust", "st_sndetail_qc" };

        static void CheckHistorySql()
        {
            List<object> ps = new List<object>();
            string sql = ListSnHistory.Build(ListSn.History(Body("sn", "SN1", "inv", "I0001")), StockTables, ps, null);
            Expect("history branches", Count(sql, " UNION ALL ") == 3 && Count(sql) == ps.Count && ps.Count == 9
                && (int)ps[0] == 101 && (string)ps[1] == "SN1" && (string)ps[2] == "I0001");
            Expect("history heads", sql.Contains("LEFT JOIN rdrecord08 m ON m.ID = d.iVouchID")
                && sql.Contains("m.dTVDate AS doc_date") && !sql.Contains("JOIN rdrecord34")
                && !sql.Contains("JOIN AdjustPVouch"));
            CheckTransferSql(sql);
        }

        static void CheckTransferSql(string sql)
        {
            Expect("history transfer", sql.Contains("d.cOutWhCode AS cWhCode, d.cInWhCode AS cInWhCode")
                && sql.Contains("d.cOutPosition AS position, d.cInPosition AS in_position, d.cInWhCode AS perm_in_wh"));
            Expect("history destination", Count(sql, "d.cWhCode AS perm_in_wh") == 3
                && Count(sql, "d.cInWhCode AS perm_in_wh") == 1);
            Expect("history order", sql.EndsWith(") u) t ORDER BY t.seek_key", StringComparison.Ordinal));
            Expect("history no table", ListSnHistory.Build(ListSn.History(Body("sn", "SN1")), new HashSet<string>(),
                new List<object>(), null) == null);
        }

        static void CheckSources()
        {
            foreach (SnStockSource source in ListSnSources.Stock)
            {
                Expect("history source " + source.Detail, source.Detail.StartsWith("ST_SNDetail_", StringComparison.Ordinal)
                    && !string.IsNullOrEmpty(source.Head));
            }
        }

        static void CheckHistoryPaging()
        {
            string cursor = "20260105" + "001" + "0000000007" + "0000000008" + "0000000009";
            List<object> ps = new List<object>();
            SnArgs args = ListSn.History(Body("sn", "SN1", "after", cursor, "limit", 2));
            string sql = ListSnHistory.Build(args, StockTables, ps, null);
            Expect("history cursor", sql.EndsWith(" WHERE t.seek_key > ? ORDER BY t.seek_key", StringComparison.Ordinal)
                && (int)ps[0] == 3 && (string)ps[ps.Count - 1] == cursor && Count(sql) == ps.Count
                && cursor.Length == ListSnHistory.CursorLength);
            List<Dictionary<string, object>> rows = new List<Dictionary<string, object>>();
            for (int i = 1; i <= 3; i++)
            {
                rows.Add(Body("source", "ST_SNDetail_OtherIN", "seek_key", "k" + i));
            }
            Dictionary<string, object> more = ListSnHistory.Page(rows, 2).Body;
            Expect("history next", (string)more["next"] == "k2" && ((List<object>)more["items"]).Count == 2);
            Dictionary<string, object> last = ListSnHistory.Page(rows, 3).Body;
            Expect("history last page", last["next"] == null && ((List<object>)last["items"]).Count == 3);
        }

        static HashSet<string> AllTables()
        {
            HashSet<string> tables = new HashSet<string>();
            foreach (object name in ListSnSources.Names())
            {
                tables.Add(((string)name).ToLowerInvariant());
            }
            return tables;
        }

        static void CheckDocSql()
        {
            List<object> ps = new List<object>();
            string sql = ListSnHistory.Build(ListSn.History(Body("sn", "SN1")), AllTables(), ps, null);
            Expect("doc branches", Count(sql, "FROM SA_SNDetail_Disp d") == 2 && sql.Contains("FROM SA_SNDetail_Bill d")
                && sql.Contains("FROM KC_SNDetail_Disp d") && sql.Contains("FROM mom_SNDetail d")
                && Count(sql) == ps.Count);
            Expect("doc red blue", sql.Contains(" AND " + ListKinds.BlueDispatch) && sql.Contains(" AND " + ListKinds.RedDispatch));
            HashSet<string> tables = AllTables();
            tables.Remove("mom_order");
            sql = ListSnHistory.Build(ListSn.History(Body("sn", "SN1")), tables, new List<object>(), null);
            Expect("doc table missing", !sql.Contains("mom_SNDetail"));
        }

        // 调拨调入仓库为空不能放行。
        static void CheckHistoryPerm()
        {
            List<object> ps = new List<object>();
            string sql = ListSnHistory.Build(ListSn.History(Body("sn", "SN1")), AllTables(), ps, Context());
            Expect("perm destination", sql.Contains(" AND s.cWhCode IN (?) AND s.perm_in_wh IN (?)")
                && !sql.Contains("LTRIM(RTRIM(s.perm_in_wh))") && Count(sql) == ps.Count);
            Expect("perm no voucher right", !sql.Contains("SA_SNDetail_") && !sql.Contains("KC_SNDetail_Disp")
                && !sql.Contains("mom_SNDetail"));
        }

        static void CheckDocPerm()
        {
            List<object> ps = new List<object>();
            string sql = ListSnHistory.Build(ListSn.History(Body("sn", "SN1")), AllTables(),
                ps, Context("SA03020104"));
            Expect("doc perm dispatch", Count(sql, "FROM SA_SNDetail_Disp d") == 1 && sql.Contains("FROM KC_SNDetail_Disp d")
                && !sql.Contains("SA_SNDetail_Bill") && !sql.Contains("mom_SNDetail"));
            Expect("doc perm rows", sql.Contains("h.cCusCode IN (?)") && sql.Contains("l.cWhCode IN (?)")
                && Count(sql) == ps.Count);
            sql = ListSnHistory.Build(ListSn.History(Body("sn", "SN1")), AllTables(), new List<object>(),
                Context("MO02001Q"));
            Expect("doc perm mo", sql.Contains("FROM mom_SNDetail d") && sql.Contains("l.WhCode")
                && !sql.Contains("SA_SNDetail_"));
        }

        // 现存量查询权限加上给定的单据查询权限；仓库、客户按数据权限控制。
        static WorkContext Context(params string[] funcs)
        {
            PermContext p = new PermContext();
            p.Acc = "999";
            p.Operator = "op001";
            p.Funcs.Add("ST020107_01");
            foreach (string func in funcs)
            {
                p.Funcs.Add(func);
            }
            Control(p, PermObj.Warehouse, "W01");
            Control(p, PermObj.Customer, "C900001");
            WorkContext ctx = new WorkContext();
            ctx.Item = new WorkItem();
            ctx.Item.Path = ListSn.HistoryPath;
            ctx.Item.Body = Body("sn", "SN1");
            ctx.Perm = p;
            return ctx;
        }

        static void Control(PermContext p, string obj, string code)
        {
            p.On.Add(obj);
            HashSet<string> codes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            codes.Add(code);
            p.Codes[obj] = codes;
            string[] modules = new string[] { PermModuleOptions.ST, PermModuleOptions.SA, PermModuleOptions.MO };
            foreach (string module in modules)
            {
                p.SetOption(module, obj, true);
            }
        }

        static void CheckDocType()
        {
            Dictionary<string, object> item = Body("source", "ST_SNDetail_OtherIN", "vouch_type", "08", "doc_code", "R1");
            Expect("doc type", ListSnHistory.DocType(item) == "other_in");
            item["vouch_type"] = "34";
            Expect("doc type opening", ListSnHistory.DocType(item) == ListPositionMoves.DocType("34"));
            item["doc_code"] = null;
            Expect("doc type unmatched", ListSnHistory.DocType(item) == null);
            item = Body("source", "SA_SNDetail_Disp", "vouch_type", "05", "doc_type", "dispatch", "doc_code", "D1");
            Expect("doc type dispatch", ListSnHistory.DocType(item) == "dispatch");
        }

        static void CheckRoutes()
        {
            Expect("serial paths", Requests.IsList(ListSn.StatePath) && Requests.IsList(ListSn.HistoryPath)
                && Requests.OpOf(ListSn.StatePath) == ListSn.StateOp
                && Requests.OpOf(ListSn.HistoryPath) == ListSn.HistoryOp);
            Expect("serial rules", Rule(ListSn.StatePath) == PermRegistry.ForKey("stock")
                && Rule(ListSn.HistoryPath) == PermRegistry.ForKey("stock_serial_history"));
        }

        static PermRule Rule(string path)
        {
            WorkItem item = new WorkItem();
            item.Path = path;
            return PermRegistry.IsRead(path) ? PermRegistry.Find(item) : null;
        }

        static Dictionary<string, object> Body(params object[] pairs)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            for (int i = 0; i + 1 < pairs.Length; i += 2)
            {
                body[(string)pairs[i]] = pairs[i + 1];
            }
            return body;
        }

        static int Count(string sql)
        {
            return Count(sql, "?");
        }

        static int Count(string text, string part)
        {
            return (text.Length - text.Replace(part, "").Length) / part.Length;
        }

        static void Refused(string name, Action run)
        {
            try
            {
                run();
            }
            catch (BridgeException ex)
            {
                Expect("refuse " + name, ex.Status == 400);
                return;
            }
            throw new InvalidOperationException("refuse " + name);
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("serial list " + name);
            }
        }
    }
}
