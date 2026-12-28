using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 期间损益结转 gl/transfer/pnl（第二级写入，只对测试账套开放）：U8「转账生成 - 期间损益」。
    // 闸门（GlPnlCheck）→ U8 总账 .NET 组件在进程内按收入、支出分组各生成一张凭证（GlPnlNet：CheckSyJZ 只取提示、GetSyJZCreateData、
    // GetVouchDefualtValue）→ 本期已有期间损益凭证时只留缺的那一类（GlPnlCheck.Settle）→ 每张分录核对（数据权限、借贷平衡、行数、
    // 制单序时）→ 预演停在这里 → 逐张经本机 U8 应用服务保存并按外部业务号回读（GlFxSave.Store，coutsign 期间损益）。
    // 标记都是 U8 给的，桥不再补写 SQL。请求、响应、预演的形状同 12f4f11（收入、支出各一张，pack、existing、count）。
    // 功能权限同 12f4f11：填制凭证 GL0201（GlState.Permit "create"）；数据权限同总账查询。
    // 第一张保存之后出错（含第二张被 U8 拒绝）一律 504 outcome_unknown，消息列出已保存的凭证和补救办法；
    // 第二张本身 504（可能已保存）时说结果未知，补救先核对它（Saved 的 unknown）。
    // exclude_existing（核对模式）只能预演：登录前按 dry_run 查、这里按实际的预演状态查、保存之前再查一次。
    internal static class GlPnl
    {
        public static ApiResult Run(WorkContext ctx)
        {
            if (ctx.Session == null)
            {
                throw new BridgeException(500, "internal", "期间损益结转需要登录对象");
            }
            TestAccountGate.Require(ctx.Item, GlTransferReq.PnlTestOnly);
            GlTransferAsk ask = GlTransferReq.Parse(GlTransferReq.PnlPath, ctx.Item.Body, ctx.Item.DryRun, GlState.LoginYear(ctx));
            GlState.Permit(ctx, "create");
            DryOnly(ask);
            CoRows.Note(ctx.Item, ask.Title());
            GlPnlPlan plan = GlPnlCheck.Prepare(ctx, ask, PermCheck.Of(ctx));
            if (plan.Vouchers.Count > 0)
            {
                string conn = GlPostSql.Text(AdoXml.ConnectionString(ctx.Session.Login, ctx.Config));
                GlPnlNet.Calc(ctx, plan, conn);
            }
            GlPnlCheck.Settle(plan);
            GlPnlCheck.CheckAll(ctx.Conn, plan);
            Preview(ctx, plan);
            DryOnly(ask);
            return ApiResult.Ok(Body(plan, Save(ctx, plan)));
        }

        // 核对模式不查结账、未记账、重复三道闸门，绝不能走到保存。
        internal static void DryOnly(GlTransferAsk ask)
        {
            if (ask.Exclude && !DryRun.Active)
            {
                throw GlReq.Bad("exclude_existing 仅可与 dry_run 同时使用（仅核对，不生成）", "exclude_existing");
            }
        }

        // 逐张保存并回读；返回 U8 的提示（结转前的提示在前，各张保存后的提示在后）。第一张的错误原样抛出，之后的一律 504（Later）。
        static string Save(WorkContext ctx, GlPnlPlan plan)
        {
            string message = plan.Notice;
            for (int i = 0; i < plan.Vouchers.Count; i++)
            {
                GlPnlVoucher v = plan.Vouchers[i];
                string saved;
                try
                {
                    v.Rows = GlFxSave.Store(ctx, Job(plan, v), out saved);
                }
                catch (BridgeException ex)
                {
                    if (i == 0)
                    {
                        throw;
                    }
                    throw Later(plan, i, ex);
                }
                message = Join(message, saved);
            }
            return message;
        }

        // 第 i+1 张（i > 0）出错：明确失败说「没有保存」（同 12f4f11）；它自己 504 时可能已保存，说「结果未知」。
        internal static BridgeException Later(GlPnlPlan plan, int i, BridgeException ex)
        {
            bool unknown = ex.Status == 504;
            string why = "第 " + Int(i + 1) + " 张" + (unknown ? "结果未知" : "未保存") + "（" + ex.Message + "）";
            return new BridgeException(504, "outcome_unknown", Saved(plan, why, unknown));
        }

        internal static GlFxJob Job(GlPnlPlan plan, GlPnlVoucher v)
        {
            GlFxJob job = new GlFxJob();
            job.Year = plan.Ask.Year;
            job.Period = plan.Ask.Period;
            job.OutNo = v.OutNo;
            job.Json = v.Json;
            job.OutSign = GlTransferReq.PnlSign;
            job.Name = GlPnlCheck.Name(v);
            job.Lines = v.Lines;
            return job;
        }

        // 已保存（含部分保存）时的消息：列出已回读到的凭证和补救办法（同 12f4f11 的 GlTransferSave.Saved / Remedy）。
        // unknown：后一张结果未知，补救先核对它是否已保存。
        internal static string Saved(GlPnlPlan plan, string why, bool unknown)
        {
            List<string> done = new List<string>();
            foreach (GlPnlVoucher v in plan.Vouchers)
            {
                if (v.Rows != null && v.Rows.Count > 0)
                {
                    done.Add(GlSql.Col(v.Rows[0], "csign") + "-" + GlSql.Col(v.Rows[0], "ino_id"));
                }
            }
            string head = done.Count > 0 ? "结转凭证已保存（" + string.Join("、", done.ToArray()) + "）"
                : "结转凭证可能已保存（" + plan.Ask.Title() + "）";
            string remedy = done.Count == 0 || done.Count >= plan.Vouchers.Count ? ""
                : unknown ? "。补救：先用 gl/vouchers/list 列出候选凭证，再经 gl/vouchers/load 查看 voucher.out_no 核对结果未知的那张；已保存时不再结转，"
                    + "未保存时将已保存的凭证审核、记账后再调用 gl/transfer/pnl，仅补生成缺失的凭证"
                : "。补救：已保存的凭证带有期间损益标记（coutsign）时，审核、记账后再调用 gl/transfer/pnl，桥只补生成缺的那张；"
                    + "未标记或不需补生成时，作废并删除已保存的凭证后整体重做";
            return head + "，" + why + "；请先用 gl/vouchers/list 查询，不要重复提交" + remedy;
        }

        // 预演：U8 生成的凭证和分录（同 12f4f11 的 detail.transfer），停在 U8 应用服务的保存之前。
        static void Preview(WorkContext ctx, GlPnlPlan plan)
        {
            if (!DryRun.Active)
            {
                return;
            }
            DryRun.Set("transfer", Detail(plan));
            DryRun.Stop(ctx, "U8FAGHttpPool " + GlFxHttp.SavePath);
        }

        internal static Dictionary<string, object> Detail(GlPnlPlan plan)
        {
            Dictionary<string, object> detail = GlTransfer.Head(plan.Base);
            List<object> list = new List<object>();
            foreach (GlPnlVoucher v in plan.Vouchers)
            {
                Dictionary<string, object> one = Brief(v.Sign, GlTransferReq.PnlDigest, v.Pack, v.Lines);
                one["date"] = plan.Base.Date;
                one["maker"] = plan.Base.Maker;
                one["lines"] = Maps(v.Lines);
                one["lines_total"] = v.Lines.Count;
                list.Add(one);
            }
            detail["vouchers"] = list;
            if (plan.Ask.Exclude)
            {
                detail["excluded"] = plan.Base.Excluded;
            }
            return detail;
        }

        // 成功的响应（同 12f4f11）：每张凭证取回读的（U8 实际保存的）；message 只在 U8 有提示时给。
        internal static Dictionary<string, object> Body(GlPnlPlan plan, string message)
        {
            List<object> list = new List<object>();
            foreach (GlPnlVoucher v in plan.Vouchers)
            {
                list.Add(Reply(plan, v));
            }
            Dictionary<string, object> body = GlTransfer.Head(plan.Base);
            body["ok"] = true;
            body["vouchers"] = list;
            body["count"] = list.Count;
            if (!string.IsNullOrEmpty(message))
            {
                body["message"] = message;
            }
            return body;
        }

        static Dictionary<string, object> Reply(GlPnlPlan plan, GlPnlVoucher v)
        {
            List<Dictionary<string, object>> rows = v.Rows ?? new List<Dictionary<string, object>>();
            List<GlFxLine> lines = new List<GlFxLine>();
            foreach (Dictionary<string, object> row in rows)
            {
                lines.Add(GlFx.Saved(row));
            }
            Dictionary<string, object> first = rows.Count > 0 ? rows[0] : new Dictionary<string, object>();
            string digest = GlSql.Col(first, "cdigest");
            string sign = GlSql.Col(first, "csign");
            Dictionary<string, object> one = Brief(sign.Length > 0 ? sign : v.Sign, digest.Length > 0 ? digest : GlTransferReq.PnlDigest,
                v.Pack, lines);
            one["period"] = plan.Ask.Period;
            int no;
            one["no"] = int.TryParse(GlSql.Col(first, "ino_id"), NumberStyles.Integer, CultureInfo.InvariantCulture, out no) ? no : 0;
            one["lines"] = rows.Count;
            one["out_no"] = v.OutNo;
            return one;
        }

        // U8 的提示合在一句里（「；」隔开），都没有为空串。
        internal static string Join(string first, string next)
        {
            string a = first ?? "";
            string b = next ?? "";
            if (a.Length == 0 || b.Length == 0)
            {
                return a + b;
            }
            return a + "；" + b;
        }

        static string Int(int value)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }

        // 一张凭证的概要（同 12f4f11 的 GlTransfer.Brief）：类别、摘要、收入 / 支出、借贷合计。
        static Dictionary<string, object> Brief(string sign, string digest, string pack, List<GlFxLine> lines)
        {
            decimal debit = 0;
            decimal credit = 0;
            foreach (GlFxLine line in lines)
            {
                debit += line.Debit;
                credit += line.Credit;
            }
            Dictionary<string, object> one = new Dictionary<string, object>();
            one["sign"] = sign;
            one["digest"] = digest;
            one["pack"] = pack;
            one["debit"] = debit;
            one["credit"] = credit;
            return one;
        }

        // 预演的分录：字段名同自定义转账的预演（GlDryRun.Lines），辅助项、币种为空的不写。
        internal static List<object> Maps(List<GlFxLine> lines)
        {
            string[] names = new string[] { "dept", "person", "customer", "supplier", "item_class", "item" };
            List<object> list = new List<object>();
            foreach (GlFxLine line in lines)
            {
                Dictionary<string, object> row = new Dictionary<string, object>();
                row["account"] = line.Account;
                row["debit"] = line.Debit;
                row["credit"] = line.Credit;
                row["digest"] = GlTransferReq.PnlDigest;
                for (int k = 0; k < names.Length; k++)
                {
                    Put(row, names[k], line.Aux[k]);
                }
                Put(row, "currency", line.Currency);
                if (line.Currency.Length > 0 && line.Rate != 0m)
                {
                    row["rate"] = line.Rate;
                }
                list.Add(row);
            }
            return list;
        }

        static void Put(Dictionary<string, object> row, string key, string value)
        {
            if (value != null && value.Length > 0)
            {
                row[key] = value;
            }
        }
    }
}
