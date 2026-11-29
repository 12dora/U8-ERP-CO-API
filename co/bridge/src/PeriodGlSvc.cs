using System;
using System.Collections.Generic;
using System.Globalization;
using System.Web.Script.Serialization;

namespace U8Co
{
    // config.json 的 glCloseViaService（缺省 true）：periods/close 的总账步骤经本机 U8 应用服务做月末结账检查、结账 / 取消结账；
    // false 时退回桥自己只改 GL_mend.bflag 的做法，供运维回退，改后重启桥生效，不需要重新部署。
    internal static class GlCloseConfig
    {
        internal const string Key = "glCloseViaService";
        static bool _via = true;

        public static bool ViaService
        {
            get { return _via; }
        }

        public static void Load(Dictionary<string, object> map)
        {
            _via = ConfigRules.OptionalBool(map, Key, true);
        }
    }

    // 总账一个期间经本机 U8 应用服务（U8FAGHttpPool，同 U8 客户端的月末结账向导；地址、超时用 GlFxConfig）：
    // balance/MonthCheck 只检查（U8 写自己的检查报告和对账结果），balance/MonthSettle 改 GL_mend 的结账标志并自己提交，
    // 它不做任何检查。调用时桥的请求连接上不能有开着的事务（U8 用自己的连接读写 GL_mend）。
    internal static class PeriodGlSvc
    {
        internal const string CheckPath = "balance/MonthCheck";
        internal const string SettlePath = "balance/MonthSettle";
        const string FlagSql = "SELECT CONVERT(varchar(2), CONVERT(int, ISNULL(bflag,0))) b,"
            + " CONVERT(varchar(2), CONVERT(int, ISNULL(bflag_GLGZ,0))) g FROM GL_mend WHERE iyear=? AND iperiod=?";

        internal static string CheckBody(int year, int period)
        {
            Dictionary<string, object> body = Body(year, period);
            body["isCloseAcc"] = false;
            return new JavaScriptSerializer().Serialize(body);
        }

        // isJz：true 结账，false 取消结账。isCloseAcc 恒为 false（只做总账的「关账」不在本接口里）。
        internal static string SettleBody(int year, int period, bool close)
        {
            Dictionary<string, object> body = Body(year, period);
            body["isJz"] = close;
            body["isCloseAcc"] = false;
            return new JavaScriptSerializer().Serialize(body);
        }

        static Dictionary<string, object> Body(int year, int period)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["iperiod"] = period;
            body["iyear"] = year;
            return body;
        }

        // U8 月末结账检查。没通过时结果带报告的前几行；调用本身失败按 CheckVerdict 抛出（这时没有结账）。
        public static PeriodGlCheck Check(WorkContext ctx, int year, int period)
        {
            GlFxReply reply = Post(ctx, CheckPath, CheckBody(year, period));
            BridgeException bad = CheckVerdict(reply);
            if (bad != null)
            {
                throw bad;
            }
            PeriodGlCheck check = PeriodGlCheck.Parse(reply.Body);
            if (check == null)
            {
                throw new BridgeException(502, "u8_service_error", "U8 月末结账检查的回应认不出（"
                    + Clip(GlPostTx.FirstLine(reply.Body)) + "），未结账");
            }
            if (!check.Passed)
            {
                check.Report = PeriodGlCheck.ReadReport(ctx, year, period);
            }
            return check;
        }

        // 结账 / 取消结账：调用之后在新连接上回读标志，按回应和回读到的状态定性（SettleVerdict）。
        public static void Settle(WorkContext ctx, int year, int period, bool close)
        {
            // 账套选项「调整期」bAdjust 关着时 U8 连 bflag_GLGZ 一起改，开着时只改 bflag。
            bool adjust = PeriodCloseChecks.Option(ctx.Conn, "GL", "bAdjust");
            GlFxReply reply = Post(ctx, SettlePath, SettleBody(year, period, close));
            bool readOk = false;
            bool reached = false;
            if (reply.Sent)
            {
                readOk = Readback(ctx, year, period, close, adjust, out reached);
            }
            BridgeException bad = SettleVerdict(PeriodGate.At(PeriodModules.Gl, year, period), close, reply, readOk, reached);
            if (bad != null)
            {
                throw bad;
            }
        }

