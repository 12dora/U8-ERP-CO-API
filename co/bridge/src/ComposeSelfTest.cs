using System;
using System.Collections;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的组合写入部分：非组合路径不变性、环境事务钩子、引用解析、配置上限、登记表不变量。
    // 请求校验、闸门 AND、单据锁、配额与测试步骤在 ComposeSelfTestReq。不连库、不建 COM。
    internal static class ComposeSelfTest
    {
        public static void Run()
        {
            ResetHooks();
            try
            {
                CheckInactivePaths();
                CheckAmbientActive();
                CheckRefs();
                CheckConfig();
                CheckRegistry();
                ComposeSelfTestReq.Run();
                ComposeSelfTestTran.Run();
            }
            finally
            {
                ResetHooks();
                DryRun.End();
                IdemMark.End();
                IdemLedger.Reset();
            }
        }

        internal static void ResetHooks()
        {
            Compose.End();
            Compose.TranCountHook = null;
            Compose.TranIdHook = null;
            Compose.SpidHook = null;
            Compose.SessionInfoHook = null;
            Compose.ForceOpenHook = null;
            ComposeRun.StepDispatchHook = null;
            ComposeRun.OuterTranHook = null;
            ComposeRun.WatchFactoryHook = null;
            ComposeRun.TestConnHook = null;
            ComposeRun.FreshClaimConnHook = null;
        }

        // Compose 未激活时，CoTrans / OpenFresh / AdoXml.Close / IdemMark / DryRun 行为与单路由完全一致。
        static void CheckInactivePaths()
        {
            Compose.End();
            object dummy = new object();
            ExpectAll("inactive hooks",
                !Compose.Active,
                Compose.SharedConn() == null,
                !Compose.IsSharedConn(dummy),
                !Compose.OnBegin(dummy),
                !Compose.OnCommit(dummy),
                !Compose.OnRollback(dummy));
            AdoXml.Close(null);
            CheckInactiveOpenFresh();
            CheckInactiveDryAndCoTrans();
            CheckInactiveIdem();
        }

        static void CheckInactiveOpenFresh()
        {
            WorkContext ctx = new WorkContext();
            bool threw = false;
            try
            {
                ctx.OpenFresh();
            }
            catch (BridgeException ex)
            {
                threw = ex.Status == 500 && ex.Code == "internal";
            }
            Expect("inactive openfresh not short-circuited", threw);
        }

        static void CheckInactiveDryAndCoTrans()
        {
            WorkContext ctx = new WorkContext();
            ctx.Item = new WorkItem();
            ctx.Item.DryRun = true;
            ctx.Item.DryRunMode = DryRunModes.Rollback;
            DryRun.Begin(ctx);
            try
            {
                bool stopped = false;
                try
                {
                    DryRun.Stop(ctx, "x");
                }
                catch (DryRunDone)
                {
                    stopped = true;
                }
                Expect("inactive dry stop throws", stopped);
                bool beginThrew = false;
                try
                {
                    CoTrans.Begin(new object());
                }
                catch (DryRunDone)
                {
                    beginThrew = true;
                }
                Expect("inactive cotrans begin calls dryrun", beginThrew);
                CoTrans.Rollback(null);
                bool commitThrew = false;
                try
                {
                    CoTrans.Commit(new object());
                }
                catch (DryRunDone)
                {
                    commitThrew = true;
                }
                Expect("inactive cotrans commit calls dryrun", commitThrew);
            }
            finally
            {
                DryRun.End();
            }
        }

        static void CheckInactiveIdem()
        {
            IdemFakeLedger fake = new IdemFakeLedger();
            fake.Tran = 1;
            IdemLedger.Use(fake, IdemLedger.DefaultName);
            try
            {
                object conn = new object();
                IdemMarkState s = IdemMark.Start(conn, IdemMarkSelfTest.Item("cmp-inact-1", "sale_order", "create"));
                IdemMark.Result("sale_order", 42, "SO0042");
                IdemMark.Touched();
                IdemMark.AtCommit(conn);
                ExpectAll("inactive idem marks", s.DocId == "42", s.DocCode == "SO0042", s.SelfCommits == 1,
                    s.Commits == 1, s.Wrote, fake.StateOf("cmp-inact-1") == IdemMark.Executed);
                IdemMark.End();
            }
            finally
            {
                IdemMark.End();
                IdemLedger.Reset();
            }
        }

        // Compose 激活时：CoTrans 钩子、OpenFresh 共享连接、AdoXml.Close / LockWait 跳过、IdemMark 屏蔽与 SelfCommitted 保留、DryRun 累积与 Stop 跳过。
        static void CheckAmbientActive()
        {
            object shared = new object();
            object other = new object();
            int tc = 1;
            Compose.TranCountHook = delegate(object c) { return tc; };
            ComposeSession s = Compose.Begin(shared);
            try
            {
                ExpectAll("active flags", Compose.Active, object.ReferenceEquals(Compose.SharedConn(), shared),
                    Compose.IsSharedConn(shared), !Compose.IsSharedConn(other));
                WorkContext ctx = new WorkContext();
                Expect("active openfresh returns shared", object.ReferenceEquals(ctx.OpenFresh(), shared));
                AdoXml.Close(shared);
                CoTrans.LockWait(shared);
                CoTrans.Begin(shared);
                CoTrans.Commit(shared);
                ExpectAll("active commit marks", s.StepCommitted, s.SeenTran, !s.StepRolledBack, !s.Doomed);
                Compose.StartStep();
                CoTrans.Rollback(shared);
                ExpectAll("active rollback dooms", s.StepRolledBack, s.Doomed, !s.StepCommitted);
                CheckActiveIdemAndDry(shared, delegate(int v) { tc = v; });
            }
            finally
            {
                Compose.End();
                Compose.TranCountHook = null;
                DryRun.End();
                IdemMark.End();
                IdemLedger.Reset();
            }
        }

        static void CheckActiveIdemAndDry(object shared, Action<int> setTc)
        {
            IdemFakeLedger fake = new IdemFakeLedger();
            fake.Tran = 0;
            IdemLedger.Use(fake, IdemLedger.DefaultName);
            IdemMarkState ms = IdemMark.Start(shared, IdemMarkSelfTest.Item("cmp-act-1", "sale_order", "create"));
            IdemMark.Result("sale_order", 99, "SO0099");
            IdemMark.AtCommit(shared);
            IdemMark.LostTran(shared);
            ExpectAll("active idem suppressed", ms.DocId == null, ms.DocCode == null, ms.SelfCommits == 0,
                ms.Commits == 0, !ms.Wrote, !ms.Lost, fake.StateOf("cmp-act-1") == null);
            // 组合激活时调用 IdemMark.Touched 不静默忽略，作废组合并保留幂等键。
            IdemMark.Touched();
            ExpectAll("active touched dooms", Compose.Current.Doomed, Compose.Current.TouchedSelfCommit, ms.SelfCommits == 1);
            // 步骤提交点发现 @@TRANCOUNT=0：标 claimed（indeterminate，绝非 nonatomic）并抛 504。
            setTc(0);
            bool got504 = false;
            try
            {
                CoTrans.CommitSeen(shared);
            }
            catch (BridgeException ex)
            {
                got504 = ex.Status == 504 && ex.Code == "outcome_unknown";
            }
            ExpectAll("active lost tran 504 claimed", got504, ms.Lost, fake.StateOf("cmp-act-1") == IdemMark.ClaimedState);
            IdemMark.End();
            CheckActiveDryAccumulate();
        }

        static void CheckActiveDryAccumulate()
        {
            WorkContext ctx = new WorkContext();
            ctx.Item = new WorkItem();
            ctx.Item.DryRun = true;
            ctx.Item.DryRunMode = DryRunModes.Rollback;
            DryRun.Begin(ctx);
            DryRun.Created(Kinds.Find("sale_order"), 101);
            DryRun.Touched(Kinds.Find("dispatch"), 202);
            DryRun.Set("k1", "v1");
            // validate 模式的 Stop / StopWith 在组合激活时不提前终止步骤。
            DryRun.Stop(ctx, "ignored");
            DryRun.StopWith(ctx, new Dictionary<string, object>());
            ExpectAll("active dry accumulate", DryRun.Current.RefIds.Count == 2,
                (string)DryRun.Current.Detail["k1"] == "v1", !DryRun.Finished);
            DryRun.End();
        }

        static void CheckRefs()
        {
            Dictionary<string, Dictionary<string, object>> results = BuildRefResults();
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["id"] = RefObj("so.id");
            body["code"] = RefObj("so.head.cSOCode");
            body["line_id"] = RefObj("so.lines[1].line_id");
            body["nested"] = RefObj("so.matrix[0][1]");
            HashSet<string> earlier = new HashSet<string>(StringComparer.Ordinal);
            earlier.Add("so");
            Expect("inspect finds refs", ComposeRef.InspectBody(body, earlier));
            Dictionary<string, object> resolved = ComposeRef.ResolveBody(body, results);
            ExpectAll("resolved values",
                (int)resolved["id"] == 1001,
                (string)resolved["code"] == "SO001",
                (int)resolved["line_id"] == 22,
                (string)resolved["nested"] == "cell");
            CheckRefErrors(results, earlier);
            CheckRefForbiddenFields(earlier);
        }

        static Dictionary<string, Dictionary<string, object>> BuildRefResults()
        {
            Dictionary<string, object> head = new Dictionary<string, object>();
            head["cSOCode"] = "SO001";
            Dictionary<string, object> l0 = new Dictionary<string, object>();
            l0["line_id"] = 11;
            Dictionary<string, object> l1 = new Dictionary<string, object>();
            l1["line_id"] = 22;
            Dictionary<string, object> so = new Dictionary<string, object>();
            so["id"] = 1001;
            so["head"] = head;
            so["lines"] = new object[] { l0, l1 };
            so["matrix"] = new object[] { new object[] { "a", "cell" } };
            so["empty"] = null;
            Dictionary<string, Dictionary<string, object>> all = new Dictionary<string, Dictionary<string, object>>();
            all["so"] = so;
            return all;
        }

        static void CheckRefErrors(Dictionary<string, Dictionary<string, object>> results, HashSet<string> earlier)
        {
            ExpectRef400("unknown step", delegate { ComposeRef.InspectBody(Map("id", RefObj("later.id")), earlier); });
            ExpectRef400("missing key", delegate { ComposeRef.Lookup("so.nope", results); });
            ExpectRef400("index out of range", delegate { ComposeRef.Lookup("so.lines[5].line_id", results); });
            ExpectRef400("non-scalar dict", delegate { ComposeRef.Lookup("so.head", results); });
            ExpectRef400("non-scalar list", delegate { ComposeRef.Lookup("so.lines", results); });
            ExpectRef400("null target", delegate { ComposeRef.Lookup("so.empty", results); });
            ExpectRef400("bad syntax dot", delegate { ComposeRef.Lookup("so.", results); });
            ExpectRef400("bad syntax index", delegate { ComposeRef.Lookup("so.lines[-1]", results); });
            Dictionary<string, object> badObj = RefObj("so.id");
            badObj["extra"] = 1;
            ExpectRef400("extra key on ref", delegate { ComposeRef.InspectBody(Map("id", badObj), earlier); });
        }

        static void CheckRefForbiddenFields(HashSet<string> earlier)
        {
            string[] fields = new string[] { "type", "action", "flag", "kind", "source_type", "archive", "module", "lines", "dispatch" };
            for (int i = 0; i < fields.Length; i++)
            {
                string f = fields[i];
                ExpectRef400("forbidden " + f, delegate { ComposeRef.InspectBody(Map(f, RefObj("so.id")), earlier); });
            }
            Dictionary<string, object> receipt = Map("type", RefObj("so.id"));
            ExpectRef400("forbidden receipt.type", delegate { ComposeRef.InspectBody(Map("receipt", receipt), earlier); });
        }

        static void CheckConfig()
        {
            BridgeConfig def = new BridgeConfig();
            ExpectAll("config defaults", def.ComposeMaxSteps == 10, def.ComposeMaxMs == 20000, def.ComposeSelfBlockMs == 3000);
            Dictionary<string, object> map = new Dictionary<string, object>();
            map[ComposeConfig.MaxStepsKey] = 20;
            map[ComposeConfig.MaxMsKey] = 30000;
            map[ComposeConfig.SelfBlockMsKey] = 20000;
            BridgeConfig.CheckKeys(map);
            ComposeConfig.Load(def, map);
            ExpectAll("config max bounds", def.ComposeMaxSteps == 20, def.ComposeMaxMs == 30000, def.ComposeSelfBlockMs == 20000);
            map[ComposeConfig.MaxStepsKey] = 1;
            map[ComposeConfig.MaxMsKey] = 1000;
            map[ComposeConfig.SelfBlockMsKey] = 1000;
            ComposeConfig.Load(def, map);
            ExpectAll("config min bounds", def.ComposeMaxSteps == 1, def.ComposeMaxMs == 1000, def.ComposeSelfBlockMs == 1000);
            CheckBadConfig(ComposeConfig.MaxStepsKey, 0);
            CheckBadConfig(ComposeConfig.MaxStepsKey, 21);
            CheckBadConfig(ComposeConfig.MaxStepsKey, "10");
            CheckBadConfig(ComposeConfig.MaxMsKey, 999);
            CheckBadConfig(ComposeConfig.MaxMsKey, 30001);
            CheckBadConfig(ComposeConfig.MaxMsKey, true);
            CheckBadConfig(ComposeConfig.SelfBlockMsKey, 999);
            CheckBadConfig(ComposeConfig.SelfBlockMsKey, 20001);
            CheckBadConfig(ComposeConfig.SelfBlockMsKey, "3000");
        }

        static void CheckBadConfig(string key, object value)
        {
            Dictionary<string, object> map = new Dictionary<string, object>();
            map[key] = value;
            bool failed = false;
            try
            {
                ComposeConfig.Load(new BridgeConfig(), map);
            }
            catch (InvalidOperationException)
            {
                failed = true;
            }
            Expect("bad config " + key + "=" + value.ToString(), failed);
        }

        static void CheckRegistry()
        {
            List<ComposeEntry> admitted = ComposeRegistry.AdmittedEntries();
            List<ComposeEntry> excluded = ComposeRegistry.ExcludedEntries();
            ExpectAll("registry non-empty", admitted.Count > 20, excluded.Count > 15);
            CheckRegistryWriteRoutes(admitted, "admitted");
            CheckRegistryWriteRoutes(excluded, "excluded");
            CheckRegistryDisjoint(admitted, excluded);
            CheckRegistryDryRunInvariant(admitted);
            CheckRegistryBehaviors();
        }

        // 不变量：每个已登记的 (route, type) 的 DryRunModes 必须是 rollback 或在 DryValidateRoutes 里。
        static void CheckRegistryDryRunInvariant(List<ComposeEntry> admitted)
        {
            for (int i = 0; i < admitted.Count; i++)
            {
                ComposeEntry e = admitted[i];
                string op = e.Ops != null && e.Ops.Length > 0 ? e.Ops[0] : "";
                if (e.Types == null)
                {
                    Expect("dry invariant " + e.Route, ComposeRegistry.DryRunAllowed(e.Route, "", op, ""));
                    continue;
                }
                for (int j = 0; j < e.Types.Length; j++)
                {
                    Expect("dry invariant " + e.Route + ":" + e.Types[j],
                        ComposeRegistry.DryRunAllowed(e.Route, e.Types[j], op, ""));
                }
            }
        }

        static void CheckRegistryWriteRoutes(List<ComposeEntry> list, string tag)
        {
            for (int i = 0; i < list.Count; i++)
            {
                string full = ComposeReq.RoutePrefix + list[i].Route;
                Expect(tag + " is write " + full, WriteGate.IsWrite(full));
                Dictionary<string, object> body = Map("type", "sale_order");
                body["action"] = "verify";
                Expect(tag + " has write class " + full, WriteClass.Of(full, body) != null);
                Expect(tag + " has reason " + full, !string.IsNullOrEmpty(list[i].Reason));
            }
        }

        static void CheckRegistryDisjoint(List<ComposeEntry> admitted, List<ComposeEntry> excluded)
        {
            for (int i = 0; i < admitted.Count; i++)
            {
                ComposeEntry a = admitted[i];
                for (int j = 0; j < excluded.Count; j++)
                {
                    ComposeEntry e = excluded[j];
                    if (a.Route != e.Route || e.Condition == "eai_archive")
                    {
                        continue;
                    }
                    Expect("disjoint " + a.Route, !OverlapTypes(a.Types, e.Types));
                }
            }
        }

        static bool OverlapTypes(string[] a, string[] b)
        {
            if (a == null || b == null)
            {
                return true;
            }
            for (int i = 0; i < a.Length; i++)
            {
                if (Array.IndexOf(b, a[i]) >= 0)
                {
                    return true;
                }
            }
            return false;
        }

        static void CheckRegistryBehaviors()
        {
            Expect("so create admitted", ComposeRegistry.Check("vouchers/create", "sale_order", "create", Map("type", "sale_order")) == null);
            Expect("sale_out gen repeats", ComposeRegistry.StBillNoCard("vouchers/generate", "sale_out") == null);
            Expect("sale_out gen whole admitted", ComposeRegistry.Check("vouchers/generate", "sale_out", "generate", Map("type", "sale_out")) == null);
            Dictionary<string, object> withLines = Map("type", "sale_out");
            withLines["lines"] = new object[] { Map("source_line_id", 1) };
            Expect("sale_out gen lines admitted", ComposeRegistry.Check("vouchers/generate", "sale_out", "generate", withLines) == null);
            withLines["source_type"] = "sale_return";
            Expect("red sale_out gen lines admitted", ComposeRegistry.Check("vouchers/generate", "sale_out", "generate", withLines) == null);
            Expect("cash_flow excluded", ComposeRegistry.Check("gl/vouchers/cash_flow", "gl", "cash_flow", new Dictionary<string, object>()) != null);
            Expect("legacy excluded", ComposeRegistry.Check("sale-orders/verify", "sale_order", "verify", new Dictionary<string, object>()) != null);
            Expect("auto writeoff excluded", ComposeRegistry.Check("arap/writeoff/auto", "arap", "writeoff", new Dictionary<string, object>()) != null);
            Expect("arc project admitted", ComposeRegistry.Check("archives/create", "archives", "create", Map("archive", "project")) == null);
            Expect("arc customer eai refused", ComposeRegistry.Check("archives/create", "archives", "create", Map("archive", "customer")) != null);
            string[] sqlArcs = new string[] { "equipment", "exchange_rate", "vendor_contact" };
            for (int i = 0; i < sqlArcs.Length; i++)
            {
                string r = ComposeRegistry.Check("archives/create", "archives", "create", Map("archive", sqlArcs[i]));
                Expect("arc sql excluded " + sqlArcs[i], r != null && r.IndexOf("EAI", StringComparison.Ordinal) < 0);
            }
            string soReason = ComposeRegistry.Check("vouchers/create", "stock_opening", "create", Map("type", "stock_opening"));
            Expect("stock_opening not eai", soReason != null && soReason.IndexOf("EAI", StringComparison.Ordinal) < 0);
            Expect("unregistered says 未登记", ComposeRegistry.Check("archives/customer_person", "archives", "customer_person", new Dictionary<string, object>()) == "未登记");
            bool prev = GlStateConfig.ViaService;
            try
            {
                GlStateConfig.Load(Map("glStateViaService", true));
                Expect("gl state refused when service on", ComposeRegistry.Check("gl/vouchers/void", "gl", "other", new Dictionary<string, object>()) != null);
                GlStateConfig.Load(Map("glStateViaService", false));
                Expect("gl state admitted when service off", ComposeRegistry.Check("gl/vouchers/void", "gl", "other", new Dictionary<string, object>()) == null);
            }
            finally
            {
                GlStateConfig.Load(Map("glStateViaService", prev));
            }
            Dictionary<string, object> meta = ComposeRegistry.MetaView(10, 20000, 3000);
            IList routes = meta["routes"] as IList;
            ExpectAll("meta compose", (int)meta["max_steps"] == 10, (int)meta["max_ms"] == 20000,
                (int)meta["self_block_ms"] == 3000,
                routes != null && routes.Count == ComposeRegistry.AdmittedEntries().Count + ComposeRegistry.ExcludedEntries().Count);
            CheckGenerateMeta(routes);
        }

        // 销售出库生单在 meta 里只有一条准入项：when 保留旧值，with_lines 表示按行也准入；没有排除项。
        static void CheckGenerateMeta(IList routes)
        {
            int found = 0;
            for (int i = 0; i < routes.Count; i++)
            {
                Dictionary<string, object> row = (Dictionary<string, object>)routes[i];
                string[] types = Requests.Field(row, "types") as string[];
                if ((string)row["route"] != "vouchers/generate" || types == null || Array.IndexOf(types, "sale_out") < 0)
                {
                    continue;
                }
                found++;
                ExpectAll("meta sale_out generate", (bool)row["admitted"], (string)row["when"] == "sale_out_no_lines", true.Equals(row["with_lines"]), !row.ContainsKey("active"));
            }
            Expect("meta sale_out generate once", found == 1);
        }

        internal static Dictionary<string, object> RefObj(string expr)
        {
            return Map(ComposeRef.Key, expr);
        }

        internal static Dictionary<string, object> Map(string key, object value)
        {
            Dictionary<string, object> map = new Dictionary<string, object>();
            map[key] = value;
            return map;
        }

        static void ExpectRef400(string name, Action act)
        {
            try
            {
                act();
            }
            catch (BridgeException ex)
            {
                Expect(name, ex.Status == 400 && ex.Code == ComposeRef.Code);
                return;
            }
            throw new InvalidOperationException("expected compose_ref: " + name);
        }

        internal static void ExpectAll(string name, params bool[] checks)
        {
            for (int i = 0; i < checks.Length; i++)
            {
                Expect(name + " #" + i.ToString(), checks[i]);
            }
        }

        internal static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("compose selftest: " + name);
            }
        }
    }
}
