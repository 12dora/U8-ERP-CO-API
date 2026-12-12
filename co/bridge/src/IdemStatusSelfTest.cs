using System;
using System.Collections.Generic;
using System.Threading;

namespace U8Co
{
    // --selftest 的 idempotency/status 部分（由 IdemMarkSelfTest.Run 调用，接着用它的假台账和行）：
    // 判定表（台账行 × 文件记录 × 在跑）、只有台账和文件都没有时才封存、在跑登记与封存互斥、入队失败不算在跑、
    // 配置、建表 SQL 的排序规则、清理（分批、失败推迟）、请求校验（route 必填）。
    internal static class IdemStatusSelfTest
    {
        static readonly object Conn = IdemMarkSelfTest.Conn;
        const string Route = "/u8co/v1/vouchers/create";

        public static void Run(IdemFakeLedger fake)
        {
            CheckTable(fake);
            CheckFile(fake);
            CheckFenceExclusion();
            CheckTrack();
            CheckConfig();
            CheckSql();
            CheckPrune(fake);
            CheckParse();
        }

        static IdemStatusAsk Ask(string key)
        {
            IdemStatusAsk ask = new IdemStatusAsk();
            ask.Key = key;
            ask.Caller = IdemMarkSelfTest.CallerA;
            ask.Route = Route;
            return ask;
        }

        // 假的本进程状态：文件记录、是否在跑，登记 / 撤销核对的次数。
        sealed class FakeProbe
        {
            public IdemRecord Record;
            public bool SlotRunning;
            public bool Tracked;
            public bool FileDown;
            public int Entered;
            public int Left;

            public IdemStatusProbe Probe()
            {
                IdemStatusProbe probe = new IdemStatusProbe();
                probe.File = delegate
                {
                    if (FileDown)
                    {
                        throw new BridgeException(503, "store_unavailable", "x");
                    }
                    IdemFileView view = new IdemFileView();
                    view.Record = Record;
                    view.Running = SlotRunning;
                    return view;
                };
                probe.Enter = delegate
                {
                    if (Tracked)
                    {
                        return false;
                    }
                    Entered++;
                    return true;
                };
                probe.Leave = delegate { Left++; };
                return probe;
            }
        }

        static Dictionary<string, object> Decide(IdemFakeLedger fake, string key, FakeProbe probe)
        {
            return IdemStatus.Decide(fake, Conn, "801", Ask(key), probe.Probe());
        }

        static IdemRecord Rec(string state, int status, string response)
        {
            IdemRecord rec = new IdemRecord();
            rec.State = state;
            rec.Status = status;
            rec.Response = response;
            rec.BodySha = new string('a', 64);
            rec.Route = Route;
            rec.CreatedTicks = new DateTime(2026, 12, 8, 8, 0, 0, DateTimeKind.Utc).Ticks;
            return rec;
        }

        static string Str(Dictionary<string, object> body, string key)
        {
            object value;
            return body != null && body.TryGetValue(key, out value) ? value as string : null;
        }

        // 不拆箱：值不是 bool 或缺失都算 false（自检断言不因缺字段抛 NullReferenceException）。
        static bool Flag(Dictionary<string, object> body, string key)
        {
            object value;
            return body != null && body.TryGetValue(key, out value) && value is bool && (bool)value;
        }

        // 台账行（IdemMarkSelfTest 留下的 c-1 executed、s-1 nonatomic、n-3 claimed）× 在跑。
        static void CheckTable(IdemFakeLedger fake)
        {
            FakeProbe idle = new FakeProbe();
            FakeProbe busy = new FakeProbe();
            busy.Tracked = true;
            FakeProbe slot = new FakeProbe();
            slot.SlotRunning = true;
            Expect("in flight tracked", Str(Decide(fake, "c-1", busy), "state") == "in_flight");
            ExpectAll("in flight slot", Str(Decide(fake, "c-1", slot), "state") == "in_flight", slot.Entered == 1, slot.Left == 1);
            Dictionary<string, object> done = Decide(fake, "c-1", idle);
            ExpectAll("executed", Str(done, "state") == "executed", Flag(done, "atomic"), Str(done, "doc_id") == "1000123",
                Flag(done, "doc_exists"), Str(done, "source") == "ledger");
            ExpectAll("enter leave paired", idle.Entered == 1, idle.Left == 1);
            Dictionary<string, object> loose = Decide(fake, "s-1", idle);
            ExpectAll("nonatomic executed", Str(loose, "state") == "executed", !Flag(loose, "atomic"));
            Expect("claimed indeterminate", Str(Decide(fake, "n-3", idle), "reason") == "nonatomic");
            Dictionary<string, object> fresh = Decide(fake, "new-1", idle);
            ExpectAll("not executed fences", Str(fresh, "state") == "not_executed", Flag(fresh, "fenced"),
                fake.StateOf("new-1") == IdemMark.Fenced);
            Expect("still not executed", Str(Decide(fake, "new-1", idle), "state") == "not_executed");
            IdemMarkSelfTest.Expect409("write after fence", delegate { IdemMark.Start(Conn, IdemMarkSelfTest.Item("new-1", "sale_order", "create")); });
            IdemMark.End();
            // 别的调用方同一个键：看不到、也不会封存这一行。
            IdemStatusAsk other = Ask("c-1");
            other.Caller = "tool:client-b";
            ExpectAll("other caller", Str(IdemStatus.Decide(fake, Conn, "801", other, idle.Probe()), "state") == "not_executed",
                fake.StateOf("c-1") == IdemMark.Executed);
            fake.Down = true;
            int left = idle.Left;
            ExpectAll("ledger down", Str(Decide(fake, "x-1", idle), "reason") == "ledger_unavailable", idle.Left == left + 1);
            fake.Down = false;
            IdemLedger.Use(fake, "");
            Expect("ledger off", Str(Decide(fake, "x-1", idle), "reason") == "ledger_unavailable");
            IdemLedger.Use(fake, IdemLedger.DefaultName);
            Expect("off no fence", fake.StateOf("x-1") == null);
        }

