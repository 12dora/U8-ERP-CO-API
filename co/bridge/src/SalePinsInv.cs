using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 生单的一行（给 SalePins.ForInvoice / ForDispatch）：来源行（发票为发货行 iDLsID，发货单为订单行 iSOsID）、请求数量、请求字段。
    internal sealed class InvPinLine
    {
        internal int SrcLine;
        // 该行在请求里的路径；null 时按全部请求行的顺序编号 lines.<i>。
        internal string At;
        internal decimal Qty;
        // 蓝字发票请求的价税合计 isum；0 为没给（保存后核对 iSum，SumProblem）。
        internal decimal Sum;
        // 发货单生单：来源订单行的存货编码（用于 SalePinsCheck 核对 cunitid 计量组）。
        internal string Inv = "";
        internal Dictionary<string, object> Fields;
    }

    // 销售发票参照发货单（蓝字，单张或多张来源）的保存后核对与表体扩展自定义项 cbdefineN：
    // 保存前（事务之外）收集请求给了的 cbdefineN，按列目录校验列存在、类型、长度（SalePinsCheck.Check）；
    // Save 之后、提交之前在同一事务里（SalePinsSave.Settle）：按 iDLsID 找本次保存的发票行——行数等于请求行数、
    // 每个请求行恰有一条发票行且数量相同（6 位小数，同 QtyText），否则 409 u8_rejected 回滚；
    // 请求行给了价税合计 isum 时，同一次查询里的 iSum 与请求相差超过 0.005 也 409 u8_rejected 回滚；
    // 再把这些列写进 SaleBillVouchs_extradefine（有行 UPDATE、没有行 INSERT）并逐项回读。
    // 请求给了汇率 iexchrate 时另核对各行本币列（SaleInvRate），表头 iExchRate 回读；
    // 表头扩展自定义项 chdefineN 写进 SaleBillVouch_extradefine（按 SBVID），同样回读。
    // 扩展自定义项从不进 DOM（DomOnly 在 FillInvLine 之前去掉）。
    // 发货单参照销售订单生单的表体扩展自定义项 cbdefineN（DispatchLists_extradefine）同一套：按 iSOsID 找本次保存的发货单行
    // iDLsID（行数、数量同样核对），请求用 sources 或给了表体扩展自定义项时核对（ForDispatch）；DomOnly 在 FillLine 之前去掉。
    internal sealed partial class SalePins
    {
        // 数量先转 decimal(38,6) 再转文本：float / real 列直接转 varchar 只保留 6 位有效数字（12.345678 成了 12.3457），
        // 会把正确保存的行误判为不一致。请求一侧同样按 6 位小数（AwayFromZero）规整后比较（Match）。
        const string QtySel = "CONVERT(varchar(40), CONVERT(decimal(38,6), iQuantity)) AS q";
        const string InvoiceLinesSql = "SELECT AutoID, iDLsID, " + QtySel
            + ", CONVERT(varchar(40), CONVERT(decimal(38,6), iSum)) AS s FROM SaleBillVouchs WHERE SBVID=?";
        const string DispatchLinesSql = "SELECT iDLsID, iSOsID, " + QtySel + " FROM DispatchLists WHERE DLID=?";
        // {保存后的行 SQL, 行主键, 来源行列, 行说明, 来源行说明}
        static readonly string[] InvoiceMatch = new string[] { InvoiceLinesSql, "AutoID", "iDLsID", "发票行", "来源发货行" };
        // 红冲蓝字发票：红字行按 iSBVID 对应蓝字行。
        const string BlueRedLinesSql = "SELECT AutoID, iSBVID, " + QtySel
            + ", CONVERT(varchar(40), CONVERT(decimal(38,6), iSum)) AS s FROM SaleBillVouchs WHERE SBVID=?";
        static readonly string[] BlueRedMatch = new string[] { BlueRedLinesSql, "AutoID", "iSBVID", "红字发票行", "蓝字发票行" };
        static readonly string[] DispatchMatch = new string[] { DispatchLinesSql, "iDLsID", "iSOsID", "发货单行", "来源订单行" };

        internal List<InvPinLine> InvLines = new List<InvPinLine>();
        // 红冲蓝字发票：来源行是蓝字发票行（BlueRedMatch）。
        internal bool ByBlue;

        internal static SalePins ForInvoice(object conn, string date, Dictionary<string, object> head, List<InvPinLine> lines)
        {
            SalePins pins = Collect(Invoice, head, null, false);
            TakeSrcLines(pins, lines);
            pins.Date = date;
            pins.Check(conn);
            return pins;
        }

        internal static SalePins ForBlueRed(object conn, string date, Dictionary<string, object> head, List<InvPinLine> lines)
        {
            SalePins pins = ForInvoice(conn, date, head, lines);
            pins.ByBlue = true;
            return pins;
        }

        // 纯收集（--selftest 用）：路径按请求里全部行的顺序编号（多来源时各张 lines 依次连起来）。
        internal static SalePins Collect(string kind, List<InvPinLine> lines)
        {
            SalePins pins = new SalePins();
            pins.Kind = kind;
            TakeSrcLines(pins, lines);
            return pins;
        }

        // 各行的表体核对字段记下来源行；InvLines 是全部请求行（保存后按来源行一一核对）。
        static void TakeSrcLines(SalePins pins, List<InvPinLine> lines)
        {
            pins.InvLines = lines ?? new List<InvPinLine>();
            for (int i = 0; i < pins.InvLines.Count; i++)
            {
                int before = pins.Items.Count;
                Take(pins, pins.InvLines[i].Fields, false, pins.InvLines[i].At ?? FieldPath.Item("lines", i), false);
                for (int k = before; k < pins.Items.Count; k++)
                {
                    pins.Items[k].SrcLine = pins.InvLines[i].SrcLine;
                    pins.Items[k].Inv = pins.InvLines[i].Inv ?? "";
                }
            }
        }

        // 发货单参照订单（--selftest 也用）：always（请求用 sources）时总是保留 InvLines，保存后逐行核对来源行和数量；
        // 单张的 id + lines 只有请求给了表体扩展自定义项才保留，否则与没有表体核对字段时一样，不加新的 409。
        internal static void TakeDispatchLines(SalePins pins, List<InvPinLine> lines, bool always)
        {
            TakeSrcLines(pins, lines);
            if (!always && !pins.Items.Exists(delegate(SalePin p) { return p.SrcLine > 0; }))
            {
                pins.InvLines = new List<InvPinLine>();
            }
        }

        // 写进 DOM 的字段：去掉该类型表体的核对字段（扩展自定义项由桥在 Save 之后写）。原字典不动。
        internal static Dictionary<string, object> DomOnly(string kind, Dictionary<string, object> fields)
        {
            if (fields == null)
            {
                return null;
            }
            Dictionary<string, object> kept = new Dictionary<string, object>();
            foreach (KeyValuePair<string, object> pair in fields)
            {
                string lower = pair.Key == null ? "" : pair.Key.ToLowerInvariant();
                if (Find(kind, false, lower) == null)
                {
                    kept[pair.Key] = pair.Value;
                }
            }
            return kept;
        }

        // 保存后的行按来源行编索引；来源缺失、重复或数量不是数时返回说明。m 是 InvoiceMatch / DispatchMatch。
        static string IndexLines(List<Dictionary<string, object>> rows, string[] m, Dictionary<int, int> autoBySrc,
            Dictionary<int, decimal> qtyBySrc)
        {
            for (int i = 0; i < rows.Count; i++)
            {
                int src = CoRows.AsId(CoRows.Col(rows[i], m[2]));
                decimal qty;
                if (src <= 0 || autoBySrc.ContainsKey(src) || !SoUnits.Dec(CoRows.Col(rows[i], "q"), out qty))
                {
                    return m[3] + " " + CoRows.Col(rows[i], m[1]) + " 的" + m[4] + "缺失或重复";
                }
                autoBySrc[src] = CoRows.AsId(CoRows.Col(rows[i], m[1]));
                qtyBySrc[src] = Math.Round(qty, 6, MidpointRounding.AwayFromZero);
            }
            return "";
        }

        // 销售发票（全部行）、发货单（请求用 sources，或给了表体扩展自定义项时）：按来源行找本次保存的行，表头核对字段不动（SrcLine 为 0）。
        void AssignBySource(object conn, WorkItem item)
        {
            string[] m = Kind != Invoice ? DispatchMatch : (ByBlue ? BlueRedMatch : InvoiceMatch);
            List<Dictionary<string, object>> rows = LineCap.QueryLines(conn, m[0], new object[] { HeadId });
            Dictionary<int, int> autoBySrc = new Dictionary<int, int>();
            string problem = Match(rows, m, InvLines, autoBySrc);
            if (problem.Length > 0)
            {
                CoRows.Note(item, m[3] + "核对：" + problem);
                throw new BridgeException(409, "u8_rejected", "U8 保存的明细与请求不一致");
            }
            string sums = Kind == Invoice ? SumProblem(rows, m, InvLines) : "";
            if (sums.Length > 0)
            {
                CoRows.Note(item, "价税合计核对：" + sums);
                throw new BridgeException(409, "u8_rejected", "保存后价税合计与请求不一致");
            }
            if (InvRate > 0m)
            {
                SaleInvRate.Check(conn, item, HeadId, InvRate);
            }
            for (int i = 0; i < Items.Count; i++)
            {
                if (Items[i].SrcLine > 0)
                {
                    Items[i].Key = autoBySrc[Items[i].SrcLine];
                }
            }
        }

        // 纯核对（--selftest 用）：rows 是保存后的发票行（AutoID、iDLsID、q），按来源发货行一一对上；返回空串为一致，否则说明。
        internal static string MatchInvoice(List<Dictionary<string, object>> rows, List<InvPinLine> want, Dictionary<int, int> autoBySrc)
        {
            return Match(rows, InvoiceMatch, want, autoBySrc);
        }

        // 纯核对（--selftest 用）：rows 是保存后的发货单行（iDLsID、iSOsID、q），按来源订单行一一对上。
        internal static string MatchDispatch(List<Dictionary<string, object>> rows, List<InvPinLine> want, Dictionary<int, int> dlsBySrc)
        {
            return Match(rows, DispatchMatch, want, dlsBySrc);
        }

        // 纯核对（--selftest 用）：rows 是保存后的发票行（iDLsID、s = iSum），请求给了 isum（非 0，红字行为负）的行与 iSum 相差超过 0.005 时返回说明。
        internal static string SumProblem(List<Dictionary<string, object>> rows, List<InvPinLine> want)
        {
            return SumProblem(rows, InvoiceMatch, want);
        }

        static string SumProblem(List<Dictionary<string, object>> rows, string[] m, List<InvPinLine> want)
        {
            for (int i = 0; i < want.Count; i++)
            {
                if (want[i].Sum == 0m)
                {
                    continue;
                }
                string got = "";
                for (int k = 0; k < rows.Count; k++)
                {
                    if (CoRows.AsId(CoRows.Col(rows[k], m[2])) == want[i].SrcLine)
                    {
                        got = CoRows.Col(rows[k], "s");
                    }
                }
                decimal sum;
                if (!SoUnits.Dec(got, out sum) || Math.Abs(sum - want[i].Sum) > 0.005m)
                {
                    return m[4] + " " + want[i].SrcLine.ToString(CultureInfo.InvariantCulture) + " 的价税合计 "
                        + (got.Length == 0 ? "缺失" : got) + "，请求 " + want[i].Sum.ToString(CultureInfo.InvariantCulture);
                }
            }
            return "";
        }

        static string Match(List<Dictionary<string, object>> rows, string[] m, List<InvPinLine> want, Dictionary<int, int> autoBySrc)
        {
            Dictionary<int, decimal> qtyBySrc = new Dictionary<int, decimal>();
            string bad = IndexLines(rows, m, autoBySrc, qtyBySrc);
            if (bad.Length > 0)
            {
                return bad;
            }
            if (rows.Count != want.Count)
            {
                return "行数 " + rows.Count.ToString(CultureInfo.InvariantCulture) + "/" + want.Count.ToString(CultureInfo.InvariantCulture);
            }
            for (int i = 0; i < want.Count; i++)
            {
                decimal got;
                decimal expect = Math.Round(want[i].Qty, 6, MidpointRounding.AwayFromZero);
                if (!qtyBySrc.TryGetValue(want[i].SrcLine, out got) || got != expect)
                {
                    return m[4] + " " + want[i].SrcLine.ToString(CultureInfo.InvariantCulture) + " 的数量 "
                        + (qtyBySrc.ContainsKey(want[i].SrcLine) ? got.ToString(CultureInfo.InvariantCulture) : "缺失");
                }
            }
            return "";
        }
    }
}
