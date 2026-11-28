using System;

namespace U8Co
{
    // --selftest：检验单审批中修改的闸门逻辑、功能 id、写规则（不连库、不建 COM）。
    internal static class QmWfEditSelfTest
    {
        public static void Run()
        {
            CheckApplies();
            CheckRules();
            CheckFlag();
            CheckSql();
        }

        // 只有来料 / 产品检验单、受控、已提交（含退回 -1）、未审核才走审批中修改；其余维持 409。
        static void CheckApplies()
        {
            True("wf applies incoming", QmWfEdit.Applies("qm_incoming_check", true, true, false));
            True("wf applies product", QmWfEdit.Applies("qm_product_check", true, true, false));
            True("wf not verified only", !QmWfEdit.Applies("qm_product_check", true, true, true));
            True("wf not controlled", !QmWfEdit.Applies("qm_product_check", false, true, false));
            True("wf not submitted", !QmWfEdit.Applies("qm_product_check", true, false, false));
            True("wf not other check", !QmWfEdit.Applies("qm_other_check", true, true, false));
            True("wf not reject", !QmWfEdit.Applies("qm_incoming_reject", true, true, false));
            Expect("wf auth", "QM02010211 QM02020211||",
                QmWfEdit.Auth("qm_incoming_check") + " " + QmWfEdit.Auth("qm_product_check") + "|"
                + QmWfEdit.Auth("qm_other_check") + "|" + QmWfEdit.Auth("qm_incoming_inspect"));
        }

        // 写规则：各自独立的 update_in_wf，持有 update 的 id 不连带；报检单、其他检验单没有。
        static void CheckRules()
        {
            string[] kinds = new string[] { "qm_incoming_check", "qm_product_check" };
            string[] good = new string[] { "QM02010211", "QM02020211" };
            string[] bad = new string[] { "QM02010203", "QM02020203" };
            for (int i = 0; i < kinds.Length; i++)
            {
                PermRule rule = PermRegistry.ForKey("write:" + kinds[i] + ":update_in_wf");
                PermRule edit = PermRegistry.ForKey("write:" + kinds[i] + ":update");
                True("wf rule " + kinds[i], rule != null && edit != null && rule.Objs.Length == edit.Objs.Length);
                True("wf pin " + kinds[i], Holds(rule, good[i]) && !Holds(rule, bad[i]) && !Holds(edit, good[i]));
            }
            string[] none = new string[] { "qm_other_check", "qm_other_inspect", "qm_incoming_inspect", "qm_product_inspect" };
            for (int i = 0; i < none.Length; i++)
            {
                True("wf no rule " + none[i], PermRegistry.ForKey("write:" + none[i] + ":update_in_wf") == null);
            }
        }

        static void CheckFlag()
        {
            True("wf flag on", QmWfEdit.Allows("1") && QmWfEdit.Allows(" 1 "));
            True("wf flag off", !QmWfEdit.Allows("0") && !QmWfEdit.Allows("") && !QmWfEdit.Allows(null));
            Expect("wf not allowed text", "流程设置审核中不允许修改", QmWfEdit.NotAllowed);
        }

        // 在途流程（FlagCode=0）才算；待办任务类型只收 1、4、5，且关联在途实例。
        static void CheckSql()
        {
            True("wf sql running", QmWfEdit.RunningSql.Contains("FlagCode=0"));
            True("wf sql modify", QmWfEdit.ModifySql.Contains("f.FlagCode=0"));
            True("wf sql mine", QmWfEdit.MineSql.Contains("f.FlagCode=0") && QmWfEdit.MineSql.Contains("t.cProcInstID")
                && QmWfEdit.MineSql.Contains("cTaskType in (1, 4, 5)") && !QmWfEdit.MineSql.Contains("between"));
        }

        static bool Holds(PermRule rule, string auth)
        {
            PermContext p = new PermContext();
            p.Acc = "999";
            p.Operator = "U1";
            p.Year = 2024;
            p.DateYear = 2024;
            p.AcctYear = 2024;
            p.Funcs.Add(auth);
            return p.HasAny(rule.Auths);
        }

        static void True(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException(name);
            }
        }

        static void Expect(string name, string want, string got)
        {
            if (!string.Equals(want, got, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(name + ": " + got);
            }
        }
    }
}
