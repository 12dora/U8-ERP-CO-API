using System;
using System.Collections.Generic;

namespace U8Co
{
    // idempotency/status 的请求：幂等键、调用方（缺省 direct，经 API 时是 API 按已验签令牌填的 caller）、原请求的桥路由（必填）。
    internal sealed class IdemStatusAsk
    {
        public string Key;
        public string Caller;
        // 原请求的路由：定位文件记录（IdemFlow 的存储键含路由）。台账没有行时据文件记录判断，不能省。
        public string Route;
    }

    // status 判定要用的本进程状态。生产用 IdemFlow / IdemMark（LiveProbe），自检换成假的。
    internal sealed class IdemStatusProbe
    {
        // 文件记录（IdemFlow.Peek）。
        public Func<IdemFileView> File;
        // 与同键写请求互斥地登记「正在核对」（IdemMark.EnterFence）：本进程同键在跑返回 false。
        public Func<bool> Enter;
        public Action Leave;
    }

    internal sealed class IdemFileView
    {
        // 本进程有同键的槽位（IdemFlow 正在跑或等结果）。
        public bool Running;
        public IdemRecord Record;
    }

    // idempotency/status：键 K 在这个账套上执行过没有（按 caller 区分，不按操作员）。读路由：照常登录核对，只用 ctx.Conn。
    // 原则：只有能证明没有提交、以后也不会提交时才答 not_executed；拿不准一律 indeterminate（不封存）。判定顺序：
    // 本进程同键在跑 → in_flight；台账 executed / nonatomic → executed；fenced → not_executed；claimed → 文件记录是成功的按
    // executed，否则 indeterminate；台账没有行 → 看文件记录（成功 → executed；结果未知、中断遗留 → indeterminate，都不封存）；
    // 台账、文件都没有 → 先写 fenced（自己一条语句，撞上同时写入的行按那一行答），再答 not_executed。
    // 「没有在跑」与写 fenced 在 EnterFence / LeaveFence 之间，同键写请求在这期间不会开始（IdemMark.Track 等它）。
    // 封存之后带这个键的写请求一律 409 key_fenced、不执行，所以 not_executed 不会再变。台账不可用：indeterminate。
    internal static class IdemStatus
    {
        internal const string Path = "/u8co/v1/idempotency/status";
        internal const string Action = "idempotency_status";
        internal const string Sub = "AS";

        // 登录前和处理函数里各调一次，纯校验。
        public static IdemStatusAsk Parse(Dictionary<string, object> body)
        {
            IdemStatusAsk ask = new IdemStatusAsk();
            object key = Field(body, IdemReq.KeyField);
            if (key == null)
            {
                throw BridgeException.BadField(IdemReq.KeyField, "缺少 " + IdemReq.KeyField);
            }
            ask.Key = Checked(IdemReq.KeyField, delegate { return IdemReq.CheckKey(key); });
            bool hasCaller = body != null && body.ContainsKey(IdemReq.CallerField);
            ask.Caller = hasCaller
                ? Checked(IdemReq.CallerField, delegate { return IdemReq.CheckCaller(body[IdemReq.CallerField]); })
                : IdemReq.DirectCaller;
            string route = Field(body, "route") as string;
            if (route == null || !IdemReq.Supports(route))
            {
                throw BridgeException.BadField("route", "route 必填，是原写请求的桥路径，如 /u8co/v1/vouchers/create");
            }
            ask.Route = route;
            return ask;
        }

        static string Checked(string field, Func<string> check)
        {
            try
            {
                return check();
            }
            catch (BridgeException ex)
            {
                throw BridgeException.BadField(field, ex.Message);
            }
        }

        // 登录前（Requests）：校验字段，登录子系统 AS。处理了返回 true。
        internal static bool Apply(Dictionary<string, object> body, WorkItem item, string path)
        {
            if (path != Path)
            {
                return false;
            }
            Parse(body);
            item.SubId = Sub;
            return true;
        }

        public static ApiResult Run(WorkContext ctx)
        {
            if (ctx == null || ctx.Item == null || ctx.Item.Body == null)
            {
                throw new BridgeException(500, "internal", "查询请求缺少请求体");
            }
            IdemStatusAsk ask = Parse(ctx.Item.Body);
            string acc = ctx.Item.Acc ?? "";
            CoRows.Note(ctx.Item, "幂等键 " + ask.Key);
            Dictionary<string, object> body = Decide(IdemLedger.Store, new LazyConn(ctx), acc, ask, LiveProbe(acc, ask));
            return ApiResult.Ok(body);
        }

        static IdemStatusProbe LiveProbe(string acc, IdemStatusAsk ask)
        {
            IdemStatusProbe probe = new IdemStatusProbe();
            probe.File = delegate
            {
                IdemAsk idem = new IdemAsk();
                idem.Key = ask.Key;
                idem.Caller = ask.Caller;
                IdemFileView view = new IdemFileView();
                view.Record = IdemFlow.Peek(idem.StoreId(acc, ask.Route), out view.Running);
                return view;
            };
            probe.Enter = delegate { return IdemMark.EnterFence(ask.Caller, acc, ask.Key); };
            probe.Leave = delegate { IdemMark.LeaveFence(ask.Caller, acc, ask.Key); };
            return probe;
        }

        // 判定表（自检直接调用，conn 可以是任意对象）。
        internal static Dictionary<string, object> Decide(IIdemLedger store, object conn, string acc, IdemStatusAsk ask,
            IdemStatusProbe probe)
        {
            if (!IdemLedger.Enabled)
            {
                return Indeterminate("ledger_unavailable");
            }
            if (!probe.Enter())
            {
                return State("in_flight");
            }
            try
            {
                return Within(store, conn, acc, ask, probe);
            }
            finally
            {
                probe.Leave();
            }
        }

