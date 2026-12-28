using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace U8Co
{
    // --selftest 的应收 / 应付制单与 U8 制单逐列一致（ArapVoucherParity）：按受控系统的 ccodecontrol / bvalueedit / bPCSedit /
    // bCusSupInput、整张的 bvouchmoneyhold=0、iprice=0、ctext 为 NULL、doutdate、GL_CodeRemark、往来明细 isignseq = 凭证期间
    // （取消制单清空），以及防重复制单按 coutid 认「单号」和「单号 分录号」（GlOutId）。只核对语句和参数，不连库、不建 COM。
    internal static class ArapVoucherParitySelfTest
    {
        public static void Run()
        {
            CheckRole();
            CheckFill();
            CheckPatchSql();
            CheckMarkSql();
            CheckLineMeta();
            CheckOutId();
            CheckOrphan();
        }

        static void CheckRole()
        {
            Expect("ap role ar", Same(ArapVoucherParity.Role("AR"), 0, "AR"));
            Expect("ap role ap", Same(ArapVoucherParity.Role(" ap "), 0, "AP"));
            Expect("ap role none", Same(ArapVoucherParity.Role(""), 1, "! AR AP #") && Same(ArapVoucherParity.Role(null), 1, "! AR AP #"));
        }

        // 应收（1122，cother AR）、收入（无）、销项税（无）：只有第 1 行记受控系统。
        static void CheckFill()
        {
            List<VoucherRow> rows = new List<VoucherRow>();
            rows.Add(Row("1122", true, "AR"));
            rows.Add(Row("6001", false, ""));
            rows.Add(Row("222101", false, ""));
            VoucherPlan plan = new VoucherPlan();
            plan.Docs.Add(new VoucherDoc());
            ArapVoucherPlan.Fill(plan, rows);
            string control;
            Expect("ap fill", plan.Controls.Count == 1 && plan.Controls.TryGetValue(1, out control) && control == "AR"
                && plan.Controlled.Count == 1 && plan.Controlled[0] == 1);
        }

        // 整张：10 个来源列（含 doutdate）+ Role("") 四个 + 凭证键 4 个；受控行：Role 四个 + 键 4 个 + 分录号；
        // GL_CodeRemark 先删后按凭证行插（各 4 个键参数）。
        static void CheckPatchSql()
        {
            string patch = ArapVoucherBack.PatchSql;
            Expect("ap patch cols", patch.Contains("bvalueedit=?, ccodecontrol=?, bPCSedit=?, bCusSupInput=?, bvouchmoneyhold=0, iprice=0, "
                + "ctext1=null, ctext2=null") && patch.Contains("doutdate=") && !patch.Contains("bvalueedit=1"));
            Expect("ap patch args", Marks(patch) == 18);
            string role = ArapVoucherBack.RoleSql;
            Expect("ap role sql", role.Contains("set bvalueedit=?, ccodecontrol=?, bPCSedit=?, bCusSupInput=?")
                && role.EndsWith(" and inid=?", StringComparison.Ordinal) && Marks(role) == 9);
            Expect("ap remark sql", ArapVoucherBack.RemarkSql.StartsWith("insert into GL_CodeRemark (iPeriod, csign, iNo_id, inid, iyear, iYPeriod) ",
                StringComparison.Ordinal) && ArapVoucherBack.RemarkSql.Contains("iyear*100+iperiod") && Marks(ArapVoucherBack.RemarkSql) == 4
                && Marks(ArapVoucherBack.RemarkDropSql) == 4);
        }

        // 回写：外部业务号、日期、类别、凭证号、期间（isignseq）+ 本单三列；取消制单连 isignseq 一起清。
        static void CheckMarkSql()
        {
            string mark = ArapVoucherBack.MarkSql("Ar_Detail");
            Expect("ap mark isignseq", mark.StartsWith("update Ar_Detail set ", StringComparison.Ordinal) && mark.Contains("isignseq=?")
                && Marks(mark) == 8);
            string clear = ArapVoucherBack.ClearSql("Ap_Detail");
            Expect("ap clear isignseq", clear.Contains("isignseq=null") && clear.Contains("cPZid=null") && Marks(clear) == 1);
        }

        // 补回 U8 应用服务清空的四列（仅在行上原列为空、cname 为 '-' 时补入，不覆盖已有值）与回读核对。
        static void CheckLineMeta()
        {
            string sql = ArapVoucherParity.RestoreLineMetaSql;
            Expect("ap meta sql", sql.Contains("csettle=case when ltrim(rtrim(isnull(csettle,N'')))=N'' then coalesce(nullif(?,N''),csettle) else csettle end")
                && sql.Contains("cn_id=case when ltrim(rtrim(isnull(cn_id,N'')))=N'' then coalesce(nullif(?,N''),cn_id) else cn_id end")
                && sql.Contains("dt_date=coalesce(dt_date, cast(convert(date, nullif(?,N''), 23) as datetime))")
                && sql.Contains("cname=case when ltrim(rtrim(isnull(cname,N''))) in (N'',N'-') then coalesce(nullif(?,N''),cname) else cname end")
                && Marks(sql) == 9);
            VoucherPlan plan = new VoucherPlan();
            GlLine l1 = new GlLine { Account = "1002", Settle = "1", DocNo = "PJ01", DocDate = "2026-09-20", Debit = 100m };
            GlLine l2 = new GlLine { Account = "1122", Credit = 100m };
            plan.Draft.Lines.Add(l1);
            plan.Draft.Lines.Add(l2);
            plan.Operators[1] = "张三";
            List<object[]> updates = ArapVoucherParity.LineMetaUpdates(plan.Draft, plan.Operators);
            Expect("ap meta updates", updates.Count == 1 && (int)updates[0][0] == 1 && (string)updates[0][1] == "1"
                && (string)updates[0][2] == "PJ01" && (string)updates[0][3] == "2026-09-20" && (string)updates[0][4] == "张三");
            List<Dictionary<string, object>> rows = new List<Dictionary<string, object>>();
            rows.Add(new Dictionary<string, object> { { "csettle", "1" }, { "cn_id", "PJ01" }, { "dt_date", "2026-09-20" }, { "cname", "张三" } });
            rows.Add(new Dictionary<string, object> { { "csettle", "" }, { "cn_id", "" }, { "dt_date", "" }, { "cname", "-" } });
            Expect("ap meta ok", ArapVoucherParity.LineMetaMismatch(plan, rows) == null);
            rows[0]["csettle"] = "";
            Expect("ap meta settle", ArapVoucherParity.LineMetaMismatch(plan, rows).Contains("结算方式"));
            rows[0]["csettle"] = "1";
            rows[0]["cn_id"] = "";
            Expect("ap meta docno", ArapVoucherParity.LineMetaMismatch(plan, rows).Contains("票号"));
            rows[0]["cn_id"] = "PJ01";
            rows[0]["dt_date"] = "";
            Expect("ap meta docdate", ArapVoucherParity.LineMetaMismatch(plan, rows).Contains("票据日期"));
            rows[0]["dt_date"] = "2026-09-20";
            rows[0]["cname"] = "";
            Expect("ap meta op", ArapVoucherParity.LineMetaMismatch(plan, rows).Contains("业务员"));
        }

        static void CheckOutId()
        {
            Expect("ap like", GlOutId.Like("SK001") == "SK001 %" && GlOutId.Like("A_1%[") == "A\\_1\\%\\[ %");
            Expect("ap cond", GlOutId.Cond("g") == "(g.coutid=? or g.coutid like ? escape N'\\')"
                && GlOutId.Cond("") == "(coutid=? or coutid like ? escape N'\\')");
            Expect("ap match plain", Hit("SK001", "SK001") && Hit("SK001 1", "SK001") && Hit("SK001 12", "SK001"));
            Expect("ap match other", !Hit("SK0012", "SK001") && !Hit("SK00", "SK001") && !Hit("XSK001 1", "SK001") && !Hit(null, "SK001"));
            Expect("ap match wild", Hit("A_1 2", "A_1") && !Hit("AB1 2", "A_1"));
        }

        static void CheckOrphan()
        {
            VoucherDoc doc = new VoucherDoc();
            doc.Flag = "AR";
            doc.VType = "48";
            doc.Code = "SK001";
            object[] args = ArapVoucherDoc.OrphanArgs(doc);
            string sql = ArapVoucherDoc.OrphanSql;
            Expect("ap orphan sql", sql.Contains(GlOutId.Cond("g")) && sql.Contains("d.cVouchID=?") && !sql.Contains("d.cVouchID=g.coutid"));
            Expect("ap orphan args", Marks(sql) == args.Length && args.Length == 6 && (string)args[2] == "SK001"
                && (string)args[3] == "SK001 %" && (string)args[4] == "SK001" && (string)args[5] == "SK001");
        }

        static VoucherRow Row(string account, bool debit, string other)
        {
            VoucherPart part = new VoucherPart();
            part.Account = account;
            part.Debit = debit;
            part.Amount = 100m;
            part.Kind = debit ? ArapVoucherBuild.DwPart : ArapVoucherBuild.OppPart;
            Dictionary<string, object> acct = new Dictionary<string, object>();
            acct["ccode"] = account;
            acct["cother"] = other;
            return ArapVoucherLines.Row(part, ArapVoucherLines.NewLine(part), acct);
        }

        // 按 GlOutId 的条件比一行 coutid（= 单号，或 LIKE「单号 + 空格」开头；SQL Server 的 = 忽略末尾空格）。
        static bool Hit(string coutid, string code)
        {
            if (coutid == null)
            {
                return false;
            }
            return coutid.TrimEnd() == code.TrimEnd() || Like(coutid, GlOutId.Like(code));
        }

        // SQL LIKE（% 任意串、_ 一个字符，\ 转义）转成正则比较。
        static bool Like(string text, string pattern)
        {
            StringBuilder re = new StringBuilder("^");
            for (int i = 0; i < pattern.Length; i++)
            {
                char c = pattern[i];
                if (c == '\\' && i + 1 < pattern.Length)
                {
                    i++;
                    re.Append(Regex.Escape(pattern[i].ToString()));
                }
                else
                {
                    re.Append(c == '%' ? ".*" : c == '_' ? "." : Regex.Escape(c.ToString()));
                }
            }
            return Regex.IsMatch(text, re.Append("$").ToString(), RegexOptions.Singleline);
        }

        static bool Same(object[] role, int edit, string control)
        {
            return role.Length == 4 && (int)role[0] == edit && (string)role[1] == control && (int)role[2] == edit && (int)role[3] == edit;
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
