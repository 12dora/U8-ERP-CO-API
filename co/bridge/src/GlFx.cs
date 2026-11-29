using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 汇兑损益结转 gl/transfer/fx（第二级写入，只对测试账套开放）：U8「转账生成 - 汇兑损益」。
    // 闸门（GlFxCheck）→ U8 总账 .NET 组件在进程内计算凭证（GlFxNet：CheckSyJZ、GetHdSyJZCreateData、GetVouchDefualtValue）
    // → 分录核对（数据权限、行数）→ 预演停在这里 → 经本机 U8 应用服务保存并回读（GlFxSave）。
    // 功能权限：U8「汇兑损益」转账生成 GL1508（规则 write:gl:transfer:fx），另要填制凭证 GL0201；数据权限同总账查询（GlTransferPerm）。
    internal static class GlFx
    {
        public static ApiResult Run(WorkContext ctx)
        {
            if (ctx.Session == null)
            {
                throw new BridgeException(500, "internal", "汇兑损益结转需要登录对象");
            }
            TestAccountGate.Require(ctx.Item, GlFxReq.TestOnly);
            GlFxAsk ask = GlFxReq.Parse(ctx.Item.Body, GlState.LoginYear(ctx));
            PermContext perm = PermCheck.Of(ctx);
            PermCheck.RequireRule(perm, PermRegistry.ForKey(GlFxReq.Rule));
            GlState.Permit(ctx, "create");
            CoRows.Note(ctx.Item, ask.Title());
            GlFxPlan plan = GlFxCheck.Prepare(ctx, ask, perm);
            string conn = GlPostSql.Text(AdoXml.ConnectionString(ctx.Session.Login, ctx.Config));
            GlFxNet.Calc(ctx, plan, conn);
            CheckLines(plan.Perm, plan.Lines, "汇兑损益", null, false);
            Preview(ctx, plan);
            return GlFxSave.Save(ctx, plan);
        }

        // 算出的分录：每行科目和辅助项有查询权限（403 不带金额），至少一行金额不为零、借贷平衡、行数不超限。name 是结转名称
        //（汇兑损益、期间损益，GlPnl 共用）；codes 给项目大类的回退（分录没带 citem_class 时按科目取，可空）。
        // offset 为真（期间损益，同改用 U8 组件之前）：带符号的金额可以互相抵消，合计为零但有非零行的凭证照常生成；
        // 为假（汇兑损益，同以前）：借贷合计都为零时 409「余额为零」。
        internal static void CheckLines(PermContext perm, List<GlFxLine> lines, string name, GlTransferCodes codes, bool offset)
        {
            // 先查数据权限，之后的 409 才会带金额。
            foreach (GlFxLine line in lines)
            {
                GlTransferPerm.Check(perm, line.Account, line.Aux, codes);
            }
            decimal debit;
            decimal credit;
            bool any = Totals(lines, out debit, out credit);
            if (!any || (!offset && debit == 0m && credit == 0m))
            {
                throw GlState.Refuse(GlFxNet.ZeroText);
            }
            if (debit != credit)
            {
                throw GlState.Refuse("U8 算出的" + name + "凭证借贷不平（借 " + GlTransfer.Money(debit) + "，贷 " + GlTransfer.Money(credit) + "）");
            }
            if (lines.Count > GlTransfer.MaxLines)
            {
                throw GlState.Refuse(name + "凭证有 " + lines.Count.ToString(CultureInfo.InvariantCulture) + " 行分录，超过 "
                    + GlTransfer.MaxLines.ToString(CultureInfo.InvariantCulture) + " 行，请在 U8 客户端结转");
            }
        }

        // 借、贷合计；返回是否有金额不为零的行。
        internal static bool Totals(List<GlFxLine> lines, out decimal debit, out decimal credit)
        {
            debit = 0m;
            credit = 0m;
            bool any = false;
            foreach (GlFxLine line in lines)
            {
                debit += line.Debit;
                credit += line.Credit;
                any = any || line.Debit != 0m || line.Credit != 0m;
            }
            return any;
        }

        // 预演：要生成的凭证和分录，停在 U8 应用服务的保存之前。自动编号时 no 为空（保存时由 U8 取号）。
        static void Preview(WorkContext ctx, GlFxPlan plan)
        {
            if (!DryRun.Active)
            {
                return;
            }
            Dictionary<string, object> detail = Head(plan, plan.Manual ? (object)plan.No : null, plan.Lines);
            detail.Remove("ok");
            DryRun.Set("transfer", detail);
            DryRun.Stop(ctx, "U8FAGHttpPool " + GlFxHttp.SavePath);
        }

        // 成功的响应：分录取回读的（U8 实际保存的）。
        internal static Dictionary<string, object> Body(GlFxPlan plan, List<Dictionary<string, object>> rows, string message)
        {
            List<GlFxLine> lines = new List<GlFxLine>();
            object no = null;
            foreach (Dictionary<string, object> row in rows)
            {
                lines.Add(Saved(row));
                int n;
                if (no == null && int.TryParse(GlSql.Col(row, "ino_id"), NumberStyles.Integer, CultureInfo.InvariantCulture, out n))
                {
                    no = n;
                }
            }
            Dictionary<string, object> body = Head(plan, no, lines);
            if (message.Length > 0)
            {
                body["message"] = message;
            }
            return body;
        }

        static Dictionary<string, object> Head(GlFxPlan plan, object no, List<GlFxLine> lines)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["ok"] = true;
            body["kind"] = "fx";
            body["fiscal_year"] = plan.Ask.Year;
            body["period"] = plan.Ask.Period;
            body["sign"] = plan.Sign;
            body["no"] = no;
            body["voucher_date"] = plan.Date;
            List<object> list = new List<object>();
            foreach (GlFxLine line in lines)
            {
                list.Add(line.ToMap());
            }
            body["lines"] = list;
            body["count"] = lines.Count;
            return body;
        }

        internal static GlFxLine Saved(Dictionary<string, object> row)
        {
            GlFxLine line = new GlFxLine();
            line.Entry = (int)Num(row, "inid");
            line.Account = GlSql.Col(row, "ccode");
            line.Currency = GlSql.Col(row, "cexch_name");
            line.Debit = Num(row, "md");
            line.Credit = Num(row, "mc");
            decimal fd = Num(row, "md_f");
            line.Fc = fd != 0 ? fd : Num(row, "mc_f");
            line.Rate = Num(row, "nfrat");
            for (int k = 0; k < GlTransferBal.AuxCols.Length; k++)
            {
                line.Aux[k] = GlSql.Col(row, GlTransferBal.AuxCols[k]);
            }
            return line;
        }

        static decimal Num(Dictionary<string, object> row, string name)
        {
            decimal value;
            string text = GlSql.Col(row, name);
            return decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) ? value : 0m;
        }
    }
}
