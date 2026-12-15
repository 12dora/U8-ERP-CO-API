using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace U8Co
{
    // 制单后往来明细的回写：与 U8 客户端制单一致，原始往来明细（Ar_Detail / Ap_Detail）按它落在的那条往来分录改写
    // 辅助项 cItem_Class / cItemCode / cItemName，以及（应收 / 应付选项 bFillbackDigest「制单时回写摘要」开着时）摘要 cDigest。
    // 审核（Sign_SaleBill 等）按单据表体写进明细的辅助项和摘要，制单后以分录为准：往来科目不核算项目时辅助项为空，
    // 摘要是分录摘要。选项没有、关着时不动 cDigest。
    // 只改本次 ArapVoucherBack.Entries 刚写了 ino_id 的那批行（同一事务、同一批 Auto_ID），且分录科目必须等于明细的 cCode：
    // 指到别的科目的分录不动，留给提交前后的核对（ArapVoucherRedoNorm.Problem 的 AimSql）拒绝。cCode 不写。
    internal static class ArapVoucherFill
    {
        const string DigestSql = "select cValue from AccInformation where cSysID=? and cName=N'bFillbackDigest'";
        const string ClassSql = "select citem_class as cls from GL_accvouch where iyear=? and iperiod=? and csign=? and ino_id=? and inid=? "
            + "and isnull(citem_id,N'')<>N'' and isnull(citem_class,N'')<>N''";
        const string TableSql = "select f.ctable as t from fitem f where f.citem_class=? and OBJECT_ID(N'dbo.' + f.ctable, N'U') is not null";
        const string ColumnSql = "select convert(varchar(4), count(*)) from sys.columns where object_id=OBJECT_ID(N'dbo.' + ?, N'U') and name in (?,?)";

        // 选项 bFillbackDigest 是否开着（读不到按关）。
        public static bool Digest(object conn, VoucherDoc doc)
        {
            return DigestOn(Rows.Scalar(conn, DigestSql, new object[] { doc.Flag }));
        }

        // 回写一批明细行（ids 是 Auto_ID，都落在凭证的分录 entry 上）。
        public static void Apply(object conn, VoucherPlan plan, VoucherDoc doc, int entry, List<object> ids, bool digest)
        {
            object[] at = GlSql.With(GlSql.KeyArgs(plan.Key), new object[] { entry });
            GlSql.Exec(conn, FillSql(doc.Detail, digest, ids.Count), GlSql.With(GlSql.With(at, new object[] { plan.PzId }), ids.ToArray()));
            string cls = Rows.Scalar(conn, ClassSql, at);
            if (cls != null && cls.Trim().Length > 0)
            {
                Names(conn, doc.Detail, cls.Trim(), at, ids);
            }
        }

        // 选项值是否为开（AccInformation 布尔值存 1 / 0，也认 true / false）；没有这一行或关着都不回写摘要。
        internal static bool DigestOn(string value)
        {
            string text = value == null ? "" : value.Trim();
            return text == "1" || text.Equals("true", StringComparison.OrdinalIgnoreCase);
        }

        // 明细行（Auto_ID 在列表里）对到凭证上的分录 g.inid = 本批的分录号，且科目相同。
        // 项目名称先清空，分录有项目的另由 Names 按项目档案补上。detail 是常量表名（Ar_Detail / Ap_Detail），count 是 Auto_ID 个数。
        internal static string FillSql(string detail, bool digest, int count)
        {
            return "update d set d.cItem_Class=g.citem_class, d.cItemCode=g.citem_id, d.cItemName=null"
                + (digest ? ", d.cDigest=g.cdigest" : "") + " from " + detail
                + " d inner join GL_accvouch g on g.iyear=? and g.iperiod=? and g.csign=? and g.ino_id=? and g.inid=? and g.ccode=d.cCode"
                + " where d.cPZid=? and d.Auto_ID in (?" + new StringBuilder().Insert(0, ",?", count - 1).ToString() + ")";
        }

        // 项目档案的编码列、名称列：存货核算（ctable=inventory）是 cInvCode / cInvName，其余项目大类（fitemss<大类>）是 citemcode / citemname；
        // 别的写法没有。
        internal static string[] ItemColumns(string table)
        {
            if (!IsIdentifier(table))
            {
                return null;
            }
            if (table.Equals("inventory", StringComparison.OrdinalIgnoreCase))
            {
                return new string[] { "cInvCode", "cInvName" };
            }
            return table.StartsWith("fitemss", StringComparison.OrdinalIgnoreCase) ? new string[] { "citemcode", "citemname" } : null;
        }

        // 表名只含字母、数字、下划线（拼进语句前的最后一道校验；表名本身取自账套 fitem.ctable 且已在库里查到）。
        internal static bool IsIdentifier(string name)
        {
            return name != null && Regex.IsMatch(name, "^[A-Za-z0-9_]{1,100}\\z");
        }

        // 只改本批里和分录科目相同的行（与 FillSql 同一条件，科目对不上被跳过的行不动）。参数：项目大类、凭证键 4 个、分录号、Auto_ID。
        internal static string NameSql(string detail, string table, string[] columns, int count)
        {
            return "update d set d.cItemName=(select top 1 i.[" + columns[1] + "] from [" + table + "] i where i.[" + columns[0]
                + "]=d.cItemCode) from " + detail + " d where d.cItem_Class=? and d.cItemCode is not null and exists (select 1 from GL_accvouch g "
                + "where g.iyear=? and g.iperiod=? and g.csign=? and g.ino_id=? and g.inid=? and g.ccode=d.cCode) and d.Auto_ID in (?"
                + new StringBuilder().Insert(0, ",?", count - 1).ToString() + ")";
        }

        // 项目名称取项目档案的名称（档案表和列取自 fitem.ctable，都在库里查到才写）；查不到时保持为空。
        static void Names(object conn, string detail, string cls, object[] at, List<object> ids)
        {
            string table = Rows.Scalar(conn, TableSql, new object[] { cls });
            string[] columns = ItemColumns(table == null ? null : table.Trim());
            if (columns == null)
            {
                return;
            }
            string found = Rows.Scalar(conn, ColumnSql, new object[] { table.Trim(), columns[0], columns[1] });
            if (found == null || found.Trim() != "2")
            {
                return;
            }
            GlSql.Exec(conn, NameSql(detail, table.Trim(), columns, ids.Count), GlSql.With(GlSql.With(new object[] { cls }, at), ids.ToArray()));
        }
    }
}
