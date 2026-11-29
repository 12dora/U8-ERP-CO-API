using System;
using System.Collections.Generic;

namespace U8Co
{
    // 固定资产变动单新增（fa/changes/create）：经 U8 官方 EAI 组件 EAIFaCards.clsFaVouchers.Transact 直接调用，
    // 组件自己提交（含写 UFSystem 的 UA_Account_Sub.iModiPeri，U8 自己的行为），不在请求连接的事务里：
    // 调用前查完（功能权限、固定资产当前期间未结账、卡片未减少且不是本期新增、部门数据权限），预演停在 Transact 之前（validate），
    // 调用后在新连接上回读新变动单和新版本（U8 拒绝 409 u8_rejected，回读不到 504 outcome_unknown）。
    // 只收实测通过的变动类型（FaChangeReq.Supported：1、2、4、5、6、7、8、9、10、11），其余 409；变动内容的核对在 FaChangeValue，
    // 工作量信息（7 改为工作量法、8 工作总量调整）在 FaChangeWork。
    // 变动日期、期间取固定资产当前期间，不由调用方选；请求的 date 落在期间之外时夹进期间。
    // 没有撤销：U8 的 EAI 不提供 delete（710），要删除请在 U8 客户端（FA1606）。
    internal static class FaChange
    {
        public static ApiResult Run(WorkContext ctx)
        {
            if (ctx == null || ctx.Session == null)
            {
                throw new BridgeException(500, "internal", "缺少 U8 登录");
            }
            FaChangeAsk ask = FaChangeReq.Parse(ctx.Item.Body);
            PermContext perm = PermCheck.Of(ctx);
            PermCheck.RequireRule(perm, PermRegistry.ForKey(FaChangeReq.RuleKey));
            bool closed;
            FaPeriod period = FaPeriod.Current(ctx, out closed);
            if (closed)
            {
                throw new BridgeException(409, "period_closed", "固定资产 " + period.Label() + "已结账");
            }
            FaCardNow now = FaChangeSql.Load(ctx.Conn, ask);
            Gate(ctx, now, period);
            FaChangeValue.Check(ctx.Conn, ask, now, period);
            string currency = ask.Currency.Length > 0 ? ask.Currency : FaChangeSql.LocalCurrency(ctx.Conn);
            string date = period.Clamp(ctx.Item.Date.Trim());
            string xml = FaChangeXml.Build(ask, now, currency, date, period.Period, now.Depts);
            Preview(ask, now, period, date);
            DryRun.Stop(ctx, FaChangeReq.ProgId + "." + FaChangeReq.Method);
            string raw = FaChangeXml.Call(ctx, xml);
            return Finish(ctx, ask, now, period, raw);
        }

        // 卡片闸门：部门数据权限（卡片全部版本的全部使用部门，同卡片写入）、资产编号唯一（U8 按资产编号定位）、已减少、本期新增（U8：当月原始录入或新增的资产
        // 不允许做变动业务，要直接改卡片）。
        static void Gate(WorkContext ctx, FaCardNow now, FaPeriod period)
        {
            FaCardSql.Dept(ctx, now.Card);
            FaChangeSql.CheckUnique(ctx.Conn, now);
            if (now.Disposed != null)
            {
                throw ArcGuard.State("卡片 " + now.Card + " 已减少，不能做变动单");
            }
            if (now.Input != null && string.CompareOrdinal(now.Input, period.First) >= 0 && string.CompareOrdinal(now.Input, period.Last) <= 0)
            {
                throw ArcGuard.State("本期新增的资产请直接修改卡片：卡片 " + now.Card + " 是固定资产当前期间（" + period.Label() + "）录入的，不能做变动单");
            }
        }

        // 预演 detail：要做的变动（不含 XML）。
        static void Preview(FaChangeAsk ask, FaCardNow now, FaPeriod period, string date)
        {
            if (!DryRun.Active)
            {
                return;
            }
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["card"] = now.Card;
            d["asset_no"] = now.AssetNo;
            d["change_type"] = ask.Type;
            d["period"] = period.Period;
            d["date"] = date;
            d["version_before"] = now.Version;
            d["depts"] = now.Depts.Count;
            FaChangeWork.Preview(ask, d);
            DryRun.Set("fa_change", d);
        }

        // U8 应答与回读：拒绝 409；应答成功或无法识别时按回读找新变动单，找不到 504。
        static ApiResult Finish(WorkContext ctx, FaChangeAsk ask, FaCardNow now, FaPeriod period, string raw)
        {
            string dsc;
            int outcome = ArcXml.Outcome(raw, out dsc);
            if (outcome == 0)
            {
                throw new BridgeException(409, "u8_rejected", dsc);
            }
            string[] found = Reread(ctx, now, ask.Type, period.Period);
            if (found == null)
            {
                CoRows.Note(ctx.Item, "fa_change reread empty " + ArcXml.Short(raw));
                throw new BridgeException(504, "outcome_unknown", "U8 已处理卡片 " + now.Card + " 的变动单，但回读不到新变动单，结果未知，"
                    + "请先用 reports/fa_changes 核对，不要直接重发");
            }
            CoRows.Note(ctx.Item, "fa_change " + FaChangeReq.Int(ask.Type) + " card=" + now.Card + " no=" + found[0]
                + " field=" + FaChangeValue.Field(ask.Type) + " before=" + found[2] + " after=" + found[3] + FaChangeWork.Note(ask));
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["ok"] = true;
            body["card"] = now.Card;
            body["asset_no"] = now.AssetNo;
            body["change_no"] = found[0];
            body["change_type"] = ask.Type;
            body["period"] = period.Period;
            body["version"] = CoRows.AsId(found[1]);
            return ApiResult.Ok(body);
        }

        static string[] Reread(WorkContext ctx, FaCardNow now, int type, int period)
        {
            object conn = null;
            try
            {
                conn = ctx.OpenFresh();
                return FaChangeSql.Found(conn, now, type, period);
            }
            catch (Exception ex)
            {
                CoRows.Note(ctx.Item, "fa_change readback " + ex.Message);
                throw new BridgeException(504, "outcome_unknown", "U8 已处理卡片 " + now.Card + " 的变动单，但回读失败，结果未知，"
                    + "请先用 reports/fa_changes 核对，不要直接重发");
            }
            finally
            {
                AdoXml.Close(conn);
            }
        }
    }
}
