namespace U8Co
{
    // 计量单位组、结算方式、收发类别、采购类型、销售类型、地区分类、银行档案改为可写，走 EAI。
    // 发运方式、付款条件、单据类型与收发类别对照、仓库存货对照、存货货位对照同一条路（新增、修改、删除走 EAI）。
    // get、list 仍按表列名返回（RoRead），新增、修改、删除的字段是 RsXml 的 EAI 标签；调用 U8 之前的校验在 ArcMoreGuard、
    // 删除前的下级与引用检查在 ArcRefs。EAI 目录（Dir.xml）里这七个根标签都是 in="y"，Distribute.xml 指向 U8SrvTrans.IclsCommon。
    // 币种不在这里：Distribute.xml 指向 U8PzInsert.icurrency，实测按 clsPZInsert 的写法（先设 ToEAICon）报 DISP_E_UNKNOWNNAME；
    // 改为不设 ToEAICon、只调 Transact，与凭证类别、科目一起见 ArcGlKinds / ArcGl（docs/u8-notes.md §11）。
    // 行业（TradeClass）、客户收货地址（CusDeliverAdd）在 Dir.xml / Distribute.xml 里没有根标签，仍只读；
    // 汇率的 currencyrate 走 U8PzInsert.icurrencyrate，RsXml 目录里没有它的字段表；经 EAI 分发器新增、受控 SQL 改删（ArcExchWrite）。
    // 未覆盖：这七类 EAI 是否都支持 diffedit（与自定义项档案不同，RsXml 的定位标签只有 code）。
    internal static class ArcKindRwMore
    {
        internal const string UnitGroup = "unit_group";
        internal const string Settle = "settle_style";
        internal const string Rd = "rd_style";
        internal const string PurchaseType = "purchase_type";
        internal const string SaleType = "sale_type";
        internal const string District = "district_class";
        internal const string AaBank = "aa_bank";
        internal const string ExpenseItem = "expense_item";
        internal const string Shipping = "shipping_choice";
        internal const string PayCondition = "pay_condition";
        internal const string VoucherRd = "voucher_rd_style";
        internal const string WhInv = "warehouse_inventory";
        internal const string InvPos = "inventory_position";

        // 计量单位组 UnitGroupXmlRs.xml：换算类型 type（0 无换算、1 固定、2 浮动）新增必填，组里有单位后不能改（ArcMoreGuard）。
        internal static ArcKind UnitGroupKind(ArcKind k)
        {
            ArcKindRw.Eai(k, "unitgroup", "UnitGroupXmlRs.xml");
            k.Resend = new string[] { "name", "type" };
            k.TplSkip = new string[] { "cgrprelinvcode" };
            return k;
        }

        // 结算方式 BalanceTypeXmlRs.xml：编码级次按 GradeDef_Base 的 settlestyle（如 12），级次、末级由桥和 U8 维护。
        // 是否票据管理 flag、对应票据类型 issbilltype 在表里非空，新增缺省 0。
        internal static ArcKind SettleKind(ArcKind k)
        {
            ArcKindRw.Eai(k, "balancetype", "BalanceTypeXmlRs.xml");
            Graded(k, "settlestyle", "code_rank", "end_rank_flag");
            k.Defaults = new string[] { "flag", "0", "issbilltype", "0" };
            return k;
        }

        // 收发类别 ReceiveSendTypeXmlRs.xml：编码级次按 rd_style（如 122）；收发标志 rsflag（1 收、0 发）下级与上级相同，
        // 没给时取上级的，一级必须给（ArcMoreGuard）。
        internal static ArcKind RdKind(ArcKind k)
        {
            ArcKindRw.Eai(k, "receivesendtype", "ReceiveSendTypeXmlRs.xml");
            Graded(k, "rd_style", "sort", "end_flag");
            k.Resend = new string[] { "name", "rsflag" };
            return k;
        }

        // 采购类型 PurchaseTypeXmlRs.xml / 销售类型 SaleTypeXmlRs.xml：入（出）库类别 rstype_code 可空，给了必须是末级收发类别。
        // 是否默认值 bdefau（采购另有委外默认 bpfdefault）在表里非空，新增缺省 0。
        internal static ArcKind PurchaseTypeKind(ArcKind k)
        {
            ArcKindRw.Eai(k, "purchasetype", "PurchaseTypeXmlRs.xml");
            k.Defaults = new string[] { "bdefau", "0", "bpfdefault", "0" };
            k.TplSkip = new string[] { "bdefau", "bpfdefault" };
            return k;
        }

