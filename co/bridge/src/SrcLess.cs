using System;
using System.Collections.Generic;

namespace U8Co
{
    // 无来源新增（vouchers/create）的入口：发货单（SA VT 9 卡片 01，不挂订单）、先开票销售发票（idisp=0，不挂发货单，
    // U8 自己生成发货单）、到货单与采购退货单（PU vt 2，不挂订单；退货单用红字 Init）、采购发票（PU vt 4，不挂入库单和订单）、材料出库单、产成品入库单（USERPCO.Insert("11" / "10")，csource=库存）。
    // 顺序：字段校验 → 账套选项（打开「必有订单」一类选项时 409，同无来源采购入库 StockPurInPos.RefuseHavePo）→ 调用 U8。
    internal static class SrcLess
    {
        // Dispatch.CreateOf 的钩子：不是这几类（及无来源销售出库单）返回 null。
        public static ApiResult TryCreate(WorkContext ctx, VoucherKind kind)
        {
            // 无来源销售出库单：StockSaleOut 自己做名单、选项和档案预检，再走其他出库的 StockCo.Create。
            if (kind != null && kind.Name == "sale_out")
            {
                return StockSaleOut.Create(ctx, kind, ctx.Item.Head, ctx.Item.Lines);
            }
            if (!SrcLessReq.Handles(kind))
            {
                return null;
            }
            Dictionary<string, object> head = ctx.Item.Head;
            object[] lines = ctx.Item.Lines;
            SrcLessReq.Check(kind, head, lines);
            RefuseOption(ctx.Conn, kind, head);
            if (kind.Name == "arrival" || kind.Name == "purchase_return")
            {
                return PuArr.CreateFree(ctx, kind, head, lines);
            }
            if (kind.Name == "purchase_invoice")
            {
                return PuInv.CreateFree(ctx, kind, head, lines);
            }
            if (SrcLessReq.IsSt(kind.Name))
            {
                return MfgGen.StockFree(ctx, kind, head, lines);
            }
            return SrcLessSa.Create(ctx, kind, head, lines);
        }

        // DocLocks.KeysOf 的新增锁：退货单与发货单同表（共用 cDLCode 编号），另锁 new:dispatch；先开票的发票复核时才生成发货单，锁在复核（DocLocks.IdKeys）；
        // 到货单与采购退货单同表同编号，两种新增都持 new:arrival 与 new:purchase_return（同生单的互锁）。
        public static string[] CreateLocks(string kind)
        {
            if (kind == SaleReturn.KindName)
            {
                return new string[] { "new:" + kind, "new:dispatch" };
            }
            if (kind == "arrival" || kind == "purchase_return")
            {
                return new string[] { "new:arrival", "new:purchase_return" };
            }
            return new string[] { "new:" + kind };
        }

        // 选项口径同 StockPurInPos.RefuseHavePo：409 state_mismatch，消息带 U8 选项名。
        // 无来源退货单（红字）不受 SA.bMustSO_ptxs 约束：账套打开该选项时 U8 仍有无来源红字发货单。
        // SA.bMustSO_thbydd（退货必有订单）与它同时打开时，U8 自己拒绝无来源退货单和红字先开票发票（实测），桥不重复判断。
        // ST.ballowAddnewVouch 的选项名是「领料必有订单」：为 true 时 U8 拒绝无来源领料（USERPBO 资源 00690，实测）。
        static void RefuseOption(object conn, VoucherKind kind, Dictionary<string, object> head)
        {
            // 「普通业务必有订单」只管专用、普通发票，运费发票照常手工录入（U8 帮助）。
            if (kind.Name == "purchase_invoice" && PuInvReq.BillType(head) == PuBillType.Freight)
            {
                return;
            }
            // red 只有销售发票、采购发票、材料出库、产成品入库的名单收；其余类型的红字单据是另一种 type。
            bool red = StockCo.RedHead(head);
            string why = OptionWhy(kind.Name, red, delegate(string sys, string name) { return IsOn(conn, sys, name, false); });
            if (why != null)
            {
                throw Refused(why, kind);
            }
        }

        // 单据类型对应的禁止原因（没有则 null）；red 是红字销售发票、红字采购发票、红字材料出库；on(系统, 选项名) 读账套选项，只读该类型相关的选项。
        internal static string OptionWhy(string name, bool red, Func<string, string, bool> on)
        {
            return red ? null : BlueWhy(name, on);
        }

        static string BlueWhy(string name, Func<string, string, bool> on)
        {
            if (name == "dispatch" || name == "sale_invoice")
            {
                return on("SA", "bMustSO_ptxs") ? "账套设置了普通销售必有订单（SA.bMustSO_ptxs）" : null;
            }
            // 只限蓝字到货单和蓝字采购发票：红字（采购退货单）U8 不受该选项约束（同红字采购入库 StockPurInRed）。
            // 采购发票的保存组件不核对该选项（实测），由桥按选项的含义拒绝。
            if (name == "arrival" || name == "purchase_invoice")
            {
                return on("PU", "bPTHavePO") ? "账套设置了普通业务必有订单（PU.bPTHavePO）" : null;
            }
            // 产成品入库没有「必有订单」一类的库存选项。
            // 「领料必有订单」只拦蓝字：选项打开时 U8 仍保存无来源的红字材料出库（实测）。
            if (name == "material_out" && on("ST", "ballowAddnewVouch"))
            {
                return "账套设置了领料必有订单（ST.ballowAddnewVouch）";
            }
            return null;
        }

        static BridgeException Refused(string why, VoucherKind kind)
        {
            return new BridgeException(409, "state_mismatch", why + "，不能无来源录入" + Plain(kind));
        }

        internal static string Plain(VoucherKind kind)
        {
            // 发货单、退货单的 Title 带括号说明，消息里去掉。
            string title = kind.Title ?? kind.Name;
            int cut = title.IndexOf('(');
            return cut > 0 ? title.Substring(0, cut) : title;
        }

        // 账套选项：委托唯一属主 AccOption.Bool（cValue 为空回退 cDefault，缺省取 missing）。
        internal static bool IsOn(object conn, string sys, string name, bool missing)
        {
            return AccOption.Bool(conn, sys, name, missing);
        }
    }
}
