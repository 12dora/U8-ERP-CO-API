using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;

namespace U8Co
{
    // 凭证整理 gl/vouchers/compact（第二级写入，只对测试账套开放）：U8 客户端「凭证整理」，把本期未记账凭证的断号按 order
    // 重新连续编号。写入调用 U8 总账 .NET 组件 UFIDA.U8.GL.Rules.VoucherRule.FilingVoucher(年度, 期间, sortType)：它在自己的
    // TransactionScope 里查重号、逐张改号（凭证、现金流量、附件等总账表），再调 U8 的存储过程同步应收应付、费用等的凭证号，
    // 自己提交；外部业务号 coutno_id 不变。没有反向操作。U8 的组件不占 GL_mvcontrol，桥在调用前查（有人在填制凭证 409 busy）。
    // 闸门与计划见 GlCompactCheck。预演（validate）做完闸门和计划停在组件之前，detail.compact 是每个类别会改号的张数。
    // 组件返回后在新连接上按同一口径重算：每个类别从已记账最大号 + 1 连续、张数不变；不符或回读失败 504 outcome_unknown。
    internal static class GlCompact
    {
        static readonly GlNet Net = new GlNet("U8 总账凭证整理组件不可用：");

        public static ApiResult Run(WorkContext ctx)
        {
            if (ctx.Session == null)
            {
                throw new BridgeException(500, "internal", "凭证整理需要登录对象");
            }
            TestAccountGate.Require(ctx.Item, GlCompactReq.TestOnly);
            GlCompactReq.RequireSerial(ctx.Item);
            GlCompactAsk ask = GlCompactReq.Parse(ctx.Item.Body, GlState.LoginYear(ctx));
            PermCheck.RequireRule(PermCheck.Of(ctx), PermRegistry.ForKey(GlCompactReq.Rule));
            CoRows.Note(ctx.Item, "凭证整理 " + ask.Summary());
            GlCompactCheck.Gates(ctx.Conn, ask);
            ask.Signs = GlCompactCheck.Plan(ctx.Conn, ask);
            int moved = ask.Moved();
            if (moved > GlCompactReq.MaxMoved)
            {
                throw GlState.Refuse("本期要改号的凭证有 " + moved.ToString(CultureInfo.InvariantCulture) + " 张，超过 "
                    + GlCompactReq.MaxMoved.ToString(CultureInfo.InvariantCulture) + " 张，请在 U8 客户端整理");
            }
            Preview(ctx, ask);
            if (moved == 0)
            {
                return ApiResult.Ok(Body(ask));
            }
            string conn = GlPostSql.Text(AdoXml.ConnectionString(ctx.Session.Login, ctx.Config));
            Call(ctx, ask, conn);
            return Readback(ctx, ask);
        }

        // 预演：每个类别的计划，停在组件之前。
        static void Preview(WorkContext ctx, GlCompactAsk ask)
        {
            if (!DryRun.Active)
            {
                return;
            }
            Dictionary<string, object> detail = new Dictionary<string, object>();
            detail["fiscal_year"] = ask.Year;
            detail["period"] = ask.Period;
            detail["order"] = ask.Order;
            List<object> signs = new List<object>();
            foreach (GlCompactSign s in ask.Signs)
            {
                Dictionary<string, object> one = new Dictionary<string, object>();
                one["sign"] = s.Sign;
                one["count"] = s.Count;
                one["renumbered"] = s.Moved;
                one["first_no"] = s.Base + 1;
                one["last_no"] = s.LastNo;
                one["before_max"] = s.Max;
                signs.Add(one);
            }
            detail["signs"] = signs;
            DryRun.Set("compact", detail);
            DryRun.Stop(ctx, "VoucherRule.FilingVoucher");
        }

