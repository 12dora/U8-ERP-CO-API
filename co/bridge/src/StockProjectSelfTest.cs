using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的库存单据项目、红字数量部分：字段名单、成对校验、档案表选择、红字符号，不连库、不建 COM。
    internal static class StockProjectSelfTest
    {
        public static void Run()
        {
            CheckFields();
            CheckPair();
            CheckSql();
            CheckSigns();
            CheckReset();
        }

        static void CheckFields()
        {
            string[] kinds = new string[] { "purchase_in", "other_in", "other_out", "sale_out" };
            for (int i = 0; i < kinds.Length; i++)
            {
                VoucherKind kind = Kinds.Find(kinds[i]);
                Expect("line " + kinds[i], StockDom.MetaAllowed(kind, false, "citem_class") && StockDom.MetaAllowed(kind, false, "citemcode"));
                Expect("no name " + kinds[i], !StockDom.MetaAllowed(kind, false, "cname") && !StockDom.MetaAllowed(kind, false, "citemcname"));
            }
            Expect("material_out", SrcLessReq.LineAllowed(Kinds.Find("material_out"), "citemcode"));
            Expect("sourced", StockEditSrc.SrcField(Kinds.Find("product_in"), false, "citemcode")
                && !StockEditSrc.SrcField(Kinds.Find("product_in"), true, "citemcode"));
            Dictionary<string, object> line = new Dictionary<string, object>();
            line["cItemCode"] = "DEMO-001";
            MfgReq.LineOf(line, true);
            Refused("material_app", delegate { MfgReq.LineOf(line, false); });
            VoucherKind other = Kinds.Find("other_out");
            Expect("other extra", StockDom.MetaAllowed(other, false, "cbatchproperty10") && StockDom.MetaAllowed(other, false, "ccusinvcode"));
            Expect("other extra refused", !StockDom.MetaAllowed(other, false, "cbatchproperty11")
                && !StockDom.MetaAllowed(Kinds.Find("other_in"), false, "ccusinvcode")
                && !StockDom.MetaAllowed(Kinds.Find("sale_out"), false, "inquantity"));
        }

        static void CheckPair()
        {
            Expect("key case", StockProject.IsKey("cItem_class") && StockProject.IsKey("citemcode") && !StockProject.IsKey("citemcname"));
            StockProject.RequirePair("00", "P1", "lines");
            StockProject.RequirePair("", "", "lines");
            Refused("pair no code", delegate { StockProject.RequirePair("00", "", "lines"); });
            Refused("pair no class", delegate { StockProject.RequirePair("", "P1", "lines"); });
        }

        static void CheckSql()
        {
            Expect("sql inventory", ArcProjectSql.RefSql("Inventory", false, false, true).EndsWith("FROM Inventory WHERE cInvCode=?", StringComparison.Ordinal));
            Expect("sql own", ArcProjectSql.RefSql("fitemss00", true, true, false).EndsWith("dbo.fitemss00 WHERE citemcode=?", StringComparison.Ordinal));
            Expect("sql locked", ArcProjectSql.RefSql("fitemss00", true, true, true).EndsWith("dbo.fitemss00 WITH (HOLDLOCK, ROWLOCK) WHERE citemcode=?", StringComparison.Ordinal));
            Expect("sql none", ArcProjectSql.RefSql("other", false, false, false) == null);
        }

        static void CheckSigns()
        {
            Expect("signed", StockDom.SignedQty(Kinds.Find("other_in")) && StockDom.SignedQty(Kinds.Find("other_out"))
                && !StockDom.SignedQty(Kinds.Find("sale_out")) && !StockDom.SignedQty(Kinds.Find("transfer")));
            StockUnits.CheckRedSigns("-2", "-1", "3", "-6", "lines");
            StockUnits.CheckRedSigns("-2", "", "", "", "lines");
            StockUnits.CheckRedSigns("2", "1", "3", "6", "lines");
            Refused("red num", delegate { StockUnits.CheckRedSigns("-2", "1", "3", "-6", "lines"); });
            StockUnits.CheckRedSigns("-1", "", "-0.001", "0.00", "lines", false);
            Refused("red num kept", delegate { StockUnits.CheckRedSigns("-1", "1", "", "", "lines", false); });
            Refused("red cost", delegate { StockUnits.CheckRedSigns("-1", "", "-0.001", "0.00", "lines"); });
            try
            {
                StockUnits.CheckRedSigns("-1", "", "-5", "5", "lines");
                Expect("red price first", false);
            }
            catch (BridgeException ex)
            {
                Expect("red price field", ex.Field == "lines.iprice");
            }
            Refused("red price", delegate { StockUnits.CheckRedSigns("-2", "-1", "3", "6", "lines"); });
        }

        // 组合写入逐步清掉上一步引用的项目。
        static void CheckReset()
        {
            WorkContext ctx = new WorkContext();
            ctx.Projects = new StockProject(ctx);
            ComposeRun.ResetPerStepContext(ctx, new WorkItem());
            Expect("compose reset", ctx.Projects == null);
            StockProject.Recheck(ctx, null);
        }

        static void Refused(string what, Action call)
        {
            try
            {
                call();
            }
            catch (BridgeException ex)
            {
                Expect(what, ex.Status == 400);
                return;
            }
            throw new Exception("stock project selftest: " + what);
        }

        static void Expect(string what, bool ok)
        {
            if (!ok)
            {
                throw new Exception("stock project selftest: " + what);
            }
        }
    }
}
