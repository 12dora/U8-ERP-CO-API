using System.Collections.Generic;

namespace U8Co
{
    // 签名自检各功能（SigNeed.Feature）给人看的名称。SigTable 里新增功能时在这里加一行（ProbeU8SelfTest 核对）。
    internal static class SigTitles
    {
        static readonly Dictionary<string, string> Names = new Dictionary<string, string>
        {
            { "ado", "数据访问组件（ADO）" }, { "msxml", "XML 组件（MSXML）" }, { "login", "U8 登录" }, { "wf", "审批流" },
            { "sa", "销售单据" }, { "sa-invoice", "销售发票复核" }, { "pu", "采购单据" }, { "st", "库存单据" },
            { "stock-opening", "库存期初结存" }, { "mo", "生产订单" }, { "bom", "物料清单" },
            { "qm", "质量单据" }, { "qm-merge", "合并报检与检验" }, { "qm-reject", "不良品处理单" }, { "qm-other", "其他报检与检验单" },
            { "arap", "收付款单与应收应付单" }, { "arap-audit", "发票应收应付审核" }, { "arap-voucher", "应收应付制单" },
            { "arap-zd", "应收应付制单引擎" }, { "arap-writeoff", "应收应付核销" }, { "arap-writeoff-cancel", "取消核销" },
            { "arap-transfer", "应收应付对冲" }, { "arap-red-offset", "红票对冲" }, { "arap-process-cancel", "取消应收应付处理" },
            { "arap-exchange-gain", "汇兑损益" }, { "arap-bad-debt", "坏账处理" },
            { "gl-write", "总账凭证" }, { "gl-cash-flow", "现金流量录入" }, { "fa-change", "固定资产变动单" },
            { "ia-u8-engine", "存货核算记账与期末处理" }, { "ia-u8-close", "存货核算月末结账" }, { "uap", "通用报表" },
            { "arc-write", "基础档案" }, { "arc-batch-write", "批次档案" }, { "arc-gl-write", "币种与凭证类别档案" },
            { "arc-partner-write", "客户联系人档案" }, { "arc-eai-dist", "固定资产卡片与设备台账" }, { "eai-target", "EAI 导入组件" }
        };

        // 没有登记的返回功能标识本身。
        public static string Of(string feature)
        {
            string name;
            return Names.TryGetValue(feature, out name) ? name : feature;
        }
    }
}