        static bool Readback(WorkContext ctx, int year, int period, bool close, bool adjust, out bool reached)
        {
            reached = false;
            object conn = null;
            try
            {
                conn = ctx.OpenFresh();
                Dictionary<string, object> row = Rows.One(conn, FlagSql, new object[] { year, period });
                if (row == null)
                {
                    return false;
                }
                reached = Reached(close, adjust, GlSql.Col(row, "b"), GlSql.Col(row, "g"));
                CoRows.Note(ctx.Item, "GL_mend bflag=" + GlSql.Col(row, "b") + " bflag_GLGZ=" + GlSql.Col(row, "g"));
                return true;
            }
            catch (Exception ex)
            {
                CoRows.Note(ctx.Item, "PeriodGlReadback " + GlPostTx.FirstLine(ex.Message));
                return false;
            }
            finally
            {
                AdoXml.Close(conn);
            }
        }

        // 目标状态：bflag 为 1（取消结账 0）；bAdjust 关着时 bflag_GLGZ 也要一样。纯函数，--selftest 用。
        internal static bool Reached(bool close, bool adjust, string flag, string closing)
        {
            string want = close ? "1" : "0";
            return flag == want && (adjust || closing == want);
        }

        static GlFxReply Post(WorkContext ctx, string path, string body)
        {
            string token = ctx.Session.Token;
            int seconds = GlOpsSvc.Budget(GlFxConfig.Seconds, ctx.Item.DeadlineUtcTicks, DateTime.UtcNow.Ticks);
            GlFxReply reply = GlFxHttp.Post(GlFxConfig.Base + path, token, body, seconds);
            reply.Body = GlFxHttp.Scrub(reply.Body, token);
            reply.Error = GlFxHttp.Scrub(reply.Error, token);
            CoRows.Note(ctx.Item, "PeriodGl " + path + " HTTP " + reply.Status.ToString(CultureInfo.InvariantCulture)
                + (reply.TimedOut ? " timeout" : ""));
            return reply;
        }

        // 检查的定性（null = 拿到了结果）：检查不改结账标志，所以失败都是确定的「未结账」，不报结果未知。
        // 没送出、token 失效、404、其他 HTTP 错误、超时或断开 502；U8 的业务错误 409 u8_rejected。
        internal static BridgeException CheckVerdict(GlFxReply reply)
        {
            const string Undone = "未结账";
            if (!reply.Sent)
            {
                return Unreachable(reply, Undone);
            }
            BridgeException bad = Refusal("U8 拒绝月末结账检查", CheckPath, reply, Undone);
            if (bad != null || reply.Status == 200)
            {
                return bad;
            }
            return new BridgeException(502, "u8_service_error", "U8 应用服务没有按时回应月末结账检查（" + reply.Error + "），" + Undone);
        }

        // 结账 / 取消结账的定性（null = 成功），同总账凭证状态操作（GlOpsSvc.Verdict）：没送出 502；U8 明确拒绝或没有执行
        // （业务错误 409 u8_rejected，token 失效、404 502）即使回读到目标状态（别人做的）也不算成功；其他 HTTP 错误按回读：
        // 仍是原状态 502，回读失败或已是目标状态 504；
        // 其余（HTTP 200 或超时、断开）：回读失败 504，回读到目标状态成功，否则 504 outcome_unknown。纯函数，--selftest 用。
        internal static BridgeException SettleVerdict(string at, bool close, GlFxReply reply, bool readOk, bool reached)
        {
            string name = close ? "结账" : "取消结账";
            if (!reply.Sent)
            {
                return Unreachable(reply, "未" + name);
            }
            BridgeException refused = SettleRefusal(at, name, reply, readOk, reached);
            if (refused != null)
            {
                return refused;
            }
            if (!readOk)
            {
                return Unknown(at, name, "回读结账标志失败");
            }
            if (reached)
            {
                return null;
            }
            return Unknown(at, name, reply.Status == 0 ? "U8 应用服务没有按时回应（" + reply.Error + "），结账标志还不是目标状态"
                : "U8 应用服务回应成功，但回读的结账标志不是目标状态");
        }

