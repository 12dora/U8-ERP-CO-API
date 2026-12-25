using System.Collections.Generic;

namespace U8Co
{
    // stock/serial_history 的来源。次序（Stock 在前，Docs 接着编号）是翻页游标里的单据类别序号，新来源只追加在各自末尾。

    // 库存、质量单据的序列号明细表 ST_SNDetail_*：表头按 U8 序列号组件（UFSTSNSet.xml 的 sTableSN / sMTable / sMainCode）对应。
    internal sealed class SnStockSource
    {
        public string Detail;
        // 单据短码；没有短码的单据为 null。
        public string VouchType;
        // 账套里没有表头表时不关联，单据号、日期为 null。
        public string Head;
        public string Key = "ID";
        // 表头单据号列；该单据没有单据号时为 null。
        public string Code = "cCode";
        public string Date = "dDate";
    }

    // 发货单、退货单、销售发票、拣货单、生产订单上的序列号。数据权限按对应单据的规则：表头对象判 h，表体对象判本行 l。
    internal sealed class SnDocSource
    {
        public string Detail;
        // PermRegistry 的单据读取规则键；没有该单据的查询功能权限时这一来源不返回。
        public string Rule;
        // 账套里缺任意一张时跳过这一来源。
        public string[] Tables;
        // vouch_type、doc_type、row_id、doc_id、line_id、doc_code、doc_date 七列。
        public string Columns;
        // 明细表别名 d，表体行别名 l，表头别名 h。
        public string From;
        public string Cond;
    }

    internal static class ListSnSources
    {
        internal static readonly SnStockSource[] Stock = new SnStockSource[]
        {
            Of("ST_SNDetail_PUIN", "01", "rdrecord01", "cCode"),
            Of("ST_SNDetail_OtherIN", "08", "rdrecord08", "cCode"),
            Of("ST_SNDetail_OtherOut", "09", "rdrecord09", "cCode"),
            Of("ST_SNDetail_PROIN", "10", "rdrecord10", "cCode"),
            Of("ST_SNDetail_MaOut", "11", "rdrecord11", "cCode"),
            Of("ST_SNDetail_SaleOut", "32", "rdrecord32", "cCode"),
            // 库存期初。
            Of("ST_SNDetail_QC", "34", "rdrecord34", "cCode"),
            Dated(Of("ST_SNDetail_Tran", "12", "TransVouch", "cTVCode"), "dTVDate"),
            Of("ST_SNDetail_InvPosAjust", "19", "AdjustPVouch", "cVouchCode"),
            // 不合格品记录单、处理单、期初不合格品。
            Of("ST_SNDetail_QARecord", "45", "ScrapVouch", "cSpCode"),
            Of("ST_SNDetail_QA", "46", "ScrapVouch", "cSpCode"),
            Of("ST_SNDetail_QCUnQ", "55", "ScrapVouch", "cSpCode"),
            // 库存期初合格品、不合格品。
            Keyed(Of("ST_SNDetail_QCQu", "SN88", "St_QCQualifiedSNdetail", null), "AutoID"),
            Keyed(Of("ST_SNDetail_QCScrap", "SN89", "St_QCQualifiedSNdetail", null), "AutoID"),
            // 序列号调整单、借出借用转换单。
            Of("ST_SNDetail_SNAdjVouch", null, "ST_SNAdjustVouch", "cCode"),
            Of("ST_SNDetail_BorrowOutChange", null, "HY_DZ_BorrowOutChange", "cCode")
        };

        const string DispatchFrom = " FROM SA_SNDetail_Disp d LEFT JOIN DispatchLists l ON l.iDLsID = d.idlsid"
            + " LEFT JOIN DispatchList h ON h.DLID = l.DLID";

