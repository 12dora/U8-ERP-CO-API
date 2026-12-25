using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest：生产订单新增的请求解析（可选字段、子件、混用规则）、辅计量核对和找回时的子件、字段比对，不连库。
    internal static class MoCreateReqSelfTest
    {
        public static void Run()
        {
            CheckLine();
            CheckComps();
            CheckRefused();
            CheckMix();
            CheckAux();
            CheckLost();
            CheckLostTypes();
        }

        static void CheckLine()
        {
            Dictionary<string, object> row = Line();
            MoLine line = One(row);
            True("mo default class", line.MoClass == MoLine.Standard && line.MoType == "" && line.Cells.Items.Count == 0);
            row["mo_class"] = 2;
            row["Mo_Lot"] = " L1 ";
            row["define26"] = 1.5m;
            row["free3"] = "";
            line = One(row);
            True("mo nonstd", line.MoClass == MoLine.NonStandard && line.Cells.Text("mo_lot") == "L1");
            True("mo define", line.Cells.Has("define26") && !line.Cells.Has("free3"));
            Dictionary<string, object> head = Map("define1", "a", "define5", 3);
            MoCreateAsk ask = MoCreateReq.Parse(head, new object[] { Line() });
            True("mo head define", ask.Cells.Text("define1") == "a" && 3.Equals(ask.Cells.Get("define5")));
        }

        static void CheckComps()
        {
            Dictionary<string, object> row = Line();
            row["components"] = new object[]
            {
                Map("inv_code", "M001", "qty", 5),
                Map("inv_code", "M002", "base_qty_n", 1, "base_qty_d", 3, "start_dem_date", "2026-01-20"),
                Map("inv_code", "M003", "qty", 2, "fv_flag", 0, "sort_seq", 99)
            };
            List<MoCompLine> comps = One(row).Comps;
            True("mo comp seq", comps[0].Seq == 10 && comps[1].Seq == 20 && comps[2].Seq == 99);
            // 只给 qty：变动用量为 qty / 行数量，固定用量为 qty / 1；需求日期缺省取开工日期。
            True("mo comp usage", Dec(comps[0], "base_qty_n") == 5m && Dec(comps[0], "base_qty_d") == 10m);
            True("mo comp fixed", Dec(comps[2], "base_qty_n") == 2m && Dec(comps[2], "base_qty_d") == 1m);
            True("mo comp date", comps[0].Cells.Text("start_dem_date") == "2026-01-15"
                && comps[1].Cells.Text("start_dem_date") == "2026-01-20");
            True("mo comp base only", comps[1].Qty == 0m);
        }

        static void CheckRefused()
        {
            Bad("lines.0.mo_class", With(Line(), "mo_class", 3));
            Bad("lines.0.order_code", With(Line(), "order_code", "SO1"));
            Bad("lines.0.order_line", With(Line(), "order_line", 1));
            Bad("lines.0.change_rate", With(Line(), "change_rate", 2));
            Bad("lines.0.bom_ident", With(With(Line(), "bom_version", 10), "bom_ident", "A"));
            Bad("lines.0.components", With(Line(), "components", new object[0]));
            Bad("lines.0.components.0.qty", Comp(Map("inv_code", "M001")));
            Bad("lines.0.components.0.op", Comp(Map("inv_code", "M001", "qty", 1, "op", "add")));
            Bad("lines.0.components.0.base_qty_d", Comp(Map("inv_code", "M001", "base_qty_n", 1)));
            Bad("lines.0.components.0.qty", Comp(Map("inv_code", "M001", "qty", 1, "aux_unit_code", "02")));
            Bad("lines.0.components.1.sort_seq",
                Comp(Map("inv_code", "M001", "qty", 1, "sort_seq", 20), Map("inv_code", "M002", "qty", 1)));
        }

        static void CheckMix()
        {
            Dictionary<string, object> comps = Comp(Map("inv_code", "M001", "qty", 1));
            Dictionary<string, object> bare = With(Line(), "mo_class", 2);
            True("mo mix nonstd", MoCreateReq.Parse(null, new object[] { comps, bare }).HasComps);
            Bad("lines.1.components", comps, Line());
            Bad("lines.1.components", comps, With(With(Line(), "mo_class", 2), "bom_version", 10));
        }

        static void CheckAux()
        {
            Dictionary<string, object> row = With(With(Line(), "aux_unit_code", "02"), "aux_qty", 5);
            MoCreateSql.AuxFits(One(row), false, 2m, 2);
            Fails("mo aux qty", One(row), false, 3m);
            row["change_rate"] = 2;
            Fails("mo aux fixed rate", One(row), false, 3m);
            // 浮动换算率用请求的换算率；没给时由 U8 反算，不核对。
            MoCreateSql.AuxFits(One(row), true, 3m, 2);
            row.Remove("change_rate");
            MoCreateSql.AuxFits(One(row), true, 3m, 2);
        }

        static void CheckLost()
        {
            Dictionary<string, object> row = Comp(Map("inv_code", "M002", "qty", 1, "sort_seq", 20), Map("inv_code", "M001", "qty", 1, "sort_seq", 10));
            MoCreateAsk ask = MoCreateReq.Parse(null, new object[] { row });
            List<Dictionary<string, object>> found = new List<Dictionary<string, object>>();
            found.Add(Found("10", "m001"));
            True("mo lost comps short", !MoCreateLost.SameComps(found, ask));
            found.Add(Found("20", "M002"));
            True("mo lost comps", MoCreateLost.SameComps(found, ask));
            found[1]["Qty"] = "50.000000";
            True("mo lost comps qty", !MoCreateLost.SameComps(found, ask));
            found[1] = Found("20", "M002");
            found[1]["StartDemDate"] = "2026-01-16 00:00:00.000";
            True("mo lost comps date", !MoCreateLost.SameComps(found, ask));
            found[1] = Found("20", "M002");
            found.Add(Found("30", "M003"));
            True("mo lost comps more", !MoCreateLost.SameComps(found, ask));
            MoLine line = One(With(With(With(Line(), "mo_lot", "L1"), "order_type", 1), "order_code", "SO1"));
            True("mo lost cells", !MoCreateLost.SameCells(Map("MoLotCode", "L2", "OrderType", "1", "OrderCode", "SO1"), line.Cells));
            // 未登记在请求里的列不比。
            True("mo lost cells same", MoCreateLost.SameCells(Map("MoLotCode", "l1", "OrderType", "1", "OrderCode", "SO1", "ReasonCode", "X"), line.Cells));
        }

        // 数、日期按值比；没有对应列的字段核对不了，不认。
        static void CheckLostTypes()
        {
            MoLine line = One(With(With(Line(), "define26", 1.5), "define36", "2026-01-15"));
            True("mo lost types", MoCreateLost.SameCells(Map("Define26", "1.5000000000000000e+000", "Define36", "2026-01-15 00:00:00.000"), line.Cells));
            True("mo lost float", !MoCreateLost.SameCells(Map("Define26", "1.6000000000000001e+000", "Define36", "2026-01-15 00:00:00.000"), line.Cells));
            True("mo lost date", !MoCreateLost.SameCells(Map("Define26", "1.5000000000000000e+000", "Define36", ""), line.Cells));
            True("mo lost no column", !MoCreateLost.SameCells(Map(), One(With(Line(), "bom_version", 10)).Cells));
        }

        // 对应请求 M001 / M002、数量 1、行数量 10 的子件行。
        static Dictionary<string, object> Found(string seq, string inv)
        {
            return Map("line", "1", "seq", seq, "InvCode", inv, "Qty", "1.000000", "BaseQtyN", "1.000000", "BaseQtyD", "10.000000",
                "StartDemDate", "2026-01-15 00:00:00.000");
        }

        static decimal Dec(MoCompLine comp, string key)
        {
            return (decimal)comp.Cells.Get(key);
        }

        static MoLine One(Dictionary<string, object> row)
        {
            return MoCreateReq.Parse(null, new object[] { row }).Lines[0];
        }

        static Dictionary<string, object> Line()
        {
            return Map("inv_code", "P001", "qty", 10, "start_date", "2026-01-15", "due_date", "2026-01-25", "dept_code", "D901");
        }

        static Dictionary<string, object> Comp(params object[] comps)
        {
            return With(Line(), "components", comps);
        }

        static Dictionary<string, object> With(Dictionary<string, object> row, string key, object value)
        {
            row[key] = value;
            return row;
        }

        static Dictionary<string, object> Map(params object[] pairs)
        {
            Dictionary<string, object> map = new Dictionary<string, object>();
            for (int i = 0; i < pairs.Length; i += 2)
            {
                map[(string)pairs[i]] = pairs[i + 1];
            }
            return map;
        }

        static void Bad(string field, params object[] rows)
        {
            try
            {
                MoCreateReq.Parse(null, rows);
            }
            catch (BridgeException ex)
            {
                True("mo refused " + field + " got " + ex.Field, ex.Status == 400 && ex.Field == field);
                return;
            }
            throw new InvalidOperationException("mo accepted " + field);
        }

        static void Fails(string name, MoLine line, bool floating, decimal rate)
        {
            try
            {
                MoCreateSql.AuxFits(line, floating, rate, 2);
            }
            catch (BridgeException ex)
            {
                True(name, ex.Status == 400);
                return;
            }
            throw new InvalidOperationException(name);
        }

        static void True(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException(name);
            }
        }
    }
}
