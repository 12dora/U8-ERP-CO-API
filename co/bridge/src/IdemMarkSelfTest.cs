using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的幂等台账部分：路由分类、环境状态的设置与清除、提交钩子、封存、自行提交、多段事务、收尾。
    // idempotency/status 的判定表、在跑登记与封存互斥、配置与清理在 IdemStatusSelfTest。用内存假台账（IdemFakeLedger），不连库。
    // 开头先清掉本线程的环境状态和在跑登记（同一进程里别的自检可能留下），键都按本次运行唯一，结果不依赖执行顺序和时刻。
    internal static class IdemMarkSelfTest
    {
        internal static readonly object Conn = new object();
        internal const string CallerA = "tool:client-a";

        public static void Run()
        {
            IdemFakeLedger fake = new IdemFakeLedger();
            IdemMark.End();
            IdemMark.ResetTrack();
            IdemLedger.Use(fake, IdemLedger.DefaultName);
            try
            {
                CheckRoutes();
                CheckAmbient(fake);
                CheckCommit(fake);
                CheckLazyTran(fake);
                CheckFenced(fake);
                CheckSelfCommit(fake);
                CheckMarkLost(fake);
                CheckSelfCommitRoute(fake);
                CheckPostCommitRefusal(fake);
                CheckMultiCommit(fake);
                CheckTouched(fake);
                CheckDown(fake);
                IdemStatusSelfTest.Run(fake);
            }
            finally
            {
                IdemMark.End();
                IdemMark.ResetTrack();
                IdemLedger.Reset();
            }
        }

        internal static WorkItem Item(string key, string type, string action)
        {
            WorkItem item = new WorkItem();
            item.Path = "/u8co/v1/vouchers/" + action;
            item.Type = Kinds.Find(type);
            item.Action = action;
            item.Acc = "801";
            item.Operator = "op001";
            item.Idem = new IdemAsk();
            item.Idem.Key = key;
            item.Idem.Caller = CallerA;
            item.Idem.BodySha = new string('a', 64);
            return item;
        }

        static WorkItem PathItem(string key, string path)
        {
            WorkItem item = Item(key, "sale_order", "x");
            item.Path = path;
            item.Type = null;
            return item;
        }

        // rollback 的组合按原子写；validate（自行提交）、表里没有的组合、真写经 U8 应用服务的按自提交；旧版审核路由、自动核销是原子的。
        static void CheckRoutes()
        {
            Expect("atomic so create", IdemMark.AtomicRoute(Item("k", "sale_order", "create")));
            Expect("bom self commit", !IdemMark.AtomicRoute(Item("k", "bom", "create")));
            Expect("unknown route self commit", !IdemMark.AtomicRoute(PathItem("k", "/u8co/v1/vouchers/nope")));
            Expect("legacy atomic", IdemMark.AtomicRoute(PathItem("k", "/u8co/v1/sale-orders/verify")));
            Expect("tax fix in tran", IdemMark.AtomicRoute(Item("k", "sale_invoice", "tax_fix")));
            Expect("auto writeoff in tran", IdemMark.AtomicRoute(PathItem("k", Requests.WriteoffAutoPath)));
            WorkItem cus = PathItem("k", Requests.ArcRoot + ArcCusFields.Op);
            Expect("customer op in tran", IdemMark.AtomicRoute(cus));
            cus.Path = Requests.ArcRoot + "create";
            Expect("archive create eai", !IdemMark.AtomicRoute(cus));
            // 预演表里是 rollback，真写经 U8 应用服务（缺省 glStateViaService=true）或分段提交：按自提交（先占 claimed）。
            Expect("period close service", !IdemMark.AtomicRoute(PathItem("k", PeriodCloseReq.Path)));
            WorkItem gl = PathItem("k", Requests.GlRoot + "verify");
            Expect("gl verify follows config", IdemMark.AtomicRoute(gl) == !GlStateConfig.ViaService);
            Expect("gl service commits", IdemMark.ServiceCommits(Requests.GlRoot + "void") == GlStateConfig.ViaService);
            Expect("gl unpost in tran", !IdemMark.ServiceCommits(Requests.GlRoot + "unpost"));
            BridgeException rb = CommitReadback.Mismatch("x");
            Expect("readback 504", rb.Status == 504 && rb.Code == "outcome_unknown");
        }

        // 没有键、预演、台账关闭都不生效；Start 设环境状态，End 清掉。
        static void CheckAmbient(IdemFakeLedger fake)
        {
            WorkItem plain = Item("k", "sale_order", "create");
            plain.Idem = null;
            Expect("no key", !IdemMark.Applies(plain));
            WorkItem dry = Item("k", "sale_order", "create");
            dry.DryRun = true;
            Expect("dry run", !IdemMark.Applies(dry));
            Expect("keyed", IdemMark.Applies(Item("k", "sale_order", "create")));
            IdemLedger.Use(fake, "");
            Expect("ledger off", !IdemMark.Applies(Item("k", "sale_order", "create")));
            IdemLedger.Use(fake, IdemLedger.DefaultName);
            IdemMark.End();
            IdemMark.AtCommit(Conn);
            Expect("no ambient no row", fake.Rows.Count == 0);
            int ensures = fake.Ensures;
            IdemMark.Start(Conn, Item("amb-1", "sale_order", "create"));
            Expect("ambient set", IdemMark.Current != null && IdemMark.Current.Atomic && fake.Ensures == ensures + 1);
            Expect("atomic no claim", fake.StateOf("amb-1") == null);
            IdemMark.Start(Conn, Item("amb-2", "sale_order", "create"));
            Expect("schema once", fake.Ensures == ensures + 1);
            IdemMark.End();
            Expect("ambient cleared", IdemMark.Current == null);
        }

        // 事务开着：executed 随提交写入，带上处理函数登记的单据；第二次提交不再写。
        static void CheckCommit(IdemFakeLedger fake)
        {
            fake.Tran = 1;
            IdemMarkState s = IdemMark.Start(Conn, Item("c-1", "sale_order", "create"));
            IdemMark.Result("sale_order", 1000123, " 0000000123 ");
            IdemMark.AtCommit(Conn);
            IdemMarkRow row = fake.Find(Conn, CallerA, "801", "c-1");
            Expect("executed row", row != null);
            ExpectAll("executed in tran", row.State == IdemMark.Executed, s.Wrote, s.Commits == 1);
            ExpectAll("doc fields", row.DocKind == "sale_order", row.DocId == "1000123", row.DocCode == "0000000123");
            IdemMark.After(Conn, s, 200, null, null);
            Expect("still executed", fake.StateOf("c-1") == IdemMark.Executed);
            IdemMark.End();
            // 成功但没经过提交钩子：补 nonatomic，并用响应补单据字段。
            s = IdemMark.Start(Conn, Item("c-2", "sale_order", "update"));
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["ok"] = true;
            body["type"] = "sale_order";
            body["code"] = "0000000124";
            IdemMark.After(Conn, s, 200, null, body);
            row = fake.Find(Conn, CallerA, "801", "c-2");
            Expect("success row", row != null);
            ExpectAll("success nonatomic", row.State == IdemMark.NonAtomic, row.DocCode == "0000000124");
            IdemMark.End();
            // 生单：请求的 id 是来源单据，不当成新单。
            WorkItem gen = Item("g-1", "dispatch", "generate");
            gen.HasId = true;
            gen.Id = 5;
            s = IdemMark.Start(Conn, gen);
            ExpectAll("generate no source id", s.DocId == null, s.DocKind == "dispatch", s.Atomic);
            IdemMark.End();
            // 提交前的拒绝：原子路由不留行。
            s = IdemMark.Start(Conn, Item("c-3", "sale_order", "create"));
            IdemMark.After(Conn, s, 409, "u8_rejected", null);
            Expect("refused no row", fake.StateOf("c-3") == null);
            IdemMark.End();
            // 键区分大小写（台账主键是二进制排序规则）：Abc 已执行不影响 abc。
            s = IdemMark.Start(Conn, Item("Case-1", "sale_order", "create"));
            IdemMark.AtCommit(Conn);
            IdemMark.End();
            s = IdemMark.Start(Conn, Item("case-1", "sale_order", "create"));
            IdemMark.AtCommit(Conn);
            ExpectAll("case sensitive keys", s.Wrote, fake.StateOf("case-1") == IdemMark.Executed, fake.StateOf("Case-1") == IdemMark.Executed);
            IdemMark.End();
        }

        // ADO 延迟开事务：提交前第一次读到 @@TRANCOUNT=0、再读是 1，照样在事务里写 executed。
        static void CheckLazyTran(IdemFakeLedger fake)
        {
            fake.Tran = 1;
            fake.TranReads.Enqueue(0);
            IdemMarkState s = IdemMark.Start(Conn, Item("lz-1", "sale_order", "create"));
            IdemMark.AtCommit(Conn);
            Expect("lazy tran executed", fake.StateOf("lz-1") == IdemMark.Executed && s.Wrote);
            IdemMark.End();
            fake.TranReads.Clear();
        }

        // 封存的键：执行前 409；执行中被封存（提交时撞上）回滚并 409，CatchTran 不再记 claimed。
        static void CheckFenced(IdemFakeLedger fake)
        {
            fake.Tran = 1;
            fake.Put(Conn, FenceRow("f-1"));
            Expect409("fenced before run", delegate { IdemMark.Start(Conn, Item("f-1", "sale_order", "create")); });
            Expect409("fenced self commit route", delegate { IdemMark.Start(Conn, Item("f-1", "bom", "create")); });
            IdemMarkState s = IdemMark.Start(Conn, Item("f-2", "sale_order", "create"));
            fake.Put(Conn, FenceRow("f-2"));
            int before = fake.Rollbacks;
            Expect409("fenced at commit", delegate { IdemMark.AtCommit(Conn); });
            Expect("rolled back", fake.Rollbacks == before + 1 && s.Aborted && !s.Wrote);
            IdemMark.LostTran(Conn);
            Expect("fence kept", fake.StateOf("f-2") == IdemMark.Fenced);
            IdemMark.End();
            fake.Tran = 1;
        }

        internal static IdemMarkRow FenceRow(string key)
        {
            IdemMarkRow fence = new IdemMarkRow();
            fence.Caller = CallerA;
            fence.Acc = "801";
            fence.Key = key;
            fence.State = IdemMark.Fenced;
            return fence;
        }

        // 提交时 @@TRANCOUNT 已是 0、或 SalePins / AfterCheck 判定 U8 自行提交：nonatomic。事务不见了（CatchTran）：claimed，且不再放掉。
        static void CheckSelfCommit(IdemFakeLedger fake)
        {
            fake.Tran = 0;
            IdemMarkState s = IdemMark.Start(Conn, Item("s-1", "sale_order", "create"));
            IdemMark.AtCommit(Conn);
            Expect("trancount 0 nonatomic", fake.StateOf("s-1") == IdemMark.NonAtomic && s.Wrote);
            IdemMark.End();
            s = IdemMark.Start(Conn, Item("s-2", "sale_order", "create"));
            IdemMark.SelfCommitted(Conn);
            IdemMark.LostTran(Conn);
            IdemMark.After(Conn, s, 504, "outcome_unknown", null);
            Expect("self committed", fake.StateOf("s-2") == IdemMark.NonAtomic);
            IdemMark.End();
            s = IdemMark.Start(Conn, Item("s-3", "sale_order", "create"));
            IdemMark.LostTran(Conn);
            Expect("lost tran claimed", fake.StateOf("s-3") == IdemMark.ClaimedState && s.Claimed && s.Lost);
            IdemMark.After(Conn, s, 504, "outcome_unknown", null);
            Expect("unknown keeps claim", fake.StateOf("s-3") == IdemMark.ClaimedState);
            IdemMark.End();
            // 事务被 U8 结束之后，哪怕最后是不占键的错误码，也不能证明没有提交：claimed 留着。
            s = IdemMark.Start(Conn, Item("s-4", "sale_order", "create"));
            IdemMark.LostTran(Conn);
            IdemMark.After(Conn, s, 503, "busy", null);
            Expect("lost tran keeps claim", fake.StateOf("s-4") == IdemMark.ClaimedState);
            IdemMark.End();
            fake.Tran = 1;
        }

        // U8 已自行提交、台账却写不上：不能答成功，504 outcome_unknown。
        static void CheckMarkLost(IdemFakeLedger fake)
        {
            fake.Tran = 0;
            IdemMarkState s = IdemMark.Start(Conn, Item("ml-1", "sale_order", "create"));
            fake.PutDown = true;
            ExpectCode("mark lost", 504, "outcome_unknown", delegate { IdemMark.AtCommit(Conn); });
            fake.PutDown = false;
            Expect("mark lost no claim", s.Aborted && fake.StateOf("ml-1") == null);
            IdemMark.LostTran(Conn);
            Expect("mark lost skips lost tran", fake.StateOf("ml-1") == null);
            IdemMark.End();
            // 已封存又自行提交了（封存被打破）：同样 504，封存行不动。
            s = IdemMark.Start(Conn, Item("ml-2", "sale_order", "create"));
            fake.Put(Conn, FenceRow("ml-2"));
            ExpectCode("fence broken", 504, "outcome_unknown", delegate { IdemMark.AtCommit(Conn); });
            Expect("fence broken kept", fake.StateOf("ml-2") == IdemMark.Fenced);
            IdemMark.End();
            fake.Tran = 1;
        }

        // 自行提交的路由：执行前占 claimed；成功升级为 nonatomic；确定没执行放掉；结果不明留着。
        static void CheckSelfCommitRoute(IdemFakeLedger fake)
        {
            fake.Tran = 1;
            IdemMarkState s = IdemMark.Start(Conn, Item("n-1", "bom", "create"));
            Expect("claimed before run", s.Claimed && fake.StateOf("n-1") == IdemMark.ClaimedState);
            IdemMark.AtCommit(Conn);
            Expect("no executed for self commit route", fake.StateOf("n-1") == IdemMark.ClaimedState);
            IdemMark.After(Conn, s, 200, null, null);
            Expect("success nonatomic", fake.StateOf("n-1") == IdemMark.NonAtomic);
            IdemMark.End();
            s = IdemMark.Start(Conn, Item("n-2", "bom", "create"));
            IdemMark.After(Conn, s, 400, "bad_request", null);
            Expect("refused drops claim", fake.StateOf("n-2") == null);
            IdemMark.End();
            s = IdemMark.Start(Conn, Item("n-3", "bom", "create"));
            IdemMark.After(Conn, s, 504, "outcome_unknown", null);
            Expect("unknown keeps claim", fake.StateOf("n-3") == IdemMark.ClaimedState);
            IdemMark.End();
            // 以前留下的 claimed 不归本请求：确定没执行时也不放掉。
            s = IdemMark.Start(Conn, Item("n-3", "bom", "create"));
            Expect("old claim not owned", !s.Claimed && s.HadRow);
            IdemMark.After(Conn, s, 400, "bad_request", null);
            Expect("old claim kept", fake.StateOf("n-3") == IdemMark.ClaimedState);
            IdemMark.End();
            // 总账凭证审核（经 U8 应用服务）、月末结账同样先占 claimed。
            s = IdemMark.Start(Conn, PathItem("n-4", PeriodCloseReq.Path));
            Expect("period close claims", s.Claimed && !s.Atomic && fake.StateOf("n-4") == IdemMark.ClaimedState);
            IdemMark.After(Conn, s, 504, "outcome_unknown", null);
            Expect("period close unknown kept", fake.StateOf("n-4") == IdemMark.ClaimedState);
            IdemMark.End();
        }

        // 经 CoTrans 提交过之后的 4xx 不是「提交之前的拒绝」：claimed 不放掉。
        static void CheckPostCommitRefusal(IdemFakeLedger fake)
        {
            fake.Tran = 1;
            IdemMarkState s = IdemMark.Start(Conn, Item("pc-1", "bom", "create"));
            IdemMark.AtCommit(Conn);
            Expect("commit counted", s.Commits == 1 && !IdemMark.Releasable(s, 409, "state_mismatch"));
            IdemMark.After(Conn, s, 409, "state_mismatch", null);
            Expect("post commit 409 keeps claim", fake.StateOf("pc-1") == IdemMark.ClaimedState);
            IdemMark.End();
            s = IdemMark.Start(Conn, Item("pc-2", "bom", "create"));
            Expect("pre commit releasable", IdemMark.Releasable(s, 409, "u8_rejected") && !IdemMark.Releasable(s, 504, "outcome_unknown"));
            IdemMark.End();
        }

        // 原子路由提交了不止一次且最后没有成功：executed 改回 claimed（indeterminate）；成功则保持。
        static void CheckMultiCommit(IdemFakeLedger fake)
        {
            fake.Tran = 1;
            IdemMarkState s = IdemMark.Start(Conn, Item("mc-1", "sale_order", "create"));
            IdemMark.AtCommit(Conn);
            IdemMark.AtCommit(Conn);
            ExpectAll("two commits one row", s.Commits == 2, fake.StateOf("mc-1") == IdemMark.Executed);
            IdemMark.After(Conn, s, 409, "u8_rejected", null);
            Expect("undone reclaimed", fake.StateOf("mc-1") == IdemMark.ClaimedState);
            IdemMark.End();
            s = IdemMark.Start(Conn, Item("mc-2", "sale_order", "create"));
            IdemMark.AtCommit(Conn);
            IdemMark.AtCommit(Conn);
            IdemMark.After(Conn, s, 200, null, null);
            Expect("settled executed", fake.StateOf("mc-2") == IdemMark.Executed);
            IdemMark.End();
            // 只提交了一次、之后回读不符（504）：确实提交了，executed 保持。
            s = IdemMark.Start(Conn, Item("mc-3", "sale_order", "verify"));
            IdemMark.AtCommit(Conn);
            IdemMark.After(Conn, s, 504, "outcome_unknown", null);
            Expect("single commit kept", fake.StateOf("mc-3") == IdemMark.Executed);
            IdemMark.End();
            CheckSaleOutGenerate(fake);
        }

        // 销售出库单生单现为单个 CoTrans 事务（原子路由）：提交前拒绝不留行，单次提交同事务记 executed。
        static void CheckSaleOutGenerate(IdemFakeLedger fake)
        {
            Expect("sale out generate atomic", IdemMark.AtomicRoute(Item("k", "sale_out", "generate")));
            Expect("dispatch generate atomic", IdemMark.AtomicRoute(Item("k", "dispatch", "generate")));
            IdemMarkState fail = IdemMark.Start(Conn, Item("so-gen-fail", "sale_out", "generate"));
            Expect("no pre-claim", !fail.Claimed && fail.Atomic && fake.StateOf("so-gen-fail") == null);
            IdemMark.After(Conn, fail, 409, "u8_rejected", null);
            Expect("rolled back leaves none", fake.StateOf("so-gen-fail") == null);
            IdemMark.End();
            IdemMarkState ok = IdemMark.Start(Conn, Item("so-gen-ok", "sale_out", "generate"));
            IdemMark.AtCommit(Conn);
            IdemMark.After(Conn, ok, 200, null, null);
            Expect("settled executed", fake.StateOf("so-gen-ok") == IdemMark.Executed);
            IdemMark.End();
            // 提交钩子因台账封存回滚（Aborted=true）：LostOf 必须原样透传 409 key_fenced，不改报 504，也不写 nonatomic。
            IdemMarkState fenced = IdemMark.Start(Conn, Item("so-gen-fenced", "sale_out", "generate"));
            fake.Put(Conn, FenceRow("so-gen-fenced"));
            BridgeException caught = null;
            try
            {
                IdemMark.AtCommit(Conn);
            }
            catch (BridgeException ex)
            {
                caught = ex;
            }
            Expect("fenced aborted", caught != null && caught.Code == "key_fenced" && fenced.Aborted);
            Expect("aborted passes through LostOf", StockCall.LostOf(caught, true) == null);
            Expect("fenced stays fenced", fake.StateOf("so-gen-fenced") == IdemMark.Fenced);
            IdemMark.End();
            // 事务已不在（连接读不出 @@TRANCOUNT）：结果未知，记 claimed，之后不放掉。
            WorkItem item = Item("so-gen-lost", "sale_out", "generate");
            IdemMarkState lost = IdemMark.Start(Conn, item);
            BridgeException unknown = StockCall.Lost(Conn, item, new BridgeException(500, "internal", "x"));
            Expect("lost is unknown", unknown != null && unknown.Code == "outcome_unknown" && fake.StateOf("so-gen-lost") == IdemMark.ClaimedState);
            Expect("lost keeps claim", !IdemMark.Releasable(lost, 409, "u8_rejected"));
            IdemMark.End();
        }

        // 自提交路由的多步写入（复制凭证、经服务的多期结账、存货核算多张凭证）：一步提交之后再报 4xx，claimed 也不放掉。
        static void CheckTouched(IdemFakeLedger fake)
        {
            IdemMarkState s = IdemMark.Start(Conn, PathItem("tc-1", Requests.GlRoot + "copy"));
            Expect("copy claims", s.Claimed && !s.Atomic);
            IdemMark.Touched();
            Expect("touched not releasable", !IdemMark.Releasable(s, 409, "u8_rejected"));
            IdemMark.After(Conn, s, 409, "state_mismatch", null);
            Expect("partial copy keeps claim", fake.StateOf("tc-1") == IdemMark.ClaimedState);
            IdemMark.End();
            s = IdemMark.Start(Conn, PathItem("tc-2", Requests.GlRoot + "copy"));
            IdemMark.After(Conn, s, 409, "u8_rejected", null);
            Expect("first copy refused drops claim", fake.StateOf("tc-2") == null);
            IdemMark.End();
            IdemMark.Touched();
            Expect("touched without ambient", IdemMark.Current == null);
        }

        // 台账连不上：执行前 503 ledger_unavailable（不执行）；提交时写不进去回滚并 503。
        static void CheckDown(IdemFakeLedger fake)
        {
            fake.Down = true;
            ExpectCode("down before run", 503, "ledger_unavailable", delegate { IdemMark.Start(Conn, Item("d-1", "sale_order", "create")); });
            Expect("no ambient after refuse", IdemMark.Current == null);
            fake.Down = false;
            fake.Tran = 1;
            IdemMarkState s = IdemMark.Start(Conn, Item("d-2", "sale_order", "create"));
            fake.Down = true;
            int before = fake.Rollbacks;
            ExpectCode("down at commit", 503, "ledger_unavailable", delegate { IdemMark.AtCommit(Conn); });
            fake.Down = false;
            Expect("down rolled back", fake.Rollbacks == before + 1 && s.Aborted && fake.StateOf("d-2") == null);
            IdemMark.End();
            Expect("free code", IdemFlow.StateOf(503, "ledger_unavailable") == null && IdemFlow.StateOf(409, "key_fenced") == null);
            fake.Tran = 1;
        }

        internal static void Expect409(string name, Action action)
        {
            ExpectCode(name, 409, "key_fenced", action);
        }

        internal static void ExpectCode(string name, int status, string code, Action action)
        {
            try
            {
                action();
            }
            catch (BridgeException ex)
            {
                Expect(name, ex.Status == status && ex.Code == code);
                return;
            }
            throw new InvalidOperationException("idem mark " + name);
        }

        // 多个条件一起断言（逗号分开，不用 && 连，免得自检函数的圈复杂度虚高）。
        internal static void ExpectAll(string name, params bool[] checks)
        {
            for (int i = 0; i < checks.Length; i++)
            {
                Expect(name + " #" + i.ToString(System.Globalization.CultureInfo.InvariantCulture), checks[i]);
            }
        }

        internal static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("idem mark " + name);
            }
        }
    }
}
