using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace U8Co
{
    // 存货核算凭证的外部业务号：照 U8 存货核算制单取号——Ap_CancelNo 的 cType='PZ'、cFlag='IA' 行加一，
    // 号为「年度 4 位 + IA + 13 位补零的序号」（同 U8，如 2026IA0000000000001）。被占用（总账、存货明细账、发出商品明细已有）就往后跳。
    internal static class IaVoucherNo
    {
        public static string Allocate(object conn, int year)
        {
            return ArapVoucherNo.Allocate(conn, "IA", no => PzId(year, no), id => Used(conn, id));
        }

        internal static string PzId(int year, int no)
        {
            string digits = no.ToString(CultureInfo.InvariantCulture);
            return year.ToString("0000", CultureInfo.InvariantCulture) + "IA" + (digits.Length < 13 ? new string('0', 13 - digits.Length) : "") + digits;
        }

        static bool Used(object conn, string id)
        {
            const string Sql = "select top 1 'x' from GL_accvouch where coutno_id=? union all select top 1 'x' from IA_Subsidiary where cPZID=? "
                + "union all select top 1 'x' from IA_EnSubsidiary where cPZID=?";
            return Rows.Scalar(conn, Sql, new object[] { id, id, id }) != null;
        }
    }

    // 凭证保存经本机 U8 应用服务（GlSaveSvc.Insert，自行提交）：由 IaPlan 拼 GlCarry 带上存货核算来源列与逐行编辑标志，
    // 保存后按外部业务号回读核对，再在回写事务里按 U8 的样子补齐来源列并回写存货明细账（IaVoucherBack）。
    internal static class IaVoucherSave
    {
        public const string OutSign = "存货核算";
        public const string System = "IA";

        public static void Save(WorkContext ctx, IaJob job, IaPlan plan, string maker)
        {
            plan.MakingSystem = System;
            GlSaveAsk ask = Ask(plan, ctx.Item.Acc, maker);
            // 预演在 Prepare 的提交处已经结束；这里再挡一道，保证不调用自提交的保存。
            DryRun.Stop(ctx, GlDryRun.SaveStop());
            try
            {
                GlSaveSvc.Insert(ctx, ask);
            }
            catch (BridgeException ex)
            {
                throw FailSave(job, plan, ex);
            }
            CoRows.Note(ctx.Item, "凭证 " + plan.Key.Text() + " " + plan.PzId + " 制单系统 " + plan.MakingSystem);
        }

        internal static GlCarry Carry(IaPlan plan, string acc)
        {
            GlCarry carry = new GlCarry();
            carry.OutSys = System;
            carry.OutSign = OutSign;
            carry.OutAccSet = acc ?? "";
            carry.OutYear = plan.Key.Year;
            carry.OutPeriod = plan.Key.Period;
            carry.AddOrDele = true;
            carry.MoneyHold = false;
            carry.DefaultOutBillDate = plan.Date;
            for (int i = 0; i < plan.Draft.Lines.Count && i < plan.Src.Count; i++)
            {
                IaLineSrc src = plan.Src[i];
                GlCarryLine det = new GlCarryLine();
                det.BillType = src.BillType;
                det.BillId = src.BillCode;
                det.OutBillDate = plan.Date;
                det.OutDate = src.BillDate;
                det.CodeControl = src.Control;
                det.ValueEdit = src.Editable;
                det.CodeEdit = src.CodeEditable;
                string op;
                if (plan.Operators.TryGetValue(i + 1, out op))
                {
                    det.Op = op;
                }
                carry.PutDetail(i + 1, plan.Draft.Lines[i].Account, det);
            }
            return carry;
        }

        internal static GlSaveAsk Ask(IaPlan plan, string acc, string maker)
        {
            return GlSaveAsk.Of(plan.Key, plan.Seq, plan.Draft, new string[] { plan.Date, maker }, Carry(plan, acc), plan.PzId);
        }

        internal static BridgeException FailSave(IaJob job, IaPlan plan, BridgeException ex)
        {
            if (ex.Code == "outcome_unknown")
            {
                return Partial(job, new BridgeException(504, "outcome_unknown", ex.Message + "（外部业务号 " + plan.PzId
                    + "；存货明细账可能尚未写入凭证号）"));
            }
            return Partial(job, ex);
        }

        public static BridgeException Saved(IaJob job, IaPlan plan, string why)
        {
            return Partial(job, new BridgeException(504, "outcome_unknown", "凭证已保存（" + plan.Key.Text() + "，外部业务号 " + plan.PzId
                + "），" + why + "；请先在总账凭证里按外部业务号核对，确认后用 ia/voucher/delete 删除再制单"));
        }

        // 第 2 张起失败：前面已完成的凭证保留。结果明确的失败保留原状态码和错误码，结果不明的仍是 504；
        // 两种都在消息里列出已完成的凭证，detail 带 done（已完成的凭证）和 pending（还没制单的单据，只重发这些）。
        public static BridgeException Partial(IaJob job, BridgeException ex)
        {
            if (job.Done == 0 || ex.Detail != null)
            {
                return ex;
            }
            string message = (ex.Code == "outcome_unknown" ? ex.Message : "第 " + Int(job.Done + 1) + " 张凭证未生成（" + ex.Message + "）")
                + Tail(job);
            return new BridgeException(ex.Status, ex.Code, message).WithDetail(Progress(job));
        }

        // detail：done = [{pz_id, year, period, sign, no, bills:[{type, id, code, rows}]}]，pending = [{type, id}]。
        internal static Dictionary<string, object> Progress(IaJob job)
        {
            List<object> done = new List<object>();
            for (int i = 0; i < job.Done; i++)
            {
                done.Add(IaVoucherView.Brief(job.Plans[i]));
            }
            Dictionary<string, object> detail = new Dictionary<string, object>();
            detail["done"] = done;
            detail["pending"] = job.Pending();
            return detail;
        }

        // 已完成的凭证（第 2 张起失败时）。
        static string Tail(IaJob job)
        {
            StringBuilder done = new StringBuilder();
            for (int i = 0; i < job.Done; i++)
            {
                IaPlan p = job.Plans[i];
                done.Append(i > 0 ? "、" : "").Append(p.Key.Text()).Append("（").Append(p.PzId).Append("）");
            }
            return "。已完成 " + Int(job.Done) + " 张凭证并回写：" + done + "；其余单据未制单（见 detail.pending），核对后只重发这些";
        }

        static string Int(int value)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }
    }
}
