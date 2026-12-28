using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 应收 / 应付制单及重做的凭证保存经本机 U8 应用服务（GlSaveSvc，自行提交，不包 CoTrans）。
    // 保存前按计划构造 GlCarry（来源表头列、逐行来源单据与受控编辑标志），U8 提交时即完整并生成 cpzchcode；
    // 调用后由 GlSaveSvc 回读核对，确认落库后返回。
    internal static class ArapVoucherSave
    {
        const string NotConfirmed = "未能确认 U8 的保存结果";

        public static void Save(WorkContext ctx, VoucherPlan plan)
        {
            string maker = GlState.Operator(ctx);
            plan.MakingSystem = plan.Doc.Flag;
            GlSaveAsk ask = Ask(plan, maker, ctx.Item.Acc, false);
            DryRun.Stop(ctx, GlDryRun.SaveStop());
            RequireNoTran(ctx.Conn);
            try
            {
                GlSaveSvc.Insert(ctx, ask);
            }
            catch (BridgeException ex)
            {
                CoRows.Note(ctx.Item, "制单保存 " + ex.Message);
                throw MapError(plan, ex);
            }
            CoRows.Note(ctx.Item, "凭证 " + plan.Key.Text() + " " + plan.PzId + " 制单系统 " + plan.MakingSystem);
        }

        // 凭证重做的原号替换：沿用原制单人、原凭证号与原外部业务号。
        internal static void Replace(WorkContext ctx, RedoWork work, string maker)
        {
            string acc = ctx != null && ctx.Item != null ? ctx.Item.Acc : "";
            GlSaveAsk ask = Ask(work.Plan, maker, acc, true);
            DryRun.Stop(ctx, GlDryRun.SaveStop());
            RequireNoTran(ctx.Conn);
            try
            {
                GlSaveSvc.Replace(ctx, ask);
            }
            catch (BridgeException ex)
            {
                CoRows.Note(ctx.Item, "重做保存 " + ex.Message);
                throw MapRedoError(work, ex);
            }
        }

        internal static GlSaveAsk Ask(VoucherPlan plan, string maker, string acc, bool update)
        {
            GlSaveAsk ask = GlSaveAsk.Of(plan.Key, plan.Seq, plan.Draft, new string[] { plan.Date, maker }, Carry(plan, acc), plan.PzId);
            if (update)
            {
                ask.Update = true;
                ask.Known = true;
            }
            return ask;
        }

        // 构造应收 / 应付凭证的来源列与逐行受控编辑标志（制单与重做共用）。
        internal static GlCarry Carry(VoucherPlan plan, string acc)
        {
            DateTime day = DateTime.ParseExact(plan.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture);
            GlCarry carry = new GlCarry();
            carry.OutSys = plan.Doc != null ? (plan.Doc.Flag ?? "") : "";
            carry.OutSign = plan.OutSign ?? "";
            carry.OutAccSet = acc ?? "";
            carry.OutYear = day.Year;
            carry.OutPeriod = day.Month;
            carry.AddOrDele = true;
            carry.MoneyHold = false;
            for (int i = 0; i < plan.Draft.Lines.Count; i++)
            {
                int entry = i + 1;
                GlLine line = plan.Draft.Lines[i];
                carry.PutDetail(entry, line.Account ?? "", Detail(plan, i, entry));
            }
            return carry;
        }

        static GlCarryLine Detail(VoucherPlan plan, int index, int entry)
        {
            VoucherDoc doc = SourceDoc(plan, index);
            GlCarryLine det = new GlCarryLine();
            ApplySource(det, plan, index, doc);
            det.OutBillDate = plan.Date;
            det.OutDate = doc != null && doc.VDate != null && doc.VDate.Length == 10 ? doc.VDate : plan.Date;
            string op;
            if (plan.Operators.TryGetValue(entry, out op) && op != null)
            {
                det.Op = op;
            }
            string control;
            plan.Controls.TryGetValue(entry, out control);
            object[] role = ArapVoucherParity.Role(control);
            det.ValueEdit = (int)role[0] != 0;
            det.CodeControl = (string)role[1];
            det.PcsEdit = (int)role[2] != 0;
            det.CusSupInput = (int)role[3] != 0;
            return det;
        }

        static void ApplySource(GlCarryLine det, VoucherPlan plan, int index, VoucherDoc doc)
        {
            if (index < plan.Sources.Count && plan.Sources[index] != null && plan.Sources[index].Length >= 2)
            {
                det.BillType = plan.Sources[index][0] ?? "";
                det.BillId = plan.Sources[index][1] ?? "";
                return;
            }
            det.BillType = doc != null ? (doc.VType ?? "") : "";
            det.BillId = doc != null ? (doc.Code ?? "") : "";
        }

        static VoucherDoc SourceDoc(VoucherPlan plan, int index)
        {
            if (index < plan.Bills.Count && plan.Bills[index] >= 0 && plan.Bills[index] < plan.Docs.Count)
            {
                return plan.Docs[plan.Bills[index]];
            }
            return plan.Doc;
        }

        // U8 应用服务自行提交，调用前请求连接上不能有未结束的事务。
        static void RequireNoTran(object conn)
        {
            string open = CoTrans.Count(conn);
            if (open != "0")
            {
                throw new BridgeException(500, "internal", "保存凭证前连接上仍有未结束的事务（@@TRANCOUNT " + open + "），未保存");
            }
        }

        // 409 u8_rejected、409 state_mismatch、502 u8_service_error 原样透传；504 outcome_unknown 转为带外部业务号的单据提示。
        internal static BridgeException MapError(VoucherPlan plan, BridgeException ex)
        {
            if (ex.Code == "outcome_unknown" || ex.Status == 504)
            {
                return Unknown(plan, NotConfirmed);
            }
            return ex;
        }

        internal static BridgeException MapRedoError(RedoWork work, BridgeException ex)
        {
            if (ex.Code == "outcome_unknown" || ex.Status == 504)
            {
                return ArapVoucherRedoView.Unknown(work, NotConfirmed);
            }
            return ex;
        }

        public static BridgeException Unknown(VoucherPlan plan, string why)
        {
            GlKey key = plan.Key;
            string at = Int(key.Year) + "年" + Int(key.Period) + "期 " + key.Sign + (key.No > 0 ? "-" + Int(key.No) : " 字");
            return new BridgeException(504, "outcome_unknown", "凭证可能已保存（" + at + "，外部业务号 " + plan.PzId + "），" + why
                + "；单据的往来明细可能尚未写入凭证号，请先在总账凭证中按单据号（coutid）/ 外部业务号核对，不要直接重试"
                + "（重试时若总账已有本单未回写的凭证会 409）");
        }

        public static BridgeException Saved(VoucherPlan plan, string why)
        {
            return new BridgeException(504, "outcome_unknown", "凭证已保存（" + plan.Key.Text() + "，外部业务号 " + plan.PzId + "），" + why
                + "；请先在总账凭证中按单据号（coutid）/ 外部业务号核对，不要重复制单（重试时若总账已有本单未回写的凭证会 409）");
        }

        static string Int(int value)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }
    }
}