        // 台账没有行时先看文件记录（台账上线前的键、台账写失败的键）：有记录就不封存。
        static void CheckFile(IdemFakeLedger fake)
        {
            FakeProbe ok = new FakeProbe();
            ok.Record = Rec(IdemStore.Ok, 200, "{\"ok\":true,\"type\":\"sale_order\",\"id\":1000200,\"code\":\"0000000200\"}");
            Dictionary<string, object> body = Decide(fake, "file-ok", ok);
            ExpectAll("file ok executed", Str(body, "state") == "executed", Str(body, "source") == "file", !Flag(body, "atomic"),
                Str(body, "doc_id") == "1000200", Str(body, "doc_code") == "0000000200", body.ContainsKey("response"),
                Str(body, "created_at") == "2026-12-08T08:00:00Z");
            Expect("file ok no fence", fake.StateOf("file-ok") == null);
            FakeProbe unknown = new FakeProbe();
            unknown.Record = Rec(IdemStore.Unknown, 504, "{\"ok\":false}");
            ExpectAll("file unknown", Str(Decide(fake, "file-unk", unknown), "reason") == "outcome_unknown", fake.StateOf("file-unk") == null);
            FakeProbe orphan = new FakeProbe();
            orphan.Record = Rec(IdemStore.InFlight, 0, "");
            ExpectAll("file orphaned", Str(Decide(fake, "file-orph", orphan), "reason") == "orphaned", fake.StateOf("file-orph") == null);
            FakeProbe failed = new FakeProbe();
            failed.Record = Rec(IdemStore.Failed, 409, "{\"ok\":false}");
            Expect("old failed fences", Str(Decide(fake, "file-fail", failed), "state") == "not_executed");
            FakeProbe down = new FakeProbe();
            down.FileDown = true;
            ExpectAll("file store down", Str(Decide(fake, "file-down", down), "reason") == "store_unavailable", fake.StateOf("file-down") == null);
            // claimed 而文件记录成功：执行了（台账升级没写上）。fenced 而文件记录成功：封存被打破，不答 not_executed。
            Expect("claimed file ok", Str(Decide(fake, "n-3", ok), "state") == "executed");
            Expect("fence broken", Str(Decide(fake, "new-1", ok), "reason") == "fence_broken");
            CheckFenceBroken(fake, unknown, orphan, failed);
            // 认不出的记录（ok 却不是 2xx、未知状态）：拿不准，不封存。
            FakeProbe bad = new FakeProbe();
            bad.Record = Rec(IdemStore.Ok, 504, "");
            ExpectAll("malformed ok", Str(Decide(fake, "file-bad", bad), "reason") == "outcome_unknown", fake.StateOf("file-bad") == null);
            bad.Record = Rec("zzz", 200, "");
            ExpectAll("unknown state", Str(Decide(fake, "file-zzz", bad), "reason") == "outcome_unknown", fake.StateOf("file-zzz") == null);
            // 台账 executed、文件还在：带上当时的响应。
            Dictionary<string, object> both = Decide(fake, "c-1", ok);
            ExpectAll("ledger with stored", Str(both, "source") == "ledger", both.ContainsKey("status"), both.ContainsKey("response"));
        }

