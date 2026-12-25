using System;
using System.Collections;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的一行多货位部分（明细行 positions）：取走与形状检查、合计与件数分摊、写后核对、有货位行的放行范围。
    // 不连库、不建 COM。
    internal static class StockPosLinesSelfTest
    {
        public static void Run()
        {
            CheckTake();
            CheckShape();
            CheckNested();
            CheckNums();
            CheckMatches();
            CheckSql();
            CheckMeta();
            CheckLocate();
        }

        static void CheckMeta()
        {
            string[] with = new string[] { "purchase_in", "other_in", "other_out", "sale_out", "material_out" };
            for (int i = 0; i < with.Length; i++)
            {
                True("pos meta create " + with[i], Listed(MetaWritable.Of(Kinds.Find(with[i])), "create"));
                True("pos meta update " + with[i], Listed(MetaWritable.Of(Kinds.Find(with[i])), "update"));
            }
            True("pos meta update product_in", Listed(MetaWritable.Of(Kinds.Find("product_in")), "update"));
            True("pos meta transfer", !Listed(MetaWritable.Of(Kinds.Find("transfer")), "create"));
        }

        static bool Listed(Dictionary<string, object> writable, string op)
        {
            Dictionary<string, object> spec = (Dictionary<string, object>)writable[op];
            Dictionary<string, object> lines = (Dictionary<string, object>)spec["lines"];
            return Array.IndexOf((string[])lines["exact"], StockPosRead.Key) >= 0;
        }

        static void CheckTake()
        {
            WorkItem item = new WorkItem();
            item.Lines = new object[]
            {
                Row("cinvcode", "I1", "iquantity", 5, "Positions", Bins("P1", 2, "P2", 3)),
                Row("cinvcode", "I2", "iquantity", 1, "cposition", "P1"),
                Row("op", "update", "line_id", 7, "positions", Bins("P1", 1))
            };
            StockPosPlan plan = StockPosReq.Take(item);
            Dictionary<string, object> first = (Dictionary<string, object>)item.Lines[0];
            True("pos taken", plan != null && plan.At(0).Length == 2 && plan.At(1) == null && plan.At(2).Length == 1);
            True("pos key removed", !first.ContainsKey("Positions") && (string)first["cposition"] == "P1");
            True("pos update keeps cposition absent", !((Dictionary<string, object>)item.Lines[2]).ContainsKey("cposition"));
            item.Lines = new object[] { Row("cinvcode", "I2", "iquantity", 1) };
            True("pos none", StockPosReq.Take(item) == null);
            item.GenSources = new GenSource[] { Source(Row("quantity", 2, "positions", Bins("P1", 1, "P2", 1))), Source(Row("quantity", 1)) };
            plan = StockPosReq.Take(item);
            True("pos paths", plan.Paths[0] == "sources.0.lines.0.positions" && plan.Paths[1] == null);
            True("pos sources", plan.Lines.Length == 2 && plan.At(0).Length == 2 && plan.At(1) == null);
        }

        static void CheckShape()
        {
            Bad("sum", Row("iquantity", 6, "positions", Bins("P1", 2, "P2", 3)), "lines.0.positions");
            Bad("generate sum", Row("quantity", 6, "positions", Bins("P1", 2, "P2", 3)), "lines.0.positions");
            Bad("both", Row("cposition", "P1", "positions", Bins("P1", 2)), "lines.0.positions");
            WorkItem serials = new WorkItem();
            serials.Lines = new object[] { Row("iquantity", 1, "positions", Bins("P1", 1)) };
            serials.Serials = new StockSnPlan();
            serials.Serials.Lines = new string[][] { new string[] { "S1" } };
            Refused("pos serials", "lines.0.positions", delegate { StockPosReq.Take(serials); });
            serials.Path = StockSnReq.UpdatePath;
            serials.Lines = new object[] { Row("op", "update", "positions", Bins("P1", 1)) };
            True("pos serials one bin on update", StockPosReq.Take(serials).At(0).Length == 1);
            serials.Lines = new object[] { Row("op", "update", "positions", Bins("P1", 1, "P2", 1)) };
            Refused("pos serials many bins on update", "lines.0.positions", delegate { StockPosReq.Take(serials); });
            serials.Serials.Lines[0] = new string[0];
            serials.Lines = new object[] { Row("op", "update", "positions", Bins("P1", 1, "P2", 1)) };
            True("pos cleared serials", StockPosReq.Take(serials).At(0).Length == 2);
            Bad("empty", Row("positions", new ArrayList()), "lines.0.positions");
            Bad("repeat", Row("positions", Bins("P1", 2, "p1", 3)), "lines.0.positions.1.cposcode");
            Bad("zero", Row("positions", Bins("P1", 0)), "lines.0.positions.0.iquantity");
            Bad("direction", Row("positions", Bins("P1", 2, "P2", -1)), "lines.0.positions.1");
            Bad("no code", Row("positions", Bins("", 2)), "lines.0.positions.0.cposcode");
            Bad("unknown key", Row("positions", new ArrayList(new object[] { Row("cposcode", "P1", "iquantity", 1, "cmemo", "x") })),
                "lines.0.positions.0.cmemo");
            Bad("same key", Row("positions", new ArrayList(new object[] { Row("cposcode", "P1", "CPosCode", "P2", "iquantity", 1) })),
                "lines.0.positions.0.CPosCode");
            Bad("too many", Row("positions", Bins("P1", "1000000000001")), "lines.0.positions.0.iquantity");
            Refused("pos same", "x.1.cbatch", delegate
            {
                StockPosRec[] two = StockPosReq.Parse(Bins("P1", 1, "P2", 1), "x");
                two[1].Same["cbatch"] = "B";
                StockPosReq.RequireSame(two, delegate(string name) { return "A"; }, "x");
            });
            Bad("decimals", Row("positions", new ArrayList(new object[] { Row("cposcode", "P1", "iquantity", "1.0000001") })),
                "lines.0.positions.0.iquantity");
            StockPosReq.RequireSum(StockPosReq.Parse(Bins("P1", 2, "P2", 3), "x"), -5m, "x");
        }

        static void CheckNested()
        {
            for (int i = 0; i < StockPosReq.KindNames.Length; i++)
            {
                True("pos nested " + StockPosReq.KindNames[i],
                    NestedFields.Allowed(Kinds.Find(StockPosReq.KindNames[i]), false, "positions", new ArrayList()));
            }
            True("pos nested transfer", !NestedFields.Allowed(Kinds.Find("transfer"), false, "positions", new ArrayList()));
        }

        // 没给件数按数量累计比例分摊；红字行带负号；给了件数要对上明细行。
        static void CheckNums()
        {
            decimal?[] nums = StockPosLines.Nums(Target(3m, "1", Bins("P1", 1, "P2", 2)));
            True("pos nums split", nums[0] == 0.333333m && nums[1] == 0.666667m);
            nums = StockPosLines.Nums(Target(0.000004m, "0.000002", Bins("P1", "0.000001", "P2", "0.000001", "P3", "0.000001", "P4", "0.000001")));
            True("pos nums sign", Array.TrueForAll(nums, delegate(decimal? n) { return n.Value >= 0m; })
                && nums[0] + nums[1] + nums[2] + nums[3] == 0.000002m);
            nums = StockPosLines.Nums(Target(-4m, "-2", Bins("P1", 1, "P2", 3)));
            True("pos nums red", nums[0] == -0.5m && nums[1] == -1.5m);
            StockPosTarget red = Target(-4m, "", Bins("P1", 1, "P2", 3));
            nums = StockPosLines.Nums(red);
            True("pos nums none", nums[0] == null && nums[1] == null && StockPosLines.Signed(red, red.Recs[1]) == -3m);
            ArrayList given = new ArrayList(new object[] { Row("cposcode", "P1", "iquantity", 4, "inum", 1) });
            Refused("pos nums differ", "x", delegate { StockPosLines.Nums(Target(4m, "2", given)); });
            Refused("pos nums without", "x", delegate { StockPosLines.Nums(Target(4m, "", given)); });
        }

        static void CheckMatches()
        {
            StockPosTarget target = Target(5m, "", Bins("P1", 2, "P2", 3));
            List<Dictionary<string, object>> rows = new List<Dictionary<string, object>>();
            rows.Add(Row("pos", "p2", "qty", "3.000000", "flag", "1"));
            True("pos match short", !StockPosTemp.Matches(rows, target, 1));
            rows.Add(Row("pos", "P1", "qty", "2", "flag", "1"));
            True("pos match", StockPosTemp.Matches(rows, target, 1));
            True("pos match direction", !StockPosTemp.Matches(rows, target, 0));
            rows[1]["num"] = "1";
            True("pos match num", !StockPosTemp.Matches(rows, target, 1));
        }

        static void CheckSql()
        {
            for (int i = 0; i < StockPosReq.KindNames.Length; i++)
            {
                VoucherKind kind = Kinds.Find(StockPosReq.KindNames[i]);
                string sql = StockPosTemp.NewSql(kind);
                int columns = sql.Substring(0, sql.IndexOf(')')).Split(',').Length;
                True("pos sql " + kind.Name, sql.IndexOf("FROM " + kind.BodyTable + " b", StringComparison.Ordinal) > 0
                    && sql.Split('?').Length == 7 && columns == 41);
            }
        }

        // 新增行按行号对应，与主键次序无关；对不上或行数不符 409。
        static void CheckLocate()
        {
            StockPosTarget target = Target(2m, "", Bins("P1", 1, "P2", 1));
            target.Order = 2;
            List<StockPosTarget> list = new List<StockPosTarget> { target };
            List<StockBodyLine> sent = new List<StockBodyLine> { NewRow(0, 2), NewRow(0, 1) };
            List<StockBodyLine> fresh = new List<StockBodyLine> { NewRow(21, 2), NewRow(22, 1) };
            StockPosEdit.Locate(list, 2, sent, fresh);
            True("pos new row by row number", target.Line == 22);
            fresh[1].RowNo = 2;
            Mismatch("pos new row ambiguous", "x", delegate { StockPosEdit.Locate(list, 2, sent, fresh); });
            fresh.RemoveAt(1);
            Mismatch("pos new row count", null, delegate { StockPosEdit.Locate(list, 2, sent, fresh); });
        }

        static StockBodyLine NewRow(int line, int rowNo)
        {
            StockBodyLine row = new StockBodyLine();
            row.Line = line;
            row.RowNo = rowNo;
            row.Inv = "A";
            row.Sources = new string[0];
            return row;
        }

        static void Mismatch(string name, string field, Action act)
        {
            try
            {
                act();
            }
            catch (BridgeException ex)
            {
                True(name, ex.Status == 409 && ex.Code == "state_mismatch" && ex.Field == field);
                return;
            }
            throw new Exception(name);
        }

        static GenSource Source(Dictionary<string, object> row)
        {
            GenSource source = new GenSource();
            source.Lines = new object[] { row };
            return source;
        }

        static StockPosTarget Target(decimal qty, string num, ArrayList bins)
        {
            StockPosTarget target = new StockPosTarget();
            target.At = "x";
            target.Qty = qty;
            target.Num = num;
            target.Recs = StockPosReq.Parse(bins, "x");
            return target;
        }

        static ArrayList Bins(params object[] pairs)
        {
            ArrayList list = new ArrayList();
            for (int i = 0; i < pairs.Length; i += 2)
            {
                list.Add(Row("cposcode", pairs[i], "iquantity", pairs[i + 1]));
            }
            return list;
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

        static void Bad(string name, Dictionary<string, object> row, string field)
        {
            WorkItem item = new WorkItem();
            item.Lines = new object[] { row };
            Refused("pos " + name, field, delegate { StockPosReq.Take(item); });
        }

        static void Refused(string name, string field, Action act)
        {
            try
            {
                act();
            }
            catch (BridgeException ex)
            {
                True(name + " field " + ex.Field, ex.Status == 400 && ex.Field == field);
                return;
            }
            throw new Exception(name);
        }

        static void True(string name, bool ok)
        {
            if (!ok)
            {
                throw new Exception("StockPosLinesSelfTest: " + name);
            }
        }
    }
}
