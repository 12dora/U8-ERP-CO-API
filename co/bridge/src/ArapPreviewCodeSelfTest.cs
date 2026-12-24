using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的应收单预览单号（ArapPreviewCode）与组合预演的占号提醒 number_may_skip：成功、中途失败两种响应。
    internal static class ArapPreviewCodeSelfTest
    {
        const string Bill = "ar_bill";

        public static void Run()
        {
            CheckPreviewCode();
            CheckPreviewStored();
            CheckNumberWarning(false, "number_may_skip");
            CheckNumberWarning(true, "locks_held");
            CheckFailedPreview();
        }

        static void CheckPreviewCode()
        {
            string code = ArapPreviewCode.New();
            bool digit = false;
            foreach (char one in code)
            {
                digit = digit || char.IsDigit(one);
            }
            Expect("preview code", code.Length == 13 && code.StartsWith("PREVIEW", StringComparison.Ordinal) && !digit);
            Expect("preview code kept", ArapPreviewCode.Kept("=7;", "=7;") && !ArapPreviewCode.Kept("=7;", "=8;") && !ArapPreviewCode.Kept("", ""));
            ArapInput input = new ArapInput();
            Expect("preview code only composed", ArapPreviewCode.Give(new WorkContext(), ArapReq.Spec(Kinds.Find(Bill)), input) == null
                && input.PreviewCode.Length == 0);
        }

        // 存下的单号必须就是预览单号；编号历史超过读取上限时按「不知道」处理。
        static void CheckPreviewStored()
        {
            Expect("preview stored", ArapPreviewCode.Same("PREVIEWA", "PREVIEWA") && ArapPreviewCode.Same(null, "PREVIEWA")
                && !ArapPreviewCode.Same("", "PREVIEWA") && !ArapPreviewCode.Same("0000000008", "PREVIEWA"));
            List<Dictionary<string, object>> rows = new List<Dictionary<string, object>>();
            for (int i = 1; i <= 2; i++)
            {
                Dictionary<string, object> row = new Dictionary<string, object>();
                row["seed"] = "S" + i.ToString();
                row["num"] = "7";
                rows.Add(row);
            }
            Expect("preview history whole", CodeKeep.WholeHistory(rows, 2) == "S1=7;S2=7;" && CodeKeep.WholeHistory(rows, 1).Length == 0);
        }

        // 预演中途失败：前面的步骤或失败的新增步骤可能占了单号时错误体也带提醒，核对过没占、没有新增或不是预演时不带。
        static void CheckFailedPreview()
        {
            Expect("failed create", FailWarns("create", false, true));
            Expect("failed create kept", !FailWarns("create", true, true));
            Expect("failed verify", !FailWarns("verify", false, true));
            Expect("failed wet", !FailWarns("create", false, false));
        }

        static bool FailWarns(string action, bool kept, bool dry)
        {
            ComposeSelfTestTran.SetupTranHooks(delegate { return 1; }, delegate { return "tx-1"; }, delegate(object c, string op) { });
            ComposeRun.StepDispatchHook = delegate(WorkContext c)
            {
                c.Item.Action = action;
                c.Item.NumberKept = kept;
                throw new BridgeException(409, "u8_rejected", "U8 拒绝");
            };
            try
            {
                WorkContext ctx = ComposeSelfTestTran.FakeCtx(ComposeSelfTestTran.OneStepPlan("vouchers/create", Bill, 7));
                ctx.Item.DryRun = dry;
                ComposeRun.Run(ctx);
            }
            catch (BridgeException ex)
            {
                object codes;
                ApiResult.From(ex).Body.TryGetValue("warnings", out codes);
                List<object> list = codes as List<object>;
                return list != null && list.Count == 1 && (string)list[0] == "number_may_skip";
            }
            finally
            {
                ComposeSelfTestTran.ResetAll();
            }
            throw new InvalidOperationException("arap preview code failed preview");
        }

        // 预演组合的提醒码：新增步骤缺省带 number_may_skip，核对过没有占号（NumberKept）时不带。
        static void CheckNumberWarning(bool kept, string first)
        {
            ComposeSelfTestTran.SetupTranHooks(delegate { return 1; }, delegate { return "tx-1"; }, delegate(object c, string op) { });
            ComposeRun.StepDispatchHook = delegate(WorkContext c)
            {
                c.Item.Action = "create";
                c.Item.NumberKept = kept;
                return ApiResult.Ok(ComposeSelfTest.Map("id", 7));
            };
            try
            {
                WorkContext ctx = ComposeSelfTestTran.FakeCtx(ComposeSelfTestTran.OneStepPlan("vouchers/create", Bill, 7));
                ctx.Item.DryRun = true;
                List<object> warnings = (List<object>)ComposeRun.Run(ctx).Body["warnings"];
                Expect("compose warnings " + first, (string)warnings[0] == first && warnings.Count == (kept ? 1 : 2));
                ctx.Item.DryRun = false;
                Expect("compose no warnings", !ComposeRun.Run(ctx).Body.ContainsKey("warnings"));
            }
            finally
            {
                ComposeSelfTestTran.ResetAll();
            }
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("arap preview code " + name);
            }
        }
    }
}
