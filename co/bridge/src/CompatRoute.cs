using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace U8Co
{
    // compat/status：签名同其他路由，不登录 U8、不带账套（全服务器），在 HTTP 线程上直接返回 CompatState 的快照。
    // 请求体为空、{} 或 {"detail": true}；detail 另给 inventory（没有结果的范围为 null）。响应按 UTF-8 字节不超过 8 MiB：
    // 超了先去掉账套库的清单，仍超再去掉全部清单，并带 inventory_truncated: true；去掉清单后仍超（必有字段本身过大）回
    // 500 internal，不发超限的响应体。compat/check 的响应同样核对。
    // compat/check：普通的读路由（acc、year、操作员口令；只读账套也能调，不经写闸门、不带幂等键），只许该账套的账套主管。
    // 现在就跑服务器侧探测和本次登录的账套库探测（ctx.Conn），总预算 60 秒（不超过 HTTP 等待的截止时刻减 3 秒）；
    // 每条语句的命令超时 = min(45 秒, 剩余)，剩余不到 2 秒不再开始；超时或 ADO 命令超时回 503 busy_timeout，
    // 发布（服务器侧各节、签名结果、账套库）在 CompatState 的锁里核对截止时刻：过了就什么都不发布，回 503 busy_timeout。
    // 同一个库正有日常探测在跑（CompatClaims）时在预算内等它结束再探测；等不到回 503 busy_timeout。
    internal static class CompatRoute
    {
        internal const string StatusPath = "/u8co/v1/compat/status";
        internal const string CheckPath = "/u8co/v1/compat/check";
        internal const string Action = "compat_check";
        internal const string RuleKey = "compat:check";
        internal const string Sub = "AS";
        internal static readonly string[] Spec = new string[] { CheckPath };
        const int BudgetMs = 60000;
        const int ReplyMs = 3000;
        // 等日常探测让出这个库：每次等 250 毫秒；剩余不足一次探测的余量（5 秒）就不再等。
        const int WaitStepMs = 250;
        const int MinProbeMs = 5000;

        internal static void ServeStatus(BridgeConfig cfg, HttpListenerContext ctx, AuditDraft draft, byte[] body)
        {
            bool detail = ParseStatus(body);
            Json.WriteRaw(ctx.Response, 200, Serialize(CompatState.StatusBody(detail)));
            draft.Responded = true;
            AuditLog.Write(cfg, draft, "ok", "", null);
        }

        // 请求体只能为空、{} 或只带布尔 detail。
        internal static bool ParseStatus(byte[] body)
        {
            if (body == null || body.Length == 0)
            {
                return false;
            }
            Dictionary<string, object> map = Json.Parse(body);
            bool detail = false;
            foreach (KeyValuePair<string, object> pair in map)
            {
                if (pair.Key != "detail")
                {
                    throw new BridgeException(400, "bad_request", "含未知字段");
                }
                if (!(pair.Value is bool))
                {
                    throw BridgeException.BadField("detail", "detail 必须是 true 或 false");
                }
                detail = (bool)pair.Value;
            }
            return detail;
        }

        internal static string Serialize(Dictionary<string, object> body)
        {
            return Serialize(body, Json.ResponseLimit);
        }

        // 按 UTF-8 字节量限：超了先去掉账套库的清单，仍超再去掉全部清单，带 inventory_truncated；仍超抛 TooLarge。
        internal static string Serialize(Dictionary<string, object> body, int limitBytes)
        {
            string text = TrySerialize(body, limitBytes);
            object raw;
            Dictionary<string, object> inventory = body.TryGetValue("inventory", out raw)
                ? raw as Dictionary<string, object> : null;
            if (text != null)
            {
                return text;
            }
            if (inventory == null)
            {
                throw TooLarge();
            }
            body["inventory_truncated"] = true;
            List<string> keys = new List<string>(inventory.Keys);
            for (int i = 0; i < keys.Count; i++)
            {
                if (keys[i].StartsWith("db:", StringComparison.Ordinal))
                {
                    inventory.Remove(keys[i]);
                }
            }
            text = TrySerialize(body, limitBytes);
            if (text != null)
            {
                return text;
            }
            inventory.Clear();
            text = TrySerialize(body, limitBytes);
            if (text == null)
            {
                throw TooLarge();
            }
            return text;
        }

        static BridgeException TooLarge()
        {
            return new BridgeException(500, "internal", "兼容性自检结果超过响应上限");
        }

        // 超过 limitBytes（UTF-8）返回 null。
        static string TrySerialize(Dictionary<string, object> body, int limitBytes)
        {
            JavaScriptSerializer ser = new JavaScriptSerializer();
            ser.MaxJsonLength = limitBytes;
            try
            {
                string text = ser.Serialize(body);
                return Encoding.UTF8.GetByteCount(text) <= limitBytes ? text : null;
            }
            catch (InvalidOperationException)
            {
                return null;
            }
        }

        public static ApiResult Check(WorkContext ctx)
        {
            if (ctx == null || ctx.Item == null)
            {
                throw new BridgeException(500, "internal", "缺少请求上下文");
            }
            if (!PermCheck.Of(ctx).Supervisor)
            {
                throw new BridgeException(403, "no_permission", "只有账套主管能做兼容性自检");
            }
            Stopwatch watch = Stopwatch.StartNew();
            DateTime deadline = Deadline(ctx.Item, DateTime.UtcNow);
            int budget = (int)Math.Max(0, (deadline - DateTime.UtcNow).TotalMilliseconds);
            CompatRound round = CompatServer.Round(ctx.Config.CompatPatchVendors, budget);
            if (round == null)
            {
                throw Busy();
            }
            if (!CompatState.RecordServer(round, deadline) || round.TimedOut)
            {
                throw Busy();
            }
            if (!ProbeDb(ctx, watch, deadline))
            {
                throw Busy();
            }
            Dictionary<string, object> body = CompatState.StatusBody(false);
            Serialize(body);
            CoRows.Note(ctx.Item, "compat=" + body["summary"]);
            return ApiResult.Ok(body);
        }

        // 预算 60 秒，且不晚于 HTTP 线程等这个任务的截止时刻（WorkItem.DeadlineUtcTicks，留 3 秒回结果），
        // 这样超时总是 503 busy_timeout，而不是 HTTP 线程先放弃的 504。
        internal static DateTime Deadline(WorkItem item, DateTime nowUtc)
        {
            DateTime deadline = nowUtc.AddMilliseconds(BudgetMs);
            if (item != null && item.DeadlineUtcTicks > 0)
            {
                DateTime http = new DateTime(item.DeadlineUtcTicks, DateTimeKind.Utc).AddMilliseconds(-ReplyMs);
                if (http < deadline)
                {
                    deadline = http;
                }
            }
            return deadline;
        }

        // 探测并发布本次登录的账套库；过了截止时刻返回 false。取不到库名时不探测、不发布（原因不外传）。
        static bool ProbeDb(WorkContext ctx, Stopwatch watch, DateTime deadline)
        {
            int year;
            int.TryParse(ctx.Item.Year, NumberStyles.Integer, CultureInfo.InvariantCulture, out year);
            try
            {
                object conn = ctx.Conn;
                string db = CompatDbProbe.DbName(conn, deadline);
                if (db == null)
                {
                    return DateTime.UtcNow <= deadline;
                }
                return Claimed(db, deadline, delegate(bool system)
                {
                    List<CompatScope> scopes = CompatDbProbe.Scopes(conn, db, ctx.Item.Acc, year, system, deadline);
                    return CompatState.RecordDb(scopes, watch.ElapsedMilliseconds, deadline);
                });
            }
            catch (CompatTimeoutException)
            {
                throw Busy();
            }
        }

        // 认领这个库（与日常探测共用），到结果发布后才释放；UFSystem 正被日常探测占着时这次不探测它（system 为 false）。
        static bool Claimed(string db, DateTime deadline, Predicate<bool> run)
        {
            CompatClaims claims = CompatWorker.Claims;
            DateTime today = DateTime.Now.Date;
            if (!WaitClaim(claims, db, today, deadline))
            {
                throw new BridgeException(503, "busy_timeout", "这个账套库的兼容性自检正在进行，可以稍后重试");
            }
            bool system = claims.TryNow(CompatDbProbe.UfSystem, today);
            try
            {
                return run(system);
            }
            finally
            {
                claims.Release(db);
                if (system)
                {
                    claims.Release(CompatDbProbe.UfSystem);
                }
            }
        }

        // 同一个库正有日常探测在跑时（通常是本次登录刚触发的），在预算内等它结束再认领，不直接回 503。
        static bool WaitClaim(CompatClaims claims, string db, DateTime today, DateTime deadline)
        {
            while (!claims.TryNow(db, today))
            {
                if (DateTime.UtcNow.AddMilliseconds(WaitStepMs + MinProbeMs) >= deadline)
                {
                    return false;
                }
                Thread.Sleep(WaitStepMs);
            }
            return true;
        }

        static BridgeException Busy()
        {
            return new BridgeException(503, "busy_timeout", "兼容性自检超时，可以稍后重试");
        }
    }
}
