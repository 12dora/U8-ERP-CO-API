using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 无来源材料出库单（11）、产成品入库单（10）的自由修改（cSource=库存）：
    // 库存选项「领料必有订单」（ST.ballowAddnewVouch）关闭时，放行给 StockEdit.Update（可改表头部门/备注/日期/仓库等、
    // 增减数量、增删行、换存货）；选项打开时蓝字 409 拒绝，红字（退料）不受该选项限制；产成品入库没有这类选项。
    // 表体没有生产订单子件关联（iMPoIds 为空），不核对、不回写 mom_moallocate.IssQty。
    internal static partial class StockEditSrc
    {
        const string MatDeptSql = "select cDepCode from Department where cDepCode=?";
        const string MatPersonSql = "select cPersonCode from Person where cPersonCode=?";
        const string MatRdSql = "select convert(varchar(5), isnull(bRdFlag,0)) as flag, convert(varchar(5), isnull(bRdEnd,0)) as leaf"
            + " from Rd_Style where cRdCode=?";
        const string MatInvSql = "select cInvCode, convert(varchar(5), isnull(bInvBatch,0)) as batch"
            + " from Inventory where cInvCode=?";
        const string MatShelfSql = "select convert(varchar(5), isnull(bInvQuality,0)) from Inventory where cInvCode=?";

        static ApiResult FreeStock(WorkContext ctx, VoucherKind kind, int id, Dictionary<string, object> before,
            Dictionary<string, object> head, object[] lines)
        {
            if (kind.Name == "material_out" && AccOption.Bool(ctx.Conn, "ST", "ballowAddnewVouch", false)
                && !StockCo.IsReturnOut(ctx.Conn, kind, id))
            {
                throw new BridgeException(409, "state_mismatch", "账套设置了领料必有订单，不能自由修改无来源材料出库单");
            }
            RefuseDone(kind, before);
            RefuseState(ctx.Conn, kind, id);
            StockCo.Gate(ctx.Conn, kind, before);
            string raw = Rows.Scalar(ctx.Conn, "select cWhCode from " + kind.HeadTable + " where ID=?", new object[] { id });
            string wh = raw == null ? "" : raw.Trim();
            string nextWh = CheckMatHead(ctx.Conn, kind, wh, head);
            CheckMatLines(ctx.Conn, kind, nextWh, lines);
            return StockEdit.Update(ctx, kind, id, head, lines);
        }

        static string CheckMatHead(object conn, VoucherKind kind, string wh, Dictionary<string, object> head)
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
                    if (StockPurInPos.WhPos(conn, next))
                    {
                        throw new BridgeException(409, "state_mismatch", "货位管理仓库的单据不能换仓库，请删除后重建");
                    }
                    effWh = next;
                }
            }
            CheckMatArchives(conn, kind, head);
            return effWh;
        }

        static void CheckMatArchives(object conn, VoucherKind kind, Dictionary<string, object> head)
        {
            string dep = CoRows.Col(head, "cdepcode");
            if (dep.Length > 0 && Rows.One(conn, MatDeptSql, new object[] { dep }) == null)
            {
                throw BridgeException.BadField("head.cdepcode", "部门不存在：" + dep);
            }
            string person = CoRows.Col(head, "cpersoncode");
            if (person.Length > 0 && Rows.One(conn, MatPersonSql, new object[] { person }) == null)
            {
                throw BridgeException.BadField("head.cpersoncode", "业务员不存在：" + person);
            }
            CheckMatRd(conn, head, kind.Name == "product_in");
        }

        static void CheckMatRd(object conn, Dictionary<string, object> head, bool inbound)
        {
            if (!StockPurIn.Sent(head, "crdcode"))
            {
                return;
            }
            string rd = CoRows.Col(head, "crdcode");
            Dictionary<string, object> row = rd.Length == 0 ? null : Rows.One(conn, MatRdSql, new object[] { rd });
            if (row == null || CoRows.Col(row, "flag") != (inbound ? "1" : "0") || CoRows.Col(row, "leaf") != "1")
            {
                throw BridgeException.BadField("head.crdcode",
                    "收发类别无效（须为" + (inbound ? "入库" : "出库") + "类的末级）：" + rd);
            }
        }

        static void CheckMatLines(object conn, VoucherKind kind, string wh, object[] lines)
        {
            if (lines == null || wh.Length == 0)
            {
                return;
            }
            bool pos = StockPurInPos.WhPos(conn, wh);
            for (int i = 0; i < lines.Length; i++)
            {
                Dictionary<string, object> line = lines[i] as Dictionary<string, object>;
                if (line == null)
                {
                    continue;
                }
                try
                {
                    CheckMatQty(kind, line);
                    if (CoRows.Col(line, "op") == "add")
                    {
                        CheckMatAdd(conn, kind, wh, pos, line);
                    }
                }
                catch (BridgeException ex)
                {
                    throw FieldPath.Index(ex, "lines", i);
                }
            }
        }

        // 送了数量才核对范围和小数位；缺少、不是数的由 StockEdit 拒绝。
        static void CheckMatQty(VoucherKind kind, Dictionary<string, object> line)
        {
            decimal qty;
            if (StockUnits.Dec(Values.Text(Raw(line, "iquantity")), out qty))
            {
                MfgReq.RequireEditQty(kind, qty, "lines.iquantity");
            }
        }

        static void CheckMatAdd(object conn, VoucherKind kind, string wh, bool pos, Dictionary<string, object> line)
        {
            string inv = CoRows.Col(line, "cinvcode");
            if (inv.Length == 0)
            {
                return;
            }
            CheckOutInv(conn, inv, line);
            if (kind.StType == "10")
            {
                RefuseShelfIn(conn, kind, inv);
            }
            StockPurInPos.CheckLine(conn, wh, pos, line, true);
        }

        // 产成品入库没有结存可带日期，也不收请求的日期。
        static void RefuseShelfIn(object conn, VoucherKind kind, string inv)
        {
            object mass = Rows.Scalar(conn, MatShelfSql, new object[] { inv });
            if (Values.Flag(mass))
            {
                throw new BridgeException(409, "state_mismatch", "存货 " + inv + " 启用保质期管理，本期不支持" + MfgGen.FreeName(kind));
            }
        }

        internal static void CheckOutInv(object conn, string inv, Dictionary<string, object> line)
        {
            Dictionary<string, object> row = Rows.One(conn, MatInvSql, new object[] { inv });
            if (row == null)
            {
                throw BridgeException.BadField("lines.cinvcode", "存货不存在：" + inv);
            }
            bool batch = CoRows.Col(row, "batch") == "1";
            string lot = CoRows.Col(line, "cbatch");
            if (batch && lot.Length == 0)
            {
                throw BridgeException.BadField("lines.cbatch", "存货 " + inv + " 启用批次管理，必须填批号 cbatch");
            }
            if (!batch && lot.Length > 0)
            {
                throw BridgeException.BadField("lines.cbatch", "存货 " + inv + " 未启用批次管理，不能填批号");
            }
        }
    }
}
