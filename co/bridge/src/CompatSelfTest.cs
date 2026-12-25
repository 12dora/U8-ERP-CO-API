using System;
using System.Collections.Generic;
using System.Text;
using System.Web.Script.Serialization;

namespace U8Co
{
    // 兼容性自检的离线自检：差异与状态规则、引用清单资源、配置校验、命令行解析、健康检查字段、状态 JSON 的形状、探测队列。
    // 只调纯函数，不读 U8 目录、不连库、不建 COM。样例全是编的。由 SelfTest.RunBasics 调用；库结构与文件探测见 CompatSelfTestMore。
    internal static class CompatSelfTest
    {
        public static void Run()
        {
            CheckDiff();
            CheckStatus();
            CheckSummary();
            CheckEvaluate();
            CheckRefs();
            CheckKeyTable();
            CheckConfig();
            CheckCli();
            CheckHealth();
            CheckView();
            CheckQueue();
            CompatSelfTestMore.Run();
            CompatSelfTestState.Run();
            CompatSelfTestFix.Run();
            CompatSelfTestWatch.Run();
            CompatSelfTestProbe.Run();
            CompatSelfTestStore.Run();
        }

        static void CheckDiff()
        {
            SortedDictionary<string, object> before = DbItems("a", "1", "b", "2", "c", "3");
            SortedDictionary<string, object> after = DbItems("a", "1", "b", "9", "d", "4");
            List<CompatChange> list = Diff("db:X", before, after);
            True("diff count", list.Count == 3);
            Same("diff changed", "b changed", list[0].Key + " " + list[0].Change);
            Same("diff removed", "c removed", list[1].Key + " " + list[1].Change);
            Same("diff added", "d added", list[2].Key + " " + list[2].Change);
            True("diff before after", (string)list[0].Before == "2" && (string)list[0].After == "9" && list[2].Before == null);
            // 文件里读回的 int 与探测得到的 long、键顺序不同的对象：不算差异。
            Dictionary<string, object> probed = new Dictionary<string, object>();
            probed["size"] = 10L;
            probed["sha256"] = "ab";
            Dictionary<string, object> loaded = new Dictionary<string, object>();
            loaded["sha256"] = "ab";
            loaded["size"] = 10;
            SortedDictionary<string, object> x = CompatScope.NewItems();
            x["f.xml"] = probed;
            SortedDictionary<string, object> y = CompatScope.NewItems();
            y["f.xml"] = loaded;
            True("diff canon", Diff("eai", y, x).Count == 0);
            loaded["size"] = 11;
            True("diff nested", Diff("eai", y, x).Count == 1);
        }

        static void CheckStatus()
        {
            CompatScope cur = Scope("components", Items("k", "v"));
            CompatScope same = Scope("components", Items("k", "v"));
            Same("status unknown", "unknown", CompatDiff.ScopeStatus(same, CompatScope.Failed("components", "x"), 0));
            Same("status failed drift", "drift", CompatDiff.ScopeStatus(same, CompatScope.Failed("components", "x"), 1));
            Same("status new", "new", CompatDiff.ScopeStatus(null, cur, 0));
            Same("status ok", "ok", CompatDiff.ScopeStatus(same, cur, 0));
            Same("status drift", "drift", CompatDiff.ScopeStatus(same, cur, 1));
        }

        static void CheckSummary()
        {
            Same("summary pending", "pending", CompatDiff.Summary(false, true, true, true));
            Same("summary failed drift", "drift", CompatDiff.Summary(true, true, true, true));
            Same("summary unknown", "unknown", CompatDiff.Summary(true, true, true, false));
            Same("summary drift", "drift", CompatDiff.Summary(true, false, false, true));
            Same("summary no_baseline", "no_baseline", CompatDiff.Summary(true, false, false, false));
            Same("summary ok", "ok", CompatDiff.Summary(true, false, true, false));
        }

