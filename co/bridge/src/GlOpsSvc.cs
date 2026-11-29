using System;
using System.Collections.Generic;
using System.Globalization;
using System.Web.Script.Serialization;

namespace U8Co
{
    // config.json 的 glStateViaService（缺省 true）：总账凭证的作废、取消作废、审核、取消审核、出纳签字、取消签字、删除
    // 经本机 U8 应用服务执行；false 时退回桥自己的 SQL（GlOps），供运维回退，改后重启桥生效，不需要重新部署。
    internal static class GlStateConfig
    {
        internal const string Key = "glStateViaService";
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

    // 总账凭证状态操作经本机 U8 应用服务（U8FAGHttpPool，U8 新界面总账的 Web API，同 U8 客户端）：
    // 事务内加锁读状态、过桥的全部闸门（GlOps.Check）、从表头行读 iYPeriod / isignseq → 回滚放锁（服务自己加 Gl_mvcontrol 锁、自己提交）
    // →（删除再读一次表头，StillDeletable）→ POST voucher/<动作>（头 userToken = 本请求 GL 登录对象的 userToken）
    // → 新连接回读表头定性（Verdict：U8 明确拒绝一律不算成功，其余以回读到的状态为准）。
    // 桥内并发：锁键另含 "period:gl"、"gl:post"、"gl:compact:<年度>-<期间>"（DocLocks.GlKeys），与结账、记账、整理互斥。
    // 预演不到这里：GlOps.Run 预演时一律走 SQL 路径，提交钩子回滚（rollback，与迁移前一致）。
    internal static class GlOpsSvc
    {
        // 空值按 -1 参与 MIN / MAX：有一行为空即各行不一致（或不是正数），IdText 拒绝。
        internal const string IdSql = "SELECT CONVERT(varchar(12), MIN(ISNULL(iYPeriod,-1))) y1, CONVERT(varchar(12), MAX(ISNULL(iYPeriod,-1))) y2,"
            + " CONVERT(varchar(12), MIN(ISNULL(isignseq,-1))) s1, CONVERT(varchar(12), MAX(ISNULL(isignseq,-1))) s2 FROM GL_accvouch"
            + GlState.KeyWhere;

        public static ApiResult Run(WorkContext ctx, GlKey key, string op)
        {
            if (ctx.Session == null)
            {
                throw new BridgeException(500, "internal", "总账凭证" + NameOf(op) + "需要登录对象");
            }
            object conn = ctx.Conn;
            string user = GlState.Operator(ctx);
            string date = GlState.LoginDate(ctx);
            string id = Prepare(ctx, conn, key, op, user, date);
            if (op == "delete")
            {
                StillDeletable(GlState.Read(conn, key, false));
            }
            string token = ctx.Session.Token;
            GlFxHttp.CheckToken(token);
            CoRows.Note(ctx.Item, "GlOps " + PathOf(op) + " " + id);
            int seconds = Budget(GlFxConfig.Seconds, ctx.Item.DeadlineUtcTicks, DateTime.UtcNow.Ticks);
            GlFxReply reply = GlFxHttp.Post(GlFxConfig.Base + PathOf(op), token, BodyOf(op, id), seconds);
            reply.Body = GlFxHttp.Scrub(reply.Body, token);
            reply.Error = GlFxHttp.Scrub(reply.Error, token);
            return Settle(ctx, key, op, user, reply);
        }

        // 事务内的闸门与 id。无论成败都不提交（这里没有写入），返回前回滚放锁。
        static string Prepare(WorkContext ctx, object conn, GlKey key, string op, string user, string date)
        {
            bool open = false;
            try
            {
                CoTrans.Begin(conn);
                open = true;
                ctx.Item.TranBefore = CoTrans.Count(conn);
                GlOps.Check(ctx, conn, key, op, user, date);
                string id = IdOf(conn, key);
                ctx.Item.TranAfter = CoTrans.Count(conn);
                CoTrans.Rollback(conn);
                open = false;
                return id;
            }
            catch (Exception)
            {
                CoRows.CatchTran(conn, ctx.Item, open);
                throw;
            }
        }

        // 删除的第二道检查：放锁之后、调用服务之前在同一连接上（不开事务）再读一次表头。U8 的 DeleteVoucher 不查作废，
        // 这期间凭证若被 U8 客户端取消作废或记账，不能交给服务删除。缩小但不消除这个窗口（见 docs/limitations.md）。
        internal static void StillDeletable(GlHead head)
        {
            if (head == null || head.Mixed || head.Flag != 1 || head.Posted)
            {
                throw GlState.Refuse("凭证在检查之后已被改动（不存在、已取消作废或已记账），未删除；请用 gl/vouchers/load 核对后再操作");
            }
        }

