using System.Collections.Generic;

namespace U8Co
{
    // 由桥在调用 U8 之前查的其余写入功能权限：总账凭证、货位调整单、退货申请单、销售报价单、供应商存货调价单、项目档案。
    // 功能 id 按 U8 授权目录（UA_Auth）核对。只查功能权限，没有数据权限对象。处理函数用 PermCheck.Require(ctx, 规则键) 取。
    internal static partial class PermRegistry
    {
        // 填制类（新增、修改、作废、取消作废、冲销，结转生成凭证同）、删除、出纳签字、审核。
        internal const string GlFill = "write:gl:fill";
        internal const string GlDelete = "write:gl:delete";
        internal const string GlSign = "write:gl:sign";
        internal const string GlVerify = "write:gl:verify";

        // 单据写入规则键「write:<类型>:<操作>」；参照生单「write:<类型>:generate:<来源>」。
        internal static string DocKey(string kind, string op)
        {
            return "write:" + kind + ":" + op;
        }

        internal static string DocGenKey(string kind, string source)
        {
            return DocKey(kind, "generate:" + source);
        }

        // 总账凭证操作 → 规则键；没有单列的操作都按填制。
        internal static string GlKeyOf(string op)
        {
            switch (op)
            {
                case "delete":
                    return GlDelete;
                case "sign":
                case "unsign":
                    return GlSign;
                case "verify":
                case "unverify":
                    return GlVerify;
                default:
                    return GlFill;
            }
        }

        static PermRule[] DocWriteRules()
        {
            List<PermRule> rules = new List<PermRule>();
            rules.Add(R(GlFill, "填制凭证", A("GL0201")));
            rules.Add(R(GlDelete, "凭证整理", A("GL0202")));
            rules.Add(R(GlSign, "出纳签字", A("GL0203")));
            rules.Add(R(GlVerify, "审核凭证", A("GL0204")));
            // 货位调整单：修改、删除没有单独的 id，同录入。
            AddDoc(rules, PositionAdjust.KindName, "货位调整单", new string[] { "ST010806", "ST010806", "ST010802", "ST010803" });
            AddDoc(rules, ReturnsApplyRead.KindName, "退货申请单", new string[] { "SA03250101", "SA03250110", "SA03250102", "SA03250103" });
            AddDoc(rules, SaleQuoteRead.KindName, "销售报价单", new string[] { "SA03000102", "SA03000108", "SA03000103", "SA03000111" });
            AddDoc(rules, PuPriceReq.KindName, "供应商存货调价单", new string[] { "PU061501", "PU061506", "PU061503", "PU061504" });
            rules.Add(R(DocGenKey("sale_return", ReturnsApplyRead.KindName), "退货单参照退货申请单", A("SA03020218")));
            rules.Add(R(DocGenKey("sale_order", SaleQuoteRead.KindName), "销售订单参照报价单", A("SA03010124")));
            // 项目档案维护：「项目目录」AS029、「项目编辑」AS029M。
            string[] ops = new string[] { "create", "update", "delete" };
            for (int i = 0; i < ops.Length; i++)
            {
                rules.Add(R(ArcGuard.RuleKey("project", ops[i]), "项目档案维护", A("AS029", "AS029M")));
                rules.Add(R(ArcGuard.RuleKey("project_category", ops[i]), "项目分类维护", A("AS029", "AS029M")));
            }
            // 批次档案修改：EAI 组件对批次档案的编辑功能号 AS703E。
            rules.Add(R(ArcGuard.RuleKey("batch_property", "update"), "批次档案修改", A("AS703E")));
            return rules.ToArray();
        }

        // ids 依次是录入（新增、修改共用）、删除、审核、弃审。
        static void AddDoc(List<PermRule> rules, string kind, string title, string[] ids)
        {
            rules.Add(R(DocKey(kind, "create"), title + "录入", A(ids[0])));
            rules.Add(R(DocKey(kind, "update"), title + "修改", A(ids[0])));
            rules.Add(R(DocKey(kind, "delete"), title + "删除", A(ids[1])));
            rules.Add(R(DocKey(kind, "verify"), title + "审核", A(ids[2])));
            rules.Add(R(DocKey(kind, "unverify"), title + "弃审", A(ids[3])));
        }
    }
}