        internal static ArcKind SaleTypeKind(ArcKind k)
        {
            ArcKindRw.Eai(k, "saletype", "SaleTypeXmlRs.xml");
            k.Defaults = new string[] { "bdefau", "0" };
            k.TplSkip = new string[] { "bdefau" };
            return k;
        }

        // 地区分类 DistrictClassXmlRs.xml：编码级次按 districtclass（如 234）。
        internal static ArcKind DistrictKind(ArcKind k)
        {
            ArcKindRw.Eai(k, "districtclass", "DistrictClassXmlRs.xml");
            Graded(k, "districtclass", "sort", "endflag");
            return k;
        }

        // 银行档案（所属银行）AA_BankXmlRs.xml：银行标识 i_id 由 U8 编号。
        internal static ArcKind AaBankKind(ArcKind k)
        {
            ArcKindRw.Eai(k, "aa_bank", "AA_BankXmlRs.xml");
            k.Block = new string[] { "i_id" };
            k.Resend = new string[] { "name" };
            return k;
        }

        // 费用项目（ExpenseItem，实测 U8SrvTrans.IClsCommon.Transact 支持 add / diffedit / delete，cexpccode 必填）。
        internal static ArcKind ExpenseItemKind(ArcKind k)
        {
            ArcKindRw.Eai(k, "expenseitem", "ExpenseItemXmlRs.xml");
            k.Resend = new string[] { "name", "cexpccode" };
            return k;
        }

        // 发运方式 ShippingChoiceXmlRs.xml。字段表的 roottag 写的是 code，EAI 目录（Dir.xml、Distribute.xml）的根标签是 shippingchoice。
        internal static ArcKind ShippingKind(ArcKind k)
        {
            ArcKindRw.Eai(k, "shippingchoice", "ShippingChoiceXmlRs.xml");
            k.Resend = new string[] { "name" };
            return k;
        }

        // 付款条件 PayConditionXmlRs.xml：信用天数 creditdays 在表里非空，新增缺省 0。名称由 U8 按信用天数和优惠条件生成
        // （如 2/10,n/30），调用方给的名称 U8 不用，所以 name 不可写。
        internal static ArcKind PayConditionKind(ArcKind k)
        {
            ArcKindRw.Eai(k, "paycondition", "PayConditionXmlRs.xml");
            k.NameTag = null;
            k.Block = new string[] { "name" };
            k.Defaults = new string[] { "creditdays", "0" };
            return k;
        }

        // 单据类型与收发类别对照 VouchRdContraposeXmlRs.xml：编码是单据业务类型 cvbtid，收发类别是 cvrrcode、cvrscode。
        internal static ArcKind VoucherRdKind(ArcKind k)
        {
            Contrast(k, "vouchrdcontrapose", "VouchRdContraposeXmlRs.xml", new string[] { "cvbtid" });
            k.NoUpdate = true;
            return k;
        }

        // 存货货位对照 InvPosContraposeXmlRs.xml：编码 "<存货编码>:<货位编码>"，优先顺序 iprior 同一存货内唯一（U8 的唯一索引）。
        internal static ArcKind InvPosKind(ArcKind k)
        {
            Contrast(k, "invposcontrapose", "InvPosContraposeXmlRs.xml", new string[] { "cinvcode", "cposcode" });
            k.NoUpdate = true;
            return k;
        }

        // 对照表没有名称和编码标签：编码按 codeTags 发送，不能在 fields 里改。
        static void Contrast(ArcKind k, string root, string file, string[] codeTags)
        {
            ArcKindRw.Eai(k, root, file);
            k.CodeTags = codeTags;
            k.Block = codeTags;
            k.NameTag = null;
        }

        static void Graded(ArcKind k, string keyword, string rankTag, string endTag)
        {
            k.Grade = keyword;
            k.RankTag = rankTag;
            k.EndTag = endTag;
            k.Block = new string[] { rankTag, endTag };
            k.UpdSkip = new string[] { rankTag, endTag };
            k.Resend = new string[] { "name" };
        }
    }
}
