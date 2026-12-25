using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 跨月检查（DocMonthGate）用的单据日期：类型名单，以及表、日期列、主键列（都取自列表元数据 ListKinds，不另列一份）。
    // 名单与 API write_policy_month.TYPES 相同。
    internal static class DocMonthDates
    {
        public static readonly string[] Names = new string[]
        {
            "sale_order", "dispatch", "sale_return", "sale_invoice", "sale_out", "purchase_in", "other_in", "other_out",
            "product_in", "material_out", "transfer", "ar_receipt", "ar_bill", "ar_refund",
            // 应付一侧（同表，与应收对称）。
            "purchase_invoice", "ap_payment", "ap_bill", "ap_refund"
        };

        // 凭证重做与取消制单连带弃审：凭证引用的销售 / 采购发票（与 ArapVoucherRedoCheck.InvoiceRowsSql 同一口径）的主键和单据日期，
        // 按往来分录顺序。
        internal const string RedoWhere = "d.cPZid=? and d.cFlag=N'AR' and d.cProcStyle=d.cVouchType";
        internal const string RedoJoin = "s.cSBVCode=d.cVouchID and s.cVouchType=d.cVouchType";
        internal const string RedoSql = "select convert(varchar(20), s.SBVID) as i, convert(varchar(10), s.dDate, 23) as d"
            + " from Ar_Detail d join SaleBillVouch s on " + RedoJoin
            + " where " + RedoWhere + " and d.cVouchType in (N'26',N'27')"
            + " group by s.SBVID, s.dDate order by " + ArapVoucherRedoCheck.FirstEntry + ", s.SBVID";
        internal const string PurWhere = "d.cPZid=? and d.cFlag=N'AP' and d.cProcStyle=d.cVouchType";
        internal const string PurJoin = "p.cPBVCode=d.cVouchID and p.cPBVBillType=d.cVouchType";
        internal const string PurSql = "select convert(varchar(20), p.PBVID) as i, convert(varchar(10), p.dPBVDate, 23) as d"
            + " from Ap_Detail d join PurBillVouch p on " + PurJoin
            + " where " + PurWhere + " and d.cVouchType in (" + PuBillType.SqlIn + ")"
            + " group by p.PBVID, p.dPBVDate order by " + ArapVoucherRedoCheck.FirstEntry + ", p.PBVID";
        internal const string ArBillSql = "select convert(varchar(20), h.Auto_ID) as i, convert(varchar(10), h.dVouchDate, 23) as d"
            + " from Ar_Detail d join Ap_Vouch h on h.cVouchID=d.cVouchID and h.cVouchType=d.cVouchType and h.cFlag=d.cFlag"
            + " where " + RedoWhere + " and d.cVouchType=N'R0'"
            + " group by h.Auto_ID, h.dVouchDate order by " + ArapVoucherRedoCheck.FirstEntry + ", h.Auto_ID";
        internal const string ApBillSql = "select convert(varchar(20), h.Auto_ID) as i, convert(varchar(10), h.dVouchDate, 23) as d"
            + " from Ap_Detail d join Ap_Vouch h on h.cVouchID=d.cVouchID and h.cVouchType=d.cVouchType and h.cFlag=d.cFlag"
            + " where " + PurWhere + " and d.cVouchType=N'P0'"
            + " group by h.Auto_ID, h.dVouchDate order by " + ArapVoucherRedoCheck.FirstEntry + ", h.Auto_ID";
        internal const string ArReceiptSql = "select convert(varchar(20), h.iID) as i, convert(varchar(10), h.dVouchDate, 23) as d"
            + " from Ar_Detail d join Ap_CloseBill h on h.cVouchID=d.cVouchID and h.cVouchType=d.cVouchType and h.cFlag=d.cFlag"
            + " where " + RedoWhere + " and d.cVouchType=N'48'"
            + " group by h.iID, h.dVouchDate order by " + ArapVoucherRedoCheck.FirstEntry + ", h.iID";
        internal const string ArRefundSql = "select convert(varchar(20), h.iID) as i, convert(varchar(10), h.dVouchDate, 23) as d"
            + " from Ar_Detail d join Ap_CloseBill h on h.cVouchID=d.cVouchID and h.cVouchType=d.cVouchType and h.cFlag=d.cFlag"
            + " where " + RedoWhere + " and d.cVouchType=N'49'"
            + " group by h.iID, h.dVouchDate order by " + ArapVoucherRedoCheck.FirstEntry + ", h.iID";
        internal const string ApPaymentSql = "select convert(varchar(20), h.iID) as i, convert(varchar(10), h.dVouchDate, 23) as d"
            + " from Ap_Detail d join Ap_CloseBill h on h.cVouchID=d.cVouchID and h.cVouchType=d.cVouchType and h.cFlag=d.cFlag"
            + " where " + PurWhere + " and d.cVouchType=N'49'"
            + " group by h.iID, h.dVouchDate order by " + ArapVoucherRedoCheck.FirstEntry + ", h.iID";
        internal const string ApRefundSql = "select convert(varchar(20), h.iID) as i, convert(varchar(10), h.dVouchDate, 23) as d"
            + " from Ap_Detail d join Ap_CloseBill h on h.cVouchID=d.cVouchID and h.cVouchType=d.cVouchType and h.cFlag=d.cFlag"
            + " where " + PurWhere + " and d.cVouchType=N'48'"
            + " group by h.iID, h.dVouchDate order by " + ArapVoucherRedoCheck.FirstEntry + ", h.iID";

        // {表头表, 日期列, 主键列}；不在名单或列表元数据缺列时为 null。
        public static string[] Meta(string type)
        {
            ListKind kind = Array.IndexOf(Names, type) < 0 ? null : ListKinds.Find(type);
            if (kind == null || !kind.Has(ListKind.Head) || !kind.Has(ListKind.Date) || !kind.Has(ListKind.Id))
            {
                return null;
            }
            return new string[] { kind[ListKind.Head], Bare(kind[ListKind.Date]), kind[ListKind.Id] };
        }

        static string Bare(string column)
        {
            return column.StartsWith("h.", StringComparison.Ordinal) ? column.Substring(2) : column;
        }

        // 已有单据的表头日期（yyyy-MM-dd）；查不到为 null。表名、列名都是 ListKinds 的常量。
        public static string ById(object conn, string type, int id)
        {
            string[] meta = Meta(type);
            if (meta == null)
            {
                return null;
            }
            string sql = "SELECT CONVERT(varchar(10), " + meta[1] + ", 23) AS d FROM " + meta[0] + " WHERE " + meta[2] + "=?";
            return Day(Rows.Scalar(conn, sql, new object[] { id }));
        }

        public const string BadDate = "单据日期必须是 yyyy-MM-dd";

        // 请求体 head 里的单据日期（列名不区分大小写，取第一个，去首尾空白）；没给或为空为 null（U8 用登录日期）。
        // 给了但不是 yyyy-MM-dd 开头的日期 400（field 为 head.<键>），不能靠写法绕过检查。
        public static string HeadDate(Dictionary<string, object> body, string type)
        {
            string[] meta = Meta(type);
            Dictionary<string, object> head = Requests.Field(body, "head") as Dictionary<string, object>;
            if (meta == null || head == null)
            {
                return null;
            }
            foreach (KeyValuePair<string, object> pair in head)
            {
                if (!string.Equals(pair.Key, meta[1], StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                string day = Day(pair.Value);
                if (day == null && !Blank(pair.Value))
                {
                    throw BridgeException.BadField(FieldPath.Join("head", pair.Key), BadDate);
                }
                return day;
            }
            return null;
        }

        static bool Blank(object value)
        {
            string text = value as string;
            return value == null || (text != null && text.Trim().Length == 0);
        }

        // 凭证引用的来源单据 SQL（支持全部 8 类 AR / AP 单据）；其余类型为 null。
        internal static string VoucherSourcesSql(string type)
        {
            switch (type)
            {
                case "sale_invoice":
                    return RedoSql;
                case "purchase_invoice":
                    return PurSql;
                case "ar_bill":
                    return ArBillSql;
                case "ap_bill":
                    return ApBillSql;
                case "ar_receipt":
                    return ArReceiptSql;
                case "ar_refund":
                    return ArRefundSql;
                case "ap_payment":
                    return ApPaymentSql;
                case "ap_refund":
                    return ApRefundSql;
                default:
                    return null;
            }
        }

        // 凭证重做引用的销售发票：{主键, 日期} 按往来分录顺序；查不到为空表（由处理函数照常报错）。
        public static List<KeyValuePair<int, string>> RedoSources(object conn, string pzId)
        {
            return VoucherSources(conn, "sale_invoice", pzId);
        }

        // 凭证引用的来源发票（销售 / 采购）：{主键, 日期} 按往来分录顺序；查不到为空表（由处理函数照常报错）。
        public static List<KeyValuePair<int, string>> VoucherSources(object conn, string type, string pzId)
        {
            List<KeyValuePair<int, string>> found = new List<KeyValuePair<int, string>>();
            string sql = VoucherSourcesSql(type);
            if (sql == null)
            {
                return found;
            }
            foreach (Dictionary<string, object> row in Rows.Query(conn, sql, new object[] { pzId }, ArapVoucherRedoCheck.SourceLimit + 1))
            {
                found.Add(new KeyValuePair<int, string>(CoRows.AsId(CoRows.Col(row, "i")), Day(CoRows.Col(row, "d"))));
            }
            return found;
        }

        // yyyy-MM-dd 开头的文本（去首尾空白，或日期值）取日期部分；其余为 null。
        public static string Day(object value)
        {
            if (value is DateTime)
            {
                return ((DateTime)value).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            }
            string text = value is string ? ((string)value).Trim() : null;
            DateTime day;
            if (text == null || text.Length < 10
                || !DateTime.TryParseExact(text.Substring(0, 10), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day))
            {
                return null;
            }
            return day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        // 同一个月（都是 yyyy-MM-dd）。
        public static bool SameMonth(string a, string b)
        {
            return string.CompareOrdinal(a, 0, b, 0, 7) == 0;
        }
    }
}
