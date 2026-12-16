using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 来源为库存的销售出库单（32，未启用销售管理的账套手工录入）修改。闸门同来源发货单的（未审核、未记账、
    // 非红字非期初、没有开票、审批流），换仓库统一经 SaleOutWhRule 校验（镜像 ST.bCanModifySaleoutWh，
    // 拒绝已有货位 / 序列号 / 批次 / 跟踪行与冻结 / 停用 / 货位目标仓，并在 StockEdit 事务内经 WrapMove 核对 CurrentStock.fOutQuantity）；
    // 拒绝清空客户、部门；新增行按仓库货位、存货批次预检，再按其他出库的口径
    // 交 StockEdit.Update（可增删行，已有行不能换存货，由 StockInvSwap 拒绝）。
    // 表头改了客户、部门、销售类型、收发类别的，同新增查档案（StockSaleOut.CheckArchives）；新增行的 400 带 lines[i] 路径。
    // 表体没有发货单关联（iDLsID 为空），不核对、不回写发货单累计出库。其他来源 409。
    internal static partial class StockEditSrc
    {
        const string SaleWhSql = "select cWhCode from {0} where {1}=?";
        const string SaleArcSql = "select cCusCode as ccuscode, cDepCode as cdepcode, cSTCode as cstcode, cRdCode as crdcode "
            + "from {0} where {1}=?";
        static readonly string[] SaleArcCols = new string[] { "ccuscode", "cdepcode", "cstcode", "crdcode" };

        static ApiResult SaleOutStock(WorkContext ctx, VoucherKind kind, int id, Dictionary<string, object> before,
            Dictionary<string, object> head, object[] lines)
        {
            string source = StockMsg.Col(before, "cSource");
            if (source != "库存")
            {
                throw new BridgeException(409, "state_mismatch", "只能修改来源为发货单或库存的销售出库单");
            }
            Gate(ctx, kind, id, before, source, HeadCustomOnly(kind, head, lines, null, false));
            string sql = string.Format(CultureInfo.InvariantCulture, SaleWhSql, kind.HeadTable, kind.IdColumn);
            string raw = Rows.Scalar(ctx.Conn, sql, new object[] { id });
            string wh = raw == null ? "" : raw.Trim();
            string effWh = RefuseSaleHead(ctx, id, wh, head, lines);
            StockSaleOut.CheckArchives(ctx.Conn, ChangedArchives(ctx.Conn, kind, id, head));
            CheckSaleLines(ctx.Conn, effWh, lines);
            return StockEdit.Update(ctx, kind, id, head, lines);
        }

        // 仅修改销售出库单表头自定义项（cdefine1–16 或表头扩展自定义项 chdefineN）：
        // 无表体行（含 cbdefineN）、无改单号、无复合修改（dispatch / reverify / unverify）、且 head 中全部键均为 cdefine1–16。
        // 实测 U8 在未审核且已有下游销售发票时接受这类修改；其他任何字段仍由下游闸门 409 拒绝。
        internal static bool HeadCustomOnly(VoucherKind kind, Dictionary<string, object> head, object[] lines,
            Dictionary<string, object> extra, bool blockedOps)
        {
            if (kind == null || kind.Name != "sale_out" || blockedOps)
            {
                return false;
            }
            if (lines != null && lines.Length > 0)
            {
                return false;
            }
            if (CountOf(head) + CountOf(extra) == 0)
            {
                return false;
            }
            return AllHeadDefines(head);
        }

        static int CountOf(Dictionary<string, object> map)
        {
            return map == null ? 0 : map.Count;
        }

        static bool AllHeadDefines(Dictionary<string, object> head)
        {
            if (head == null)
            {
                return true;
            }
            foreach (string key in head.Keys)
            {
                string low = key == null ? "" : key.Trim().ToLowerInvariant();
                if (!ArapReq.Span(low, "cdefine", 1, 16))
                {
                    return false;
                }
            }
            return true;
        }

        static bool SaleOutMeta(VoucherKind kind, bool head, string lowerField)
        {
            string low = lowerField == null ? "" : lowerField.Trim().ToLowerInvariant();
            if (head && CodeKeep.Is(kind, low))
            {
                // 改单号：只收来源为发货单的（StockEditSrc.RefuseStockCode）。
                return true;
            }
            return SrcField(kind, head, low) || StockDom.MetaAllowed(kind, head, low)
                || (head && SalePins.HeadEditExtra(kind.Name, low))
                || (!head && SalePins.LineEditExtra(kind.Name, low));
        }

        static string RefuseSaleHead(WorkContext ctx, int id, string wh, Dictionary<string, object> head, object[] lines)
        {
            string effWh = wh;
            if (StockPurIn.Sent(head, "cwhcode"))
            {
                string next = CoRows.Col(head, "cwhcode");
                if (next.Length == 0)
                {
                    throw BridgeException.BadField("head.cwhcode", "必须指定仓库");
                }
                if (!string.Equals(next, wh, StringComparison.OrdinalIgnoreCase))
                {
                    effWh = SaleOutWhRule.RequireCanChange(ctx, id, null, next, lines);
                }
            }
            if (StockPurIn.Sent(head, "ccuscode") && CoRows.Col(head, "ccuscode").Length == 0)
            {
                throw BridgeException.BadField("head.ccuscode", "销售出库单必须有客户");
            }
            if (StockPurIn.Sent(head, "cdepcode") && CoRows.Col(head, "cdepcode").Length == 0)
            {
                throw BridgeException.BadField("head.cdepcode", "销售出库单必须有部门");
            }
            return effWh;
        }

        // 表头送来且与现值不同（去空格、忽略大小写）的档案字段；空值留给 RefuseSaleHead 和 U8。
        static Dictionary<string, object> ChangedArchives(object conn, VoucherKind kind, int id, Dictionary<string, object> head)
        {
            Dictionary<string, object> changed = new Dictionary<string, object>();
            string sql = string.Format(CultureInfo.InvariantCulture, SaleArcSql, kind.HeadTable, kind.IdColumn);
            Dictionary<string, object> now = Rows.One(conn, sql, new object[] { id });
            for (int i = 0; i < SaleArcCols.Length; i++)
            {
                string name = SaleArcCols[i];
                string want = StockMsg.Col(head, name);
                if (StockPurIn.Sent(head, name) && want.Length > 0
                    && !string.Equals(want, StockMsg.Col(now, name), StringComparison.OrdinalIgnoreCase))
                {
                    changed[name] = want;
                }
            }
            return changed;
        }

        // 新增行校验存货、批次与货位；修改已有行的货位在 StockEdit.CheckLinePosition 统一核对，存货不能换（StockInvSwap）。
        static void CheckSaleLines(object conn, string wh, object[] lines)
        {
            if (lines == null || wh.Length == 0)
            {
                return;
            }
            bool pos = StockPurInPos.WhPos(conn, wh);
            for (int i = 0; i < lines.Length; i++)
            {
                Dictionary<string, object> line = lines[i] as Dictionary<string, object>;
                if (line == null || CoRows.Col(line, "op") != "add")
                {
                    continue;
                }
                try
                {
                    CheckSaleAdd(conn, wh, pos, line);
                }
                catch (BridgeException ex)
                {
                    throw FieldPath.Index(ex, "lines", i);
                }
            }
        }

        // 存货存在；批次管理的必须带批号，非批次管理的不能带；保质期管理的本期不收（复用 CheckOutInv）。货位照仓库设置。
        static void CheckSaleAdd(object conn, string wh, bool pos, Dictionary<string, object> line)
        {
            string inv = CoRows.Col(line, "cinvcode");
            if (inv.Length == 0)
            {
                // StockEdit.CheckAdd 报「表体行缺少存货」。
                return;
            }
            CheckOutInv(conn, inv, line, "无来源销售出库");
            StockPurInPos.CheckLine(conn, wh, pos, line, true);
        }
    }
}
