using System;
using System.Collections.Generic;
using System.Text;

namespace U8Co
{
    // vouchers/search 的 SQL：在 vouchers/list 的查询（ListSql 的选择列、APPLY、筛选）上加单号包含、往来单位两个条件，
    // 并 LEFT JOIN 客户 / 供应商档案给出 partner_name。标识符只来自 ListKind 和这里的常量表，调用方的值只进 ? 参数。
    // 往来单位列就是 ListKind 的 cus / ven 列（收付款单、应收应付单的 cDwCode 按 cFlag 放在其中之一）；两列都有的类型（出入库单、质检单）任一相等即可。
    internal static class VoucherSearchSql
    {
        public const string PartnerName = "partner_name";
        // order 为 desc 时多选的一列：游标里的日期文本（不进响应条目）。
        public const string CursorDate = "cursor_date";

        public static bool HasInventory(ListKind kind)
        {
            return ListLineFilters.HasInventory(kind);
        }

        public static bool HasPartner(ListKind kind)
        {
            return kind.Has(ListKind.Cus) || kind.Has(ListKind.Ven);
        }

        // 响应键：列表的全部键，有往来单位列的类型另加 partner_name。
        public static string[] Keys(ListKind kind)
        {
            List<string> keys = new List<string>(ListSql.FullKeys(kind));
            if (HasPartner(kind))
            {
                keys.Add(PartnerName);
            }
            return keys.ToArray();
        }

        // SELECT TOP (?) … FROM head h [APPLY] [LEFT JOIN 客户 / 供应商] WHERE [类型条件 AND] h.id > ? [列表筛选]
        // [单号包含] [往来单位] [表头自定义项] [数据权限] ORDER BY h.id（order 为 desc 时按单据日期、主键降序，见 DescPaging）。
        // 选择列另加 defines 的各列（VoucherSearchDefines）。sale_invoice 的 APPLY 只合计有表体权限的行。? 的顺序就是在文本里出现的顺序。
        public static string Build(VoucherSearchArgs args, List<object> ps, WorkContext ctx)
        {
            ListKind kind = args.Kind;
            string id = "h." + kind[ListKind.Id];
            ps.Add(args.Limit + 1);
            StringBuilder sb = new StringBuilder("SELECT TOP (?) ");
            sb.Append(ListSql.FullSelect(kind, ctx));
            if (args.Desc)
            {
                sb.Append(", ").Append(DescPaging.DateSql(kind[ListKind.Date])).Append(" AS ").Append(CursorDate);
            }
            AppendPartnerName(sb, kind);
            VoucherSearchDefines.AppendSelect(sb, args.Defines, kind, ctx);
            sb.Append(" FROM ").Append(kind[ListKind.Head]).Append(" h").Append(ListSql.ApplyOf(kind, ctx, ps));
            AppendJoins(sb, kind);
            sb.Append(" WHERE ");
            if (kind.Has(ListKind.Cond))
            {
                sb.Append(kind[ListKind.Cond]).Append(" AND ");
            }
            AppendAfter(sb, kind, args, ps);
            ListSql.AppendFilters(sb, kind, args.Filters, ps, ctx);
            AppendExtra(sb, kind, args, ps, ctx);
            // 数据权限：与 vouchers/list 同一套条件，放在 WHERE 最后。
            PermHook.Where(sb, ps, ctx, "h");
            if (args.Desc)
            {
                DescPaging.AppendOrderBy(sb, kind[ListKind.Date], new string[] { id });
            }
            else
            {
                sb.Append(" ORDER BY ").Append(id);
            }
            return sb.ToString();
        }

        // 升序：主键大于 after。降序（DescPaging）：没有游标时不限，有游标时取排在（日期，主键）之后的行。
        static void AppendAfter(StringBuilder sb, ListKind kind, VoucherSearchArgs args, List<object> ps)
        {
            string id = "h." + kind[ListKind.Id];
            if (!args.Desc)
            {
                sb.Append(id).Append(" > ?");
                ps.Add(args.After);
            }
            else if (args.Cursor == null)
            {
                sb.Append("1 = 1");
            }
            else
            {
                DescPaging.AppendAfter(sb, ps, kind[ListKind.Date], new string[] { id }, args.Cursor);
            }
        }

