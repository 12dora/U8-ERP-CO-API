using System;
using System.Collections.Generic;
using System.Text;
using System.Web.Script.Serialization;

namespace U8Co
{
    // 兼容性自检离线自检（状态与边界）：账套库归属、文件形状与时间、失败范围保留上次清单、健康检查转义、响应字节上限、
    // 语句预算、探测认领、排队过期、命令行运行目录、组件无法确定、连接串交接。只调纯函数，不连库、不读写文件。
    internal static class CompatSelfTestState
    {
        public static void Run()
        {
            CheckOwnership();
            CheckFileShape();
            CheckMerge();
            CheckFailedScope();
            CheckHealthEscape();
            CheckResponseBytes();
            CheckBudget();
            CheckClaims();
            CheckQueueAge();
            CheckSmall();
        }

        // 账套库条目除 UFSystem 外必须带账套号；UFSystem 读回用规范名，输出 acc、year 都为 null。
        static void CheckOwnership()
        {
            string text = CompatSelfTest.StateText("",
                "\"UFDATA_801_2024\":{\"acc\":\"801\",\"year\":2024,\"items\":{\"T1\":{\"kind\":\"table\"}},\"watched\":[]},"
                + "\"ufsystem\":{\"acc\":\"999\",\"year\":2024,\"items\":{\"UA_Account\":{\"kind\":\"table\"}},\"watched\":[]}");
            string error;
            string note;
            CompatInventory inv = CompatJson.Parse(text, false, false, out error, out note);
            True("own kept", inv != null && inv.Databases.Count == 2 && error == null && note == null);
            CompatScope sys = inv.Databases["UFSYSTEM"];
            True("own system", sys.Name == "UFSystem" && sys.Acc == null && sys.Year == 0);
            Dictionary<string, object> map = CompatSelfTest.Map(CompatJson.Serialize(inv, false));
            Dictionary<string, object> dbs = (Dictionary<string, object>)map["databases"];
            Dictionary<string, object> sysMap = (Dictionary<string, object>)dbs["UFSystem"];
            True("own system out", sysMap["acc"] == null && sysMap["year"] == null);
            Dictionary<string, object> acc = (Dictionary<string, object>)dbs["UFDATA_801_2024"];
            True("own acc out", (string)acc["acc"] == "801" && (int)acc["year"] == 2024);
            CompatSelfTest.BadState("own no acc", CompatSelfTest.StateText("",
                "\"UFDATA_802_2024\":{\"year\":2024,\"items\":{},\"watched\":[]}"));
        }

        static void CheckFileShape()
        {
            string head = "{\"format\":2,\"accepted_at\":\"2026-01-03T00:00:00Z\",";
            string error;
            string note;
            True("shape empty", CompatJson.Parse("{}", true, false, out error, out note) == null && error == null && note != null);
            BadBaseline("shape no accepted", "{\"format\":2,\"id\":\"b\",\"sections\":{\"eai\":{\"items\":{}}}}");
            BadBaseline("shape no id", head + "\"sections\":{\"eai\":{\"items\":{}}}}");
            BadBaseline("shape baseline empty", head + "\"id\":\"b\",\"sections\":{}}");
            True("shape baseline ok", CompatJson.Parse(head + "\"id\":\"b\",\"sections\":{\"eai\":{\"items\":{}}}}", true, false,
                out error, out note) != null && error == null);
            CompatSelfTest.BadState("shape state version only", "{\"format\":2}");
            CompatSelfTest.BadState("shape state empty", "{}");
            CompatSelfTest.BadState("shape not json", "{");
            True("time valid", CompatTime.Valid("2026-01-02T03:04:05Z") && !CompatTime.Valid("2026-01-02T03:04:05")
                && !CompatTime.Valid("\"x") && !CompatTime.Valid(null));
        }

        static void BadBaseline(string name, string text)
        {
            string error;
            string note;
            True(name, CompatJson.Parse(text, true, false, out error, out note) == null && error != null);
        }

        static void CheckMerge()
        {
            CompatInventory inv = CompatInventory.NewState();
            CompatScope noAcc = CompatSelfTest.Scope("UFDATA_801_2024", CompatSelfTest.DbItems("T1", "table"));
            True("merge no acc", !CompatState.Merge(inv, noAcc) && inv.Databases.Count == 0);
            True("merge nameless", !CompatState.Merge(inv, CompatDbProbe.Nameless("801", 2024)));
            CompatScope sys = CompatSelfTest.Scope("ufsystem", CompatSelfTest.DbItems("UA_Account", "table"));
            sys.Acc = "801";
            sys.Year = 2024;
            True("merge system", CompatState.Merge(inv, sys));
            CompatScope mine = inv.Databases["UFSystem"];
            True("merge system owner", mine.Name == "UFSystem" && mine.Acc == null && mine.Year == 0 && sys.Acc == "801");
            CheckMergeFailed(inv);
        }

