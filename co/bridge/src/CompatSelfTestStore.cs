using System;
using System.Collections.Generic;
using System.IO;

namespace U8Co
{
    // 兼容性自检离线自检（state.json 与发布）：写失败的留着重写，读不了之后接上文件里的记录，观测与记录在同一份文件里往返，
    // 基线格式，成功时间，认领到发布后才释放。不连库、不读写文件。
    internal static class CompatSelfTestStore
    {
        const string Db = CompatSelfTestWatch.Db;

        public static void Run()
        {
            CheckAbsent();
            CheckRetry();
            CheckOverlay();
            CheckRoundTrip();
            CheckLostState();
            CheckRecordedShape();
            CheckReadOnly();
            CheckFormat();
            CheckTimes();
            CheckClaimHeld();
            CheckClaimActual();
        }

        // 只有明确不存在才算没有这个文件；没有权限一类的是读不了。
        static void CheckAbsent()
        {
            True("absent file", Problem(new FileNotFoundException()) == null && Problem(new DirectoryNotFoundException()) == null);
            Same("absent denied", "state.json 无法读取（UnauthorizedAccessException）", Problem(new UnauthorizedAccessException()));
            True("absent io", Problem(new IOException()) != null);
            string error;
            True("absent read", CompatStore.Text("state.json", delegate { return "{}"; }, out error) == "{}" && error == null);
        }

        static string Problem(Exception ex)
        {
            string error;
            True("absent text", CompatStore.Text("state.json", delegate { throw ex; }, out error) == null);
            return error;
        }

        static void CheckRetry()
        {
            CompatOutbox.Clear();
            CompatInventory state = CompatInventory.NewState();
            CompatOutbox.Save(state);
            CompatOutbox.WriteState(delegate { return "state.json 写入失败（x）"; });
            True("write kept", CompatOutbox.Unsaved == state);
            CompatInventory newer = CompatInventory.NewState();
            CompatOutbox.WriteState(delegate { CompatOutbox.Save(newer); return null; });
            True("write newer kept", CompatOutbox.Unsaved == newer);
            CompatOutbox.WriteState(delegate { return null; });
            True("write done", CompatOutbox.Unsaved == null);
            CompatOutbox.Clear();
        }

        static CompatInventory State(CompatInventory baseline, CompatScope db)
        {
            CompatInventory state = CompatInventory.NewState();
            state.CheckedAt = "2026-01-02T03:04:05Z";
            state.Sections["signatures"] = CompatSelfTest.Scope("signatures", CompatSelfTest.Items("a", "ok"));
            state.Databases[Db] = db;
            CompatSelfTestWatch.Round(baseline, ref state.Recorded, db, "a", "ok");
            return state;
        }

        // 读不了期间列从 int 变成 bigint：文件恢复后照里面的记录比较，是差异。
        static void CheckOverlay()
        {
            CompatInventory baseline = CompatSelfTestWatch.Baseline(CompatSelfTestWatch.Scope("T1", "T1", "table"));
            CompatInventory file = State(baseline, CompatSelfTestWatch.Scope("T1,T2", "T1", "table", "T2", "table", "T2.a", "int"));
            CompatInventory mine = CompatInventory.NewState();
            mine.Databases[Db] = CompatSelfTestWatch.Scope("T1,T2", "T1", "table", "T2", "table", "T2.a", "bigint");
            CompatInventory state = CompatState.Overlay(file, mine);
            CompatEval eval = CompatSelfTestWatch.Round(baseline, ref state.Recorded, state.Databases[Db], "a", "ok");
            Same("overlay", "T2.a changed", CompatSelfTestWatch.Text(eval.Changes));
            True("overlay sections", state.Sections.Count == 1 && state.CheckedAt == file.CheckedAt);
            True("overlay nothing", CompatState.Overlay(file, CompatInventory.NewState()) == file);
        }

