namespace U8Co
{
    // ListKinds 的形态转换单、调拨申请单、盘点单。列顺序同 ListKinds.cs 的说明。
    // 形态转换单、组装单、拆卸单同表 AssemVouch，表头没有仓库（仓库在行上），各按 cVouchType 15 / 13 / 14 列；
    // 调拨申请单的 wh / dep 是调出方，调入方在附加列（同调拨单 TvExtra）；盘点单的审核人是 cAccounter / dveridate。
    // 表体有 rowversion 的（调拨申请 ST_AppTransVouchs.ufts、盘点 CheckVouchs.cbufts）增量按表头、表体较大的算；
    // 形态转换的 AssemVouchs 没有 rowversion，只按表头（账套库核对过）。
    internal static partial class ListKinds
    {
        const string AvExtra = "h.cIRdCode AS in_rd_code, h.cORdCode AS out_rd_code, h.csource AS source, "
            + "h.dnmaketime AS created_at, h.dnmodifytime AS modified_at";
        const string KitExtra = "h.cAccPCode AS kit_code, " + AvExtra;
        const string CvExtra = "h.cIRdCode AS in_rd_code, h.cORdCode AS out_rd_code, h.dACDate AS check_date, "
            + "h.csource AS source, h.dnmaketime AS created_at, h.dnmodifytime AS modified_at";
        // 领料申请单：表头没有仓库（仓库在行上），表体 MaterialAppVouchs 没有 rowversion，增量只按表头 ufts。
        const string MaExtra = "h.cRdCode AS rd_code, h.cMemo AS memo, h.csource AS source, h.dnmaketime AS created_at, "
            + "h.dnmodifytime AS modified_at";
        const string PaExtra = "h.cMemo AS memo, h.csource AS source, h.dnmaketime AS created_at, "
            + "h.dnmodifytime AS modified_at";

        // 不合格品单据：仓库是 cOutWhCode；source 是记录单来源（手工录入为「库存」）。
        const string SpExtra = "h.cORdCode AS out_rd_code, h.cMemo AS memo, h.cSource AS source, h.dnmaketime AS created_at, "
            + "h.dnmodifytime AS modified_at";

        // 限额领料单：表头没有审核人，verified 恒为 0；PlanDate 是文本列，写法不是日期的当作空。仓库在行上。
        const string LiDate = "CASE WHEN ISDATE(h.PlanDate)=1 THEN CONVERT(datetime, h.PlanDate) END";
        const string LiExtra = "h.cPSPCode AS product, h.Quantity AS product_quantity, h.cRdCode AS rd_code, h.cMemory AS memo, "
            + "h.cMPID AS mo_code, h.dnmodifytime AS modified_at";

        static string[][] StMiscRows()
        {
            return new string[][]
            {
                new string[] { "shape_change", "AssemVouch", "ID", "h.cAVCode", "h.dAVDate",
                    null, null, null, "h.cDepCode", "h.cPersonCode", "h.cMaker",
                    "h.cVerifyPerson", "h.dVerifyDate", null, null, null, null,
                    "ufts", null, null, null, "h.cVouchType = N'15'", AvExtra, null },
                // 组装单、拆卸单：附加列另有配套件 kit_code。
                new string[] { "assembly", "AssemVouch", "ID", "h.cAVCode", "h.dAVDate",
                    null, null, null, "h.cDepCode", "h.cPersonCode", "h.cMaker",
                    "h.cVerifyPerson", "h.dVerifyDate", null, null, null, null,
                    "ufts", null, null, null, "h.cVouchType = N'13'", KitExtra, null },
                new string[] { "disassembly", "AssemVouch", "ID", "h.cAVCode", "h.dAVDate",
                    null, null, null, "h.cDepCode", "h.cPersonCode", "h.cMaker",
                    "h.cVerifyPerson", "h.dVerifyDate", null, null, null, null,
                    "ufts", null, null, null, "h.cVouchType = N'14'", KitExtra, null },
                new string[] { "transfer_request", "ST_AppTransVouch", "ID", "h.cTVCode", "h.dTVDate",
                    null, null, "h.cOWhCode", "h.cODepCode", "h.cPersonCode", "h.cMaker",
                    "h.cVerifyPerson", "h.dVerifyDate", "h.cCloser", null, null, null,
                    "ufts", "ST_AppTransVouchs", "ID", "ufts", null, TvExtra, null },
                new string[] { "stock_check", "CheckVouch", "ID", "h.cCVCode", "h.dCVDate",
                    null, null, "h.cWhCode", "h.cDepCode", "h.cPersonCode", "h.cMaker",
                    "h.cAccounter", "h.dveridate", null, null, null, null,
                    "ufts", "CheckVouchs", "ID", "cbufts", null, CvExtra, null },
                // 货位调整单：表体 AdjustPVouchs 没有 rowversion，增量只按表头 ufts（账套库核对过）。
                new string[] { "position_adjust", "AdjustPVouch", "Id", "h.cVouchCode", "h.dDate",
                    null, null, "h.cWhCode", "h.cDepCode", "h.cPersonCode", "h.cMaker",
                    "h.chandler", "h.dVeriDate", null, null, null, null,
                    "ufts", null, null, null, null, PaExtra, null },
                // 不合格品记录单、处理单：同表 ScrapVouch，按 cVouchType 分开；表体没有 rowversion，增量只按表头 ufts。
                new string[] { StockScrap.RecordName, "ScrapVouch", "Id", "h.cSpCode", "h.dDate",
                    "h.cCusCode", "h.cVenCode", "h.cOutWhCode", "h.cDepCode", "h.cPersonCode", "h.cMaker",
                    "h.cVerifyPerson", "h.dVerifyDate", null, null, null, null,
                    "ufts", null, null, null, "h.cVouchType = N'45'", SpExtra, null },
                new string[] { StockScrap.DisposalName, "ScrapVouch", "Id", "h.cSpCode", "h.dDate",
                    "h.cCusCode", "h.cVenCode", "h.cOutWhCode", "h.cDepCode", "h.cPersonCode", "h.cMaker",
                    "h.cVerifyPerson", "h.dVerifyDate", null, null, null, null,
                    "ufts", null, null, null, "h.cVouchType = N'46'", SpExtra, null },
                new string[] { MaterialApp.KindName, "MaterialAppVouch", "ID", "h.cCode", "h.dDate",
                    null, null, null, "h.cDepCode", "h.cPersonCode", "h.cMaker",
                    "h.cHandler", "h.dVeriDate", "h.cCloser", null, null, null,
                    "ufts", null, null, null, null, MaExtra, null },
                new string[] { StockLimit.KindName, "MatchVouch", "ID", "h.cVouchCode", LiDate,
                    null, null, null, null, null, "h.cMaker",
                    null, null, "h.cCloser", null, "0", null,
                    "ufts", null, null, null, null, LiExtra, null }
            };
        }
    }
}
