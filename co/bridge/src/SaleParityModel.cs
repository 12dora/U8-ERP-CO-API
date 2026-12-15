using System.Collections.Generic;

namespace U8Co
{
    // 单条一致性违规项：用于 409 parity_violation 的 detail.violations、warn 模式的 parity_warnings 和 vouchers/parity 响应。
    internal sealed class ParityViolation
    {
        public string Rule;
        public string Column;
        public string Row;
        public string Expected;
        public string Actual;

        public Dictionary<string, object> ToMap()
        {
            Dictionary<string, object> map = new Dictionary<string, object>();
            map["rule"] = Rule ?? "";
            map["column"] = Column ?? "";
            map["row"] = Row ?? "";
            map["expected"] = Expected ?? "";
            map["actual"] = Actual ?? "";
            return map;
        }
    }

    // 单张单据一致性校验结果（由 SaleParity.CheckDoc 返回，单据不存在时返回 null）。
    internal sealed class ParityCheckResult
    {
        public string Code;
        public string Version;
        public List<ParityViolation> Violations;
    }

    // 待校验单据的只读快照（由 SaleParitySql 从库里读出，或由 --selftest 直接构造）。
    internal sealed class ParityDoc
    {
        public string Kind;
        public int Id;
        public string Code;
        public string Version;
        public bool IsRed;
        public string Date;
        public string CreateTime;
        public string CusCode;
        public string CusName;
        // 客户档案当前名称（U8 参照视图取 Customer.cCusName，客户改名或来源为空时用于核对）。
        public string ArchiveCusName;
        public string BankCode;
        public string Plan;
        public string CreditFlag;
        public string CreditStart;
        public string CreditDays;
        public string GatheringDate;
        public string SaleOutCode;
        public string ExchName;
        public string TaxRate;
        // 来源单据表头的本单位开户银行与客户名称（发货单取订单；退货单取原发货单或订单；发票取发货单或蓝字发票）。
        public List<string> SourceBanks = new List<string>();
        public List<string> SourceCusNames = new List<string>();
        public List<ParitySourceDispatch> SourceDispatches = new List<ParitySourceDispatch>();
        public List<ParityLine> Lines = new List<ParityLine>();
    }

    internal sealed class ParitySourceDispatch
    {
        public int DlId;
        public bool IsReturn;
        public string Plan;
        public bool DispCredit;
        public string DispDate;
        public string DispStart;
        public string DispDays;
        public string DispDue;
        public string BankCode;
        public string ExchName;
        public string TaxRate;
    }

    internal sealed class ParityLine
    {
        public int LineId;
        public string InvCode;
        public string InvName;
        // 存货档案当前名称（U8 参照视图取 Inventory.cInvName，存货改名或来源为空时用于核对）。
        public string ArchiveInvName;
        public string ItemCode;
        public string ItemName;
        // 含税报价标志（原始文本规整为 "1" / "0" / ""，空表示库里为 NULL）。
        public string SalePriceFlag;
        // 含税单价是否非 0（与 SaleTaxFlag.Keep 同口径）。
        public bool HasTaxPrice;
        public int SrcLineId;
        public string SrcInvName;
        public string SrcItemName;
        public string SrcSalePriceFlag;
        public decimal Qty;
        // 红冲蓝字发票行（SaleBillVouchs.iSBVID > 0）：来源是蓝字发票行而非发货 / 退货行，不走 P02 出库关联。
        public bool FromBlueInvoice;
        public int SaleOutId;
        public string SaleOutCode;
    }

    // U8 账套实时设置快照（每次校验现读，不跨请求缓存）。
    internal sealed class ParitySettings
    {
        public string ActiveBank;
        public string SalePriceTaxed;
        public CreditTerms PlanTerms;
    }
}