        static void CheckMergeFailed(CompatInventory inv)
        {
            CompatScope good = CompatSelfTest.Scope("UFDATA_801_2024", CompatSelfTest.DbItems("T1", "table"));
            good.Acc = "801";
            CompatState.Merge(inv, good);
            for (int i = 0; i < 2; i++)
            {
                CompatScope failed = CompatScope.Failed("ufdata_801_2024", "探测超时" + i);
                failed.Acc = "801";
                True("merge failed", CompatState.Merge(inv, failed) && inv.Databases.Count == 2);
                CompatScope mine = inv.Databases["UFDATA_801_2024"];
                True("merge failed keeps", mine.Name == "UFDATA_801_2024" && mine.Error == "探测超时" + i && mine.Current == null
                    && mine.Items.Count == 1 && mine.CheckedAt == good.CheckedAt && failed.Items == null);
            }
        }

        // 整轮失败：差异按上次成功的清单算，已有的 drift 还在；上次没有差异的记 unknown；文件有问题时 summary unknown。
        static void CheckFailedScope()
        {
            CompatInventory baseline = CompatSelfTest.Inventory(CompatSelfTest.Items("k", "ok"));
            CompatInventory latest = CompatSelfTest.Inventory(CompatSelfTest.Items("k", "missing"));
            latest.Sections["signatures"] = CompatScope.Failed("signatures", "探测超时").After(latest.Sections["signatures"]);
            CompatEval eval = CompatDiff.Evaluate(CompatSelfTest.Input(latest, baseline));
            True("failed keeps drift", eval.Summary == "drift" && eval.Sections[0].Status == "drift"
                && eval.Sections[0].Changes == 1 && eval.Sections[0].Error == "探测超时");
            Dictionary<string, object> inventory = CompatView.Inventory(eval);
            True("failed inventory null", inventory.ContainsKey("signatures") && inventory["signatures"] == null);
            latest.Sections["signatures"] = CompatScope.Failed("signatures", "上一轮仍未结束").After(baseline.Sections["signatures"]);
            eval = CompatDiff.Evaluate(CompatSelfTest.Input(latest, baseline));
            True("failed unknown", eval.Summary == "unknown" && eval.Sections[0].Status == "unknown" && eval.Changes.Count == 0);
            CompatEvalInput input = CompatSelfTest.Input(CompatSelfTest.Inventory(CompatSelfTest.Items("k", "ok")), baseline);
            input.StoreError = "state.json 无法读取（InvalidDataException）";
            eval = CompatDiff.Evaluate(input);
            True("store error", eval.Summary == "unknown" && eval.Sections[0].Error == input.StoreError);
            List<string> names = CompatServer.Names(new string[0]);
            True("round names", names.Count == 4 && !names.Contains("patches") && CompatServer.Names(new string[] { "a" }).Count == 5);
        }

        static void CheckHealthEscape()
        {
            CompatEval eval = new CompatEval();
            string frag = CompatSnapshot.HealthOf(eval, "x\",\"evil\":\"1");
            Dictionary<string, object> map = CompatSelfTest.Map("{" + frag.Substring(1) + "}");
            True("health escape", map.Count == 3 && (string)map["compat_checked_at"] == "x\",\"evil\":\"1");
            map = CompatSelfTest.Map("{" + CompatSnapshot.HealthOf(eval, null).Substring(1) + "}");
            True("health null", map["compat_checked_at"] == null && (string)map["compat"] == "pending");
        }

        // 按 UTF-8 字节限：中文字符数没超、字节超了也要截。
        static void CheckResponseBytes()
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["ok"] = true;
            Dictionary<string, object> inventory = new Dictionary<string, object>();
            inventory["eai"] = CompatSelfTest.Items("a", "b");
            inventory["db:UFDATA_801_2024"] = CompatSelfTest.DbItems("T1", new string('文', 300));
            body["inventory"] = inventory;
            int chars = new JavaScriptSerializer().Serialize(body).Length;
            string text = CompatRoute.Serialize(body, chars + 10);
            Dictionary<string, object> back = CompatSelfTest.Map(text);
            True("bytes truncated", Encoding.UTF8.GetByteCount(text) <= chars + 10 && (bool)back["inventory_truncated"]
                && !((Dictionary<string, object>)back["inventory"]).ContainsKey("db:UFDATA_801_2024")
                && ((Dictionary<string, object>)back["inventory"]).ContainsKey("eai"));
            Dictionary<string, object> small = new Dictionary<string, object>();
            small["inventory"] = new Dictionary<string, object>();
            True("bytes fit", !CompatSelfTest.Map(CompatRoute.Serialize(small, 1000)).ContainsKey("inventory_truncated"));
        }