        // 结账调用的拒绝或服务错误；其他 HTTP 错误在回读失败或已是目标状态时改报 504（不能说明没执行）。
        static BridgeException SettleRefusal(string at, string name, GlFxReply reply, bool readOk, bool reached)
        {
            BridgeException refused = Refusal(at + "U8 拒绝" + name, SettlePath, reply, "未" + name);
            if (refused != null && Generic(reply) && (!readOk || reached))
            {
                return Unknown(at, name, "U8 应用服务返回 HTTP " + reply.Status.ToString(CultureInfo.InvariantCulture));
            }
            return refused;
        }

        // U8 明确的拒绝（409，消息以 what 开头）或服务错误（502）；HTTP 200 不带拒绝、或没有回应（0）返回 null。
        static BridgeException Refusal(string what, string path, GlFxReply reply, string undone)
        {
            string rejected = Rejected(reply);
            if (rejected != null)
            {
                return new BridgeException(409, "u8_rejected", what + "：" + rejected);
            }
            return ServiceError(path, reply, undone);
        }

        // U8 拒绝的原话：正文 WebApiException:<消息>，或 balance 控制器 500 的 {"message": 消息}。都不是返回 null。纯函数。
        internal static string Rejected(GlFxReply reply)
        {
            string text = GlFxHttp.WebApiError(reply.Body);
            if (text != null)
            {
                return Clip(text);
            }
            if (reply.Status != 500 || IsTokenText(reply.Body))
            {
                return null;
            }
            Dictionary<string, object> map = PeriodGlCheck.ParseObject(reply.Body);
            object raw;
            if (map == null || !map.TryGetValue("message", out raw))
            {
                return null;
            }
            string message = (raw as string ?? "").Trim();
            if (message.Length == 0)
            {
                return null;
            }
            return Clip(GlFxHttp.WebApiError(message) ?? GlPostTx.FirstLine(message));
        }

        static BridgeException Unreachable(GlFxReply reply, string undone)
        {
            return new BridgeException(502, "u8_service_error", "无法连接本机 U8 应用服务（" + GlFxConfig.Base + "）：" + reply.Error
                + "；请确认 U8FAGHttpPool 服务已启动，" + undone);
        }

        // 404 以外、不带 U8 拒绝原话和登录失效的非 200：不能说明 U8 没执行，结账按回读定性（仍是原状态 502，否则 504）。
        static bool Generic(GlFxReply reply)
        {
            return reply.Status != 0 && reply.Status != 200 && reply.Status != 404 && Rejected(reply) == null && !IsTokenText(reply.Body);
        }

        static bool IsTokenText(string body)
        {
            return (body ?? "").IndexOf("token失效", StringComparison.Ordinal) >= 0;
        }

        // 明确没做成的服务错误；200 和没有响应（0）返回 null，由调用方定性。
        static BridgeException ServiceError(string path, GlFxReply reply, string undone)
        {
            string body = reply.Body ?? "";
            if (IsTokenText(body))
            {
                return new BridgeException(502, "u8_service_error", "U8 应用服务的登录已失效（"
                    + Clip(GlPostTx.FirstLine(body.Trim('"'))) + "），" + undone);
            }
            if (reply.Status == 404)
            {
                return new BridgeException(502, "u8_service_error", "U8 应用服务没有 " + path
                    + "（HTTP 404）：请确认本机 U8FAGHttpPool 服务已启动、u8AppServiceUrl 正确，" + undone);
            }
            if (reply.Status != 0 && reply.Status != 200)
            {
                return new BridgeException(502, "u8_service_error", "U8 应用服务返回 HTTP "
                    + reply.Status.ToString(CultureInfo.InvariantCulture) + "：" + Clip(GlPostTx.FirstLine(body)) + "，" + undone);
            }
            return null;
        }

        static BridgeException Unknown(string at, string name, string what)
        {
            return new BridgeException(504, "outcome_unknown", at + "已请 U8 应用服务" + name + "，但" + what
                + "；请先用 reports/close_status 核对，不要直接重试");
        }

        static string Clip(string text)
        {
            string t = text ?? "";
            return t.Length > 200 ? t.Substring(0, 200) : t;
        }
    }
}