        // 登记核对之后再读文件记录：在这之前开始的同键写请求，槽位还在（Running）或记录已落盘，不会漏看。
        static Dictionary<string, object> Within(IIdemLedger store, object conn, string acc, IdemStatusAsk ask, IdemStatusProbe probe)
        {
            IdemFileView file;
            try
            {
                file = probe.File();
            }
            catch (Exception)
            {
                return Indeterminate("store_unavailable");
            }
            if (file.Running)
            {
                return State("in_flight");
            }
            try
            {
                return Judge(store, LazyConn.Of(conn), acc, ask, file.Record);
            }
            catch (Exception ex)
            {
                NoteUnavailable(acc, ask, ex);
                return Indeterminate("ledger_unavailable");
            }
        }

        // 在 EnterFence 之内：同键写请求不会开始。
        static Dictionary<string, object> Judge(IIdemLedger store, object conn, string acc, IdemStatusAsk ask, IdemRecord rec)
        {
            IdemLedger.Ensure(conn);
            IdemMarkRow row = store.Find(conn, ask.Caller, acc, ask.Key);
            if (row == null)
            {
                Dictionary<string, object> byFile = IdemStatusFile.WithoutRow(store, conn, rec);
                if (byFile != null)
                {
                    return byFile;
                }
                row = Fence(store, conn, acc, ask);
            }
            return Describe(store, conn, row, rec);
        }

        // 没有行：写 fenced。封存成功返回封存行；同时有请求抢先写入时返回那一行。
        static IdemMarkRow Fence(IIdemLedger store, object conn, string acc, IdemStatusAsk ask)
        {
            IdemMarkRow fence = new IdemMarkRow();
            fence.Caller = ask.Caller;
            fence.Acc = acc;
            fence.Key = ask.Key;
            fence.State = IdemMark.Fenced;
            fence.Route = ask.Route;
            string got = store.Put(conn, fence);
            if (got == IdemMark.Fenced)
            {
                return fence;
            }
            IdemMarkRow now = store.Find(conn, ask.Caller, acc, ask.Key);
            if (now == null)
            {
                throw new InvalidOperationException("幂等台账封存后未能读取记录");
            }
            return now;
        }

        static Dictionary<string, object> Describe(IIdemLedger store, object conn, IdemMarkRow row, IdemRecord rec)
        {
            if (row.State == IdemMark.Executed || row.State == IdemMark.NonAtomic)
            {
                Dictionary<string, object> body = Executed(store, conn, row);
                IdemStatusFile.AddStored(body, rec);
                return body;
            }
            bool fileOk = IdemStatusFile.Succeeded(rec);
            if (row.State == IdemMark.Fenced)
            {
                // 封存时（互斥之内）文件里没有记录；之后带这个键的写请求在执行前 409、记录随之删掉。
                // 封存之后又出现任何可作证据的记录（成功、结果未知、中断遗留……）：封存被打破或拿不准，不答 not_executed。
                return IdemStatusFile.Absent(rec) ? NotExecuted() : Indeterminate("fence_broken");
            }
            // claimed：开始执行过、结果没有落定（本进程已不在跑）。文件记录是成功的就是执行了。
            return fileOk ? IdemStatusFile.FromFile(store, conn, rec) : Indeterminate("nonatomic");
        }

        // 审计：台账不可用的原因类型（连不上、权限、表结构 IdemLedgerSchemaException 等）。
        static void NoteUnavailable(string acc, IdemStatusAsk ask, Exception ex)
        {
            Dictionary<string, object> fields = new Dictionary<string, object>();
            fields["acc"] = acc;
            fields["route"] = ask.Route;
            fields["key"] = ask.Key;
            fields["error"] = ex.GetType().Name;
            AuditEvent.Write("idem_status_ledger_unavailable", fields);
        }

        static Dictionary<string, object> NotExecuted()
        {
            Dictionary<string, object> body = State("not_executed");
            body["fenced"] = true;
            return body;
        }

        static Dictionary<string, object> Executed(IIdemLedger store, object conn, IdemMarkRow row)
        {
            Dictionary<string, object> body = State("executed");
            body["source"] = "ledger";
            body["atomic"] = row.State == IdemMark.Executed;
            body["doc_kind"] = row.DocKind;
            body["doc_id"] = row.DocId;
            body["doc_code"] = row.DocCode;
            body["body_sha"] = row.BodySha;
            body["route"] = row.Route;
            body["created_at"] = row.CreatedUtc == null ? null : row.CreatedUtc + "Z";
            body["doc_exists"] = Exists(store, conn, row.DocKind, row.DocId);
            return body;
        }

        // 只是轻量存在性检查：失败或种类不认识时为 null，不影响 executed 的判定。
        internal static object Exists(IIdemLedger store, object conn, string kind, string id)
        {
            if (kind == null || id == null)
            {
                return null;
            }
            try
            {
                bool? found = store.DocExists(conn, kind, id);
                return found.HasValue ? (object)found.Value : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        internal static Dictionary<string, object> State(string state)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["ok"] = true;
            body["state"] = state;
            return body;
        }

        internal static Dictionary<string, object> Indeterminate(string reason)
        {
            Dictionary<string, object> body = State("indeterminate");
            body["reason"] = reason;
            return body;
        }

        static object Field(Dictionary<string, object> body, string key)
        {
            object value;
            if (body == null || !body.TryGetValue(key, out value))
            {
                return null;
            }
            return value;
        }
    }
}