        // U8 返回 false 或抛异常：按同一口径重算，计划不变说明 U8 已回滚（409 u8_rejected），变了说明结果未知（504）。
        // 组件不可用（503，什么都没调用）原样抛出。
        static void Call(WorkContext ctx, GlCompactAsk ask, string conn)
        {
            object result = null;
            Exception failure = null;
            try
            {
                GlNetCtx.Run(Net, GlNetLogin.Of(ctx, conn, ask.Year), delegate { result = Filing(ask); });
            }
            catch (Exception ex)
            {
                BridgeException bridge = ex as BridgeException;
                if (bridge != null && bridge.Status == 503)
                {
                    throw;
                }
                failure = ex;
            }
            if (failure == null && result is bool && (bool)result)
            {
                return;
            }
            string said = Said(ctx, failure);
            if (!Unchanged(ctx, ask))
            {
                throw new BridgeException(504, "outcome_unknown", said + "，但本期凭证号已有变动（" + ask.Summary()
                    + "）；请先用 gl/vouchers/list 核对，不要直接重试");
            }
            throw new BridgeException(409, "u8_rejected", said + "，未改动");
        }

        // U8 的原话（只取第一行），同时记进任务备注。
        static string Said(WorkContext ctx, Exception failure)
        {
            if (failure == null)
            {
                CoRows.Note(ctx.Item, "GlCompact false");
                return "U8 没有完成凭证整理";
            }
            string text = GlPostTx.FirstLine(failure.Message);
            CoRows.Note(ctx.Item, "GlCompact " + failure.GetType().Name + " " + text);
            return "U8 拒绝凭证整理：" + text;
        }

        static object Filing(GlCompactAsk ask)
        {
            Type rule = Net.TypeIn("LZW", "UFIDA.U8.GL.Rules", "UFIDA.U8.GL.Rules.VoucherRule");
            MethodInfo filing = Net.NeedMethod(rule, "FilingVoucher", new Type[] { typeof(int), typeof(int), typeof(int) });
            return GlNet.New(rule, filing, new object[] { ask.Year, ask.Period, ask.SortType });
        }

        static bool Unchanged(WorkContext ctx, GlCompactAsk ask)
        {
            object fresh = null;
            try
            {
                fresh = ctx.OpenFresh();
                return GlCompactCheck.Same(ask.Signs, GlCompactCheck.Plan(fresh, ask));
            }
            catch (Exception)
            {
                return false;
            }
            finally
            {
                AdoXml.Close(fresh);
            }
        }

        // 已提交。回读失败、或重算后不是连续编号，都是 504 outcome_unknown。
        static ApiResult Readback(WorkContext ctx, GlCompactAsk ask)
        {
            object fresh = null;
            try
            {
                fresh = ctx.OpenFresh();
                List<GlCompactSign> after = GlCompactCheck.Plan(fresh, ask);
                string bad = GlCompactCheck.Mismatch(ask.Signs, after);
                if (bad != null)
                {
                    throw Unknown(ask, "类别 " + bad + " 的未记账凭证号不连续或张数有变");
                }
                return ApiResult.Ok(Body(ask));
            }
            catch (BridgeException)
            {
                throw;
            }
            catch (Exception ex)
            {
                CoRows.Note(ctx.Item, "GlCompactReadback " + ex.Message);
                throw Unknown(ask, "回读失败");
            }
            finally
            {
                AdoXml.Close(fresh);
            }
        }

        static BridgeException Unknown(GlCompactAsk ask, string what)
        {
            return new BridgeException(504, "outcome_unknown", "凭证整理已提交，但" + what + "（" + ask.Summary()
                + "）；请先用 gl/vouchers/list 核对，不要直接重试");
        }

        static Dictionary<string, object> Body(GlCompactAsk ask)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["ok"] = true;
            body["fiscal_year"] = ask.Year;
            body["period"] = ask.Period;
            body["order"] = ask.Order;
            List<object> signs = new List<object>();
            foreach (GlCompactSign s in ask.Signs)
            {
                Dictionary<string, object> one = new Dictionary<string, object>();
                one["sign"] = s.Sign;
                one["renumbered"] = s.Moved;
                one["last_no"] = s.LastNo;
                signs.Add(one);
            }
            body["signs"] = signs;
            return body;
        }
    }
}
