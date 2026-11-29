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
            Run(ctx, Net, plan.Ask.Year, conn, "汇兑损益", delegate { Work(plan); });
        }

        // 在 U8 登录上下文里执行 work；组件抛的异常：「余额为零」→ 409 ZeroText，其他 → 409 u8_rejected（name 是结转名称）。
        // 汇兑损益、期间损益结转（GlPnlNet）共用。
        internal static void Run(WorkContext ctx, GlNet net, int year, string conn, string name, GlNetWork work)
        {
            Exception failure = null;
            try
            {
                GlNetCtx.Run(net, GlNetLogin.Of(ctx, conn, year), work);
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
                CoRows.Note(ctx.Item, "GlNetCalc " + name + " " + failure.GetType().Name + " " + text);
                if (text.IndexOf("余额为零", StringComparison.Ordinal) >= 0)
                {
                    throw GlState.Refuse(ZeroText);
                }
                throw new BridgeException(409, "u8_rejected", "U8 拒绝" + name + "结转计算：" + text);
            }
        }

        static void Work(GlFxPlan plan)
        {
            Type balance = Net.TypeIn("LZW", "UFIDA.U8.GL.Rules", "UFIDA.U8.GL.Rules.BalanceRule");
            Type voucher = Net.TypeIn("LZW", "UFIDA.U8.GL.Rules", "UFIDA.U8.GL.Rules.VoucherRule");
            Unposted(Net, balance, plan.Ask.YearMonth, plan.Ask.Period, plan.Ask.ConfirmUnposted);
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
            GlFxDto.Fill(Net, dto, def, plan.Manual, plan.No);
            plan.OutNo = GlFxDto.Text(GlFxDto.Get(Net, dto, "coutno_id"));
            if (plan.OutNo.Length == 0)
            {
                throw Net.Unavailable("生成的凭证没有外部业务号 coutno_id");
            }
            plan.Lines = GlFxDto.Lines(Net, dto);
            plan.Json = GlFxDto.Serialize(Net, dto);
        }

        // CheckSyJZ 返回 {result, msg}（匿名类型）；result=false 是 U8 的确认提示（「…月之前有未记账凭证，是否继续结转?」，
        // 期间损益另有「期间损益结转设置有科目…未指定本年利润科目」）。汇兑损益：confirm 为真时照样继续，否则 409。
        internal static void Unposted(GlNet net, Type balance, string yearMonth, int period, bool confirm)
        {
            string text = Notice(net, balance, yearMonth, period);
            if (text == null || confirm)
            {
                return;
            }
            throw GlState.Refuse(text + "（确认继续请带 confirm_unposted=true 重试）");
        }

        // CheckSyJZ 的提示原话（UnpostedText）；没有提示（result 为真或读不出）返回 null。
        internal static string Notice(GlNet net, Type balance, string yearMonth, int period)
        {
            MethodInfo check = net.NeedMethod(balance, "CheckSyJZ", new Type[] { typeof(string) });
            object result = GlNet.New(balance, check, new object[] { yearMonth });
            if (result == null)
            {
                return null;
            }
            object ok = GlFxDto.Get(net, result, "result");
            if (!(ok is bool) || (bool)ok)
            {
                return null;
            }
            return UnpostedText(GlFxDto.Text(GlFxDto.Get(net, result, "msg")), period);
        }

        // U8 的原话：{0} 是期间号，去掉换行。
        internal static string UnpostedText(string msg, int period)
        {
            string text = (msg ?? "").Replace("{0}", period.ToString(CultureInfo.InvariantCulture)).Replace("\r", "").Replace("\n", "");
            return text.Length > 0 ? text : period.ToString(CultureInfo.InvariantCulture) + "月之前有未记账凭证";
        }
    }
}
