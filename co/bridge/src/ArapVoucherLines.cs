using System;
using System.Collections.Generic;

namespace U8Co
{
    // 一行分录连同合并、回写要用的信息。
    internal sealed class VoucherRow
    {
        public GlLine Line;
        // 这一行分录汇总了哪些往来明细行（Auto_ID），合并时一起并过来。
        public List<string> Aids = new List<string>();
        public string Op = "";
        public bool Marked;
        // 来自第几张单据（VoucherPlan.Docs 的下标）；合并制单不跨单据合并分录。
        public int Bill;
        public bool Controlled;
        // 科目的受控系统 code.cother（AR / AP，非受控为空；ArapVoucherParity.Role）。
        public string Control = "";
        public bool Cash;
        public bool CashItem;
        // 本行汇总了哪些销售发票表体行的收入（合并时一起并过来，ArapVoucherIncome）。
        public List<VoucherPart> Income = new List<VoucherPart>();
        // 科目名称（code.ccode_name）。
        public string AccountName = "";
        // 本行汇总了哪些销售发票表体行（VoucherPart.Src，合并时一起并过来）；Loose：有一部分不是从发票表体行拼出的。
        // 按行摘要 line_digests 据此定这一行的摘要（ArapVoucherLineDigest.Of）。
        public List<string> Src = new List<string>();
        public bool Loose;
        // 对方分录（发票的收入 / 采购、税金，应收应付单的表体科目）；Opposite：已换到借贷另一方（ArapVoucherOpposite）。
        public bool Contra;
        public bool Opposite;
        // 本单的整张摘要（调用方的 digest 或按单据取的，ArapVoucherDigest）；给了 line_digests 时行上的摘要可以不同。
        public string DocDigest = "";
    }

    // 科目校验和辅助核算：科目要存在、末级、未封存、不核算外币；只按科目要求（code 的 bcus / bsup / bdept / bperson /
    // bitem）填辅助项，值取自单据，缺了 409，不去猜。往来单位按 flag 只能是客户（AR）或供应商（AP）。
    // 项目大类是「存货核算」（fitem.ctable = inventory）时项目取存货编码，其余大类要单据行上带了同一大类的项目。
    // 有客户或供应商辅助项的行另写业务员姓名（cname，同 U8 写入的 GL_accvouch；单据没有业务员写「-」）。
    // 数量只写在有计量单位（code.cmeasure）的科目上（按 income_accounts 改写之后的最终科目），其余行数量为 0（同 U8 制单）。
    internal static class ArapVoucherLines
    {
        internal const string AccountSql = "select ccode, convert(int, isnull(bend,0)) bend, convert(int, isnull(bclose,0)) bclose, "
            + "convert(int, isnull(bdept,0)) bdept, convert(int, isnull(bperson,0)) bperson, convert(int, isnull(bcus,0)) bcus, "
            + "convert(int, isnull(bsup,0)) bsup, convert(int, isnull(bitem,0)) bitem, isnull(cass_item,N'') cass_item, "
            + "convert(int, isnull(bcash,0)) bcash, convert(int, isnull(bbank,0)) bbank, convert(int, isnull(bCashItem,0)) bcashitem, "
            + "isnull(cother,N'') cother, isnull(cexch_name,N'') cexch_name, isnull(ccode_name,N'') ccode_name, "
            + "isnull(cmeasure,N'') cmeasure from code where iyear=? and ccode=?";

        public static List<VoucherRow> Build(object conn, VoucherDoc doc, List<VoucherPart> parts, int year)
        {
            Dictionary<string, Dictionary<string, object>> cache = new Dictionary<string, Dictionary<string, object>>(
                StringComparer.OrdinalIgnoreCase);
            Dictionary<string, string> names = new Dictionary<string, string>(StringComparer.Ordinal);
            List<VoucherRow> rows = new List<VoucherRow>();
            foreach (VoucherPart part in parts)
            {
                GlLine line = NewLine(part);
                Dictionary<string, object> acct = Checked(conn, doc.Flag, year, part, line, cache);
                VoucherRow row = Row(part, line, acct);
                if (row.Line.Customer.Length > 0 || row.Line.Supplier.Length > 0)
                {
                    row.Op = PersonName(conn, part.Ctx.Person, names);
                }
                rows.Add(row);
            }
            return rows;
        }

