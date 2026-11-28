using System;
using System.Collections.Generic;

namespace U8Co
{
    // 兼容性自检离线自检（发布与归属）：账套库只和同一归属比较与沿用、发布顺序与截止时刻、文件必有结构与嵌套时间、
    // 恢复标志沿用、被放弃子线程时的任务去向、入队时清过期、响应超限报错、--check-compat 先去掉账套库部分。
    // 只调纯函数，不连库、不读写文件。
    internal static class CompatSelfTestFix
    {
        public static void Run()
        {
            CheckOwnerDiff();
            CheckOwnerMerge();
            CheckRoundOrder();
            CheckNestedShape();
            CheckRecovery();
            CheckDeferral();
            CheckAdmission();
            CheckTooLarge();
            CheckServerOnly();
        }

        static CompatScope Db(string name, string acc, string value)
        {
            CompatScope scope = CompatSelfTest.Scope(name, CompatSelfTest.Items("T1", value));
            scope.Acc = acc;
            scope.Year = 2024;
            return scope;
        }

        // 基线与当前账套号不同：按基线里没有（new），不出差异，基线的值不外露。
        static void CheckOwnerDiff()
        {
            CompatInventory baseline = CompatSelfTest.Inventory(CompatSelfTest.Items("k", "1"));
            baseline.Databases["UFDATA_801_2024"] = Db("UFDATA_801_2024", "801", "a");
            CompatInventory latest = CompatSelfTest.Inventory(CompatSelfTest.Items("k", "1"));
            latest.Databases["UFDATA_801_2024"] = Db("UFDATA_801_2024", "802", "b");
            CompatEval eval = CompatDiff.Evaluate(CompatSelfTest.Input(latest, baseline));
            True("owner other new", eval.Databases[0].Status == "new" && eval.Databases[0].Changes == 0
                && eval.Changes.Count == 0);
            latest.Databases["UFDATA_801_2024"] = Db("UFDATA_801_2024", "801", "b");
            eval = CompatDiff.Evaluate(CompatSelfTest.Input(latest, baseline));
            True("owner same diff", eval.Databases[0].Status == "drift" && eval.Changes.Count == 1);
            True("owner system", CompatScope.SameOwner(Db("UFSystem", null, "a"), Db("ufsystem", "801", "a"))
                && !CompatScope.SameOwner(Db("X", null, "a"), Db("X", null, "a")));
        }

        // 失败的一份只接同一归属的旧清单；接受基线时用最近一次成功的，旧基线只沿用同一归属的。
        static void CheckOwnerMerge()
        {
            CompatInventory inv = new CompatInventory();
            CompatState.Merge(inv, Db("UFDATA_801_2024", "801", "a"));
            CompatScope failed = CompatScope.Failed("UFDATA_801_2024", "探测超时");
            failed.Acc = "802";
            True("owner merge other", CompatState.Merge(inv, failed) && failed.Previous == null
                && inv.Databases["UFDATA_801_2024"] == failed);
            CompatScope mine = CompatScope.Failed("UFDATA_801_2024", "探测超时");
            mine.Acc = "801";
            mine.Year = 2024;
            mine.Previous = Db("UFDATA_801_2024", null, "a");
            CompatScope kept = CompatState.Acceptable(mine, null);
            True("accept previous", kept != null && kept.Acc == "801" && kept.Year == 2024
                && CompatJson.Canon(kept.Items["T1"]) == "\"a\"");
            CompatInventory baseline = new CompatInventory();
            baseline.Databases["UFDATA_801_2024"] = Db("UFDATA_801_2024", "801", "z");
            True("accept other owner", CompatState.Acceptable(failed, baseline) == null);
            baseline.Databases["UFDATA_801_2024"] = Db("UFDATA_801_2024", "802", "z");
            CompatScope plain = CompatScope.Failed("UFDATA_801_2024", "探测超时");
            plain.Acc = "802";
            True("accept same owner", CompatState.Acceptable(plain, baseline) == baseline.Databases["UFDATA_801_2024"]);
        }

        // 发布顺序：比已发布的旧的丢掉；过了截止时刻的什么都不发布。
        static void CheckRoundOrder()
        {
            DateTime now = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
            True("round newer", CompatState.Accepts(5, 3, now.AddSeconds(1), now)
                && CompatState.Accepts(0, 0, DateTime.MaxValue, now));
            True("round older", !CompatState.Accepts(2, 3, DateTime.MaxValue, now));
            True("round late", !CompatState.Accepts(5, 3, now.AddSeconds(-1), now));
        }

