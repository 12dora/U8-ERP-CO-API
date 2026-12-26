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
            RedExpect("signed moved", OutMoved(-1m, 0m, 1m, -1)
                && !OutMoved(1m, 0m, 1m, -1)
                && OutMoved(3m, 1m, 2m, 1)
                && OutMoved(-2m, -2m, 0m, -1));
            RedExpect("moved six digits", !OutMoved(1m, 0m, 0.999999m, 1));
            RedExpect("title", SrcTitle(-1) == "退货单" && SrcTitle(1) == "发货单");
        }

        // 整单由 U8 生成：不能多于应出；红字每行都要达到。
        static void RedWholeSelfTest()
        {
            Dictionary<int, decimal> want = RedQty(10, 3m);
            RefuseShort(want, RedQty(10, 3m));
            RefuseExcess(want, RedQty(10, 3.0000001m));
            RefuseExcess(want, new Dictionary<int, decimal>());
            RedThrows("whole short", 409, delegate { RefuseShort(want, new Dictionary<int, decimal>()); });
            RedThrows("short six digits", 409, delegate { RefuseShort(want, RedQty(10, 2.999999m)); });
            RedThrows("excess six digits", 409, delegate { RefuseExcess(want, RedQty(10, 3.000001m)); });
            RedThrows("excess line", 409, delegate { RefuseExcess(want, RedQty(11, 1m)); });
        }

        static OutSrc RedSrc(decimal qty, decimal done, bool closed)
        {
            OutSrc src = new OutSrc();
            src.Qty = qty;
            src.Out = done;
            src.Raw = -done;
            src.Limit = qty;
            src.Closed = closed;
            src.Wh = "01";
            return src;
        }

        static Dictionary<int, decimal> RedQty(int line, decimal qty)
        {
            Dictionary<int, decimal> map = new Dictionary<int, decimal>();
            map[line] = qty;
            return map;
        }

        static void RedThrows(string name, int status, Action run)
        {
            try
            {
                run();
            }
            catch (BridgeException ex)
            {
                RedExpect(name, ex.Status == status);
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
            Dictionary<int, OutSrc> open = new Dictionary<int, OutSrc>();
            open[10] = RedSrc(5m, 2m, false);
            open[11] = RedSrc(4m, 4m, false);
            open[12] = RedSrc(6m, 0m, true);
            Dictionary<int, decimal> left = Remaining(open, false);
            RedExpect("remaining", left.Count == 1 && left[10] == 3m);
            OutAsk ask = ParseOut(open, new object[] { RedMap("source_line_id", 10, "quantity", 3) }, null);
            RedExpect("parse", ask.Want[10] == 3m && ask.ByLine[10][0].At == 0);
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

        // 按货位展开的预检行带着日期和仓库。
        static void CheckSplitExtras()
        {
            StockPosRec bin = new StockPosRec();
            bin.Pos = "P1";
            bin.Qty = 1m;
            OutSpec two = RedSpec(1, "B1", "");
            two.Made = "2026-01-02";
            two.Wh = "02";
            two.Bins = new StockPosRec[] { bin };
            RedExpect("bin dates", PerBin(two)[0].Made == "2026-01-02" && PerBin(two)[0].Dated && PerBin(two)[0].Wh == "02");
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

        static void RedRefused(string name, Dictionary<int, OutSrc> open, Dictionary<string, object> line, int status)
        {
            try
            {
                ParseOut(open, new object[] { line }, null);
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
