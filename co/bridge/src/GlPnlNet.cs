using System;
using System.Collections;
using System.Reflection;

namespace U8Co
{
    // 期间损益结转的生成（U8 总账 .NET 组件，进程内，登录上下文同汇兑损益 GlFxNet.Run）。照 U8 客户端 UCZZSC.TranserQjsy：
    // BalanceRule.CheckSyJZ(yyyyMM)（result=false 是 U8 的确认提示，U8 客户端确认后照样结转：桥不拦，原话记进 plan.Notice，
    // 成功响应的 message 带出；核对模式不调）→ 每组（收入 / 支出、类别、本年利润科目，GlPnlCheck.Groups）各调一次
    // GetSyJZCreateData(yyyyMM, 该组的定义对, false, false, false)：同 U8 界面按「收入 / 支出」筛选后只选这些行生成，
    // U8 界面的其余缺省（不按辅助项 / 业务员展开、不含未记账凭证），按已记账余额生成一张凭证（摘要、coutsign 期间损益、coutno_id、
    // idoc -1 都是 U8 给的；本年利润行：支出凭证在第一行，收入凭证在最后一行）；没有分录的组不生成（同 12f4f11 余额为零不出凭证）
    // → VoucherRule.GetVouchDefualtValue(类别, 凭证日期) 的表头默认值抄到 DTO 上（GlFxDto.Fill）→ 凭证日期改成 voucher_date
    //（U8 生成时取登录日期）→ 序列化。分录不重算、不重排；保存不在这里（GlPnl.Save）。
    // GetSyJZCreateData 取外部业务号时自己提交一个号码计数（预演同样消耗）。
    internal static class GlPnlNet
    {
        static readonly GlNet Net = new GlNet("U8 总账期间损益组件不可用：");

        public static void Calc(WorkContext ctx, GlPnlPlan plan, string conn)
        {
            GlFxNet.Run(ctx, Net, plan.Ask.Year, conn, "期间损益", delegate { Work(plan); });
        }

        static void Work(GlPnlPlan plan)
        {
            GlTransferAsk ask = plan.Ask;
            Type balance = Net.TypeIn("LZW", "UFIDA.U8.GL.Rules", "UFIDA.U8.GL.Rules.BalanceRule");
            Type voucher = Net.TypeIn("LZW", "UFIDA.U8.GL.Rules", "UFIDA.U8.GL.Rules.VoucherRule");
            if (!ask.Exclude)
            {
                plan.Notice = NoticeText(GlFxNet.Notice(Net, balance, ask.YearMonth, ask.Period));
            }
            MethodInfo create = Net.NeedMethod(balance, "GetSyJZCreateData",
                new Type[] { typeof(string), typeof(string[]), typeof(bool), typeof(bool), typeof(bool) });
            MethodInfo defaults = Net.NeedMethod(voucher, "GetVouchDefualtValue", new Type[] { typeof(string), typeof(string) });
            foreach (GlPnlVoucher v in plan.Vouchers)
            {
                object dto = Generate(balance, create, ask.YearMonth, v);
                if (dto != null)
                {
                    Build(plan, v, dto, voucher, defaults);
                }
            }
        }

        // 一组的生成；U8 没有分录（余额为零）时返回 null，这一组不生成。
        static object Generate(Type balance, MethodInfo create, string yearMonth, GlPnlVoucher v)
        {
            object dto;
            try
            {
                dto = GlNet.New(balance, create, new object[] { yearMonth, GlTransferPnl.Codes(v.Pairs), false, false, false });
            }
            catch (Exception ex)
            {
                if (GlPostTx.FirstLine(ex.Message).IndexOf("余额为零", StringComparison.Ordinal) < 0)
                {
                    throw;
                }
                return null;
            }
            IList details = dto == null ? null : GlFxDto.Details(Net, dto);
            return details == null || details.Count == 0 ? null : dto;
        }

        static void Build(GlPnlPlan plan, GlPnlVoucher v, object dto, Type voucher, MethodInfo defaults)
        {
            object def = GlNet.New(voucher, defaults, new object[] { v.Sign, plan.Base.Date });
            if (def == null)
            {
                throw Net.Unavailable("GetVouchDefualtValue 没有返回凭证默认值");
            }
            GlPnlCheck.Assign(plan, v);
            GlFxDto.Fill(Net, dto, def, plan.Manual, v.No);
            Dated(dto, plan.Base.Date);
            v.OutNo = GlFxDto.Text(GlFxDto.Get(Net, dto, "coutno_id"));
            if (v.OutNo.Length == 0)
            {
                throw Net.Unavailable("生成的凭证没有外部业务号 coutno_id");
            }
            v.Lines = GlFxDto.Lines(Net, dto);
            v.Json = GlFxDto.Serialize(Net, dto);
        }

        // 提示原话去掉末尾的「是否继续结转?」（桥照样结转，不是问句）；没有提示为空串。
        internal static string NoticeText(string msg)
        {
            string text = (msg ?? "").Trim();
            foreach (string ask in new string[] { "是否继续结转?", "是否继续结转？" })
            {
                if (text.EndsWith(ask, StringComparison.Ordinal))
                {
                    text = text.Substring(0, text.Length - ask.Length).TrimEnd(',', '，', ' ', '；', ';');
                }
            }
            return text;
        }

        // 凭证日期：表头 dbill_date 和带这个属性的分录都改成 date（yyyy-MM-dd，按属性类型转换）。
        internal static void Dated(object dto, string date)
        {
            GlFxDto.Set(Net, dto, "dbill_date", date);
            IList details = GlFxDto.Details(Net, dto);
            for (int i = 0; details != null && i < details.Count; i++)
            {
                if (details[i] != null && GlFxDto.Has(details[i], "dbill_date"))
                {
                    GlFxDto.Set(Net, details[i], "dbill_date", date);
                }
            }
        }
    }
}