        // 已封存的键又出现可作证据的文件记录（结果未知、中断遗留）：封存被打破或拿不准，答 indeterminate fence_broken；
        // 旧版本的 failed 不算证据，仍是 not_executed。
        static void CheckFenceBroken(IdemFakeLedger fake, FakeProbe unknown, FakeProbe orphan, FakeProbe failed)
        {
            Expect("fenced unknown", Str(Decide(fake, "new-1", unknown), "reason") == "fence_broken");
            Expect("fenced orphan", Str(Decide(fake, "new-1", orphan), "reason") == "fence_broken");
            Expect("fenced failed", Str(Decide(fake, "new-1", failed), "state") == "not_executed");
        }

        // 在跑登记与封存互斥：核对期间同键的写请求在 Track 里等，核对结束才登记；在跑时不能登记核对。
        static void CheckFenceExclusion()
        {
            IdemMark.ResetTrack();
            string caller = IdemMarkSelfTest.CallerA;
            Expect("enter idle", IdemMark.EnterFence(caller, "801", "ex-1") && IdemMark.FencingNow(caller, "801", "ex-1"));
            WorkItem item = IdemMarkSelfTest.Item("ex-1", "sale_order", "create");
            item.Phase = WorkItem.Running;
            bool tracked = false;
            long far = DateTime.UtcNow.Ticks + TimeSpan.TicksPerMinute;
            Thread writer = new Thread(delegate() { IdemMark.Track(item, far); tracked = true; });
            writer.IsBackground = true;
            writer.Start();
            Expect("writer waits", !writer.Join(200) && !tracked && !IdemMark.Running(caller, "801", "ex-1"));
            IdemMark.LeaveFence(caller, "801", "ex-1");
            Expect("writer tracked", writer.Join(5000) && tracked && IdemMark.Running(caller, "801", "ex-1"));
            Expect("enter busy", !IdemMark.EnterFence(caller, "801", "ex-1") && !IdemMark.FencingNow(caller, "801", "ex-1"));
            item.Phase = WorkItem.Finished;
            Expect("enter after finish", IdemMark.EnterFence(caller, "801", "ex-1"));
            IdemMark.LeaveFence(caller, "801", "ex-1");
            Expect("other key free", IdemMark.EnterFence(caller, "801", "ex-2"));
            IdemMark.LeaveFence(caller, "801", "ex-2");
            // 核对一直不结束：写请求只等到自己的截止时刻，之后 503 busy_timeout（不执行），也不登记为在跑。
            Expect("enter slow", IdemMark.EnterFence(caller, "801", "ex-3"));
            WorkItem late = IdemMarkSelfTest.Item("ex-3", "sale_order", "create");
            late.Phase = WorkItem.Running;
            IdemMarkSelfTest.ExpectCode("fence wait bounded", 503, "busy_timeout",
                delegate { IdemMark.Track(late, DateTime.UtcNow.Ticks + 50 * TimeSpan.TicksPerMillisecond); });
            IdemMark.LeaveFence(caller, "801", "ex-3");
            Expect("timed out not tracked", !IdemMark.Running(caller, "801", "ex-3"));
            IdemMark.ResetTrack();
        }

        // 排队（截止前）和执行中算在跑；结束、放弃（含入队失败，IdemFlow.Lead 标 Abandoned）、过了截止的不算。
        static void CheckTrack()
        {
            IdemMark.ResetTrack();
            long now = DateTime.UtcNow.Ticks;
            WorkItem item = IdemMarkSelfTest.Item("t-1", "sale_order", "create");
            item.DeadlineUtcTicks = now + TimeSpan.TicksPerMinute;
            Expect("queued live", IdemMark.Live(item, now));
            item.DeadlineUtcTicks = now - 1;
            Expect("queued late", !IdemMark.Live(item, now));
            item.Phase = WorkItem.Abandoned;
            item.DeadlineUtcTicks = 0;
            Expect("abandoned not live", !IdemMark.Live(item, now));
            item.Phase = WorkItem.Running;
            Expect("running live", IdemMark.Live(item, now));
            IdemMark.Track(item, DateTime.UtcNow.Ticks + TimeSpan.TicksPerMinute);
            Expect("tracked", IdemMark.Running(IdemMarkSelfTest.CallerA, "801", "t-1") && !IdemMark.Running("tool:client-b", "801", "t-1"));
            item.Phase = WorkItem.Finished;
            Expect("finished", !IdemMark.Running(IdemMarkSelfTest.CallerA, "801", "t-1"));
            IdemMark.ResetTrack();
        }

