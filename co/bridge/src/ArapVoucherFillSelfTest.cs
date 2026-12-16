using System;

namespace U8Co
{
    // --selftest 的制单后往来明细回写（ArapVoucherFill）：回写的列（不写 cCode）、只改本批 Auto_ID 且分录科目相同、摘要只在选项开着时写、
    // 占位符个数与参数一致、项目档案表和列只认账套里的两种形状且标识符安全。取消制单连 ino_id 一起清。只核对语句和判断，不连库。
    internal static class ArapVoucherFillSelfTest
    {
        public static void Run()
        {
            CheckSql();
            CheckOption();
            CheckArchive();
            CheckClear();
        }

        static void CheckSql()
        {
            string plain = ArapVoucherFill.FillSql("Ar_Detail", false, 1);
            string full = ArapVoucherFill.FillSql("Ap_Detail", true, 3);
            Expect("af plain cols", plain.StartsWith("update d set d.cItem_Class=g.citem_class, d.cItemCode=g.citem_id, "
                + "d.cItemName=null from Ar_Detail d inner join GL_accvouch g on ", StringComparison.Ordinal) && !plain.Contains("cDigest"));
            Expect("af no ccode write", !plain.Contains("d.cCode=g.") && !full.Contains("d.cCode=g."));
            Expect("af digest cols", full.Contains("d.cItemName=null, d.cDigest=g.cdigest from Ap_Detail d"));
            Expect("af same account", full.Contains("g.inid=? and g.ccode=d.cCode") && !full.Contains("g.inid=d.ino_id"));
            Expect("af own rows", full.EndsWith("where d.cPZid=? and d.Auto_ID in (?,?,?)", StringComparison.Ordinal)
                && plain.EndsWith("d.Auto_ID in (?)", StringComparison.Ordinal));
            Expect("af args", Marks(plain) == 7 && Marks(full) == 9);
        }

        static void CheckOption()
        {
            Expect("af option on", ArapVoucherFill.DigestOn("1") && ArapVoucherFill.DigestOn(" True ") && ArapVoucherFill.DigestOn("true"));
            Expect("af option off", !ArapVoucherFill.DigestOn("0") && !ArapVoucherFill.DigestOn("False") && !ArapVoucherFill.DigestOn("")
                && !ArapVoucherFill.DigestOn(null));
            CheckAccOption();
        }

        static void CheckAccOption()
        {
            Expect("acc option missing true", AccOption.ParseBool(null, true) && AccOption.ParseBool("  ", true));
            Expect("acc option missing false", !AccOption.ParseBool(null, false) && !AccOption.ParseBool("", false));
            Expect("acc option zero false", !AccOption.ParseBool("0", true));
            Expect("acc option fallback sql", AccOption.ValueSql.Contains("nullif(") && AccOption.ValueSql.Contains("cDefault"));
        }

        static void CheckArchive()
        {
            string[] project = ArapVoucherFill.ItemColumns("fitemss98");
            string[] stock = ArapVoucherFill.ItemColumns("inventory");
            Expect("af cols project", project != null && project[0] == "citemcode" && project[1] == "citemname"
                && ArapVoucherFill.ItemColumns("fitemssZF") != null);
            Expect("af cols stock", stock != null && stock[0] == "cInvCode" && stock[1] == "cInvName");
            CheckBadTables();
            string sql = ArapVoucherFill.NameSql("Ar_Detail", "inventory", stock, 2);
            Expect("af name sql", sql.StartsWith("update d set d.cItemName=(select top 1 i.[cInvName] from [inventory] i where i.[cInvCode]"
                + "=d.cItemCode) from Ar_Detail d where d.cItem_Class=? and ", StringComparison.Ordinal) && sql.EndsWith("Auto_ID in (?,?)",
                StringComparison.Ordinal) && Marks(sql) == 8);
            Expect("af name same rows", sql.Contains("g.inid=? and g.ccode=d.cCode) and d.Auto_ID in (?,?)"));
        }

        static void CheckBadTables()
        {
            string[] bad = new string[] { null, "", "code", "fitemss1];drop", "fitemss1 ", "fitemss1\n" };
            foreach (string table in bad)
            {
                Expect("af cols bad", ArapVoucherFill.ItemColumns(table) == null);
            }
        }

        // 取消制单：ino_id 与 cPZid 一起清（没有凭证的原始行 ino_id 都是 NULL）。
        static void CheckClear()
        {
            string clear = ArapVoucherBack.ClearSql("Ar_Detail");
            Expect("af clear ino", clear.Contains("isignseq=null, ino_id=null where cPZid=?") && Marks(clear) == 1);
        }

        static int Marks(string sql)
        {
            int n = 0;
            foreach (char c in sql)
            {
                n += c == '?' ? 1 : 0;
            }
            return n;
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException(name);
            }
        }
    }
}
