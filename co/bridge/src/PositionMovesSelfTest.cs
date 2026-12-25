using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的货位流水（ListPositionMoves）、现存量增量（ListStock）与单据读取的 positions（StockPosRead）。不连库。
    internal static class PositionMovesSelfTest
    {
        public static void Run()
        {
            CheckSql();
            CheckArgs();
            CheckRoute();
            CheckStockSince();
            CheckAttach();
            CheckPositionMask();
            CheckLatestDay();
        }

        // 字段权限按物理列名登记，单据读取里货位用别的响应键。
        static void CheckPositionMask()
        {
            PermContext p = new PermContext();
            p.Columns["0302"] = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "cPosition" };
            Dictionary<string, object> line = Row("cinvcode", "I0001");
            line["positions"] = new List<object> { Row("cposcode", "A1", "iquantity", "2") };
            line["serials"] = new List<object> { Row("sn", "SN1", "position", "A1") };
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["lines"] = new List<object> { line };
            WorkItem item = new WorkItem();
            item.Path = "/u8co/v1/vouchers/load";
            item.Type = Kinds.Find("other_out");
            PermMask.Mask(p, item.Path, PermColumnMap.Plan(item), body);
            Dictionary<string, object> bin = (Dictionary<string, object>)((List<object>)line["positions"])[0];
            Dictionary<string, object> serial = (Dictionary<string, object>)((List<object>)line["serials"])[0];
            Expect("position masked", bin["cposcode"] == null && (string)bin["iquantity"] == "2"
                && serial["position"] == null && (string)serial["sn"] == "SN1");
        }

        static void CheckLatestDay()
        {
            Expect("latest day", ListSql.CheckDate("9999-12-30", "date_to") == "9999-12-30"
                && GlReq.OptDate("9999-12-30", "date_to") == "9999-12-30");
            Expect("list day", Rejects(delegate { ListSql.CheckDate("9999-12-31", "date_to"); }));
            Expect("report day", Rejects(delegate { GlReq.OptDate("9999-12-31", "date_to"); }));
            Expect("login day", Rejects(delegate { Requests.CheckDate("9999-12-31"); }));
        }

        static bool Rejects(Action call)
        {
            try
            {
                call();
            }
            catch (BridgeException ex)
            {
                return ex.Status == 400 && ex.Code == "bad_request";
            }
            return false;
        }

        static void CheckSql()
        {
            List<object> ps = new List<object>();
            string sql = ListPositionMoves.Build(Moves("wh", "W01", "position", "A1", "inv", "I0001", "batch", "B1",
                "doc_type", "other_out", "doc_id", 7, "date_from", "2026-01-01", "date_to", "2026-01-31",
                "changed_since", "12", "after", 3, "limit", 5), ps, null);
            Expect("params", Count(sql, '?') == ps.Count && ps.Count == 11);
            Expect("page", (int)ps[0] == 6 && (int)ps[1] == 3 && sql.EndsWith(" ORDER BY p.AutoID", StringComparison.Ordinal));
            Expect("prefix", ps.Contains("A1%") && sql.Contains("p.cPosCode LIKE ?"));
            Expect("doc", ps.Contains("09") && ps.Contains(7) && sql.Contains("p.RdID = ?"));
            Expect("since", sql.Contains("p.ufts > CONVERT(binary(8), CONVERT(bigint, ?))"));
            string plain = ListPositionMoves.Build(Moves(), new List<object>(), null);
            Expect("plain", plain.EndsWith("WHERE p.AutoID > ? ORDER BY p.AutoID", StringComparison.Ordinal));
            foreach (string key in ListPositionMoves.Keys)
            {
                Expect("column " + key, key == "doc_type" || plain.Contains(" AS " + key) || plain.Contains("p." + key));
            }
        }

        static void CheckArgs()
        {
            Expect("doc type name", ListPositionMoves.DocType("32") == "sale_out" && ListPositionMoves.DocType("19 ") == "position_adjust"
                && ListPositionMoves.DocType("zz") == null && ListPositionMoves.DocType(null) == null);
            Expect("doc_id alone", Refused("doc_id", 7));
            Expect("not stock type", Refused("doc_type", "sale_order"));
            Expect("bad position", Refused("position", "A\n") && Refused("position", new string('A', 41)));
            List<object> ps = new List<object>();
            string text = ListPositionMoves.Build(Moves("position", "一区_%[1"), ps, null);
            Expect("literal position", ps.Contains("一区\\_\\%\\[1%") && text.Contains("p.cPosCode LIKE ? ESCAPE '\\'"));
            Expect("reversed dates", Refused("date_from", "2026-02-01", "date_to", "2026-01-01"));
            Expect("bad date", Refused("date_from", "2026-13-01"));
        }

        static void CheckRoute()
        {
            string path = Requests.StockMovesPath;
            Expect("list path", Requests.IsList(path) && Requests.OpOf(path) == ListRoutes.MovesOp);
            ListRoutes.Check(Requests.OpOf(path), new Dictionary<string, object>());
            WorkItem item = new WorkItem();
            item.Path = path;
            Expect("perm rule", PermRegistry.IsRead(path) && PermRegistry.Find(item) == PermRegistry.ForKey("report:position_stock"));
        }

        static void CheckStockSince()
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["nonzero"] = true;
            const string Filter = "cs.iQuantity <> 0";
            Expect("nonzero", ListStock.Build(ListArgs.Stock(body), new List<object>(), null).Contains(Filter));
            body["changed_since"] = "5";
            Expect("nonzero since", ListStock.Build(ListArgs.Stock(body), new List<object>(), null).Contains(Filter));
            body.Remove("nonzero");
            Expect("since alone", !ListStock.Build(ListArgs.Stock(body), new List<object>(), null).Contains(Filter));
        }

        static void CheckAttach()
        {
            List<object> lines = new List<object> { Row("AutoID", "11"), Row("AutoID", "12") };
            List<Dictionary<string, object>> records = new List<Dictionary<string, object>>
            {
                Row("RdsID", "11", "cPosCode", "A1", "iQuantity", "2", "cBatch", "B1"),
                Row("rdsid", "11", "cposcode", "A2", "iquantity", "3", "cfree1", "")
            };
            StockPosRead.Attach(lines, records, "AutoID");
            Dictionary<string, object> first = (Dictionary<string, object>)lines[0];
            List<object> found = (List<object>)first[StockPosRead.Key];
            Dictionary<string, object> one = (Dictionary<string, object>)found[0];
            Dictionary<string, object> two = (Dictionary<string, object>)found[1];
            Expect("two positions", found.Count == 2 && (string)one["cposcode"] == "A1" && (string)two["iquantity"] == "3");
            Expect("blank omitted", one.ContainsKey("cbatch") && !two.ContainsKey("cbatch") && !two.ContainsKey("cfree1"));
            Expect("no record no key", !((Dictionary<string, object>)lines[1]).ContainsKey(StockPosRead.Key));
        }

        static Dictionary<string, object> Row(params object[] pairs)
        {
            Dictionary<string, object> row = new Dictionary<string, object>();
            for (int i = 0; i < pairs.Length; i += 2)
            {
                row[(string)pairs[i]] = pairs[i + 1];
            }
            return row;
        }

        static ListArgs Moves(params object[] pairs)
        {
            return ListArgs.PositionMoves(Row(pairs));
        }

        static bool Refused(params object[] pairs)
        {
            try
            {
                ListArgs.PositionMoves(Row(pairs));
            }
            catch (BridgeException ex)
            {
                return ex.Status == 400;
            }
            return false;
        }

        static int Count(string text, char c)
        {
            return text.Split(c).Length - 1;
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("position_moves " + name);
            }
        }
    }
}