        static void CheckNestedShape()
        {
            Bad("shape mtime", "{\"format\":1,\"sections\":{\"eai\":{\"items\":{\"a.xml\":{\"size\":1,\"mtime_utc\":\"x\"}}}}}");
            Bad("shape absolute", "{\"format\":1,\"sections\":{\"signatures\":{\"absolute\":\"yes\",\"items\":{}}}}");
            Bad("shape previous time", "{\"format\":1,\"sections\":{\"eai\":{\"items\":{},"
                + "\"previous\":{\"checked_at\":\"yesterday\",\"items\":{}}}}}");
            string error;
            string warning;
            CompatInventory ok = CompatJson.Parse("latest.json", "{\"format\":1,\"sections\":{\"eai\":{\"absolute\":false,"
                + "\"items\":{\"a.xml\":{\"size\":1,\"mtime_utc\":\"2026-01-02T03:04:05Z\"}}}}}", false, out error, out warning);
            True("shape nested ok", ok != null && error == null);
        }

        static void Bad(string name, string json)
        {
            string error;
            string warning;
            True(name, CompatJson.Parse("latest.json", json, false, out error, out warning) == null && error != null);
        }

        // 带恢复标志的那份还没写出就被新一份取代：标志沿用；没有标志的不会凭空带上。
        static void CheckRecovery()
        {
            CompatOutbox.Clear();
            CompatOutbox.Save(new CompatInventory(), true);
            CompatOutbox.Save(new CompatInventory(), false);
            True("recovery carried", CompatOutbox.PendingClears);
            CompatOutbox.Clear();
            CompatOutbox.Save(new CompatInventory(), false);
            True("recovery none", !CompatOutbox.PendingClears);
            CompatOutbox.Clear();
        }

        static void CheckDeferral()
        {
            True("defer none", CompatWorker.Deferral(null, "UFDATA_801_2024") == null);
            Same("defer own", "busy", CompatWorker.Deferral("UFDATA_801_2024", "ufdata_801_2024"));
            Same("defer other", "defer", CompatWorker.Deferral("UFDATA_801_2024", "UFDATA_802_2024"));
        }

        // 满了的队列里全是过期任务时，新任务入队时先清掉它们（连同连接串）。
        static void CheckAdmission()
        {
            CompatQueue q = new CompatQueue(2);
            DateTime now = DateTime.UtcNow;
            CompatJob a = CompatSelfTest.Job("UFDATA_801_2024");
            a.EnqueuedUtc = now.AddMinutes(-11);
            CompatJob b = CompatSelfTest.Job("UFDATA_802_2024");
            b.EnqueuedUtc = now.AddMinutes(-11);
            True("admit old", q.Offer(a) && q.Offer(b) && q.Count == 2);
            CompatJob fresh = CompatSelfTest.Job("UFDATA_803_2024");
            fresh.EnqueuedUtc = now;
            True("admit purge", q.Offer(fresh) && q.Count == 1 && a.ConnString == null && b.ConnString == null
                && q.Offer(CompatSelfTest.Job("UFDATA_801_2024")));
        }

        // 去掉清单后必有字段仍超限：报 500，不给超限的响应体。
        static void CheckTooLarge()
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["summary"] = new string('文', 400);
            Dictionary<string, object> inventory = new Dictionary<string, object>();
            inventory["eai"] = CompatSelfTest.Items("a", "b");
            body["inventory"] = inventory;
            True("too large inventory", TooLarge(body, 500));
            Dictionary<string, object> plain = new Dictionary<string, object>();
            plain["summary"] = new string('文', 400);
            True("too large plain", TooLarge(plain, 500));
        }

        static bool TooLarge(Dictionary<string, object> body, int limit)
        {
            try
            {
                CompatRoute.Serialize(body, limit);
            }
            catch (BridgeException ex)
            {
                return ex.Status == 500 && ex.Code == "internal";
            }
            return false;
        }

        // --check-compat：账套库部分有问题（年度不是整数、缺账套号）也不影响服务器侧。
        static void CheckServerOnly()
        {
            string text = "{\"format\":1,\"sections\":{\"eai\":{\"items\":{}}},\"databases\":{"
                + "\"UFDATA_801_2024\":{\"acc\":\"801\",\"year\":\"2024\"},\"UFDATA_802_2024\":{\"items\":{}}}}";
            string error;
            string warning;
            True("server only full", CompatJson.Parse("latest.json", text, false, out error, out warning) == null
                && error != null);
            CompatInventory inv = CompatJson.Parse("latest.json", text, false, true, out error, out warning);
            True("server only", inv != null && error == null && inv.Databases.Count == 0 && inv.Sections.ContainsKey("eai"));
        }

        static void True(string name, bool ok)
        {
            CompatSelfTest.True(name, ok);
        }

        static void Same(string name, string want, string got)
        {
            CompatSelfTest.Same(name, want, got);
        }
    }
}
