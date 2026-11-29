using System;

namespace U8Co
{
    // --selftest 的汇兑损益结转权限：规则 GL1508（放行填制凭证 GL0201、期间损益 GL1510 不连带），数据权限同凭证查询（科目）。
    // 由 PermSelfTest.CheckGlNetRules 调用。
    internal static class PermSelfTestGlFx
    {
        public static void Run()
        {
            PermRule fx = PermRegistry.ForKey(GlFxReq.Rule);
            Expect("gl fx rule", fx != null && fx.Auths.Length == 1 && fx.Objs.Length == 1);
            Expect("gl fx objs", fx.Objs[0].Mode == PermObj.GlLines && fx.Objs[0].Obj == PermObj.Account);
            Expect("gl fx ids", Allows(fx, "GL1508") && !Allows(fx, "GL0201") && !Allows(fx, "GL1510"));
        }

        static bool Allows(PermRule rule, string func)
        {
            PermContext p = new PermContext();
            p.Acc = "999";
            p.Operator = "U1";
            p.Year = 2024;
            p.DateYear = 2024;
            p.AcctYear = 2024;
            p.Funcs.Add(func);
            return p.HasAny(rule.Auths);
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("perm " + name);
            }
        }
    }
}