        // 写进文件再读回，不产生差异，也不再重复记录。
        static void CheckRoundTrip()
        {
            CompatInventory baseline = CompatSelfTestWatch.Baseline(CompatSelfTestWatch.Scope("V1", "V1", "view"));
            CompatScope db = CompatSelfTestWatch.Scope("V1,V2,abc%,T9", "V1", "view", "V2", "view", "abc1", "table", "abc1.x", "int");
            Dictionary<string, object> deps = new Dictionary<string, object>(CompatNames.Comparer);
            deps["dbo.B1"] = "h";
            ((CompatParts)db.Items["V2"])[CompatParts.Deps] = deps;
            string error;
            string note;
            CompatInventory back = CompatJson.Parse(CompatJson.Serialize(State(baseline, db), false), false, false, out error, out note);
            CompatScope recorded = back.Recorded.Databases[Db];
            True("file recorded", back.Recorded.Id == baseline.Id && recorded.Items.Count == 2
                && recorded.Watched.SetEquals(new string[] { "abc%", "T9", "V2" }));
            CompatInventory same = back.Recorded;
            CompatEval eval = CompatSelfTestWatch.Round(baseline, ref back.Recorded, db, "a", "ok");
            True("file quiet", eval.Summary == "ok" && back.Recorded == same);
            eval = CompatSelfTestWatch.Round(baseline, ref back.Recorded, back.Databases[Db], "a", "ok");
            True("file latest quiet", eval.Summary == "ok" && back.Recorded == same);
        }

        // state.json 没有内容时接受基线：原基线和记录里的账套库参照留着并列出。
        static void CheckLostState()
        {
            CompatInventory baseline = CompatSelfTestWatch.Baseline(CompatSelfTestWatch.Scope("T1", "T1", "table"));
            CompatInventory state = CompatInventory.NewState();
            state.Sections["signatures"] = CompatSelfTest.Scope("signatures", CompatSelfTest.Items("a", "ok"));
            CompatAccept accept = new CompatAccept(state, baseline, "");
            True("lost state", accept.Kept.Count == 1 && accept.Kept[0] == "db:" + Db
                && accept.Baseline.Databases[Db].Items.ContainsKey("T1"));
        }

        // 有自动记录却没有基线的 id、或记录没有内容：文件算读不了，不当成没有记录。
        static void CheckRecordedShape()
        {
            string scope = "{\"UFDATA_801_2024\":{\"acc\":\"801\",\"items\":{\"T1\":{\"kind\":\"table\"}},\"watched\":[\"T1\"]}}";
            string head = "{\"format\":2,\"sections\":{},\"recorded\":{";
            CompatSelfTest.BadState("store recorded no baseline", head + "\"sections\":{},\"databases\":" + scope + "}}");
            CompatSelfTest.BadState("store recorded empty baseline", head
                + "\"baseline\":\"\",\"sections\":{\"eai\":{\"items\":{\"a\":\"1\"}}}}}");
            CompatSelfTest.BadState("store recorded no items", head
                + "\"baseline\":\"b1\",\"sections\":{\"eai\":{\"error\":\"x\"}}}}");
            string error;
            string note;
            True("recorded ok", CompatJson.Parse(head + "\"baseline\":\"b1\",\"sections\":{},\"databases\":" + scope + "}}",
                false, false, out error, out note) != null && CompatJson.Parse(head + "\"sections\":{}}}", false, false,
                out error, out note) != null);
        }

        // 不保存的一方（命令行）不把新条目算作已记录，已有的记录照算。
        static void CheckReadOnly()
        {
            CompatInventory baseline = CompatSelfTestWatch.Baseline(null);
            CompatInventory latest = CompatSelfTest.Inventory(CompatSelfTest.Items("a", "ok", "b", "ok"));
            CompatEvalInput input = CompatSelfTest.Input(latest, baseline);
            input.Recorded = CompatAdopt.For(baseline, null);
            CompatEval eval = CompatDiff.Evaluate(input);
            True("read only", eval.Summary == "ok" && CompatAdopt.Count(CompatState.Recorded(input, eval, false)) == 0);
            CompatInventory recorded = CompatState.Recorded(input, eval, true);
            True("service records", CompatAdopt.Count(recorded) == 1);
            input.Recorded = recorded;
            True("read only known", CompatState.Recorded(input, CompatDiff.Evaluate(input), false) == recorded);
            input.Recorded = null;
            latest.Recorded = recorded;
            True("no baseline keeps", CompatState.Recorded(input, eval, true) == recorded);
        }