        static void AppendPartnerName(StringBuilder sb, ListKind kind)
        {
            bool cus = kind.Has(ListKind.Cus);
            bool ven = kind.Has(ListKind.Ven);
            if (cus && ven)
            {
                sb.Append(", COALESCE(pc.cCusName, pv.cVenName) AS ").Append(PartnerName);
            }
            else if (cus)
            {
                sb.Append(", pc.cCusName AS ").Append(PartnerName);
            }
            else if (ven)
            {
                sb.Append(", pv.cVenName AS ").Append(PartnerName);
            }
        }

        // 客户、供应商编码是档案主键，LEFT JOIN 不会让单据重复。
        static void AppendJoins(StringBuilder sb, ListKind kind)
        {
            if (kind.Has(ListKind.Cus))
            {
                sb.Append(" LEFT JOIN Customer pc ON pc.cCusCode = ").Append(kind[ListKind.Cus]);
            }
            if (kind.Has(ListKind.Ven))
            {
                sb.Append(" LEFT JOIN Vendor pv ON pv.cVenCode = ").Append(kind[ListKind.Ven]);
            }
        }

        static void AppendExtra(StringBuilder sb, ListKind kind, VoucherSearchArgs args, List<object> ps,
            WorkContext ctx)
        {
            AppendCodeLike(sb, kind, args, ps, ctx);
            if (args.Partner != null)
            {
                AppendPartner(sb, kind, args.Partner, ps);
            }
            VoucherSearchDefines.AppendWhere(sb, args.Defines, ps, kind, ctx);
            AppendSettled(sb, kind, args, ctx);
        }

        // sale_invoice 在账套配置了数电号列、且操作员看得见该列时，单号包含同时匹配 U8 单号和该列（同一模式两个 ?）。
        static void AppendCodeLike(StringBuilder sb, ListKind kind, VoucherSearchArgs args, List<object> ps,
            WorkContext ctx)
        {
            if (args.CodeLike == null)
            {
                return;
            }
            string tax = TaxInvoiceNo.SearchColumn(kind, ctx);
            sb.Append(" AND ");
            if (tax == null)
            {
                sb.Append(kind[ListKind.Code]).Append(" LIKE ? ESCAPE '\\'");
                ps.Add(args.CodeLike);
                return;
            }
            sb.Append("(").Append(kind[ListKind.Code]).Append(" LIKE ? ESCAPE '\\' OR h.").Append(tax)
                .Append(" LIKE ? ESCAPE '\\')");
            ps.Add(args.CodeLike);
            ps.Add(args.CodeLike);
        }

        internal static bool SupportsSettled(ListKind kind)
        {
            if (kind == null)
            {
                return false;
            }
            string name = kind[ListKind.Name];
            return name == "sale_invoice" || name == "ar_bill" || name == "ap_bill";
        }

        static void AppendSettled(StringBuilder sb, ListKind kind, VoucherSearchArgs args, WorkContext ctx)
        {
            if (args.Settled == null)
            {
                return;
            }
            if (PermMask.WillMaskAmounts(ctx))
            {
                throw new BridgeException(403, "no_permission", "无权按核销状态筛选：缺少金额字段权限");
            }
            string expr = SettledSql(kind);
            sb.Append(" AND ").Append(expr);
            if ((bool)args.Settled)
            {
                sb.Append(" = 1");
            }
            else
            {
                sb.Append(" = 0");
            }
        }

        static string SettledSql(ListKind kind)
        {
            if (kind[ListKind.Name] == "sale_invoice")
            {
                return ListKinds.SbvSettled;
            }
            return "CASE WHEN ISNULL(h.iRAmount,0) = 0 THEN 1 ELSE 0 END";
        }

        static void AppendPartner(StringBuilder sb, ListKind kind, string partner, List<object> ps)
        {
            bool cus = kind.Has(ListKind.Cus);
            bool ven = kind.Has(ListKind.Ven);
            if (cus && ven)
            {
                sb.Append(" AND (").Append(kind[ListKind.Cus]).Append(" = ? OR ").Append(kind[ListKind.Ven]).Append(" = ?)");
                ps.Add(partner);
                ps.Add(partner);
                return;
            }
            sb.Append(" AND ").Append(kind[cus ? ListKind.Cus : ListKind.Ven]).Append(" = ?");
            ps.Add(partner);
        }
    }
}
