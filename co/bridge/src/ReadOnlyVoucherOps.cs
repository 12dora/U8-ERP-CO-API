using System;
using System.Collections.Generic;

namespace U8Co
{
    // 只读例外 type=vouchers 的可开放 (op, 单据类型) 登记表，与 API readonly_voucher_ops.VOUCHER_OPS 同一份内容。
    // 一行一个 op：路径恰为 /u8co/v1/vouchers/<Route>（Route 省略即 op）；Kinds 是配置项 voucher 可列的单据类型（请求体 type 须等于规则的
    // voucher，区分大小写）；ClassOps 是该路径按 action 映射后的写入分类 op（WriteClass），不在里面的 action 不放行
    // （verify 覆盖审核与弃审，close 只覆盖关闭、不连带放行打开）；Fixed 为 true 时只有一种单据类型，配置可省 voucher；
    // Sources 与 Kinds 一一对应：不为 null 时该单据类型的生单来源 source_type 须是它（省略 source_type 即缺省来源，
    // 见 Kinds.GenerateFrom）；Actions 不为 null 时请求体 action 须在里面（verify 只认 verify / unverify，
    // 销售发票的应收审核 arap_verify / arap_unverify 虽同记 verify / unverify 也不放行；应收应付审核与弃审另由
    // op=arap_verify、op=arap_unverify 分别开放，路径同为 vouchers/verify，各自只认对应 action，互不连带）。
    // 新增一行就是开放一种 (op, 单据类型)；登记表之外的 op 配置加载即报错。
    internal static class ReadOnlyVoucherOps
    {
        internal const string Root = "/u8co/v1/vouchers/";
        const string SaleOrder = "sale_order";
        const string Dispatch = "dispatch";
        const string SaleInvoice = "sale_invoice";
        const string PurchaseInvoice = "purchase_invoice";
        const string SaleOut = "sale_out";
        const string OtherOut = "other_out";
        const string SaleReturn = "sale_return";
        // 销售出库单参照退货单（红字出库）单独一项，路径同 vouchers/generate。
        internal const string GenerateReturn = "generate_return";
        const string PurchaseOrder = "purchase_order";
        const string SourceField = "source_type";
        const string ActionField = "action";
        internal const string ArapVerify = "arap_verify";
        internal const string ArapUnverify = "arap_unverify";

        internal sealed class Row
        {
            public string Op;
            public string[] Kinds;
            public string[] ClassOps;
            public bool Fixed;
            public string[] Sources;
            public string[] Actions;
            // 路径的最后一段；为 null 时就是 Op。
            public string Route;
        }

        internal static readonly Row[] Rows = new Row[]
        {
            // 历史发货单表头修正、销售订单表头自定义项写入：单据类型固定，voucher 可省。
            Make(VoucherHeadFix.Op, new string[] { VoucherHeadFix.Kind }, new string[] { VoucherHeadFix.Op }, true, null),
            Make(VoucherSoDefines.Op, new string[] { VoucherSoDefines.Kind }, new string[] { VoucherSoDefines.Op }, true, null),
            // 销售发票行税额拆分修正：单据类型固定（sale_invoice），voucher 可省。
            Make(VoucherTaxFix.Op, new string[] { VoucherTaxFix.Kind }, new string[] { VoucherTaxFix.Op }, true, null),
            // 新增销售订单；其他出库单（无来源，来源库存；新单未审核）。
            Make("create", new string[] { SaleOrder, OtherOut }, new string[] { "create" }, false, null),
            // 修改未审核的销售订单、发货单（发货单含单价 / 税率 / 折扣、表头扩展自定义项与带价 op=add 行；桥另查未审核、无下游、不在审批流）；
            // 销售出库单（来源发货单的另收表头 / 表体扩展自定义项 chdefineN / cbdefineN，库存选项 bCanModifySaleoutWh 开启时支持换仓 cwhcode；StockEditSrc 另查未审核、未记账、没有开票）。
            Make("update", new string[] { SaleOrder, Dispatch, SaleOut }, new string[] { "update" }, false, null),
            Make("close", new string[] { SaleOrder }, new string[] { "close" }, false, null),
            // 销售发票的 verify 是复核（cChecker），不含应收审核；销售出库单、其他出库单的是库存审核（cHandler，StockCo.Verify）。
            Actions(Make("verify", new string[] { SaleOrder, Dispatch, SaleInvoice, SaleOut, OtherOut },
                new string[] { "verify", "unverify" }, false, null), new string[] { "verify", "unverify" }),
            // 发票应收 / 应付审核与弃审：路径 vouchers/verify，分别只认 action=arap_verify / action=arap_unverify，互不连带。
            Routed(Actions(Make(ArapVerify, new string[] { SaleInvoice, PurchaseInvoice }, new string[] { "verify" }, false, null),
                new string[] { ArapVerify }), "verify"),
            Routed(Actions(Make(ArapUnverify, new string[] { SaleInvoice, PurchaseInvoice }, new string[] { "unverify" }, false, null),
                new string[] { ArapUnverify }), "verify"),
            // 发货单参照销售订单生单；销售发票参照发货单生单（单张或多张 sources），不含参照退货单、红冲蓝字发票；
            // 销售出库单参照发货单生单（新单未审核），不含参照退货单的红字出库（另见 generate_return）。
            Make("generate", new string[] { Dispatch, SaleInvoice, SaleOut }, new string[] { "generate" }, false,
                new string[] { SaleOrder, Dispatch, Dispatch }),
            // 销售出库单参照退货单生单（红字出库，新单未审核）：source_type 必须写 sale_return；与 generate 项互不连带。
            Routed(Make(GenerateReturn, new string[] { SaleOut }, new string[] { "generate" }, false,
                new string[] { SaleReturn }), "generate"),
            // 删除未审核的销售订单、发货单（SaleOrderCo / SaleEdit 另查未审核、无下游、不在审批流）；销售出库单（StockCo.Delete
            // 另查未审核、来源发货单或库存、没有开票）；销售发票（SaleEdit.DeleteInvoice 另查未复核、应收未审核、没有红冲、
            // 已复核开票数量已退回）。预演同一路由、随事务回滚。
            Make("delete", new string[] { SaleOrder, Dispatch, SaleOut, SaleInvoice }, new string[] { "delete" }, false, null),
            // 已审核单据变更（VoucherChange）：只登记可开放的类型，是否开放看配置。
            Make(VoucherChange.Op, new string[] { SaleOrder, Dispatch, PurchaseOrder }, new string[] { VoucherChange.Op }, false, null),
        };