        static void CheckEvaluate()
        {
            CompatInventory latest = Inventory(Items("x|ADODB.Connection|", "ok"));
            CompatScope db = Scope("UFDATA_801_2024", DbItems("T1", "table"));
            db.Acc = "801";
            latest.Databases["UFDATA_801_2024"] = db;
            CompatEvalInput input = Input(latest, null);
            Same("eval no baseline", "no_baseline", CompatDiff.Evaluate(input).Summary);
            input.ServerDone = false;
            Same("eval pending", "pending", CompatDiff.Evaluate(input).Summary);
            CompatInventory baseline = Inventory(Items("x|ADODB.Connection|", "ok"));
            input = Input(latest, baseline);
            CompatEval eval = CompatDiff.Evaluate(input);
            Same("eval ok", "ok", eval.Summary);
            Same("eval db new", "new", eval.Databases[0].Status);
            CompatScope before = Scope("UFDATA_801_2024", DbItems("T1", "view"));
            before.Acc = "801";
            baseline.Databases["UFDATA_801_2024"] = before;
            eval = CompatDiff.Evaluate(input);
            Same("eval db drift", "drift", eval.Summary);
            Same("eval change scope", "db:UFDATA_801_2024", eval.Changes[0].Scope);
            baseline.Databases.Clear();
            latest.Sections["signatures"] = Scope("signatures", Items("x|ADODB.Connection|", "mismatch"));
            Same("eval absolute", "drift", CompatDiff.Evaluate(input).Summary);
            Same("eval absolute no baseline", "drift", CompatDiff.Evaluate(Input(latest, null)).Summary);
            latest.Sections["signatures"] = Scope("signatures", Items("x|ADODB.Connection|", "ok"));
            latest.Sections["eai"] = CompatScope.Failed("eai", "探测出错 IOException");
            Same("eval section error", "unknown", CompatDiff.Evaluate(input).Summary);
            latest.Sections.Remove("eai");
            input.StoreError = "baseline.json 无法读取";
            Same("eval baseline corrupt", "unknown", CompatDiff.Evaluate(input).Summary);
        }

        static void CheckKeyTable()
        {
            string names = CompatDbProbe.KeyTable(",AB,CD,AB,X-Y,", false);
            True("keys names", names != null && names.Contains("(N'AB'),(N'CD');") && !names.Contains("X-Y")
                && names.StartsWith(CompatDbSql.NameKeys, StringComparison.Ordinal));
            string ids = CompatDbProbe.KeyTable(",12,34,1x,", true);
            True("keys pattern", CompatDbProbe.KeyTable(",ABC%,", false).Contains("(N'ABC%');"));
            True("keys ids", ids != null && ids.Contains("(12),(34);") && !ids.Contains("1x"));
            True("keys none", CompatDbProbe.KeyTable(",,x'y,", false) == null && CompatDbProbe.KeyTable(",a,", true) == null);
        }

