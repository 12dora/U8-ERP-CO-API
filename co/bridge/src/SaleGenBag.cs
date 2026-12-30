using System.Collections.Generic;

namespace U8Co
{
    internal static partial class SaleGen
    {
        static HeadFill HeadFillOf(object sys, object srcHead, Dictionary<string, object> head, string soCode, string card)
        {
            HeadFill fill = new HeadFill();
            fill.Sys = sys;
            fill.SrcHead = srcHead;
            fill.Head = head;
            fill.SoCode = soCode;
            fill.Card = card;
            return fill;
        }

        static LineFill LineFillOf(object co, Dictionary<string, object> head, string soCode)
        {
            LineFill fill = new LineFill();
            fill.Co = co;
            fill.Head = head;
            fill.SoCode = soCode;
            fill.Sign = 1m;
            return fill;
        }

        // 发货单修改新增行（SaleEditMore.AddLines）：同生单 FillLine，从 sale_RefSOVouch_B 取订单行、
        // 去掉主键和累计列、按数量缩放金额、BodyCheck iquantity，写仓库、来源订单行、订单号、行号和 editprop=A。
        internal static void EditAddLine(WorkContext ctx, object co, object[] doms, SaleEditRow row, int rowNo)
        {
            LineFill fill = LineFillOf(co, new Dictionary<string, object>(), row.SoCode ?? "");
            ShipLine line = new ShipLine();
            line.LineId = row.SoLine;
            line.Qty = row.New;
            line.OrderRow = row.OrderRow ?? "";
            line.UnitPath = FieldPath.Join(FieldPath.Item("lines", row.At), "cunitid");
            line.Fields = new Dictionary<string, object>();
            foreach (KeyValuePair<string, string> pair in row.Fields)
            {
                line.Fields[pair.Key] = pair.Value;
            }
            FillLine(ctx, doms, fill, line, rowNo - 1);
        }

        // 响应里的来源单据。新单的主键、单号由保存时认定（SavedVoucher）。
        static SaveEcho Echo(string sourceName, int sourceId)
        {
            SaveEcho echo = new SaveEcho();
            echo.SourceName = sourceName;
            echo.SourceId = sourceId;
            return echo;
        }

        sealed class HeadFill
        {
            internal object Sys;
            internal object SrcHead;
            internal Dictionary<string, object> Head;
            internal string SoCode;
            internal string Card;
            internal SalePins Pins;
            // 发货单参照销售订单：保存前在事务里锁住来源订单重核（SaleGenSoSrc.LockOrders）；退货单为 null，由 SaveReturn 自己核对。
            internal StockCheck Before;
            // 退货单参照销售订单时非空（表头 breturnflag=1、bneedbill 按 Invoiced）。
            internal RetJob Red;
        }

        sealed class LineFill
        {
            internal object Co;
            internal Dictionary<string, object> Head;
            internal string SoCode;
            // 1 发货单，-1 退货单（数量、金额取负）。
            internal decimal Sign;
        }

        sealed class SaveEcho
        {
            internal string SourceName;
            internal int SourceId;
        }
    }
}