        static Row Make(string op, string[] kinds, string[] classOps, bool fixedKind, string[] sources)
        {
            Row row = new Row();
            row.Op = op;
            row.Kinds = kinds;
            row.ClassOps = classOps;
            row.Fixed = fixedKind;
            row.Sources = sources;
            return row;
        }

        static Row Actions(Row row, string[] actions)
        {
            row.Actions = actions;
            return row;
        }

        static Row Routed(Row row, string route)
        {
            row.Route = route;
            return row;
        }

        // 该行放行的路径最后一段：Route，没有时是 Op。
        internal static string RouteOf(Row row)
        {
            return row.Route ?? row.Op;
        }

        // 该行里某单据类型规定的生单来源；没有规定时 null。
        internal static string SourceOf(Row row, string kind)
        {
            int at = row == null || row.Sources == null ? -1 : Array.IndexOf(row.Kinds, kind);
            return at < 0 ? null : row.Sources[at];
        }

        // 登记表里的 op（配置校验和报错用，顺序同登记表）。
        internal static string[] Ops()
        {
            string[] ops = new string[Rows.Length];
            for (int i = 0; i < Rows.Length; i++)
            {
                ops[i] = Rows[i].Op;
            }
            return ops;
        }

        internal static Row Find(string op)
        {
            for (int i = 0; i < Rows.Length; i++)
            {
                if (string.Equals(Rows[i].Op, op, StringComparison.Ordinal))
                {
                    return Rows[i];
                }
            }
            return null;
        }

        // 规则实际放行的单据类型：配置了就用配置的（须在该行里）；单据类型固定的 op 省略时取那一种。
        internal static string VoucherOf(string op, string voucher)
        {
            Row row = Find(op);
            if (row == null)
            {
                return null;
            }
            if (voucher != null)
            {
                return Array.IndexOf(row.Kinds, voucher) >= 0 ? voucher : null;
            }
            return row.Fixed ? row.Kinds[0] : null;
        }

        // 路径恰为 vouchers/<Route>、请求体 type 等于规则的单据类型、写入分类 op 在该行里、生单来源与 action 对得上才放行。
        internal static bool Covers(ReadOnlyExceptionRule rule, string path, string type, string classOp,
            Dictionary<string, object> body)
        {
            Row row = rule == null ? null : Find(rule.Op);
            string kind = row == null ? null : VoucherOf(rule.Op, rule.Voucher);
            if (kind == null || rule.Archives != null || !string.Equals(path, Root + RouteOf(row), StringComparison.Ordinal))
            {
                return false;
            }
            return string.Equals(type, kind, StringComparison.Ordinal) && Array.IndexOf(row.ClassOps, classOp) >= 0
                && SourceOk(SourceOf(row, kind), kind, body) && ActionOk(row, body);
        }

        // 省略 source_type 即该单据类型的缺省来源（Kinds.GenerateFrom），与规定的来源比较；
        // 所以只放行参照退货单的 generate_return 项不放行省略来源的请求。
        static bool SourceOk(string source, string kind, Dictionary<string, object> body)
        {
            object raw;
            if (source == null)
            {
                return true;
            }
            if (body == null || !body.TryGetValue(SourceField, out raw))
            {
                return string.Equals(DefaultSource(kind), source, StringComparison.Ordinal);
            }
            return string.Equals(raw as string, source, StringComparison.Ordinal);
        }

        static string DefaultSource(string kind)
        {
            VoucherKind k = Kinds.Find(kind);
            return k == null ? null : k.GenerateFrom;
        }

        static bool ActionOk(Row row, Dictionary<string, object> body)
        {
            object raw;
            if (row.Actions == null)
            {
                return true;
            }
            if (body == null || !body.TryGetValue(ActionField, out raw))
            {
                return false;
            }
            return Array.IndexOf(row.Actions, raw as string) >= 0;
        }
    }
}