        static void CheckRefs()
        {
            string[] names = CompatRefs.Names();
            True("refs loaded", names.Length > 100);
            True("refs has UA_Account", Array.IndexOf(names, "UA_Account") >= 0);
            string[] parsed = CompatRefs.Parse("Tbl_A\r\nab\n9abc\nbad-name\ntbl_a\n\nTbl_B\n");
            Same("refs parse", "Tbl_A,Tbl_B", string.Join(",", parsed));
            Same("refs patterns", "abc%,%_xyz", string.Join(",", CompatRefs.Parse("abc%\n%_xyz\na%\n%\n")));
            True("refs split", !Array.Exists(names, CompatNames.IsPattern)
                && Array.TrueForAll(CompatRefs.Patterns(), CompatNames.IsPattern));
            List<string> values = new List<string>();
            for (int i = 0; i < 50; i++)
            {
                values.Add("Name_" + i);
            }
            List<string> batches = CompatRefs.Batches(values, 40);
            int seen = 0;
            for (int i = 0; i < batches.Count; i++)
            {
                True("refs batch size", batches[i].Length <= 40 && batches[i].StartsWith(",") && batches[i].EndsWith(","));
                seen += batches[i].Split(new char[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Length;
            }
            True("refs batch cover", seen == 50 && batches[0].StartsWith(",NAME_0,"));
            True("refs batch empty", CompatRefs.Batches(new List<string>(), 40).Count == 0);

        }

        static void CheckConfig()
        {
            BridgeConfig cfg = new BridgeConfig();
            CompatRules.Load(cfg, Map("{}"));
            True("config defaults", cfg.CompatIntervalMinutes == 60 && cfg.CompatDailyDb && cfg.CompatPatchVendors.Length == 3);
            CompatRules.Load(cfg, Map("{\"compatIntervalMinutes\":0,\"compatDailyDb\":false,\"compatPatchVendors\":[]}"));
            True("config off", cfg.CompatIntervalMinutes == 0 && !cfg.CompatDailyDb && cfg.CompatPatchVendors.Length == 0);
            CompatRules.Load(cfg, Map("{\"compatPatchVendors\":[\" acme \"]}"));
            Same("config vendor trim", "acme", cfg.CompatPatchVendors[0]);
            True("config describe", CompatRules.Describe(cfg).Length == 3);
            string[] bad = new string[]
            {
                "{\"compatIntervalMinutes\":1441}", "{\"compatIntervalMinutes\":-1}", "{\"compatIntervalMinutes\":\"60\"}",
                "{\"compatDailyDb\":1}", "{\"compatPatchVendors\":\"acme\"}", "{\"compatPatchVendors\":[\"\"]}",
                "{\"compatPatchVendors\":[1]}", "{\"compatPatchVendors\":[\"a\",\"A\"]}"
            };
            for (int i = 0; i < bad.Length; i++)
            {
                Throws("config bad " + bad[i], bad[i]);
            }
        }

        static void CheckCli()
        {
            BridgeArgs a = BridgeArgs.Parse(new string[] { "--check-compat", "--strict", "--root", "C:\\a\\b" });
            True("cli check", a != null && a.Mode == "--check-compat" && a.Strict && CompatCli.Owns(a.Mode));
            a = BridgeArgs.Parse(new string[] { "--compat-accept", "--note", "补丁 DEMO-001 后回归通过" });
            True("cli accept", a != null && a.Mode == "--compat-accept" && a.Note == "补丁 DEMO-001 后回归通过");
            True("cli note needs accept", BridgeArgs.Parse(new string[] { "--check-compat", "--note", "x" }) == null);
            True("cli two modes", BridgeArgs.Parse(new string[] { "--check-compat", "--compat-accept" }) == null);
            True("cli note twice", BridgeArgs.Parse(new string[] { "--compat-accept", "--note", "a", "--note", "b" }) == null);
            True("cli owns", !CompatCli.Owns("--check-signatures"));
            True("cli note ok", CompatCli.NoteProblem("文本A") == null);
            True("cli note long", CompatCli.NoteProblem(new string('x', 201)) != null);
            True("cli note control", CompatCli.NoteProblem("a\nb") != null);
        }

        static void CheckHealth()
        {
            Dictionary<string, object> frag = Map("{" + CompatState.HealthFragment().Substring(1) + "}");
            True("health fields", frag.Count == 3 && frag["compat"] is string && frag["compat_changes"] is int
                && frag.ContainsKey("compat_checked_at"));
            Dictionary<string, object> health = Map(StaWorker.HealthJson());
            True("health body", health.ContainsKey("compat") && health.ContainsKey("compat_changes")
                && health.ContainsKey("compat_checked_at") && health.ContainsKey("signatures"));
            Dictionary<string, object> meta = CompatState.MetaView();
            True("meta compat", meta.Count == 1 && meta["summary"] is string);
        }

        static void CheckView()
        {
            // signatures 里不是 ok 的行都是差异。
            SortedDictionary<string, object> many = CompatScope.NewItems();
            for (int i = 0; i < 250; i++)
            {
                many["k" + i.ToString("000")] = "missing";
            }
            CompatInventory latest = Inventory(many);
            latest.Databases["UFDATA_801_2024"] = Scope("UFDATA_801_2024", DbItems("T1", "table", "T1.c", "int(4,10,0) null"));
            latest.Databases["UFDATA_801_2024"].Acc = "801";
            latest.Databases["UFDATA_801_2024"].Year = 2024;
            CompatInventory baseline = Inventory(CompatScope.NewItems());
            baseline.AcceptedAt = "2026-01-01T00:00:00Z";
            CompatEval eval = CompatDiff.Evaluate(Input(latest, baseline));
            Dictionary<string, object> body = Map(new JavaScriptSerializer().Serialize(CompatSnapshot.Build(eval, latest, baseline, 0).Status(true)));
            string[] keys = new string[]
            {
                "ok", "summary", "checked_at", "baseline", "sections", "databases", "changes", "changes_truncated", "recorded",
                "inventory"
            };
            for (int i = 0; i < keys.Length; i++)
            {
                True("view key " + keys[i], body.ContainsKey(keys[i]));
            }
            True("view truncated", (bool)body["changes_truncated"] && ((object[])body["changes"]).Length == CompatView.MaxChanges);
            Dictionary<string, object> db = (Dictionary<string, object>)((object[])body["databases"])[0];
            True("view db", (string)db["key"] == "UFDATA_801_2024" && (int)db["objects"] == 1 && (int)db["year"] == 2024
                && (string)db["status"] == "new");
            Dictionary<string, object> sec = (Dictionary<string, object>)((object[])body["sections"])[0];
            True("view section", (string)sec["name"] == "signatures" && (int)sec["items"] == 250 && (int)sec["changes"] == 250);
            True("view inventory", ((Dictionary<string, object>)body["inventory"]).ContainsKey("db:UFDATA_801_2024"));
            True("view no detail", !CompatSnapshot.Build(eval, latest, null, 0).Status(false).ContainsKey("inventory"));
        }

        static void CheckQueue()
        {
            CompatQueue q = new CompatQueue(8);
            True("queue first", q.Offer(Job("UFDATA_801_2024")));
            True("queue dedupe", !q.Offer(Job("ufdata_801_2024")));
            for (int i = 0; i < 7; i++)
            {
                True("queue fill " + i, q.Offer(Job("K" + i)));
            }
            True("queue full", !q.Offer(Job("K9")) && q.Count == 8);
            CompatJob taken = q.Take(DateTime.UtcNow);
            True("queue running dedupe", taken.Key == "UFDATA_801_2024" && !q.Offer(Job("UFDATA_801_2024")));
            q.Done(taken.Key);
            True("queue after done", q.Offer(Job("UFDATA_801_2024")));
            CompatJob queued = Job("K9");
            q.Close();
            True("queue close", q.Count == 0 && q.Take(DateTime.UtcNow) == null && !q.Offer(Job("K0")) && !q.IsOpen);
            q.Open();
            True("queue reopen", q.Offer(queued));
            q.Close();
            True("queue close drops conn", queued.ConnString == null);
            q.Open();
            True("queue no key", !q.Offer(Job("")));
            bool provisional;
            Same("queue key catalog", "UFDATA_801_2024", CompatQueue.KeyOf(
                "Provider=SQLOLEDB;Data Source=203.0.113.9;Initial Catalog=ufdata_801_2024;User ID=u", "801", "2024", out provisional));
            True("queue key real", !provisional);
            Same("queue key fallback", "801:2024", CompatQueue.KeyOf("not a connection string", "801", "2024", out provisional));
            True("queue key provisional", provisional);
        }

        internal static SortedDictionary<string, object> Items(params string[] pairs)
        {
            SortedDictionary<string, object> items = CompatScope.NewItems();
            for (int i = 0; i + 1 < pairs.Length; i += 2)
            {
                items[pairs[i]] = pairs[i + 1];
            }
            return items;
        }

        // 账套库的条目：键写成输出的样子（T1、T1.a、P1(params)、V1#body），拆成对象和各项。
        internal static SortedDictionary<string, object> DbItems(params string[] pairs)
        {
            SortedDictionary<string, object> items = CompatScope.NewItems();
            for (int i = 0; i + 1 < pairs.Length; i += 2)
            {
                int cut = pairs[i].IndexOfAny(new char[] { '.', '(', '#' });
                string name = cut < 0 ? pairs[i] : pairs[i].Substring(0, cut);
                object parts;
                if (!items.TryGetValue(name, out parts))
                {
                    parts = new CompatParts();
                    items[name] = parts;
                }
                ((CompatParts)parts)[cut < 0 ? CompatParts.Kind : pairs[i].Substring(cut)] = pairs[i + 1];
            }
            return items;
        }

        internal static CompatScope Scope(string name, SortedDictionary<string, object> items)
        {
            CompatScope scope = new CompatScope();
            scope.Name = name;
            scope.Items = items;
            scope.CheckedAt = "2026-01-02T03:04:05Z";
            if (items != null)
            {
                scope.Watched = CompatNames.Set(items.Keys);
            }
            return scope;
        }

        // 两边监控的名单相同时的差异。
        internal static List<CompatChange> Diff(string scope, SortedDictionary<string, object> before,
            SortedDictionary<string, object> after)
        {
            CompatScope a = Scope("X", before);
            CompatScope b = Scope("X", after);
            a.Watched = CompatNames.Set(a.Watched, b.Watched);
            b.Watched = a.Watched;
            return new CompatWatch(scope, a, b, new string[0]).Run().Changes;
        }

        internal static CompatInventory Inventory(SortedDictionary<string, object> signatures)
        {
            CompatInventory inv = new CompatInventory();
            inv.CheckedAt = "2026-01-02T03:04:05Z";
            inv.Sections["signatures"] = Scope("signatures", signatures);
            return inv;
        }

        internal static CompatEvalInput Input(CompatInventory latest, CompatInventory baseline)
        {
            CompatEvalInput input = new CompatEvalInput();
            input.Latest = latest;
            input.Baseline = baseline;
            input.ServerDone = true;
            return input;
        }

        internal static CompatJob Job(string key)
        {
            CompatJob job = new CompatJob();
            job.Key = key;
            job.ConnString = "x";
            job.EnqueuedUtc = DateTime.UtcNow;
            return job;
        }

        // state.json 的文本：sections、databases 里的内容照给的写。
        internal static string StateText(string sections, string databases)
        {
            return "{\"format\":2,\"sections\":{" + sections + "},\"databases\":{" + databases
                + "},\"recorded\":{\"baseline\":null,\"sections\":{}}}";
        }

        internal static void BadState(string name, string text)
        {
            string error;
            string note;
            True(name, CompatJson.Parse(text, false, false, out error, out note) == null && error != null && note == null);
        }

        static void Throws(string name, string json)
        {
            try
            {
                CompatRules.Load(new BridgeConfig(), Map(json));
            }
            catch (InvalidOperationException)
            {
                return;
            }
            throw new InvalidOperationException(name);
        }

        internal static Dictionary<string, object> Map(string json)
        {
            return (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(json);
        }

        internal static void True(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("compat " + name);
            }
        }

        internal static void Same(string name, string want, string got)
        {
            True(name, string.Equals(want, got, StringComparison.Ordinal));
        }
    }
}
