using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;

namespace U8Co
{
    // 汇兑损益结转的计算（U8 总账 .NET 组件，进程内，GlNet + GlNetCtx 的登录上下文）。照 U8 客户端 UCZZSC.TranserHdsy：
    // BalanceRule.CheckSyJZ(yyyyMM)（之前月份有未记账凭证时 result=false，是 U8 的确认提示）→ GetHdSyJZCreateData(yyyyMM, 科目, 按人员)
    // 生成凭证 DTO（摘要、coutsign 汇兑损益、coutno_id、idoc -1、日期 = 登录日期）→ VoucherRule.GetVouchDefualtValue(类别, 日期)
    // 的表头默认值抄到 DTO 上（GlFxDto.Fill）→ 用 U8 的 Newtonsoft.Json 序列化。保存不在这里（GlFxSave，经 U8 应用服务）。
    // GetHdSyJZCreateData 取外部业务号时自己提交一个号码计数（预演同样消耗一个号，不影响凭证）。
    internal static class GlFxNet
    {
        static readonly GlNet Net = new GlNet("U8 总账汇兑损益组件不可用：");
        internal const string ZeroText = "所选科目余额为零，没有生成转账凭证";

        public static void Calc(WorkContext ctx, GlFxPlan plan, string conn)
        {
            Exception failure = null;
            try
            {
                GlNetCtx.Run(Net, GlNetLogin.Of(ctx, conn, plan.Ask.Year), delegate { Work(plan); });
            }
            catch (BridgeException)
            {
                throw;
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            if (failure != null)
            {
                string text = GlPostTx.FirstLine(failure.Message);
                CoRows.Note(ctx.Item, "GlFxCalc " + failure.GetType().Name + " " + text);
                if (text.IndexOf("余额为零", StringComparison.Ordinal) >= 0)
                {
                    throw GlState.Refuse(ZeroText);
                }
                throw new BridgeException(409, "u8_rejected", "U8 拒绝汇兑损益结转计算：" + text);
            }
        }

        static void Work(GlFxPlan plan)
        {
            Type balance = Net.TypeIn("LZW", "UFIDA.U8.GL.Rules", "UFIDA.U8.GL.Rules.BalanceRule");
            Type voucher = Net.TypeIn("LZW", "UFIDA.U8.GL.Rules", "UFIDA.U8.GL.Rules.VoucherRule");
            Unposted(balance, plan.Ask);
            MethodInfo create = Net.NeedMethod(balance, "GetHdSyJZCreateData",
                new Type[] { typeof(string), typeof(List<string>), typeof(bool) });
            object dto = GlNet.New(balance, create, new object[] { plan.Ask.YearMonth, new List<string>(plan.Accounts), plan.Ask.ByPerson });
            if (dto == null || GlFxDto.Details(Net, dto) == null || GlFxDto.Details(Net, dto).Count == 0)
            {
                throw GlState.Refuse(ZeroText);
            }
            MethodInfo defaults = Net.NeedMethod(voucher, "GetVouchDefualtValue", new Type[] { typeof(string), typeof(string) });
            object def = GlNet.New(voucher, defaults, new object[] { plan.Sign, plan.Date });
            if (def == null)
            {
                throw Net.Unavailable("GetVouchDefualtValue 没有返回凭证默认值");
            }
            GlFxDto.Fill(Net, dto, def, plan);
            plan.OutNo = GlFxDto.Text(GlFxDto.Get(Net, dto, "coutno_id"));
            if (plan.OutNo.Length == 0)
            {
                throw Net.Unavailable("生成的凭证没有外部业务号 coutno_id");
            }
            plan.Lines = GlFxDto.Lines(Net, dto);
            plan.Json = GlFxDto.Serialize(Net, dto);
        }

        // CheckSyJZ 返回 {result, msg}（匿名类型）；result=false 是 U8 的「…月之前有未记账凭证，是否继续结转?」。
        static void Unposted(Type balance, GlFxAsk ask)
        {
            MethodInfo check = Net.NeedMethod(balance, "CheckSyJZ", new Type[] { typeof(string) });
            object result = GlNet.New(balance, check, new object[] { ask.YearMonth });
            if (result == null)
            {
                return;
            }
            object ok = GlFxDto.Get(Net, result, "result");
            if (!(ok is bool) || (bool)ok || ask.ConfirmUnposted)
            {
                return;
            }
            throw GlState.Refuse(UnpostedText(GlFxDto.Text(GlFxDto.Get(Net, result, "msg")), ask.Period)
                + "（确认继续请带 confirm_unposted=true 重试）");
        }

        // U8 的原话：{0} 是期间号，去掉换行。
        internal static string UnpostedText(string msg, int period)
        {
            string text = (msg ?? "").Replace("{0}", period.ToString(CultureInfo.InvariantCulture)).Replace("\r", "").Replace("\n", "");
            return text.Length > 0 ? text : period.ToString(CultureInfo.InvariantCulture) + "月之前有未记账凭证";
        }
    }
}