        // 别的格式的基线：不报错、不比较，summary 是 no_baseline，各范围写明原因。
        static void CheckFormat()
        {
            string error;
            string note;
            CompatInventory old = CompatJson.Parse("{\"format\":1,\"accepted_at\":\"2026-01-03T00:00:00Z\","
                + "\"sections\":{\"eai\":{\"items\":{\"a\":\"1\"}}}}", true, false, out error, out note);
            True("format old", old == null && error == null && note.Contains("--compat-accept"));
            CompatInventory latest = CompatSelfTest.Inventory(CompatSelfTest.Items("a", "ok"));
            latest.Databases[Db] = CompatSelfTestWatch.Scope("T1", "T1", "table");
            CompatEvalInput input = CompatSelfTest.Input(latest, null);
            input.BaselineNote = note;
            CompatEval eval = CompatDiff.Evaluate(input);
            True("format no baseline", eval.Summary == "no_baseline" && eval.Changes.Count == 0 && eval.Sections[0].Status == "new"
                && eval.Sections[0].Error == note && eval.Databases[0].Error == note);
            True("format state", CompatJson.Parse("{\"format\":1,\"sections\":{}}", false, false, out error, out note) == null
                && error == null && note != null);
        }

        // 时间只记成功：从没成功过为 null，有一节失败的一轮不前进。
        static void CheckTimes()
        {
            CompatRound round = new CompatRound();
            round.CheckedAt = "2026-01-05T00:00:00Z";
            round.Sections.Add(CompatSelfTest.Scope("eai", CompatSelfTest.Items("a", "1")));
            CompatInventory state = CompatState.Observed(CompatInventory.NewState(), round);
            Same("time ok", "2026-01-05T00:00:00Z", state.CheckedAt);
            round.CheckedAt = "2026-01-06T00:00:00Z";
            round.Sections[0] = CompatScope.Failed("eai", "x");
            state = CompatState.Observed(state, round);
            True("time failed", state.CheckedAt == "2026-01-05T00:00:00Z" && state.Sections["eai"].CheckedAt == "2026-01-02T03:04:05Z");
            CompatInventory latest = CompatSelfTest.Inventory(CompatSelfTest.Items("a", "ok"));
            CompatScope db = CompatScope.Failed(Db, "缺少 VIEW DEFINITION 权限");
            db.Acc = "801";
            CompatState.Merge(latest, db);
            List<object> rows = CompatView.Databases(CompatDiff.Evaluate(CompatSelfTest.Input(latest, null)));
            True("time never", ((Dictionary<string, object>)rows[0])["checked_at"] == null);
        }

        // 探测线程结束后、结果发布前，这个库仍算在跑。
        static void CheckClaimHeld()
        {
            const string key = "SELFTEST_CLAIM";
            True("claim taken", CompatWorker.Claims.TryNow(key, DateTime.MinValue));
            CompatDbJob job = new CompatDbJob(CompatSelfTest.Job(key), false);
            job.Leave();
            True("claim held", !CompatWorker.Claims.TryNow(key, DateTime.MinValue));
            job.Leave();
            True("claim released", CompatWorker.Claims.TryNow(key, DateTime.MinValue));
            CompatWorker.Claims.Release(key);
        }

        // 任务键不是库名：取到库名后认领这个库；正在探测的不认领，认领到的同样到结果发布后才释放。
        static void CheckClaimActual()
        {
            const string db = "SELFTEST_ACTUAL";
            CompatClaims claims = CompatWorker.Claims;
            CompatDbJob job = new CompatDbJob(CompatSelfTest.Job("801:SELFTEST"), false);
            True("actual own key", job.Claim("801:selftest"));
            True("actual busy", claims.TryNow(db, DateTime.MinValue) && !job.Claim(db));
            claims.Release(db);
            True("actual claimed", job.Claim(db) && !claims.TryNow(db, DateTime.MinValue));
            job.Leave();
            True("actual held", !claims.TryNow(db, DateTime.MinValue));
            job.Leave();
            True("actual released", claims.TryNow(db, DateTime.MinValue));
            claims.Release(db);
        }

        static void True(string name, bool ok)
        {
            CompatSelfTest.True("store " + name, ok);
        }

        static void Same(string name, string want, string got)
        {
            CompatSelfTest.Same("store " + name + "：" + got, want, got);
        }
    }
}
