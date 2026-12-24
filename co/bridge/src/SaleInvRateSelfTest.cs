using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的蓝字发票表头汇率 iexchrate（SaleInvRate）：白名单只给蓝字、取值规则、表头回读项、保存后本币核对、
    // 汇率与发货单不同时一致性规则与画像不当作违规。不连库。
    internal static class SaleInvRateSelfTest
    {
        const string Home = "人民币";

        public static void Run()
        {
            CheckWhitelist();
            CheckValue();
            CheckPin();
            CheckLines();
            CheckParity();
        }

        static void CheckWhitelist()
        {
            Expect("blue head", SaleGen.MetaInvoice("iexchrate", true) && !SaleGen.MetaInvoice("iexchrate", false));
            Expect("currency refused", !SaleGen.MetaInvoice("cexch_name", true));
            Expect("red flush refused", !SaleGen.RedInvoiceHead("iexchrate"));
            Expect("red return refused", !SaleGen.RedReturnInvoiceHead("iexchrate") && SaleGen.RedReturnInvoiceHead("chdefine1"));
            Expect("dispatch refused", !SaleGen.MetaDispatch("iexchrate", true));
        }

        static void CheckValue()
        {
            Expect("fx number", SaleInvRate.Of(7.1357m, "美元", Home) == 7.1357m);
            Expect("fx text", SaleInvRate.Of(" 7.1357 ", "美元", Home) == 7.1357m);
            Expect("home one", SaleInvRate.Of(1, Home, Home) == 1m && SaleInvRate.Of("1.0", "", Home) == 1m);
            Bad("home other", 7.1m, Home);
            Bad("home empty currency", 7.1m, "");
            Bad("fx zero", 0, "美元");
            Bad("fx negative", -7.1m, "美元");
            Bad("fx empty", "", "美元");
            Bad("fx text bad", "x", "美元");
            Expect("text", SaleInvRate.Text(7.10m) == "7.1");
        }

        static void CheckPin()
        {
            Dictionary<string, object> head = Map("iExchRate", 7.1357m, "cMemo", "m");
            SalePins pins = SalePins.Collect(SalePins.Invoice, head, null, false);
            Expect("pin", pins.Items.Count == 1 && pins.Items[0].Path == "head.iexchrate");
            SalePin pin = pins.Items[0];
            // 只由组件保存，桥只回读、不补写。
            Expect("pin calc", pin.Table == "SaleBillVouch" && pin.KeyColumn == "SBVID" && pin.Calc && !pin.Explicit);
            Expect("pin read", SalePins.ReadSql(pin) == "SELECT [iExchRate] AS v FROM [SaleBillVouch] WHERE [SBVID]=?");
            Expect("pin absent", SalePins.Collect(SalePins.Invoice, Map("cMemo", "m"), null, false).Items.Count == 0);
        }

        static void CheckLines()
        {
            // 数量 3、单价 100、税率 13%、汇率 7.1357。
            Expect("line ok", SaleInvRate.Problem(Row("713.57", "2140.71", "278.29", "2419.00"), 7.1357m) == "");
            Expect("line old rate", SaleInvRate.Problem(Row("710", "2130.00", "276.90", "2406.90"), 7.1357m).Length > 0);
            Expect("line old sum", SaleInvRate.Problem(Row("713.57", "2140.71", "278.29", "2406.90"), 7.1357m).Length > 0);
            Expect("line old price", SaleInvRate.Problem(Row("710", "2140.71", "278.29", "2419.00"), 7.1357m).Length > 0);
            Expect("line split", SaleInvRate.Problem(Row("713.57", "2140.71", "278.27", "2419.00"), 7.1357m).Length > 0);
            Expect("line empty", SaleInvRate.Problem(Row("713.57", "2140.71", "278.29", ""), 7.1357m).Length > 0);
            // 单价按本币无税金额 / 数量回算。
            Expect("line price by amount", SaleInvRate.Problem(Row("713.57", "2140.72", "278.29", "2419.01"), 7.1357m) == "");
            // 混开的红字退货行：数量、金额为负。
            Dictionary<string, object> red = Map("q", "-1", "u", "100", "nu", "713.57", "m", "-100", "nm", "-713.57",
                "t", "0", "nt", "0", "s", "-100", "ns", "-713.57");
            Expect("line red", SaleInvRate.Problem(red, 7.1357m) == "" && SaleInvRate.Problem(red, 7.1m).Length > 0);
        }

        // 一致性规则（P01–P07）不比汇率；画像只在 copy 列提醒，不是违规。
        static void CheckParity()
        {
            ParityProfile profile = new ParityProfile();
            ProfileCol col = new ProfileCol();
            col.Name = "head.iexchrate";
            col.Class = SaleParityProfile.ClassMixed;
            profile.Columns["head.iexchrate"] = col;
            List<string> cols = new List<string>(new string[] { "iexchrate" });
            Dictionary<string, string> src = new Dictionary<string, string>();
            src["iexchrate"] = "7.100000";
            Dictionary<string, string> dst = new Dictionary<string, string>();
            dst["iexchrate"] = "7.135700";
            Expect("profile mixed", SaleParityProfile.EvaluateSide(profile, true, cols, "head", src, dst).Count == 0);
            Expect("profile never skips", SaleParityProfile.IsProtected(true, "iexchrate"));
        }

        static Dictionary<string, object> Row(string price, string money, string tax, string sum)
        {
            return Map("q", "3", "u", "100", "nu", price, "m", "300", "nm", money, "t", "39", "nt", tax, "s", "339", "ns", sum);
        }

        static Dictionary<string, object> Map(params object[] pairs)
        {
            Dictionary<string, object> map = new Dictionary<string, object>();
            for (int i = 0; i + 1 < pairs.Length; i += 2)
            {
                map[(string)pairs[i]] = pairs[i + 1];
            }
            return map;
        }

        static void Bad(string name, object value, string currency)
        {
            try
            {
                SaleInvRate.Of(value, currency, Home);
            }
            catch (BridgeException ex)
            {
                Expect(name + " field=" + ex.Field, ex.Status == 400 && ex.Field == "head.iexchrate");
                return;
            }
            throw new InvalidOperationException("sale_inv_rate " + name);
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("sale_inv_rate " + name);
            }
        }
    }
}
