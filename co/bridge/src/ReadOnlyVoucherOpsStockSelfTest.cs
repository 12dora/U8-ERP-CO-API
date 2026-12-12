using System;

namespace U8Co
{
    // --selftest 的只读例外单据登记表（续，由 ReadOnlyVoucherOpsSelfTest 调用）：其他出库单的新增（create + other_out）、
    // 审核与弃审（verify + other_out），销售出库单参照退货单生单（generate_return + sale_out，路径 vouchers/generate，
    // source_type 必须写 sale_return）。各项互不连带；generate + sale_out 仍不放行参照退货单，generate_return 不放行省略来源或参照发货单。
    // 与 API tests/test_readonly_exceptions_stock_ops.py 同一组用例。不连库、不建 COM、不登录。
    internal static class ReadOnlyVoucherOpsStockSelfTest
    {
        const string Listed = ReadOnlyGateSelfTest.Listed;
        const string Root = ReadOnlyVoucherOps.Root;
        const string Oo = "other_out";
        const string Out = "sale_out";
        const string Dl = "dispatch";
        const string Ret = "sale_return";
        const string Gr = ReadOnlyVoucherOps.GenerateReturn;

        public static void Run()
        {
            CheckRegistry();
            CheckConfig();
            CheckCreate();
            CheckVerify();
            CheckGenerateReturn();
        }

        static void CheckRegistry()
        {
            Expect("rovs create oo", ReadOnlyVoucherOps.VoucherOf("create", Oo) == Oo);
            Expect("rovs verify oo", ReadOnlyVoucherOps.VoucherOf("verify", Oo) == Oo);
            Expect("rovs no other oo", ReadOnlyVoucherOps.VoucherOf("delete", Oo) == null
                && ReadOnlyVoucherOps.VoucherOf("update", Oo) == null && ReadOnlyVoucherOps.VoucherOf("generate", Oo) == null);
            ReadOnlyVoucherOps.Row gr = ReadOnlyVoucherOps.Find(Gr);
            Expect("rovs gr row", gr != null && ReadOnlyVoucherOps.RouteOf(gr) == "generate" && !gr.Fixed);
            Expect("rovs gr source", ReadOnlyVoucherOps.SourceOf(gr, Out) == Ret && ReadOnlyVoucherOps.VoucherOf(Gr, Dl) == null);
            Expect("rovs gen out source", ReadOnlyVoucherOps.SourceOf(ReadOnlyVoucherOps.Find("generate"), Out) == Dl);
        }

        static void CheckConfig()
        {
            string[] ro = new string[] { Listed };
            string[][] pairs = new string[][] { new string[] { "create", Oo }, new string[] { "verify", Oo }, new string[] { Gr, Out } };
            for (int i = 0; i < pairs.Length; i++)
            {
                ReadOnlyExceptionRule[] rules = ReadOnlyExceptionSelfTest.Parse(
                    ReadOnlyVoucherOpsSelfTest.Rule(pairs[i][0], pairs[i][1]), ro);
                Expect("rovs parse " + pairs[i][0] + " " + pairs[i][1], rules.Length == 1 && rules[0].Op == pairs[i][0]
                    && rules[0].Voucher == pairs[i][1]);
            }
            ReadOnlyVoucherOpsSelfTest.ExpectError("rovs gr missing", ReadOnlyVoucherOpsSelfTest.Rule(Gr, null), "必须给出");
            ReadOnlyVoucherOpsSelfTest.ExpectError("rovs gr dispatch", ReadOnlyVoucherOpsSelfTest.Rule(Gr, Dl), "目前只允许");
            ReadOnlyVoucherOpsSelfTest.ExpectError("rovs delete oo", ReadOnlyVoucherOpsSelfTest.Rule("delete", Oo), "目前只允许");
            ReadOnlyVoucherOpsSelfTest.ExpectError("rovs update oo", ReadOnlyVoucherOpsSelfTest.Rule("update", Oo), "目前只允许");
        }

        static void CheckCreate()
        {
            BridgeConfig cfg = ReadOnlyVoucherOpsSelfTest.Cfg("create", Oo);
            string create = Root + "create";
            string verify = Root + "verify";
            Admit("rovs create oo", cfg, create, Body(create, Oo, null, false));
            Admit("rovs create oo dry", cfg, create, Body(create, Oo, null, true));
            Refuse("rovs create oo not so", cfg, create, Body(create, "sale_order", null, false));
            Refuse("rovs create oo not other_in", cfg, create, Body(create, "other_in", null, false));
            Refuse("rovs create oo not verify", cfg, verify, Body(verify, Oo, "verify", false));
            Refuse("rovs create so not oo", ReadOnlyVoucherOpsSelfTest.Cfg("create", "sale_order"), create, Body(create, Oo, null, false));
        }

        static void CheckVerify()
        {
            BridgeConfig cfg = ReadOnlyVoucherOpsSelfTest.Cfg("verify", Oo);
            string verify = Root + "verify";
            string create = Root + "create";
            Admit("rovs verify oo", cfg, verify, Body(verify, Oo, "verify", false));
            Admit("rovs unverify oo", cfg, verify, Body(verify, Oo, "unverify", false));
            Refuse("rovs verify oo not out", cfg, verify, Body(verify, Out, "verify", false));
            Refuse("rovs verify oo not create", cfg, create, Body(create, Oo, null, false));
            Refuse("rovs verify out not oo", ReadOnlyVoucherOpsSelfTest.Cfg("verify", Out), verify, Body(verify, Oo, "verify", false));
        }

        static void CheckGenerateReturn()
        {
            BridgeConfig cfg = ReadOnlyVoucherOpsSelfTest.Cfg(Gr, Out);
            string gen = Root + "generate";
            Admit("rovs gr return", cfg, gen, ReadOnlyVoucherOpsSelfTest.GenBody(Out, Ret, false));
            string[] bad = new string[] { "dispatch", "Sale_Return", "" };
            for (int i = 0; i < bad.Length; i++)
            {
                Refuse("rovs gr source " + bad[i], cfg, gen, ReadOnlyVoucherOpsSelfTest.GenBody(Out, bad[i], false));
            }
            Refuse("rovs gr omit", cfg, gen, ReadOnlyVoucherOpsSelfTest.GenBody(Out, null, false));
            Refuse("rovs gr null", cfg, gen, ReadOnlyVoucherOpsSelfTest.NullSource(Out));
            Refuse("rovs gr not dl", cfg, gen, ReadOnlyVoucherOpsSelfTest.GenBody(Dl, Ret, false));
            BridgeConfig plain = ReadOnlyVoucherOpsSelfTest.Cfg("generate", Out);
            Refuse("rovs gen out not return", plain, gen, ReadOnlyVoucherOpsSelfTest.GenBody(Out, Ret, false));
            Admit("rovs gen out still omit", plain, gen, ReadOnlyVoucherOpsSelfTest.GenBody(Out, null, false));
        }

        static byte[] Body(string path, string kind, string action, bool dry)
        {
            return ReadOnlyVoucherOpsSelfTest.Body(path, Listed, "op009", kind, action, dry);
        }

        static void Admit(string name, BridgeConfig cfg, string path, byte[] body)
        {
            ReadOnlyVoucherOpsSelfTest.ExpectAdmit(name, cfg, path, body);
        }

        static void Refuse(string name, BridgeConfig cfg, string path, byte[] body)
        {
            ReadOnlyVoucherOpsSelfTest.ExpectRefused(name, cfg, path, body);
        }

        static void Expect(string name, bool ok)
        {
            ReadOnlyGateSelfTest.Expect(name, ok);
        }
    }
}
