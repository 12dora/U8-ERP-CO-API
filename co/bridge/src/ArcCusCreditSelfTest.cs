using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest：客户字段的信用、状态与等级、出口键（ArcCusCols 的 Credit / Status / Export）：取值校验、引用声明、
    // 信用单位留空取自己、分公司联动规则、SET 子句。由 ArcCusColsSelfTest 调用。不连库。
    internal static class ArcCusCreditSelfTest
    {
        public static void Run()
        {
            CheckCredit();
            CheckStatus();
            CheckExport();
            CheckBranch();
            CheckSql();
        }

        static void CheckCredit()
        {
            CheckCreditNumbers();
            CheckCreditText();
            CheckCreditCompany();
        }

        static void CheckCreditNumbers()
        {
            Expect("credit line", Parse("credit_line", "0") == "0" && Parse("credit_line", "12345.50") == "12345.5"
                && Parse("credit_line", "") == "");
            Bad("credit line negative", "credit_line", "-0.01");
            Bad("credit line word", "credit_line", "abc");
            Expect("credit days", Parse("credit_days", "30") == "30" && Parse("credit_days", "0") == "0");
            Bad("credit days negative", "credit_days", "-1");
            Bad("credit days frac", "credit_days", "1.5");
            Bad("credit days empty", "credit_days", "");
            Expect("credit days expect empty", ArcCusValue.Parse(ArcCusCols.Of("credit_days"), "", "expect.credit_days", true) == "");
        }

        static void CheckCreditText()
        {
            Expect("credit grade", Parse("credit_grade", "AAA") == "AAA" && Parse("credit_grade", new string('甲', 6)).Length == 6
                && Parse("credit_grade", "") == "");
            Bad("credit grade long", "credit_grade", new string('A', 7));
            Expect("credit bits", Parse("credit_check", "1") == "1" && Parse("credit_by_head", "0") == "0"
                && Parse("credit_days_check", "1") == "1");
            Bad("credit bit empty", "credit_check", "");
            Bad("credit bit word", "credit_days_check", "yes");
        }

        static void CheckCreditCompany()
        {
            ArcCusCol company = ArcCusCols.Of("credit_company");
            Expect("credit company ref", company.Column == "cCusCreditCompany" && company.RefTable == "Customer"
                && company.RefCode == "cCusCode" && company.SelfDefault && company.Max == 20 && !company.EndLevel);
            Expect("credit company clear", Parse("credit_company", "") == "" && Parse("credit_company", "C900002") == "C900002");
            Bad("credit company padded", "credit_company", " C900002");
            Bad("credit company long", "credit_company", new string('C', 21));
            Expect("head self default", ArcCusCols.Of("head_corp_code").SelfDefault && !ArcCusCols.Of("sa_protocol").SelfDefault);
            Expect("credit company sql", ArcCusRefs.RefSql(company, null)
                == "SELECT LTRIM(RTRIM(cCusCode)) AS code FROM Customer WHERE cCusCode=?");
        }

        static void CheckStatus()
        {
            Expect("status bits", Parse("active", "1") == "1" && Parse("limit_sale", "0") == "0");
            Bad("active empty", "active", "");
            Bad("limit word", "limit_sale", "true");
            Expect("price grade", Parse("price_grade", "-1") == "-1" && Parse("price_grade", "0") == "0"
                && Parse("price_grade", "32767") == "32767");
            Bad("price grade low", "price_grade", "-2");
            Bad("price grade high", "price_grade", "32768");
            Bad("price grade frac", "price_grade", "1.5");
            Bad("price grade empty", "price_grade", "");
        }

        static void CheckExport()
        {
            CheckExportRefs();
            CheckExportText();
            CheckExportBranchText();
        }

        static void CheckExportRefs()
        {
            ArcCusCol country = ArcCusCols.Of("country");
            ArcCusCol port = ArcCusCols.Of("port");
            Expect("export country", country.Column == "cCusCountryCode" && country.RefTable == "EX_Nation"
                && country.RefCode == "cNationCode" && country.Max == 10 && !country.EndLevel);
            Expect("export port", port.Column == "cCusPortCode" && port.RefTable == "EX_Port"
                && port.RefCode == "cPortCode" && port.Max == 10);
            Expect("export ref sql", ArcCusRefs.RefSql(country, null)
                == "SELECT LTRIM(RTRIM(cNationCode)) AS code FROM EX_Nation WHERE cNationCode=?");
            Expect("export clear", Parse("country", "") == "" && Parse("port", "") == "");
            Bad("country long", "country", new string('A', 11));
            Bad("port padded", "port", "P1 ");
        }

        static void CheckExportText()
        {
            Expect("english name", Parse("en_name", new string('a', 100)).Length == 100);
            Expect("english addr", Parse("en_addr1", new string('a', 255)).Length == 255 && Parse("en_addr4", "") == "");
            Bad("en name long", "en_name", new string('a', 101));
            Bad("en addr long", "en_addr3", new string('a', 256));
            Expect("rates", Parse("commission_rate", "0") == "0" && Parse("insure_rate", "99.99") == "99.99");
            Expect("rate clear", Parse("commission_rate", "") == "");
            Bad("commission at 100", "commission_rate", "100");
            Bad("insure negative", "insure_rate", "-1");
        }

        static void CheckExportBranchText()
        {
            Expect("branch addr", Parse("branch_addr", new string('a', 255)).Length == 255);
            Expect("branch phone", Parse("branch_phone", new string('1', 100)).Length == 100);
            Expect("branch person", Parse("branch_person", new string('a', 50)).Length == 50);
            Bad("branch addr long", "branch_addr", new string('a', 256));
            Bad("branch phone long", "branch_phone", new string('1', 101));
            Bad("branch person long", "branch_person", new string('a', 51));
            Expect("home branch bit", Parse("home_branch", "1") == "1");
            Bad("home branch empty", "home_branch", "");
        }

        // 国内分公司为 0 时分公司地址、电话不能有值；旧数据里已有的组合原样保留；联动键一并读出。
        static void CheckBranch()
        {
            Expect("branch needs", string.Join(",", ArcCusCols.Loaded(new string[] { "branch_addr" }).ToArray())
                == "home_branch,branch_addr,branch_phone");
            Expect("branch person alone", ArcCusCols.Loaded(new string[] { "branch_person" }).Count == 1);
            BranchBad("branch fill while off", Ask("branch_addr", "示例地址"), Cur("0", "", ""));
            BranchBad("branch off with phone", Ask("home_branch", "0"), Cur("1", "", "123"));
            BranchBad("branch both", Ask("home_branch", "0", "branch_addr", "示例地址"), Cur("1", "", ""));
            CheckBranchOk();
        }

        static void CheckBranchOk()
        {
            ArcCusCheck.CheckBranch(Ask("branch_addr", "示例地址"), Cur("1", "", ""));
            ArcCusCheck.CheckBranch(Ask("home_branch", "0", "branch_addr", ""), Cur("1", "示例地址", ""));
            ArcCusCheck.CheckBranch(Ask("home_branch", "0"), Cur("1", "", ""));
            ArcCusCheck.CheckBranch(Ask("home_branch", "0"), Cur("0", "旧地址", ""));
            ArcCusCheck.CheckBranch(Ask("branch_addr", "旧地址"), Cur("0", "旧地址", ""));
            ArcCusCheck.CheckBranch(Ask("branch_addr", ""), Cur("0", "旧地址", ""));
            ArcCusCheck.CheckBranch(Ask("contact", "x"), new Dictionary<string, string>());
            ArcCusCheck.CheckBranch(Ask("branch_person", "联系人甲"), new Dictionary<string, string>());
        }

        static void CheckSql()
        {
            List<object> args = new List<object>();
            Expect("set credit line", ArcCusFieldsSql.SetOf("credit_line", "100", args) == "iCusCreLine=CONVERT(float, ?)");
            args.Clear();
            Expect("set credit days", ArcCusFieldsSql.SetOf("credit_days", "30", args) == "iCusCreDate=CONVERT(int, ?)");
            args.Clear();
            Expect("set active", ArcCusFieldsSql.SetOf("active", "1", args) == "bCusState=CONVERT(bit, ?)");
            args.Clear();
            Expect("set price grade", ArcCusFieldsSql.SetOf("price_grade", "-1", args) == "iCostGrade=CONVERT(int, ?)");
            args.Clear();
            Expect("set country", ArcCusFieldsSql.SetOf("country", "CN", args) == "cCusCountryCode=?");
            args.Clear();
            Expect("set grade", ArcCusFieldsSql.SetOf("credit_grade", "AA", args) == "cCusCreGrade=?");
            Expect("lock credit", ArcCusFieldsSql.LockSqlOf(ArcCusCols.Loaded(new string[] { "credit_company" }))
                .IndexOf("LTRIM(RTRIM(ISNULL(cCusCreditCompany,''))) AS credit_company,", StringComparison.Ordinal) > 0);
        }

        static string Parse(string key, string value)
        {
            return ArcCusValue.Parse(ArcCusCols.Of(key), value, "fields." + key, false);
        }

        static void Bad(string name, string key, string value)
        {
            try
            {
                Parse(key, value);
            }
            catch (BridgeException ex)
            {
                Expect(name, ex.Status == 400 && ex.Code == "bad_request" && ex.Field == "fields." + key);
                return;
            }
            throw new InvalidOperationException(name);
        }

        static void BranchBad(string name, ArcCusFieldsAsk ask, Dictionary<string, string> cur)
        {
            try
            {
                ArcCusCheck.CheckBranch(ask, cur);
            }
            catch (BridgeException ex)
            {
                Expect(name, ex.Status == 409 && ex.Code == "home_branch_off" && ex.Field.StartsWith("fields.", StringComparison.Ordinal));
                return;
            }
            throw new InvalidOperationException(name);
        }

        // 当前值：国内分公司标志、分公司地址、电话。
        static Dictionary<string, string> Cur(string home, string addr, string phone)
        {
            Dictionary<string, string> cur = new Dictionary<string, string>(StringComparer.Ordinal);
            cur["home_branch"] = home;
            cur["branch_addr"] = addr;
            cur["branch_phone"] = phone;
            return cur;
        }

        static ArcCusFieldsAsk Ask(params string[] pairs)
        {
            ArcCusFieldsAsk ask = new ArcCusFieldsAsk();
            ask.Code = "C900001";
            ask.Fields = new Dictionary<string, string>(StringComparer.Ordinal);
            for (int i = 0; i + 1 < pairs.Length; i += 2)
            {
                ask.Fields[pairs[i]] = pairs[i + 1];
            }
            return ask;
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
