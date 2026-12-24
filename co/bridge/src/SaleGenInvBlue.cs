using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 蓝字销售发票参照发货单的附加字段：
    // - 表头另收表头扩展自定义项 chdefineN（SaleBillVouch_extradefine，SalePins 保存后补写并回读；参照退货单的红字发票同收，红冲不收）
    //   和汇率 iexchrate（SaleInvRate，只有蓝字收）。
    // - 表体价税合计 isum（原币含税）：数量仍是请求 quantity；按数量 BodyCheck 之后把 isum 写成请求值，再以键 isum
    //   调 U8 的 BodyCheck，由 U8 反算含税单价、无税单价、无税金额、税额和本币各列（同界面里改价税合计），桥不自己写这些列。
    //   之后核对行的 isum 等于请求、数量未变，否则 409 u8_rejected 且不保存；保存后再按发票行回读 iSum（SalePinsInv）。
    internal static partial class SaleGen
    {
        const string InvExtraHeadKeys = InvHeadKeys + "," + HeadExtra;
        const string InvBlueHeadKeys = InvExtraHeadKeys + "," + SaleInvRate.Key;
        const decimal SumMax = 1000000000000m;

        // 请求行的 isum：没给（或 JSON null）返回 0；蓝字须大于 0、红字须小于 0，绝对值不超过 1e12、最多 2 位小数，否则 400。
        internal static decimal LineSum(object value)
        {
            return LineSum(value, false, "lines.isum");
        }

        internal static decimal LineSum(object value, bool negative, string field)
        {
            string at = string.IsNullOrEmpty(field) ? "lines.isum" : field;
            if (value == null || value is DBNull)
            {
                return 0m;
            }
            decimal sum;
            if (value is string || value is bool || !TryDec(Text(value), out sum))
            {
                throw BridgeException.BadField(at, "isum 必须是数值");
            }
            if (Math.Abs(sum) > SumMax || !SignMatches(negative, sum))
            {
                throw BridgeException.BadField(at, SumRangeMsg(negative));
            }
            if (Math.Round(sum, 2) != sum)
            {
                throw BridgeException.BadField(at, "isum 最多 2 位小数");
            }
            return sum;
        }

        static string SumRangeMsg(bool negative)
        {
            return negative ? "红字退货行的 isum 必须小于 0 且绝对值不超过 1e12" : "isum 必须大于 0 且不超过 1e12";
        }

        // 行上的 isum（键不分大小写）：同一行出现两次 400「字段重复」，否则交 LineSum。
        internal static decimal LineSumOf(Dictionary<string, object> map)
        {
            return LineSumOf(map, false, "lines.isum");
        }

        internal static decimal LineSumOf(Dictionary<string, object> map, bool negative, string field)
        {
            string at = string.IsNullOrEmpty(field) ? "lines.isum" : field;
            object found = null;
            int count = 0;
            foreach (KeyValuePair<string, object> pair in map)
            {
                if (Same(pair.Key, "isum"))
                {
                    count++;
                    found = pair.Value;
                    if (count > 1)
                    {
                        throw BridgeException.BadField(at, "字段重复 " + pair.Key);
                    }
                }
            }
            return LineSum(found, negative, at);
        }

        internal static string SumText(decimal sum)
        {
            return Math.Round(sum, 2, MidpointRounding.AwayFromZero).ToString("0.00", CultureInfo.InvariantCulture);
        }

        // 写进 DOM 的表体字段：去掉扩展自定义项（SalePins.DomOnly）和 isum（已由 ApplySum 交 U8 计算）。原字典不动。
        internal static Dictionary<string, object> InvLineDom(Dictionary<string, object> fields)
        {
            Dictionary<string, object> kept = SalePins.DomOnly(SalePins.Invoice, fields);
            if (kept == null)
            {
                return null;
            }
            List<string> drop = new List<string>();
            foreach (string key in kept.Keys)
            {
                if (Same(key, "isum"))
                {
                    drop.Add(key);
                }
            }
            for (int i = 0; i < drop.Count; i++)
            {
                kept.Remove(drop[i]);
            }
            return kept;
        }

        // 请求给了 isum（非 0，红字为负）时：按数量 BodyCheck 之后写入请求值，以键 isum 让 U8 反算（U8 拒绝时 409 u8_rejected 原文），再核对。
        static void ApplySum(WorkContext ctx, object co, object[] doms, object row, ShipLine line)
        {
            if (line.Sum == 0m)
            {
                return;
            }
            DomRows.Set(doms[1], row, "isum", SumText(line.Sum));
            SaleCalc.Check(co, doms[0], doms[1], row, "isum", true);
            string got = DomRows.Get(row, "isum");
            string qty = DomRows.Get(row, "iquantity");
            if (!SumKept(got, qty, line.Sum, line.Qty))
            {
                CoRows.Note(ctx.Item, "价税合计 " + line.LineId.ToString(CultureInfo.InvariantCulture)
                    + " 请求 " + SumText(line.Sum) + " 数量 " + QtyText(line.Qty) + " → isum [" + got + "] iquantity [" + qty + "]");
                throw new BridgeException(409, "u8_rejected", "价税合计改写后与请求不一致");
            }
        }

        // 纯判断（--selftest 用）：BodyCheck 之后行的 isum（2 位小数）等于请求、数量（6 位小数）未变。
        internal static bool SumKept(string sumText, string qtyText, decimal sum, decimal qty)
        {
            decimal got;
            decimal q;
            if (!TryDec(sumText, out got) || !TryDec(qtyText, out q))
            {
                return false;
            }
            return Math.Round(got, 2, MidpointRounding.AwayFromZero) == Math.Round(sum, 2, MidpointRounding.AwayFromZero)
                && Math.Round(q, 6, MidpointRounding.AwayFromZero) == Math.Round(qty, 6, MidpointRounding.AwayFromZero);
        }

        // 红字销售发票（参照退货单、红冲）的表头白名单：不收表头扩展自定义项。
        internal static bool RedInvoiceHead(string key)
        {
            return Allowed(key, true, InvHeadKeys, false);
        }

        // 销售发票表体行构造参数（生单与修改 op=add 共用）。
        internal sealed class InvLinePin
        {
            internal int SrcLineId;
            internal string DlCode;
            internal int RowNo;
            internal decimal SignedQty;
            internal bool UseParity;
        }

        // 参照视图 Sales_FHD_W 复制单行到 doms[1]（蓝字走单据画像跳过列 SaleParityProfile.SkipCsvFor）；返回新行下标。
        internal static int AppendInvRefLine(WorkContext ctx, object[] doms, int srcLineId, bool useParity, string missingMsg)
        {
            object src = null;
            try
            {
                src = LoadRef(ctx.Conn, InvRefBody, srcLineId, missingMsg);
                List<object> srcRows = DomRows.RowsOf(src);
                if (srcRows.Count < 1)
                {
                    throw new BridgeException(409, "state_mismatch", missingMsg);
                }
                object dst = DomRows.AddRow(doms[1]);
                int at = DomRows.RowsOf(doms[1]).Count - 1;
                string skip = useParity
                    ? SaleParityProfile.SkipCsvFor(ctx, SaleParityProfile.RouteInvoiceFromDispatch, false, InvBodySkip)
                    : InvBodySkip;
                DomRows.CopyInto(doms[1], dst, srcRows[0], skip);
                return at;
            }
            finally
            {
                ComUtil.Final(src);
            }
        }

        // 发票表体行构造的唯一属主（蓝字生单与修改 op=add 共用）：参照视图复制（含单据画像跳过列）→ 按数量缩放 → 含税标志 → BodyCheck。
        internal static int BuildInvRefLine(WorkContext ctx, object co, object[] doms, InvLinePin spec, string missingMsg)
        {
            int at = AppendInvRefLine(ctx, doms, spec.SrcLineId, spec.UseParity, missingMsg);
            object dst = At(doms[1], at);
            Scale(doms[1], dst, spec.SignedQty);
            SaleTaxFlag.Keep(ctx, doms[1], dst);
            string msg = SaleCalc.Check(co, doms[0], doms[1], dst, "iquantity", false);
            if (msg.Length > 0)
            {
                CoRows.Note(ctx.Item, "BodyCheck " + msg);
            }
            return at;
        }

        // 发票表体来源关联、行号、editprop 与销售出库行关联（SaleOutLink）的唯一属主（蓝字生单、红字生单与修改 op=add 共用）。
        internal static OutLink PinInvLine(WorkContext ctx, object body, object row, InvLinePin spec)
        {
            List<string> schema = DomRows.Schema(body);
            DomRows.Set(body, row, "idlsid", spec.SrcLineId.ToString(CultureInfo.InvariantCulture), schema);
            if (!string.IsNullOrEmpty(spec.DlCode))
            {
                DomRows.Set(body, row, "cdlcode", spec.DlCode, schema);
                DomRows.Set(body, row, "cbdlcode", spec.DlCode, schema);
            }
            DomRows.Set(body, row, "irowno", spec.RowNo.ToString(CultureInfo.InvariantCulture), schema);
            DomRows.Set(body, row, "editprop", "A", schema);
            OutLink link = SaleOutLink.Find(ctx.Conn, spec.SrcLineId, spec.SignedQty);
            SaleOutLink.ApplyLine(body, row, link);
            return link;
        }
    }
}
