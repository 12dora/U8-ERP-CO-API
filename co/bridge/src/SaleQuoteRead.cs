namespace U8Co
{
    // 销售报价单（销售管理，卡片 16，SA_QuoMain / SA_QuoDetails）：读取、列表、查找；新增、修改、删除、审核、弃审（SaleQuote*.cs）；
    // 整单关闭 / 打开走 VoucherClose（OrderClose vt 21）；销售订单可参照已审核的报价单生成（SaleGenQuote.cs）。
    // 销售 CO（VoucherCO_Sa.ClsVoucherCO_SA）Init 的 VoucherTypeSA 取 21（类型库枚举 SAQuo，已在测试账套核对）；
    // 卡片 16 的 GetDefaultVoucherDom、getDefaltVTID 正常返回。Save、Delete、VerifyVouch 在请求连接的事务里（bManualTrans），
    // 与销售订单同一做法：桥包 CoTrans，U8 拒绝时回滚。表头主键 ID、单号 cCode、日期 dDate；表体外键 ID、行主键 AutoID。
    // 读取走 SaleOrderCo.Load（GetVoucherData），表头状态列见 CoRows.Extra。
    internal static class SaleQuoteRead
    {
        internal const string KindName = "sale_quote";
        internal const int SaVt = 21;
        internal const string Card = "16";

        internal static bool Is(VoucherKind kind)
        {
            return kind != null && kind.Name == KindName;
        }

        // 种类登记（Kinds.SaKinds 调用）。Closable 由 VoucherCloseSpec 派生。
        internal static VoucherKind Kind()
        {
            VoucherKind kind = new VoucherKind();
            kind.Name = KindName;
            kind.Title = "销售报价单";
            kind.Family = "sa";
            kind.SubId = "SA";
            kind.HeadTable = "SA_QuoMain";
            kind.IdColumn = "ID";
            kind.CodeColumn = "cCode";
            kind.BodyTable = "SA_QuoDetails";
            kind.BodyFk = "ID";
            kind.LineIdColumn = "AutoID";
            kind.VerifierColumn = "cVerifier";
            kind.VerifyDateColumn = "dverifydate";
            kind.StType = "";
            kind.BizObjectId = "";
            kind.SaVt = SaVt;
            kind.SaCard = Card;
            kind.GenerateFrom = "";
            kind.Sources = new string[0];
            kind.Creatable = true;
            kind.Updatable = true;
            kind.Deletable = true;
            kind.Verifiable = true;
            kind.Closable = VoucherCloseSpec.IsClosable(KindName);
            kind.VerifySub = "";
            return kind;
        }
    }
}
