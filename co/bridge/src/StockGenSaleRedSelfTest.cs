using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的红字销售出库参照退货单（StockGenSaleRed）：来源登记、数量方向、按行解析、必须的批号（货位不必给），不连库、不建 COM。
    internal static partial class StockGen
    {
        internal static void SaleRedSelfTest()
        {
            VoucherKind kind = Kinds.Find("sale_out");
            RedExpect("sources", kind != null && kind.GenerateFrom == "dispatch"
                && Array.IndexOf(kind.Sources, SaleReturn.KindName) >= 0);
            WorkItem item = new WorkItem();
            RedExpect("blue default", !RedOut(item) && !RedOut(null));
            item.Source = Kinds.Find(SaleReturn.KindName);
            RedExpect("red source", RedOut(item));
            item.Source = Kinds.Find("dispatch");
            RedExpect("blue source", !RedOut(item));
            RedSignSelfTest();
            RedLinesSelfTest();
            RedNeedSelfTest();
            CheckSplitExtras();
            RedWholeSelfTest();
            RedLockSelfTest();
        }

        // 数量方向：来源取绝对值、出库带符号、回写按带符号增量核对，标题随方向。
        static void RedSignSelfTest()
        {
            RedExpect("src abs", SrcQty(-5m, -1) == 5m && SrcQty(5m, -1) == 5m && SrcQty(-5m, 1) == -5m);
            RedExpect("out sign", OutQty(-3m, -1) == 3m && OutQty(3m, -1) == -3m && OutQty(3m, 1) == 3m);
            RedExpect("signed moved", OutMoved(new decimal[] { 0m, 0m, 0m, -1m }, new decimal[] { 0m, 0m, 0m, 0m }, 1m, -1)
                && !OutMoved(new decimal[] { 0m, 0m, 0m, 1m }, new decimal[] { 0m, 0m, 0m, 0m }, 1m, -1)
                && OutMoved(new decimal[] { 0m, 0m, 0m, 3m }, new decimal[] { 0m, 0m, 0m, 1m }, 2m, 1)
                && OutMoved(new decimal[] { 0m, 0m, 0m, -2m }, new decimal[] { 0m, 0m, 0m, -2m }, 0m, -1));
            RedExpect("moved six digits", !OutMoved(new decimal[] { 0m, 0m, 0m, 1m }, new decimal[] { 0m, 0m, 0m, 0m }, 0.999999m, 1));
            RedExpect("title", SrcTitle(-1) == "退货单" && SrcTitle(1) == "发货单");
        }

        // 整单：红字每个有效应出行都要达到目标，蓝字整单照旧接受 U8 生成的数量。
        static void RedWholeSelfTest()
        {
            OutPart red = WholePart(-1);
            RedShort("whole short", red, new Dictionary<int, decimal>());
            RedShort("whole partial", red, RedQty(10, 2m));
            RedExpect("whole exact", !red.NeedTrim(RedQty(10, 3m)));
            RedExpect("whole excess", red.NeedTrim(RedQty(10, 5m)));
            RedExpect("excess six digits", red.NeedTrim(RedQty(10, 3.000001m)) && !red.NeedTrim(RedQty(10, 3.0000001m)));
            RedShort("short six digits", red, RedQty(10, 2.999999m));
            OutPart blue = WholePart(1);
            RedExpect("blue whole lenient", !blue.NeedTrim(new Dictionary<int, decimal>()) && !blue.NeedTrim(RedQty(10, 2m)));
        }

        static OutPart WholePart(int sign)
        {
            OutPart part = new OutPart();
            part.Sign = sign;
            part.Whole = true;
            part.Want = RedQty(10, 3m);
            return part;
        }

        static Dictionary<int, decimal> RedQty(int line, decimal qty)
        {
            Dictionary<int, decimal> map = new Dictionary<int, decimal>();
            map[line] = qty;
            return map;
        }

        static void RedShort(string name, OutPart part, Dictionary<int, decimal> made)
        {
            try
            {
                part.NeedTrim(made);
            }
            catch (BridgeException ex)
            {
                RedExpect(name, ex.Status == 409);
                return;
            }
            throw new InvalidOperationException("sale_out red " + name);
        }

        // 销售出库删除与生单共用 new:sale_out，删除也持本单键。
        static void RedLockSelfTest()
        {
            WorkItem del = new WorkItem();
            del.Type = Kinds.Find("sale_out");
            del.Path = "/u8co/v1/vouchers/delete";
            del.HasId = true;
            del.Id = 7;
            string[] keys = DocLocks.KeysOf(del);
            RedExpect("delete locks", Array.IndexOf(keys, "sale_out:7") >= 0 && Array.IndexOf(keys, "new:sale_out") >= 0);
        }

        // 退货行（已按绝对值读入）：数量 5、已出 2 → 剩余 3。
        static void RedLinesSelfTest()
        {
            Dictionary<int, decimal[]> open = new Dictionary<int, decimal[]>();
            open[10] = new decimal[] { 5m, 2m, 0m };
            open[11] = new decimal[] { 4m, 4m, 0m };
            open[12] = new decimal[] { 6m, 0m, 1m };
            Dictionary<int, decimal> left = Remaining(open);
            RedExpect("remaining", left.Count == 1 && left[10] == 3m);
            OutAsk ask = ParseOut(open, new object[] { RedMap("source_line_id", 10, "quantity", 3) });
            RedExpect("parse", ask.Want[10] == 3m && ask.ByLine[10][0].At == 0 && !ask.Any);
            RedRefused("over", open, RedMap("source_line_id", 10, "quantity", 4), 409);
            RedRefused("closed", open, RedMap("source_line_id", 12, "quantity", 1), 409);
        }

        static void RedNeedSelfTest()
        {
            Dictionary<string, object> lot = RedMap("inv", "A", "wh", "01", "batch", "", "invbatch", "1", "whpos", "0");
            RedNeedField("whole lot", lot, null, "lines");
            RedNeedField("line lot", lot, RedSpec(2, "", ""), "lines.2.cbatch");
            RedNeed(lot, RedSpec(0, "B1", ""));
            try
            {
                RedNeed(RedMap("inv", "SECRET-INV", "wh", "01", "batch", "", "invbatch", "1", "whpos", "0"), null);
            }
            catch (BridgeException ex)
            {
                RedExpect("no inv code", ex.Message.IndexOf("SECRET-INV", StringComparison.Ordinal) < 0);
            }
            RedNeed(RedMap("inv", "A", "wh", "01", "batch", "B0", "invbatch", "1", "whpos", "0"), null);
            Dictionary<string, object> pos = RedMap("inv", "A", "wh", "01", "batch", "", "invbatch", "0", "whpos", "1");
            RedNeed(pos, null);
            RedNeed(pos, RedSpec(1, "", ""));
            RedNeed(pos, RedSpec(0, "", "P1"));
        }

        // 拆行时按日期对应扩展自定义项；按货位展开的预检行带着日期。
        static void CheckSplitExtras()
        {
            OutSpec one = RedSpec(0, "B1", "");
            one.Made = "2026-01-01";
            one.Extra = RedMap("cbdefine1", "A");
            OutSpec two = RedSpec(1, "B1", "");
            two.Made = "2026-01-02";
            two.Extra = RedMap("cbdefine1", "B");
            OutAsk ask = new OutAsk();
            ask.ByLine[10] = new List<OutSpec>(new OutSpec[] { one, two });
            OutRow row = new OutRow();
            row.Qty = 1m;
            row.Batch = "B1";
            row.Pos = "";
            row.Made = "2026-01-02";
            row.Valid = "";
            RedExpect("extras by date", MatchOutSpec(ask, 10, row) == two);
            row.Made = "2026-01-03";
            bool refused = false;
            try
            {
                MatchOutSpec(ask, 10, row);
            }
            catch (BridgeException ex)
            {
                refused = ex.Status == 409;
            }
            RedExpect("extras ambiguous", refused);
            StockPosRec bin = new StockPosRec();
            bin.Pos = "P1";
            bin.Qty = 1m;
            two.Bins = new StockPosRec[] { bin };
            RedExpect("bin dates", PerBin(two)[0].Made == "2026-01-02" && PerBin(two)[0].Dated);
            OutSpec plain = RedSpec(0, "", "");
            plain.Bins = two.Bins;
            RedExpect("bin undated", !PerBin(plain)[0].Dated);
        }

        static OutSpec RedSpec(int at, string batch, string pos)
        {
            OutSpec spec = new OutSpec();
            spec.At = at;
            spec.Line = 10;
            spec.Qty = 1m;
            spec.Batch = batch;
            spec.Pos = pos;
            return spec;
        }

        static void RedNeedField(string name, Dictionary<string, object> row, OutSpec spec, string field)
        {
            try
            {
                RedNeed(row, spec);
            }
            catch (BridgeException ex)
            {
                RedExpect(name, ex.Status == 400 && ex.Field == field);
                return;
            }
            throw new InvalidOperationException("sale_out red " + name);
        }

        static void RedRefused(string name, Dictionary<int, decimal[]> open, Dictionary<string, object> line, int status)
        {
            try
            {
                ParseOut(open, new object[] { line });
            }
            catch (BridgeException ex)
            {
                RedExpect(name, ex.Status == status);
                return;
            }
            throw new InvalidOperationException("sale_out red " + name);
        }

        static Dictionary<string, object> RedMap(params object[] pairs)
        {
            Dictionary<string, object> map = new Dictionary<string, object>();
            for (int i = 0; i + 1 < pairs.Length; i += 2)
            {
                map[(string)pairs[i]] = pairs[i + 1];
            }
            return map;
        }

        static void RedExpect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("sale_out red " + name);
            }
        }
    }
}
