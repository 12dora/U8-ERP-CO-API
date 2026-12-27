using System;
using System.Collections.Generic;
using System.Text;

namespace U8Co
{
    // 复制凭证 gl/vouchers/copy：把一张凭证的分录原样复制成新的总账手工凭证（可复制多份）。
    // U8 客户端的复制是填制凭证界面里的模态窗体（ZzPz.clsPZ），没有无界面的复制组件；这里读源凭证、拼草稿，
    // 保存走与 gl/vouchers/create 完全相同的路径（GlSave.Create → U8 应用服务 voucher/SaveVoucher，自己提交），
    // 所以新凭证是 GL 来源、未审核、未出纳签字、未记账，凭证号同新增（自动编号 U8 取，手工编号桥取本期该类别最大号 + 1）。
    // 每份发送前查本请求剩余时间（GlSaveSvc.SaveSeconds），不够时这一份不发送，按 Partial 报已生成的。
    // 源凭证可以是已审核、已记账、已签字或其它模块生成的（只读不改）；已作废的 409。
    // 一份保存一次，顺序保存；第 2 份起失败时前面的凭证已提交，错误里列出（见 Partial）。
    // 新增的全部检查都照 create（期间未结账、科目末级未封存、辅助核算、现金流量平衡、制单序时、操作员权限）。
    internal static class GlCopy
    {
        public static ApiResult Run(WorkContext ctx)
        {
            int loginYear = GlState.LoginYear(ctx);
            GlCopyAsk ask = GlCopyReq.Parse(ctx.Item.Body, loginYear);
            PermContext perm = PermCheck.Of(ctx);
            PermRule rule = PermRegistry.ForKey(GlCopyReq.RuleKey);
            PermCheck.RequireRule(perm, rule);
            // 填制凭证 GL0201 也要有（复制是新增）：先于读源凭证查，没有权限时不泄露源凭证是否存在。
            GlState.Permit(ctx, "create");
            GlKey source = ask.Source(loginYear);
            GlDraft draft = Plan(ctx, ask, source, perm, rule);
            if (DryRun.Active)
            {
                Dictionary<string, object> info = new Dictionary<string, object>();
                info["source"] = GlCopyReq.Int(source.Period) + "-" + source.Sign + "-" + GlCopyReq.Int(source.No);
                info["copies"] = ask.Copies;
                DryRun.Set("copy", info);
            }
            List<int> made = new List<int>();
            GlKey target = SaveAll(ctx, draft, ask.Copies, loginYear, made);
            return ApiResult.Ok(Body(source, target, made));
        }

        // 一份保存一次，顺序保存。第 2 份起出错时前面的凭证已提交，错误里带上已生成的凭证号（Partial）。
        static GlKey SaveAll(WorkContext ctx, GlDraft draft, int copies, int loginYear, List<int> made)
        {
            GlKey target = null;
            for (int i = 0; i < copies; i++)
            {
                try
                {
                    target = KeyOf(GlSave.Create(ctx, draft), loginYear);
                }
                catch (BridgeException ex)
                {
                    if (made.Count == 0)
                    {
                        throw;
                    }
                    throw Partial(ex, made, i + 1, target);
                }
                catch (DryRunDone)
                {
                    throw;
                }
                catch (Exception)
                {
                    if (made.Count == 0)
                    {
                        throw;
                    }
                    BridgeException unknown = new BridgeException(500, "internal",
                        "第 " + GlCopyReq.Int(i + 1) + " 份保存时出现内部错误，结果不明");
                    throw Partial(unknown, made, i + 1, target);
                }
                made.Add(target.No);
                // 这一份已在 U8 提交：之后哪一份失败（哪怕 4xx），幂等台账的 claimed 都不放掉。
                IdemMark.Touched();
            }
            return target;
        }

        // 读源凭证、过闸门、拼草稿并按 create 的规则预检。不写库。
        static GlDraft Plan(WorkContext ctx, GlCopyAsk ask, GlKey source, PermContext perm, PermRule rule)
        {
            object conn = ctx.Conn;
            GlHead head = GlState.Need(conn, source, false);
            if (head.Mixed)
            {
                throw GlState.Refuse("凭证各行状态不一致，请在 U8 客户端处理");
            }
            if (head.Flag == 1)
            {
                throw GlState.Refuse("作废凭证不能复制");
            }
            List<Dictionary<string, object>> rows = GlReverseSrc.ReadLines(conn, source);
            if (rows.Count == 0)
            {
                throw new BridgeException(404, "not_found", "凭证不存在：" + source.Text());
            }
            // 数据权限：源凭证的科目全部放行才能复制（同读取凭证）。
            PermCheck.CheckVoucher(perm, rule, null, rows);
            GlCopySrc.Gate(rows);
            string sign = ask.TargetSign();
            CheckSign(conn, ask);
            List<Dictionary<string, object>> cash = GlReverseSrc.ReadCash(conn, source, GlState.SignSeq(conn, source.Sign));
            GlDraft draft = GlCopySrc.Draft(sign, Date(conn, ask, head, source.Year), rows, cash);
            Validate(conn, source.Year, draft);
            return draft;
        }