        // U8 的凭证 id：表头行上的 iYPeriod、isignseq 和凭证号（各行必须一致）。
        static string IdOf(object conn, GlKey key)
        {
            Dictionary<string, object> row = Rows.One(conn, IdSql, GlSql.KeyArgs(key));
            string id = row == null ? null
                : IdText(GlSql.Col(row, "y1"), GlSql.Col(row, "y2"), GlSql.Col(row, "s1"), GlSql.Col(row, "s2"), key.No);
            if (id == null)
            {
                throw GlState.Refuse("凭证的会计期间（iYPeriod）或类别序号（isignseq）缺失或各行不一致，请在 U8 客户端处理");
            }
            return id;
        }

        // "<iYPeriod>-<isignseq>-<ino_id>"，如 202611-1-5。iYPeriod 须是 yyyyMM、isignseq 须为正、各行相同，否则 null。
        internal static string IdText(string y1, string y2, string s1, string s2, int no)
        {
            int ypd;
            int seq;
            if (y1 != y2 || s1 != s2 || !Whole(y1, out ypd) || !Whole(s1, out seq) || no <= 0)
            {
                return null;
            }
            if (!PeriodOk(ypd) || seq <= 0)
            {
                return null;
            }
            return ypd.ToString(CultureInfo.InvariantCulture) + "-" + seq.ToString(CultureInfo.InvariantCulture) + "-"
                + no.ToString(CultureInfo.InvariantCulture);
        }

        static bool PeriodOk(int ypd)
        {
            int month = ypd % 100;
            return ypd >= 190001 && ypd <= 999912 && month >= 1 && month <= 12;
        }

        static bool Whole(string text, out int value)
        {
            return int.TryParse((text ?? "").Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out value);
        }

        internal static string PathOf(string op)
        {
            switch (op)
            {
                case "void":
                    return "voucher/CancelVoucher";
                case "unvoid":
                    return "voucher/RestoreVoucher";
                case "verify":
                    return "voucher/VoucherAudit";
                case "unverify":
                    return "voucher/CancelVoucherAudit";
                case "sign":
                    return "voucher/CashierSign";
                case "unsign":
                    return "voucher/CancelCashierSign";
                default:
                    return "voucher/DeleteVoucher";
            }
        }

        internal static string NameOf(string op)
        {
            switch (op)
            {
                case "void":
                    return "作废";
                case "unvoid":
                    return "取消作废";
                case "verify":
                    return "审核";
                case "unverify":
                    return "取消审核";
                case "sign":
                    return "出纳签字";
                case "unsign":
                    return "取消出纳签字";
                default:
                    return "删除";
            }
        }

        // 请求正文：删除是 id 数组；审核 {id, batch:false}（单张审核，U8 跑完整的凭证校验）；其余 {id}。
        internal static string BodyOf(string op, string id)
        {
            JavaScriptSerializer json = new JavaScriptSerializer();
            if (op == "delete")
            {
                return json.Serialize(new string[] { id });
            }
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["id"] = id;
            if (op == "verify")
            {
                body["batch"] = false;
            }
            return json.Serialize(body);
        }

        // 调用 U8 应用服务的超时：配置值，但不超过本请求 HTTP 等待剩下的时间减去回读预留（10 秒），至少 5 秒（同 GlFxSave.Budget）。
        internal static int Budget(int configured, long deadlineTicks, long nowTicks)
        {
            if (deadlineTicks <= 0)
            {
                return configured;
            }
            long left = (deadlineTicks - nowTicks) / TimeSpan.TicksPerSecond - 10;
            return (int)Math.Max(5L, Math.Min(configured, left));
        }

        static ApiResult Settle(WorkContext ctx, GlKey key, string op, string user, GlFxReply reply)
        {
            if (!reply.Sent)
            {
                throw Verdict(key, op, reply, false, false);
            }
            CoRows.Note(ctx.Item, "GlOps HTTP " + reply.Status.ToString(CultureInfo.InvariantCulture) + (reply.TimedOut ? " timeout" : ""));
            GlHead head = null;
            bool readOk = false;
            object fresh = null;
            try
            {
                fresh = ctx.OpenFresh();
                head = GlState.Read(fresh, key, false);
                readOk = true;
            }
            catch (Exception ex)
            {
                CoRows.Note(ctx.Item, "GlOpsReadback " + GlPostTx.FirstLine(ex.Message));
            }
            finally
            {
                AdoXml.Close(fresh);
            }
            BridgeException bad = Verdict(key, op, reply, readOk, readOk && GlOps.Reached(op, head, user));
            if (bad != null)
            {
                throw bad;
            }
            return GlOps.Done(key, op, head);
        }

