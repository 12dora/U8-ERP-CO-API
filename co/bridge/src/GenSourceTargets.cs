using System.Globalization;

namespace U8Co
{
    // 支持多来源生单的目标类型。API 侧同一张表在 co_gen_sources.py，两边由夹具 gen_sources.json 对齐。
    internal static class GenSourceTargets
    {
        static readonly GenSourceTarget[] Table = new GenSourceTarget[]
        {
            SaleInvoice(),
            PurchaseOrder(),
            PurchaseInvoice(),
            PurchaseIn(),
            Arrival(),
            MaterialOut(),
            ProductIn()
        };

        internal static GenSourceTarget Find(string kind)
        {
            for (int i = 0; i < Table.Length; i++)
            {
                if (Table[i].Kind == kind)
                {
                    return Table[i];
                }
            }
            return null;
        }

        static GenSourceTarget MaterialOut()
        {
            GenSourceTarget target = new GenSourceTarget();
            target.Kind = "material_out";
            target.Sources = new string[] { "production_order" };
            return target;
        }

        static GenSourceTarget ProductIn()
        {
            GenSourceTarget target = new GenSourceTarget();
            target.Kind = "product_in";
            target.Sources = new string[] { "qm_product_check", "qm_product_reject", "production_order" };
            return target;
        }

        // 销售发票参照发货单（开关打开后可并入已开票退货单行，负数量），或参照退货单生成红字发票（开关打开后，行数量为正数，由桥取负）。
        static GenSourceTarget SaleInvoice()
        {
            GenSourceTarget target = new GenSourceTarget();
            target.Kind = "sale_invoice";
            target.Sources = new string[] { "dispatch" };
            target.GatedSources = new string[] { "sale_return" };
            target.SignedSources = new string[] { "dispatch" };
            target.Gate = SaleGen.AllowsMixedReturn;
            target.Keys = SaleInvoiceKeys;
            return target;
        }

        // 采购发票参照采购入库单（红字入库单以负数量并入蓝字发票），或直接参照采购订单。
        static GenSourceTarget PurchaseInvoice()
        {
            GenSourceTarget target = new GenSourceTarget();
            target.Kind = "purchase_invoice";
            target.Sources = new string[] { "purchase_in", "purchase_order" };
            target.SignedSources = new string[] { "purchase_in" };
            target.SignedSingle = false;
            return target;
        }

        // 采购订单参照请购单（PuAppGen）。
        static GenSourceTarget PurchaseOrder()
        {
            GenSourceTarget target = new GenSourceTarget();
            target.Kind = "purchase_order";
            target.Sources = new string[] { "purchase_requisition" };
            return target;
        }

        // 采购入库单参照采购订单、到货单或来料检验单（每张检验单 1 行）。
        static GenSourceTarget PurchaseIn()
        {
            GenSourceTarget target = new GenSourceTarget();
            target.Kind = "purchase_in";
            target.Sources = new string[] { "purchase_order", "arrival", "qm_incoming_check" };
            return target;
        }

        // 到货单参照采购订单。
        static GenSourceTarget Arrival()
        {
            GenSourceTarget target = new GenSourceTarget();
            target.Kind = "arrival";
            target.Sources = new string[] { "purchase_order" };
            target.Keys = ArrivalKeys;
            return target;
        }

        // 到货单与采购退货单、到货拒收单同表同编号，另锁 "new:purchase_return"（见 DocLocks.GenerateKeys）。
        static string[] ArrivalKeys(string source, GenSource one)
        {
            return new string[] { source + ":" + one.Id.ToString(CultureInfo.InvariantCulture), "new:purchase_return" };
        }

        // 含负数量的发货来源可能是退货单：同 VoucherHeadFix.LockKeys 锁 "dispatch:<DLID>" 与 "sale_return:<DLID>"。
        static string[] SaleInvoiceKeys(string source, GenSource one)
        {
            return source == "dispatch" && GenSources.HasNegativeLine(one.Lines) ? VoucherHeadFix.LockKeys(one.Id) : null;
        }
    }
}
