using System;
using System.Collections.Generic;
using System.Globalization;
using System.Web.Script.Serialization;

namespace U8Co
{
    // 汇兑损益凭证的保存：照 U8 客户端，把 VoucherDto 的 JSON POST 给本机 U8 应用服务（U8FAGHttpPool）的 voucher/SaveVoucher。
    // 服务端是 64 位进程：VoucherRule.Save 写 GL_accvouch 并自己提交，再调 U8GLAPI.dll（x64）生成凭证线索号 cpzchcode
    // （32 位的桥进程里加载不了它，所以不在进程内 Save）。之后在新连接上按外部业务号 coutno_id 回读：
    // 有分录、都有 cpzchcode、coutsign 是汇兑损益 → 成功；连不上服务 502 u8_service_error（没有送出）；
    // 回读没有凭证时：WebApiException 409 u8_rejected、404 / 其他 HTTP 错误 502 u8_service_error、超时或 200 504 outcome_unknown；
    // 回读有凭证但不完整、或回读失败：504 outcome_unknown。
    internal static class GlFxSave
    {
        const string ReadSql = "SELECT inid, csign, CONVERT(varchar(12), ino_id) ino_id, ccode, md, mc, ISNULL(cexch_name,'') cexch_name,"
            + " md_f, mc_f, nfrat, ISNULL(cpzchcode,'') cpzchcode, ISNULL(coutsign,'') coutsign, ISNULL(cdept_id,'') cdept_id,"
            + " ISNULL(cperson_id,'') cperson_id, ISNULL(ccus_id,'') ccus_id, ISNULL(csup_id,'') csup_id,"
            + " ISNULL(citem_class,'') citem_class, ISNULL(citem_id,'') citem_id"
            + " FROM GL_accvouch WHERE iyear=? AND iperiod=? AND coutno_id=? ORDER BY inid";

        public static ApiResult Save(WorkContext ctx, GlFxPlan plan)
        {
            string token = ctx.Session == null ? "" : ctx.Session.Token;
            GlFxHttp.CheckToken(token);
            CoRows.Note(ctx.Item, "GlFx SaveVoucher " + plan.OutNo);
            int seconds = Budget(GlFxConfig.Seconds, ctx.Item.DeadlineUtcTicks, DateTime.UtcNow.Ticks);
            GlFxReply reply = GlFxHttp.Post(GlFxConfig.Base + GlFxHttp.SavePath, token, plan.Json, seconds);
            reply.Body = GlFxHttp.Scrub(reply.Body, token);
            reply.Error = GlFxHttp.Scrub(reply.Error, token);
            if (!reply.Sent)
            {
                throw new BridgeException(502, "u8_service_error", "无法连接本机 U8 应用服务（" + GlFxConfig.Base + "）：" + reply.Error
                    + "；请确认 U8FAGHttpPool 服务已启动，未保存");
            }
            CoRows.Note(ctx.Item, "GlFx HTTP " + reply.Status.ToString(CultureInfo.InvariantCulture) + (reply.TimedOut ? " timeout" : ""));
            List<Dictionary<string, object>> rows;
            try
            {
                rows = Read(ctx, plan);
            }
            catch (Exception ex)
            {
                CoRows.Note(ctx.Item, "GlFxReadback " + GlPostTx.FirstLine(ex.Message));
                throw Unknown(plan, "回读失败");
            }
            if (rows.Count == 0)
            {
                throw NotSaved(plan, reply);
            }
            string bad = Problem(rows);
            if (bad != null)
            {
                throw Unknown(plan, bad);
            }
            return ApiResult.Ok(GlFx.Body(plan, rows, Message(reply)));
        }

        // 调用 U8 应用服务的超时：配置值，但不超过本请求 HTTP 等待剩下的时间减去回读预留（10 秒），至少 5 秒。
        // deadlineTicks 为 0（没设截止时刻）时用配置值。
        internal static int Budget(int configured, long deadlineTicks, long nowTicks)
        {
            if (deadlineTicks <= 0)
            {
                return configured;
            }
            long left = (deadlineTicks - nowTicks) / TimeSpan.TicksPerSecond - 10;
            return (int)Math.Max(5L, Math.Min(configured, left));
        }

        static List<Dictionary<string, object>> Read(WorkContext ctx, GlFxPlan plan)
        {
            object fresh = null;
            try
            {
                fresh = ctx.OpenFresh();
                return Rows.Query(fresh, ReadSql, new object[] { plan.Ask.Year, plan.Ask.Period, plan.OutNo }, GlTransfer.MaxLines + 1);
            }
            finally
            {
                AdoXml.Close(fresh);
            }
        }

        // 回读没有凭证：按服务的回应定性。
        internal static BridgeException NotSaved(GlFxPlan plan, GlFxReply reply)
        {
            string rejected = GlFxHttp.WebApiError(reply.Body);
            if (rejected != null)
            {
                return new BridgeException(409, "u8_rejected", "U8 拒绝保存汇兑损益凭证：" + rejected);
            }
            if (reply.Status == 404)
            {
                return new BridgeException(502, "u8_service_error", "U8 应用服务没有 " + GlFxHttp.SavePath
                    + "（HTTP 404）：请确认本机 U8FAGHttpPool 服务已启动、u8AppServiceUrl 正确，未保存");
            }
            if (reply.Status != 0 && reply.Status != 200)
            {
                return new BridgeException(502, "u8_service_error", "U8 应用服务返回 HTTP " + reply.Status.ToString(CultureInfo.InvariantCulture)
                    + "：" + Clip(GlPostTx.FirstLine(reply.Body)) + "，未保存");
            }
            return Unknown(plan, reply.Status == 0 ? "U8 应用服务没有按时回应（" + reply.Error + "），尚未查到凭证" : "U8 应用服务回应成功但查不到凭证");
        }

        // 回读核对：每行都有凭证线索号、coutsign 是汇兑损益、同一张凭证。不符返回说明。
        internal static string Problem(List<Dictionary<string, object>> rows)
        {
            string key = null;
            foreach (Dictionary<string, object> row in rows)
            {
                string k = GlSql.Col(row, "csign") + "-" + GlSql.Col(row, "ino_id");
                if (key != null && key != k)
                {
                    return "外部业务号对应了多张凭证";
                }
                key = k;
                if (GlSql.Col(row, "coutsign") != GlFxReq.OutSign)
                {
                    return "凭证 " + k + " 的外部业务类型不是汇兑损益";
                }
                if (GlSql.Col(row, "cpzchcode").Length == 0)
                {
                    return "凭证 " + k + " 没有凭证线索号（U8 应用服务未完成保存）";
                }
            }
            return null;
        }

        static string Message(GlFxReply reply)
        {
            try
            {
                Dictionary<string, object> map = new JavaScriptSerializer().DeserializeObject(reply.Body) as Dictionary<string, object>;
                object msg;
                if (map != null && map.TryGetValue("message", out msg) && msg is string)
                {
                    return Clip(((string)msg).Trim());
                }
            }
            catch (ArgumentException)
            {
            }
            catch (InvalidOperationException)
            {
            }
            return "";
        }

        static string Clip(string text)
        {
            string t = text ?? "";
            return t.Length > 200 ? t.Substring(0, 200) : t;
        }

        static BridgeException Unknown(GlFxPlan plan, string what)
        {
            return new BridgeException(504, "outcome_unknown", "汇兑损益凭证可能已保存，但" + what + "（外部业务号 " + plan.OutNo
                + "）；请先用 gl/vouchers/list 核对，不要直接重试");
        }
    }
}