        static void CheckConfig()
        {
            Dictionary<string, object> map = new Dictionary<string, object>();
            map[IdemLedger.NameKey] = "Bad;Name";
            ExpectConfigError("bad name", map);
            map[IdemLedger.NameKey] = "U8CoLedger";
            map[IdemLedger.KeepKey] = 30;
            ExpectConfigError("keep too short", map);
            map[IdemLedger.KeepKey] = 365;
            map[IdemLedger.NameKey] = "Ledger_2";
            IdemLedger.Load(map);
            Expect("loaded", IdemLedger.Enabled && IdemLedger.QualifiedTable == "[Ledger_2].dbo.co_idem_mark" && IdemLedger.KeepDays == 365);
            map[IdemLedger.NameKey] = "";
            IdemLedger.Load(map);
            Expect("off", !IdemLedger.Enabled);
            IdemLedger.Load(new Dictionary<string, object>());
            Expect("default", IdemLedger.Name == IdemLedger.DefaultName && IdemLedger.KeepDays == 180);
        }

        // 建表 SQL：主键三列二进制排序规则；索引按表的 object_id 查；清理分批、跳过被锁的行。
        static void CheckSql()
        {
            Expect("sql names", IdemLedgerSql.Sql("{D}|{T}") == "U8CoLedger|[U8CoLedger].dbo.co_idem_mark");
            string all = IdemLedgerSql.DdlForSelfTest();
            Expect("collation", all.Contains("caller nvarchar(200) COLLATE Latin1_General_BIN2")
                && all.Contains("acc nvarchar(16) COLLATE Latin1_General_BIN2")
                && all.Contains("idem_key nvarchar(128) COLLATE Latin1_General_BIN2"));
            Expect("index scoped", all.Contains("object_id = OBJECT_ID(N'{T}') AND name = N'ix_co_idem_mark_created'"));
            Expect("prune batched", all.Contains("DELETE TOP (" + IdemLedgerSql.PruneBatch + ")") && all.Contains("READPAST"));
        }

        // 清理与建表分开：建表一次；清理到期才做，删满一批一分钟后再清，失败推迟一小时、不抛出。
        static void CheckPrune(IdemFakeLedger fake)
        {
            IdemLedger.Use(fake, IdemLedger.DefaultName);
            long now = new DateTime(2026, 12, 8, 0, 0, 0, DateTimeKind.Utc).Ticks;
            int prunes = fake.Prunes;
            fake.PruneRows = IdemLedgerSql.PruneBatch;
            IdemLedger.Prune(Conn, now);
            Expect("prune full batch", fake.Prunes == prunes + 1 && IdemLedger.PruneDue == now + TimeSpan.TicksPerMinute);
            IdemLedger.Prune(Conn, now + 1);
            Expect("prune not due", fake.Prunes == prunes + 1);
            fake.PruneRows = 3;
            IdemLedger.Prune(Conn, now + TimeSpan.TicksPerMinute);
            Expect("prune done for a day", IdemLedger.PruneDue == now + TimeSpan.TicksPerMinute + TimeSpan.TicksPerDay);
            fake.PruneRows = -1;
            long later = now + 2 * TimeSpan.TicksPerDay;
            IdemLedger.Prune(Conn, later);
            Expect("prune failure backs off", IdemLedger.PruneDue == later + TimeSpan.TicksPerHour);
            fake.PruneRows = 0;
        }

        static void CheckParse()
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body[IdemReq.KeyField] = "order-1";
            ExpectField("route required", "route", body);
            body["route"] = Route;
            IdemStatusAsk ask = IdemStatus.Parse(body);
            Expect("parse direct", ask.Key == "order-1" && ask.Caller == IdemReq.DirectCaller && ask.Route == Route);
            body[IdemReq.CallerField] = IdemMarkSelfTest.CallerA;
            ask = IdemStatus.Parse(body);
            Expect("parse full", ask.Caller == IdemMarkSelfTest.CallerA && ask.Route == Route);
            body["route"] = "/u8co/v1/vouchers/load";
            ExpectField("read route", "route", body);
            body["route"] = Route;
            body[IdemReq.KeyField] = "has space";
            ExpectField("bad key", IdemReq.KeyField, body);
            body.Remove(IdemReq.KeyField);
            ExpectField("no key", IdemReq.KeyField, body);
        }

        static void ExpectField(string name, string field, Dictionary<string, object> body)
        {
            try
            {
                IdemStatus.Parse(body);
            }
            catch (BridgeException ex)
            {
                Expect(name, ex.Status == 400 && ex.Field == field);
                return;
            }
            throw new InvalidOperationException("idem status " + name);
        }

        static void ExpectConfigError(string name, Dictionary<string, object> map)
        {
            try
            {
                IdemLedger.Load(map);
            }
            catch (InvalidOperationException)
            {
                return;
            }
            throw new InvalidOperationException("idem status " + name);
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("idem status " + name);
            }
        }

        static void ExpectAll(string name, params bool[] checks)
        {
            for (int i = 0; i < checks.Length; i++)
            {
                Expect(name + " #" + i.ToString(System.Globalization.CultureInfo.InvariantCulture), checks[i]);
            }
        }
    }
}