        static void CheckBudget()
        {
            DateTime now = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
            True("budget cap", CompatDbProbe.CommandSeconds(now.AddSeconds(60), now) == 45);
            True("budget left", CompatDbProbe.CommandSeconds(now.AddMilliseconds(10500), now) == 10);
            True("budget min", CompatDbProbe.CommandSeconds(now.AddMilliseconds(2000), now) == 2);
            bool threw = false;
            try
            {
                CompatDbProbe.CommandSeconds(now.AddMilliseconds(1999), now);
            }
            catch (CompatTimeoutException)
            {
                threw = true;
            }
            True("budget exhausted", threw);
        }

        // 认领：日常每天至多一次；同一个库同一时刻只有一次（compat/check 也不例外）；释放后 compat/check 可以再跑。
        static void CheckClaims()
        {
            CompatClaims c = new CompatClaims();
            DateTime today = new DateTime(2026, 1, 2);
            True("claim daily", c.TryDaily("UFDATA_801_2024", today) && c.DoneOn("ufdata_801_2024", today));
            True("claim running", !c.TryNow("ufdata_801_2024", today) && !c.TryDaily("UFDATA_801_2024", today));
            c.Release("UFDATA_801_2024");
            True("claim done today", !c.TryDaily("UFDATA_801_2024", today) && c.TryDaily("UFDATA_801_2024", today.AddDays(1)));
            c.Release("UFDATA_801_2024");
            True("claim now", c.TryNow("UFDATA_801_2024", today) && !c.TryNow("UFDATA_801_2024", today));
            c.MarkDone("UFDATA_802_2024", today);
            True("claim seed", !c.TryDaily("UFDATA_802_2024", today) && !c.DoneOn("UFDATA_803_2024", today));
        }

        static void CheckQueueAge()
        {
            CompatQueue q = new CompatQueue(8);
            DateTime now = DateTime.UtcNow;
            CompatJob old = CompatSelfTest.Job("UFDATA_801_2024");
            old.EnqueuedUtc = now.AddMinutes(-11);
            CompatJob fresh = CompatSelfTest.Job("UFDATA_802_2024");
            True("age offer", q.Offer(old) && q.Offer(fresh));
            CompatJob taken = q.Take(now);
            True("age expired", taken == fresh && old.ConnString == null && q.Offer(CompatSelfTest.Job("UFDATA_801_2024")));
            CompatJob job = CompatWorker.NewJob("Initial Catalog=UFDATA_801_2024", "801", "2024", now);
            True("job new", job.Key == "UFDATA_801_2024" && !job.Provisional && job.Year == 2024 && job.EnqueuedUtc == now);
            CompatJob prov = CompatWorker.NewJob("x", "801", "2024", now);
            True("job provisional", prov.Provisional && CompatWorker.Failed(prov, "探测超时")[0].Name == null
                && CompatWorker.Failed(job, "探测超时")[0].Name == "UFDATA_801_2024");
            new CompatDbJob(job, false);
            True("job conn handed over", job.ConnString == null);
        }

        static void CheckSmall()
        {
            BridgeArgs a = BridgeArgs.Parse(new string[] { "--compat-accept" });
            True("cli root required", a != null && CompatCli.RootProblem(a) != null);
            a = BridgeArgs.Parse(new string[] { "--check-compat", "--root", "C:\\a\\b" });
            True("cli root given", a != null && CompatCli.RootProblem(a) == null);
            Dictionary<string, object> v = CompatSections.Unresolved("x");
            True("component unresolved", v.Count == 1 && (string)v["unresolved"] == "x");
            Dictionary<string, object> row = new Dictionary<string, object>();
            row["a"] = "1";
            row["p"] = "0";
            True("access", CompatDbProbe.AccessProblem(true, null) != null && CompatDbProbe.AccessProblem(true, row) != null
                && CompatDbProbe.AccessProblem(false, null) != null);
            row["p"] = "1";
            True("access ok", CompatDbProbe.AccessProblem(true, row) == null && CompatDbProbe.AccessProblem(false, row) == null);
        }

        static void True(string name, bool ok)
        {
            CompatSelfTest.True(name, ok);
        }
    }
}
