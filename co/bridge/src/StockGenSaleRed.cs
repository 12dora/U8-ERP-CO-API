using System;
using System.Collections.Generic;

namespace U8Co
{
    // 红字销售出库参照退货单（vouchers/generate，type=sale_out、source_type=sale_return，id 是退货单 DLID）。
    // 同 U8 客户端「参照发货单」选红字发货单：走蓝字的同一流程（StockGenSalePart / Trim / Batch*），只是数量方向相反
    // （OutPart.Sign = −1）：请求、剩余、核对都按正数，读出库行时取反、写回 DOM 时带负号。
    // 红字是入库方向：不查现存量、货位结存；批次存货要有批号（缺省退货行的 cBatch，退货行没有时须按行给 cbatch；
    // 退货行没有批号的情形未实测，调用 U8 之前先拒绝），
    // 货位仓不必给货位：MakeOutVouch 自己带出货位（取原出库的货位）并写 InvPosition，给了 cposition 则在数量调整后改到该货位。
    internal static partial class StockGen
    {
        // ===== 数量口径（实测：出库行 iQuantity、退货行 fOutQuantity 都为负），改口径只改这一块 =====
        // 绝对值只用于剩余数量（Remaining、ParseOut）；回写核对按带符号的 fOutQuantity（OutMoved）。整单应出行取 Remaining（每行绝对值剩余为正、未关闭）。
        // 来源行数量（iQuantity、fOutQuantity）→ 剩余口径：蓝字原值，红字绝对值。
        static decimal SrcQty(decimal raw, int sign)
        {
            return sign > 0 ? raw : Math.Abs(raw);
        }

        // 出库行数量 ↔ 出库方向的正数：蓝字原值，红字取反（rdrecords32.iQuantity 为负）。两个方向都用它。
        static decimal OutQty(decimal value, int sign)
        {
            return sign > 0 ? value : -value;
        }

        // 来源行 fOutQuantity 带符号的变化是否等于「按出库方向生成 plus」：蓝字 +plus，红字 −plus（实测红字回写为负）。
        // cur / before 是 OpenLines 的第 4 项（原值）；符号错误（红字写成 +n）不会因取绝对值而被放过。
        static bool OutMoved(decimal[] cur, decimal[] before, decimal plus, int sign)
        {
            return Math.Abs(cur[3] - before[3] - sign * plus) <= 0.000001m;
        }
        // ===== 可调整块结束 =====

        static bool RedOut(WorkItem item)
        {
            return item != null && item.Source != null && item.Source.Name == SaleReturn.KindName;
        }

        static string SrcTitle(int sign)
        {
            return sign > 0 ? "发货单" : "退货单";
        }

        // 红字调用 U8 之前：应出行（整单时是有效应出行，同一份来源快照算一次）不能为空；批次存货要有批号。蓝字不动。
        static void RefuseRed(object conn, OutPart job, OutAsk ask)
        {
            if (job.Sign > 0)
            {
                return;
            }
            if (job.Want.Count == 0)
            {
                throw new BridgeException(409, "state_mismatch", "没有可出库数量");
            }
            RefuseRedLines(conn, job.DlId, job.Want, ask);
        }

        // 要出的每个退货行：批次存货要有批号（请求的或退货行的）。整单（ask 为 null）时没法给，
        // 400 的 field 是 lines（请按行给出）；按行时 field 是 lines.<i>.cbatch。
        static void RefuseRedLines(object conn, int dlid, Dictionary<int, decimal> want, OutAsk ask)
        {
            Dictionary<int, Dictionary<string, object>> info = OutLineInfo(conn, dlid);
            foreach (int line in want.Keys)
            {
                Dictionary<string, object> row;
                if (!info.TryGetValue(line, out row))
                {
                    continue;
                }
                List<OutSpec> specs = null;
                if (ask == null || !ask.ByLine.TryGetValue(line, out specs))
                {
                    RedNeed(row, null);
                    continue;
                }
                for (int i = 0; i < specs.Count; i++)
                {
                    RedNeed(row, specs[i]);
                }
            }
        }

        static void RedNeed(Dictionary<string, object> row, OutSpec spec)
        {
            string at = spec == null ? "lines" : FieldPath.Item("lines", spec.At);
            string how = spec == null ? "请按行给出" : "必须指定";
            if (CoRows.FlagOf(row, "invbatch") && (spec == null || spec.Batch.Length == 0) && CoRows.Col(row, "batch").Length == 0)
            {
                throw BridgeException.BadField(RedField(at, spec, ".cbatch"),
                    "该行存货启用批次管理，退货单行没有批号，" + how + "批号 cbatch");
            }
        }

        static string RedField(string at, OutSpec spec, string name)
        {
            return spec == null ? at : at + name;
        }
    }
}