        internal static readonly SnDocSource[] Docs = new SnDocSource[]
        {
            Dispatch("voucher:dispatch", "dispatch", ListKinds.BlueDispatch),
            Dispatch("voucher:sale_return", "sale_return", ListKinds.RedDispatch),
            Doc("SA_SNDetail_Bill", "voucher:sale_invoice", new string[] { "SaleBillVouchs", "SaleBillVouch" },
                "h.cVouchType AS vouch_type, N'sale_invoice' AS doc_type, d.Seedid AS row_id, d.sbvid AS doc_id, "
                    + "d.autoid AS line_id, h.cSBVCode AS doc_code, h.dDate AS doc_date",
                " FROM SA_SNDetail_Bill d LEFT JOIN SaleBillVouchs l ON l.AutoID = d.autoid"
                    + " LEFT JOIN SaleBillVouch h ON h.SBVID = l.SBVID"),
            // 拣货单：明细挂拣货单行（isdid，同 U8 视图 KC_SNDetail_DispV）。拣货单没有客户等列，数据权限按来源发货单行。
            Doc("KC_SNDetail_Disp", "voucher:dispatch",
                new string[] { "KC_SaleOutOrders", "KC_SaleOutOrder", "DispatchLists", "DispatchList" },
                "CAST(NULL AS nvarchar(10)) AS vouch_type, CAST(NULL AS nvarchar(40)) AS doc_type, d.Seedid AS row_id, "
                    + "p.id AS doc_id, d.isdid AS line_id, k.ccode AS doc_code, k.ddate AS doc_date",
                " FROM KC_SNDetail_Disp d LEFT JOIN KC_SaleOutOrders p ON p.autoid = d.isdid"
                    + " LEFT JOIN KC_SaleOutOrder k ON k.id = p.id"
                    + " LEFT JOIN DispatchLists l ON l.iDLsID = d.idlsid AND k.csource = N'发货单'"
                    + " LEFT JOIN DispatchList h ON h.DLID = l.DLID"),
            Doc("mom_SNDetail", "voucher:production_order", new string[] { "mom_orderdetail", "mom_order" },
                "CAST(NULL AS nvarchar(10)) AS vouch_type, N'production_order' AS doc_type, d.AutoID AS row_id, "
                    + "l.MoId AS doc_id, d.iVouchsID AS line_id, h.MoCode AS doc_code, h.CreateDate AS doc_date",
                " FROM mom_SNDetail d LEFT JOIN mom_orderdetail l ON l.MoDId = d.iVouchsID"
                    + " LEFT JOIN mom_order h ON h.MoId = l.MoId")
        };

        // 账套里要查是否存在的全部表名。
        internal static List<object> Names()
        {
            List<object> names = new List<object>();
            for (int i = 0; i < Stock.Length; i++)
            {
                names.Add(Stock[i].Detail);
                names.Add(Stock[i].Head);
            }
            for (int i = 0; i < Docs.Length; i++)
            {
                names.Add(Docs[i].Detail);
                names.AddRange(Docs[i].Tables);
            }
            return names;
        }

        static SnStockSource Of(string detail, string vouchType, string head, string code)
        {
            SnStockSource source = new SnStockSource();
            source.Detail = detail;
            source.VouchType = vouchType;
            source.Head = head;
            source.Code = code;
            return source;
        }

        static SnStockSource Dated(SnStockSource source, string column)
        {
            source.Date = column;
            return source;
        }

        static SnStockSource Keyed(SnStockSource source, string column)
        {
            source.Key = column;
            return source;
        }

        static SnDocSource Doc(string detail, string rule, string[] tables, string columns, string from)
        {
            SnDocSource source = new SnDocSource();
            source.Detail = detail;
            source.Rule = rule;
            source.Tables = tables;
            source.Columns = columns;
            source.From = from;
            return source;
        }

        // 发货单、退货单同一张明细表和表头，按红蓝字分开用各自的权限规则；委托代销等其他类型没有单据类型名。
        static SnDocSource Dispatch(string rule, string docType, string cond)
        {
            SnDocSource source = Doc("SA_SNDetail_Disp", rule, new string[] { "DispatchLists", "DispatchList" },
                "h.cVouchType AS vouch_type, CASE WHEN h.cVouchType = N'05' THEN N'" + docType + "' END AS doc_type, "
                    + "d.Seedid AS row_id, d.dlid AS doc_id, d.idlsid AS line_id, h.cDLCode AS doc_code, "
                    + "h.dDate AS doc_date",
                DispatchFrom);
            source.Cond = cond;
            return source;
        }
    }
}