        // 校验过科目、填好辅助项的一行（acct 是 AccountSql 的一行）：科目名称、收入对应、现金 / 受控标记、回写标记、数量。
        internal static VoucherRow Row(VoucherPart part, GlLine line, Dictionary<string, object> acct)
        {
            VoucherRow row = new VoucherRow();
            row.Line = line;
            row.AccountName = GlSql.Col(acct, "ccode_name");
            if (part.BillLine.Length > 0)
            {
                row.Income.Add(part);
            }
            bool cash = GlSql.Bit(acct, "bcash") || GlSql.Bit(acct, "bbank");
            row.Cash = cash;
            row.CashItem = GlSql.Bit(acct, "bcashitem");
            row.Control = GlSql.Col(acct, "cother");
            row.Controlled = row.Control.Length > 0;
            row.Contra = part.Kind == ArapVoucherBuild.OppPart;
            // 往来行都回写明细 ino_id，结算行在现金 / 银行科目上时不写（同 U8）。
            row.Marked = part.Kind == ArapVoucherBuild.DwPart || (part.Kind == ArapVoucherBuild.SettlePart && !cash);
            if (part.Aid.Length > 0)
            {
                row.Aids.Add(part.Aid);
            }
            if (part.Src.Length > 0)
            {
                row.Src.Add(part.Src);
            }
            else
            {
                row.Loose = true;
            }
            // 数量只给对方分录（发票的收入 / 采购行；税金行 Qty 本来就是 0），且最终科目有计量单位。
            bool measure = GlSql.Col(acct, "cmeasure").Trim().Length > 0;
            line.Qty = measure && row.Contra ? part.Qty : 0;
            return row;
        }

        // 科目校验和辅助核算；income_accounts 改写的科目不合格时 409 点名发票行（ArapVoucherIncome.Named）。
        static Dictionary<string, object> Checked(object conn, string flag, int year, VoucherPart part, GlLine line,
            Dictionary<string, Dictionary<string, object>> cache)
        {
            try
            {
                Dictionary<string, object> acct = Account(conn, year, part.Account, cache);
                Currency(acct, part, line);
                Aux(conn, flag, acct, part.Ctx, line);
                return acct;
            }
            catch (BridgeException ex)
            {
                throw ArapVoucherIncome.Named(part, ex);
            }
        }

        // 外币科目按单据外币和汇率写原币金额；本币科目只写本币（同 U8 外币单据制单）。
        static void Currency(Dictionary<string, object> acct, VoucherPart part, GlLine line)
        {
            string acctCur = GlSql.Col(acct, "cexch_name").Trim();
            if (acctCur.Length == 0)
            {
                return;
            }
            if (part.Currency.Length == 0 || !acctCur.Equals(part.Currency, StringComparison.OrdinalIgnoreCase))
            {
                throw ArapVoucherDoc.Refuse("科目 " + line.Account + " 核算外币 " + acctCur + "，与单据币种不符");
            }
            if (part.Rate <= 0)
            {
                throw ArapVoucherDoc.Refuse("科目 " + line.Account + " 核算外币，但单据汇率为 0");
            }
            line.Currency = acctCur;
            line.Rate = part.Rate;
            line.Fc = part.Fc;
        }

        internal static GlLine NewLine(VoucherPart part)
        {
            GlLine line = new GlLine();
            line.Account = part.Account;
            line.Digest = "";
            line.Debit = part.Debit ? part.Amount : 0;
            line.Credit = part.Debit ? 0 : part.Amount;
            line.Dept = "";
            line.Person = "";
            line.Customer = "";
            line.Supplier = "";
            line.ItemClass = "";
            line.Item = "";
            line.Settle = part.Settle;
            line.DocNo = part.DocNo;
            line.DocDate = part.DocDate;
            line.Currency = "";
            return line;
        }

