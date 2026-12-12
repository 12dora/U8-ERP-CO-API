using System;
using System.Collections.Generic;
using System.Globalization;
using System.Web.Script.Serialization;

namespace U8Co
{
    // idempotency/status 用到的文件记录（IdemStore，按 caller + 账套 + 路由 + 键）。台账之前就在（台账上线前的键、台账写失败的键），
    // 文件里有就不能当作没有执行：成功（ok）→ executed；结果未知、中断遗留（in_flight 而本进程没在跑）→ indeterminate。
    // 过期但还没被清掉的记录照样算数（仍是当时的证据）。旧版本的 failed（执行前的拒绝）不算。
    internal static class IdemStatusFile
    {
        // 台账没有行时：文件记录能说明情况就答，返回 null 表示文件里也没有（可以封存）。
        public static Dictionary<string, object> WithoutRow(IIdemLedger store, object conn, IdemRecord rec)
        {
            if (rec == null)
            {
                return null;
            }
            if (Succeeded(rec))
            {
                return FromFile(store, conn, rec);
            }
            if (rec.State == IdemStore.Unknown)
            {
                return IdemStatus.Indeterminate("outcome_unknown");
            }
            if (rec.State == IdemStore.InFlight)
            {
                return IdemStatus.Indeterminate("orphaned");
            }
            // 只有旧版本的 failed（执行前的拒绝）算没有；状态坏了、ok 却没有 2xx 状态码等不认识的记录一律拿不准。
            return Absent(rec) ? null : IdemStatus.Indeterminate("outcome_unknown");
        }

        // 文件里没有可作证据的记录：没有记录，或旧版本的 failed。
        public static bool Absent(IdemRecord rec)
        {
            return rec == null || rec.State == IdemStore.Failed;
        }

        public static bool Succeeded(IdemRecord rec)
        {
            return rec != null && rec.State == IdemStore.Ok && rec.Status >= 200 && rec.Status < 300;
        }

        // 只凭文件记录的 executed（不是原子证明，也不封存）：单据字段取当时响应里的 type / id / code。
        public static Dictionary<string, object> FromFile(IIdemLedger store, object conn, IdemRecord rec)
        {
            Dictionary<string, object> body = IdemStatus.State("executed");
            body["source"] = "file";
            body["atomic"] = false;
            Dictionary<string, object> stored = ParseJson(rec.Response);
            string kind = Text(stored, "type");
            string id = Text(stored, "id");
            body["doc_kind"] = kind;
            body["doc_id"] = id;
            body["doc_code"] = Text(stored, "code");
            body["body_sha"] = rec.BodySha;
            body["route"] = rec.Route;
            body["created_at"] = rec.CreatedTicks > 0 ? When(rec.CreatedTicks) : null;
            body["doc_exists"] = IdemStatus.Exists(store, conn, kind, id);
            AddStored(body, rec);
            return body;
        }

        // 文件记录还在且是成功时，带上当时的成功响应（同 idempotency/get，但不按操作员过滤：caller 已限定）。
        public static void AddStored(Dictionary<string, object> body, IdemRecord rec)
        {
            if (!Succeeded(rec))
            {
                return;
            }
            Dictionary<string, object> stored = ParseJson(rec.Response);
            if (stored != null)
            {
                body["status"] = rec.Status;
                body["response"] = stored;
            }
        }

        static string When(long ticks)
        {
            return new DateTime(ticks, DateTimeKind.Utc).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        }

        static Dictionary<string, object> ParseJson(string text)
        {
            if (text == null || text.Length == 0)
            {
                return null;
            }
            try
            {
                JavaScriptSerializer ser = new JavaScriptSerializer();
                ser.MaxJsonLength = Json.ResponseLimit;
                return ser.DeserializeObject(text) as Dictionary<string, object>;
            }
            catch (Exception)
            {
                return null;
            }
        }

        static string Text(Dictionary<string, object> body, string key)
        {
            object value;
            if (body == null || !body.TryGetValue(key, out value) || value == null || value is bool)
            {
                return null;
            }
            string text = Convert.ToString(value, CultureInfo.InvariantCulture).Trim();
            return text.Length == 0 ? null : text;
        }
    }

    // 请求连接按需打开：台账关闭或本进程在跑时不为查询开连接。
    internal sealed class LazyConn
    {
        readonly WorkContext _ctx;

        public LazyConn(WorkContext ctx)
        {
            _ctx = ctx;
        }

        public static object Of(object conn)
        {
            LazyConn lazy = conn as LazyConn;
            return lazy == null ? conn : lazy._ctx.Conn;
        }
    }
}
