using System.Collections.Generic;

namespace U8Co
{
    // 制单的预演（validate）：Prepare 的事务里拼好分录、取到外部业务号之后、提交之前，把计划的凭证交给 detail；
    // 提交钩子随后回滚（外部业务号 Ap_CancelNo 的分配一并撤销）并结束任务，U8PzInsert.Transact 不会被调用。
    // 合并制单时 sources 列出全部单据，每行分录另带来源单据号 bill_code。每行分录带分录号 entry、科目名称 account_name；
    // 销售发票另有 income_lines（收入分录与表体行的对应、默认科目和实际科目），带 with_arap_verify 时 arap_verify_simulated
    // 列出在本次回滚事务里模拟了应收（应付）审核的发票主键。
    internal static class ArapVoucherDry
    {
        internal const string EnginePzIdNote = "预演已调用 U8 制单引擎（AP_ZD）生成分录并消耗一个外部业务号（Ap_CancelNo，不回退），未保存总账凭证，实际制单会重新取号";

        public static void Plan(VoucherPlan plan)
        {
            Plan(plan, false);
        }

        public static void Plan(VoucherPlan plan, bool engine)
        {
            if (!DryRun.Active)
            {
                return;
            }
            VoucherDoc first = plan.Doc;
            List<object> sources = new List<object>();
            foreach (VoucherDoc doc in plan.Docs)
            {
                VoucherKind kind = Kinds.Find(doc.DocKind);
                if (kind != null && doc.Id > 0)
                {
                    DryRun.Touched(kind, doc.Id);
                }
                Dictionary<string, object> source = new Dictionary<string, object>();
                source["type"] = doc.DocKind;
                source["id"] = doc.Id;
                source["code"] = doc.Code;
                source["vouch_type"] = doc.VType;
                source["rows"] = doc.Rows.Count;
                sources.Add(source);
            }
            Dictionary<string, object> voucher = new Dictionary<string, object>();
            voucher["flag"] = first.Flag;
            voucher["iyear"] = plan.Key.Year;
            voucher["iperiod"] = plan.Key.Period;
            voucher["csign"] = plan.Key.Sign;
            if (plan.FixedNo)
            {
                voucher["no"] = plan.Key.No;
            }
            voucher["date"] = plan.Date;
            voucher["pz_id"] = plan.PzId;
            voucher["pz_id_note"] = engine ? EnginePzIdNote : "预演取的外部业务号已随回滚撤销，实际制单会重新取号";
            voucher["making_system"] = first.Flag;
            voucher["lines"] = Lines(plan);
            voucher["lines_total"] = plan.Draft.Lines.Count;
            voucher["sources"] = sources;
            if (first.DocKind == "sale_invoice" || plan.Income.Count > 0)
            {
                voucher["income_lines"] = ArapVoucherIncome.View(plan);
            }
            if (first.Ask.WithVerify)
            {
                voucher["arap_verify_simulated"] = first.Ask.Simulated;
            }
            DryRun.Set("voucher", voucher);
        }

        // 预演组合（transactions 的 dry_run）里的制单步骤：分录已拼好并核对，不保存凭证，步骤结果与单独预演同形
        // （detail.voucher）；外部业务号随外层回滚撤销。登记表只在预演组合里准入，这里再挡一次。
        public static ApiResult StepResult(WorkContext ctx)
        {
            if (!DryRun.Active)
            {
                throw new BridgeException(500, "internal", "组合里的制单只能预演");
            }
            return ApiResult.Ok(DryRunRun.StepBody(DryRun.Current, ctx.Item, "voucher"));
        }

        static List<object> Lines(VoucherPlan plan)
        {
            List<object> lines = GlDryRun.Lines(plan.Draft);
            for (int i = 0; i < lines.Count && i < plan.Bills.Count; i++)
            {
                Dictionary<string, object> line = lines[i] as Dictionary<string, object>;
                if (line == null)
                {
                    continue;
                }
                line["entry"] = i + 1;
                if (i < plan.Names.Count)
                {
                    line["account_name"] = plan.Names[i];
                }
                if (plan.Docs.Count > 1)
                {
                    line["bill_code"] = plan.Docs[plan.Bills[i]].Code;
                }
            }
            return lines;
        }
    }
}
