using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的蓝字发票附加字段部分：表体价税合计 isum 的取值校验（SaleGen.LineSum）、写进 DOM 时去掉 isum
    // （InvLineDom）、BodyCheck 之后的核对（SumKept）、保存后 iSum 核对（SalePins.SumProblem）；表头扩展自定义项
    // chdefineN 的收集、不进 DOM 与补写 SQL 形状。不连库。
    internal static class SaleInvSumSelfTest
    {
        public static void Run()
        {
            CheckLineSum();
            CheckDom();
            CheckKept();
            CheckSaved();
            CheckHeadPins();
        }

        static void CheckLineSum()
        {
            Expect("sum absent", SaleGen.LineSum(null) == 0m);
            Expect("sum decimal", SaleGen.LineSum(1.5m) == 1.5m);
            Expect("sum int", SaleGen.LineSum(2) == 2m);
            Expect("sum two dp", SaleGen.LineSum(12.34m) == 12.34m);
            Expect("sum max", SaleGen.LineSum(1000000000000m) == 1000000000000m);
            Bad("sum string", delegate { SaleGen.LineSum("1.5"); });
            Bad("sum bool", delegate { SaleGen.LineSum(true); });
            Bad("sum zero", delegate { SaleGen.LineSum(0); });
            Bad("sum negative", delegate { SaleGen.LineSum(-1.5m); });
            Bad("sum over", delegate { SaleGen.LineSum(1000000000000.01m); });
            Bad("sum three dp", delegate { SaleGen.LineSum(1.005m); });
            Bad("sum duplicate", delegate { SaleGen.LineSumOf(Map("isum", 100, "ISum", 200)); });
            Expect("sum of map", SaleGen.LineSumOf(Map("ISum", 1.5m, "quantity", 2)) == 1.5m
                && SaleGen.LineSumOf(Map("quantity", 2)) == 0m && SaleGen.LineSumOf(Map("isum", null)) == 0m);
            Expect("sum text", SaleGen.SumText(1.5m) == "1.50" && SaleGen.SumText(2m) == "2.00");
        }

        static void CheckDom()
        {
            Dictionary<string, object> fields = Map("source_line_id", 11, "quantity", 2, "ISum", 1.5m, "cbdefine1", "文本A", "cMemo", "m");
            Dictionary<string, object> dom = SaleGen.InvLineDom(fields);
            Expect("dom drops sum", !dom.ContainsKey("ISum") && !dom.ContainsKey("cbdefine1") && dom.ContainsKey("cMemo"));
            Expect("dom keeps source", fields.ContainsKey("ISum") && fields.ContainsKey("cbdefine1"));
            Expect("dom null", SaleGen.InvLineDom(null) == null);
        }

        static void CheckKept()
        {
            Expect("kept same", SaleGen.SumKept("1.5", "2.000000", 1.5m, 2m));
            Expect("kept dp", SaleGen.SumKept("1.50000000", "2", 1.5m, 2m));
            Expect("kept sum differs", !SaleGen.SumKept("1.51", "2", 1.5m, 2m));
            Expect("kept qty differs", !SaleGen.SumKept("1.5", "2.000001", 1.5m, 2m));
            Expect("kept empty", !SaleGen.SumKept("", "2", 1.5m, 2m));
        }

        static void CheckSaved()
        {
            List<InvPinLine> want = new List<InvPinLine>();
            want.Add(PinLine(11, 2m, 1.5m));
            want.Add(PinLine(21, 1m, 0m));
            List<Dictionary<string, object>> rows = new List<Dictionary<string, object>>();
            rows.Add(Map("AutoID", "9001", "iDLsID", "11", "q", "2.000000", "s", "1.504000"));
            rows.Add(Map("AutoID", "9002", "iDLsID", "21", "q", "1.000000", "s", "9.990000"));
            Expect("saved ok", SalePins.SumProblem(rows, want) == "");
            rows[0]["s"] = "1.506000";
            Expect("saved differs", SalePins.SumProblem(rows, want).Length > 0);
            rows[0]["s"] = "";
            Expect("saved missing", SalePins.SumProblem(rows, want).Length > 0);
            rows.RemoveAt(0);
            Expect("saved no row", SalePins.SumProblem(rows, want).Length > 0);
        }

        static void CheckHeadPins()
        {
            Dictionary<string, object> head = Map("chdefine1", "文本A", "cdefine1", "文本B", "cMemo", "m", "CHDEFINE12", 1.5m);
            SalePins pins = SalePins.Collect(SalePins.Invoice, head, null, false);
            Expect("head pins count", pins.Items.Count == 2);
            SalePin first = pins.Items[0];
            Expect("head pin path", first.Path == "head.chdefine1" && first.Value == "文本A" && first.SrcLine == 0);
            Expect("head pin table", first.Table == "SaleBillVouch_extradefine" && first.KeyColumn == "SBVID" && first.Explicit);
            Expect("head pin number", pins.Items[1].Column == "chdefine12" && pins.Items[1].Value == "1.5");
            Expect("head pin sql", SalePins.WriteSql(first).StartsWith(
                "IF EXISTS (SELECT 1 FROM [SaleBillVouch_extradefine] WHERE [SBVID]=?) UPDATE [SaleBillVouch_extradefine] SET [chdefine1]=?",
                StringComparison.Ordinal));
            Expect("head pin off dom", SalePins.OffDom(SalePins.Invoice, "chdefine1", true, true));
            Expect("head define on dom", !SalePins.OffDom(SalePins.Invoice, "cdefine1", true, false));
        }

        static InvPinLine PinLine(int src, decimal qty, decimal sum)
        {
            InvPinLine line = new InvPinLine();
            line.SrcLine = src;
            line.Qty = qty;
            line.Sum = sum;
            line.Fields = new Dictionary<string, object>();
            return line;
        }

        static Dictionary<string, object> Map(params object[] pairs)
        {
            Dictionary<string, object> map = new Dictionary<string, object>();
            for (int i = 0; i + 1 < pairs.Length; i += 2)
            {
                map[(string)pairs[i]] = pairs[i + 1];
            }
            return map;
        }

        delegate void Act();

        static void Bad(string name, Act act)
        {
            try
            {
                act();
            }
            catch (BridgeException ex)
            {
                Expect(name + " field=" + ex.Field, ex.Status == 400 && ex.Field == "lines.isum");
                return;
            }
            throw new InvalidOperationException("sale_inv_sum " + name);
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("sale_inv_sum " + name);
            }
        }
    }
}