        static Dictionary<string, object> Account(object conn, int year, string code,
            Dictionary<string, Dictionary<string, object>> cache)
        {
            Dictionary<string, object> acct;
            if (cache.TryGetValue(code, out acct))
            {
                return acct;
            }
            if (code.Length == 0)
            {
                throw ArapVoucherDoc.Refuse("往来明细或单据表体上缺科目，请在 U8 客户端制单");
            }
            acct = Rows.One(conn, AccountSql, new object[] { year, code });
            string name = "科目 " + code;
            if (acct == null)
            {
                throw ArapVoucherDoc.Refuse(name + " 不存在");
            }
            if (!GlSql.Bit(acct, "bend"))
            {
                throw ArapVoucherDoc.Refuse(name + " 不是末级科目");
            }
            if (GlSql.Bit(acct, "bclose"))
            {
                throw ArapVoucherDoc.Refuse(name + " 已封存");
            }
            cache[code] = acct;
            return acct;
        }

        static void Aux(object conn, string flag, Dictionary<string, object> acct, VoucherCtx ctx, GlLine line)
        {
            string name = "科目 " + line.Account;
            if (GlSql.Bit(acct, "bcus"))
            {
                Need(flag == "AR", name + " 核算客户，但单据的往来单位是供应商");
                line.Customer = Need(ctx.Dw, name + " 核算客户，单据没有客户");
            }
            if (GlSql.Bit(acct, "bsup"))
            {
                Need(flag == "AP", name + " 核算供应商，但单据的往来单位是客户");
                line.Supplier = Need(ctx.Dw, name + " 核算供应商，单据没有供应商");
            }
            if (GlSql.Bit(acct, "bperson"))
            {
                line.Person = Need(ctx.Person, name + " 核算个人，单据没有业务员");
                line.Dept = ctx.Dept.Length > 0 ? ctx.Dept : PersonDept(conn, ctx.Person);
                Need(line.Dept, name + " 核算个人，业务员没有部门");
            }
            if (GlSql.Bit(acct, "bdept"))
            {
                line.Dept = Need(line.Dept.Length > 0 ? line.Dept : ctx.Dept, name + " 核算部门，单据没有部门");
            }
            if (GlSql.Bit(acct, "bitem"))
            {
                Item(conn, GlSql.Col(acct, "cass_item"), ctx, line, name);
            }
        }

        static void Item(object conn, string cls, VoucherCtx ctx, GlLine line, string name)
        {
            string table = Rows.Scalar(conn, "select isnull(ctable,N'') from fitem where citem_class=?", new object[] { cls }) ?? "";
            line.ItemClass = cls;
            line.ItemByStock = table.Trim().Equals("inventory", StringComparison.OrdinalIgnoreCase);
            line.Item = Need(ItemOf(cls, line.ItemByStock, ctx), line.ItemByStock
                ? name + " 核算存货项目，单据行没有存货"
                : name + " 核算项目（大类 " + cls + "），单据没有该大类的项目");
        }

        // 核算项目的科目从单据行取的项目：大类档案是存货时取存货编码，其余取单据行上同一大类的项目；取不到为空。
        internal static string ItemOf(string cls, bool byStock, VoucherCtx ctx)
        {
            if (byStock)
            {
                return ctx.Inventory;
            }
            return ctx.ItemClass.Equals(cls, StringComparison.OrdinalIgnoreCase) ? ctx.ItemCode : "";
        }

        static string PersonDept(object conn, string person)
        {
            return (Rows.Scalar(conn, "select isnull(cDepCode,N'') from Person where cPersonCode=?", new object[] { person }) ?? "").Trim();
        }

        static string PersonName(object conn, string person, Dictionary<string, string> names)
        {
            if (person.Length == 0)
            {
                return "-";
            }
            string name;
            if (!names.TryGetValue(person, out name))
            {
                name = (Rows.Scalar(conn, "select isnull(cPersonName,N'') from Person where cPersonCode=?", new object[] { person }) ?? "").Trim();
                names[person] = name;
            }
            return name.Length > 0 ? name : "-";
        }

        static void Need(bool ok, string message)
        {
            if (!ok)
            {
                throw ArapVoucherDoc.Refuse(message);
            }
        }

        static string Need(string value, string message)
        {
            if (value == null || value.Length == 0)
            {
                throw ArapVoucherDoc.Refuse(message);
            }
            return value;
        }
    }
}