        // 定性（null = 成功）：没送出 502；U8 明确拒绝或没有执行（WebApiException、审核 code 不是 200）409 u8_rejected，
        // token 失效、404 502——即使回读到目标状态（别人做的）也不算成功；其他 HTTP 错误不能说明没执行：回读到原状态 502，
        // 回读失败或已是目标状态 504；HTTP 200 或超时、断开：回读失败 504，回读到目标状态成功，否则 504 outcome_unknown。
        internal static BridgeException Verdict(GlKey key, string op, GlFxReply reply, bool readOk, bool reached)
        {
            if (!reply.Sent)
            {
                return new BridgeException(502, "u8_service_error", "无法连接本机 U8 应用服务（" + GlFxConfig.Base + "）：" + reply.Error
                    + "；请确认 U8FAGHttpPool 服务已启动，未" + NameOf(op));
            }
            BridgeException refused = Refusal(op, reply);
            if (refused != null)
            {
                return refused;
            }
            if (Other(reply))
            {
                return readOk && !reached ? HttpError(op, reply) : Unknown(key, op, "U8 应用服务返回 HTTP " + StatusText(reply));
            }
            if (!readOk)
            {
                return Unknown(key, op, "回读凭证状态失败");
            }
            if (reached)
            {
                return null;
            }
            return Unknown(key, op, reply.Status == 0 ? "U8 应用服务没有按时回应（" + reply.Error + "），凭证还不是目标状态"
                : "U8 应用服务回应成功，但回读的凭证不是目标状态");
        }

        // U8 明确的拒绝（409）或服务错误（502）；HTTP 200 不带拒绝、或没有回应（0）返回 null。
        internal static BridgeException Refusal(string op, GlFxReply reply)
        {
            string rejected = Rejected(op, reply.Body);
            if (rejected != null)
            {
                return new BridgeException(409, "u8_rejected", "U8 拒绝" + NameOf(op) + "凭证：" + rejected);
            }
            return ServiceError(op, reply);
        }

        static BridgeException ServiceError(string op, GlFxReply reply)
        {
            string body = reply.Body ?? "";
            if (body.IndexOf("token失效", StringComparison.Ordinal) >= 0)
            {
                return new BridgeException(502, "u8_service_error", "U8 应用服务的登录已失效（" + Clip(GlPostTx.FirstLine(body.Trim('"')))
                    + "），未" + NameOf(op));
            }
            if (reply.Status == 404)
            {
                return new BridgeException(502, "u8_service_error", "U8 应用服务没有 " + PathOf(op)
                    + "（HTTP 404）：请确认本机 U8FAGHttpPool 服务已启动、u8AppServiceUrl 正确，未" + NameOf(op));
            }
            return null;
        }

        // 404 以外的非 200：不能说明 U8 没执行，按回读定性（Verdict）。
        static bool Other(GlFxReply reply)
        {
            return reply.Status != 0 && reply.Status != 200;
        }

        static string StatusText(GlFxReply reply)
        {
            return reply.Status.ToString(CultureInfo.InvariantCulture) + "：" + Clip(GlPostTx.FirstLine(reply.Body ?? ""));
        }

        static BridgeException HttpError(string op, GlFxReply reply)
        {
            return new BridgeException(502, "u8_service_error", "U8 应用服务返回 HTTP " + StatusText(reply) + "，未" + NameOf(op));
        }

        // U8 拒绝的原话：正文 WebApiException:<消息>；审核另看回应的 code（200 才是审核了），不是 200 取 message。都不是返回 null。
        internal static string Rejected(string op, string body)
        {
            string text = GlFxHttp.WebApiError(body);
            if (text != null || op != "verify")
            {
                return text;
            }
            return AuditRefusal(body);
        }

        // VoucherAudit 的回应 {code, id, message}：code 为 200 或读不出来返回 null。
        internal static string AuditRefusal(string body)
        {
            Dictionary<string, object> map = Parse(body);
            object code = Field(map, "code");
            if (code == null)
            {
                return null;
            }
            string c = Convert.ToString(code, CultureInfo.InvariantCulture).Trim();
            if (c == "200")
            {
                return null;
            }
            string msg = (Field(map, "message") as string ?? "").Trim();
            return msg.Length > 0 ? Clip(GlPostTx.FirstLine(msg)) : "VoucherAudit 返回 code " + c;
        }

        static Dictionary<string, object> Parse(string body)
        {
            string text = (body ?? "").Trim();
            if (!text.StartsWith("{", StringComparison.Ordinal))
            {
                return null;
            }
            try
            {
                return new JavaScriptSerializer().DeserializeObject(text) as Dictionary<string, object>;
            }
            catch (ArgumentException)
            {
                return null;
            }
            catch (InvalidOperationException)
            {
                return null;
            }
        }

        static object Field(Dictionary<string, object> map, string name)
        {
            if (map == null)
            {
                return null;
            }
            foreach (KeyValuePair<string, object> kv in map)
            {
                if (string.Equals(kv.Key, name, StringComparison.OrdinalIgnoreCase))
                {
                    return kv.Value;
                }
            }
            return null;
        }

        static string Clip(string text)
        {
            string t = text ?? "";
            return t.Length > 200 ? t.Substring(0, 200) : t;
        }

        static BridgeException Unknown(GlKey key, string op, string what)
        {
            return new BridgeException(504, "outcome_unknown", "已请 U8 应用服务" + NameOf(op) + "凭证 " + key.Text() + "，但" + what
                + "；请先用 gl/vouchers/load 核对凭证状态，不要直接重试");
        }
    }
}