        // 新凭证类别必须存在（没给 sign_to 时就是源凭证的类别）。
        static void CheckSign(object conn, GlCopyAsk ask)
        {
            try
            {
                GlState.SignSeq(conn, ask.TargetSign());
            }
            catch (BridgeException ex)
            {
                if (ex.Status == 400 && ask.SignTo.Length > 0)
                {
                    throw ex.WithField("sign_to");
                }
                throw;
            }
        }

        // 新凭证日期：给了就用（期间是否结账由 create 的检查把关）；没给取源凭证日期，其所在期间已结账时 400。
        static string Date(object conn, GlCopyAsk ask, GlHead head, int year)
        {
            if (ask.Date.Length > 0)
            {
                return ask.Date;
            }
            string message = "源凭证所在月份已结账，请给出新凭证日期";
            try
            {
                GlState.PeriodOpen(conn, year, GlSave.PeriodOf(head.Date, year));
            }
            catch (BridgeException ex)
            {
                if (ex.Status != 409 && ex.Status != 400)
                {
                    throw;
                }
                throw GlReq.Bad(message, "voucher_date");
            }
            return head.Date;
        }

        // 源凭证的分录在新年度、新类别下不合格（科目封存、辅助核算改了、受控科目不让总账用）时 409，不是调用方写错。
        static void Validate(object conn, int year, GlDraft draft)
        {
            try
            {
                GlCheck.Validate(conn, year, draft);
            }
            catch (BridgeException ex)
            {
                if (ex.Status != 400)
                {
                    throw;
                }
                throw GlState.Refuse("源凭证的分录不能原样复制：" + ex.Message);
            }
        }

        static GlKey KeyOf(ApiResult one, int year)
        {
            GlKey key = new GlKey();
            key.Year = year;
            key.Period = ToInt(one.Body, "period");
            key.Sign = Convert.ToString(one.Body["sign"], System.Globalization.CultureInfo.InvariantCulture);
            key.No = ToInt(one.Body, "no");
            return key;
        }

        static int ToInt(Dictionary<string, object> body, string name)
        {
            return Convert.ToInt32(body[name], System.Globalization.CultureInfo.InvariantCulture);
        }

        static Dictionary<string, object> Body(GlKey source, GlKey target, List<int> made)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["ok"] = true;
            body["period"] = target.Period;
            body["sign"] = target.Sign;
            body["created"] = Created(made);
            Dictionary<string, object> from = new Dictionary<string, object>();
            from["period"] = source.Period;
            from["sign"] = source.Sign;
            from["no"] = source.No;
            body["source"] = from;
            return body;
        }

        static List<object> Created(List<int> made)
        {
            List<object> list = new List<object>();
            foreach (int no in made)
            {
                Dictionary<string, object> one = new Dictionary<string, object>();
                one["no"] = no;
                list.Add(one);
            }
            return list;
        }

        // 第 2 份起失败：前面的凭证已提交。保留原状态码、错误码与已有 detail（结果不明的仍是 504），消息列出已生成的凭证，
        // 4xx 的 detail 补充 period、sign、created。
        internal static BridgeException Partial(BridgeException ex, List<int> made, int n, GlKey target)
        {
            StringBuilder done = new StringBuilder();
            foreach (int no in made)
            {
                done.Append(done.Length > 0 ? "、" : "").Append(GlCopyReq.Int(no));
            }
            string tail = "；此前已生成 " + target.Sign + " 字 " + done + " 号（" + GlCopyReq.Int(target.Period)
                + " 期），不要重复提交";
            string message = ex.Code == "outcome_unknown" || ex.Code == "internal" ? ex.Message + tail
                : "第 " + GlCopyReq.Int(n) + " 份未生成（" + ex.Message + "）" + tail;
            Dictionary<string, object> detail = ex.Detail != null
                ? new Dictionary<string, object>(ex.Detail)
                : new Dictionary<string, object>();
            detail["period"] = target.Period;
            detail["sign"] = target.Sign;
            detail["created"] = Created(made);
            return ex.WithMessage(message).WithDetail(detail);
        }
    }
}
