using System;
using System.Collections.Generic;

namespace U8Co
{
    // 兼容性自检离线自检（监控名单与自动记录）：名单变化不算差异并自动记录、之后照记录比较，名字模式、扩展自定义项列、
    // 依赖、补丁厂商、大小写的规则，文件只比内容，没读到的条目。只调纯函数，不连库、不读写文件。
    internal static class CompatSelfTestWatch
    {
        internal const string Db = "UFDATA_801_2024";

        public static void Run()
        {
            CheckLists();
            CheckRecorded();
            CheckNewScope();
            CheckAccepted();
            CheckPatterns();
            CheckExplicit();
            CheckListed();
            CheckUserColumns();
            CheckViews();
            CheckDepends();
            CheckLearned();
            CheckVendors();
            CheckCase();
            CheckFiles();
            CheckUnread();
            CheckPartial();
        }

        internal static CompatScope Scope(string watched, params string[] items)
        {
            CompatScope scope = CompatSelfTest.Scope(Db, CompatSelfTest.DbItems(items));
            scope.Acc = "801";
            scope.Year = 2024;
            scope.Watched = CompatNames.Set(watched.Split(new char[] { ',' }, StringSplitOptions.RemoveEmptyEntries));
            return scope;
        }

        // 差异写成「键 变化」，多条用逗号连接。
        internal static string Text(List<CompatChange> list)
        {
            return string.Join(",", list.ConvertAll<string>(delegate(CompatChange c) { return c.Key + " " + c.Change; }).ToArray());
        }

        static CompatWatch Watch(string scope, CompatScope before, CompatScope now, params string[] vendors)
        {
            return new CompatWatch(scope, before, now, vendors).Run();
        }

        static string Compare(CompatScope before, CompatScope now)
        {
            return Text(Watch("db:" + Db, before, now).Changes);
        }

        internal static CompatInventory Baseline(CompatScope db)
        {
            CompatInventory inv = CompatSelfTest.Inventory(CompatSelfTest.Items("a", "ok"));
            inv.Id = "b1";
            inv.AcceptedAt = "2026-01-03T00:00:00Z";
            if (db != null)
            {
                inv.Databases[Db] = db;
            }
            return inv;
        }

        // 一轮：评估并记录，recorded 换成新的一份。
        internal static CompatEval Round(CompatInventory baseline, ref CompatInventory recorded, CompatScope db,
            params string[] signatures)
        {
            CompatInventory latest = CompatSelfTest.Inventory(CompatSelfTest.Items(signatures));
            latest.Databases[Db] = db;
            CompatEvalInput input = CompatSelfTest.Input(latest, baseline);
            input.Recorded = CompatAdopt.For(baseline, recorded);
            CompatEval eval = CompatDiff.Evaluate(input);
            recorded = CompatAdopt.Add(input.Recorded, eval);
            return eval;
        }

        // 名单增减都不是差异；两边都监控的出现、消失、变化是差异，一个对象只列一条。
        static void CheckLists()
        {
            CompatScope old = Scope("T1,T2,T3", "T1", "table", "T1.a", "int", "T2", "table");
            Same("list grown", "", Compare(old, Scope("T1,T2,T3,T4", "T1", "table", "T1.a", "int", "T2", "table", "T4", "table")));
            Same("list shrunk", "", Compare(old, Scope("T1,T3", "T1", "table", "T1.a", "int")));
            Same("list both", "T2 removed,T3 added",
                Compare(old, Scope("T1,T2,T3", "T1", "table", "T1.a", "int", "T3", "table", "T3.x", "int")));
            Same("list column", "T1.a changed,T1.b added",
                Compare(old, Scope("T1,T2,T3", "T1", "table", "T1.a", "bigint", "T1.b", "int", "T2", "table")));
            Same("list column removed", "T1.a removed", Compare(old, Scope("T1,T2", "T1", "table", "T2", "table")));
        }

        // 新增的条目第一次见到时记录、状态 ok；之后变了是 drift；当时不存在的名字后来出现也是 drift。
        static void CheckRecorded()
        {
            CompatInventory baseline = Baseline(Scope("T1", "T1", "table"));
            CompatInventory recorded = null;
            CompatScope wider = Scope("T1,T2,T3", "T1", "table", "T2", "table", "T2.a", "int");
            CompatEval eval = Round(baseline, ref recorded, wider, "a", "ok", "b", "ok");
            True("record ok", eval.Summary == "ok" && eval.Changes.Count == 0 && CompatAdopt.Count(recorded) == 3
                && recorded.Id == baseline.Id);
            CompatInventory first = recorded;
            eval = Round(baseline, ref recorded, wider, "a", "ok", "b", "ok");
            True("record once", eval.Summary == "ok" && recorded == first);
            eval = Round(baseline, ref recorded, Scope("T1,T2,T3", "T1", "table", "T2", "table", "T2.a", "bigint", "T3", "table"),
                "a", "ok", "b", "ok");
            Same("record compared", "T2.a changed,T3 added", Text(eval.Changes));
            True("record drift stays", eval.Summary == "drift" && recorded == first);
            eval = Round(baseline, ref recorded, wider, "a", "ok", "c", "missing");
            Same("record bad signature", "c added", Text(eval.Changes));
            True("record bad signature out", !recorded.Sections["signatures"].Items.ContainsKey("c"));
        }

        // 基线里没有的账套库：new，按记录比较；换了归属从头记录。
        static void CheckNewScope()
        {
            CompatInventory baseline = Baseline(null);
            CompatInventory recorded = null;
            CompatEval eval = Round(baseline, ref recorded, Scope("T1", "T1", "table"), "a", "ok");
            True("new first", eval.Summary == "ok" && eval.Databases[0].Status == "new" && CompatAdopt.Count(recorded) == 1);
            eval = Round(baseline, ref recorded, Scope("T1", "T1", "table"), "a", "ok");
            True("new again", eval.Databases[0].Status == "new" && eval.Changes.Count == 0);
            eval = Round(baseline, ref recorded, Scope("T1", "T1", "view"), "a", "ok");
            True("new drift", eval.Databases[0].Status == "drift" && eval.Summary == "drift");
            CompatScope other = Scope("T1", "T1", "view");
            other.Acc = "802";
            eval = Round(baseline, ref recorded, other, "a", "ok");
            True("new owner", eval.Databases[0].Status == "new" && recorded.Databases[Db].Acc == "802"
                && (string)((CompatParts)recorded.Databases[Db].Items["T1"])["kind"] == "view");
        }

        // 重新接受基线后旧记录作废，即使两次接受在同一秒。
        static void CheckAccepted()
        {
            CompatInventory baseline = Baseline(null);
            CompatInventory recorded = null;
            Round(baseline, ref recorded, Scope("T1", "T1", "table"), "a", "ok");
            CompatInventory next = Baseline(Scope("T1", "T1", "view"));
            next.Id = "b2";
            CompatEval eval = Round(next, ref recorded, Scope("T1", "T1", "view"), "a", "ok");
            True("accept discards", eval.Summary == "ok" && CompatAdopt.Count(recorded) == 0 && recorded.Id == "b2"
                && next.AcceptedAt == baseline.AcceptedAt);
            CompatInventory state = CompatInventory.NewState();
            True("accept unique", new CompatAccept(state, null, "").Baseline.Id != new CompatAccept(state, null, "").Baseline.Id);
        }

        static void CheckPatterns()
        {
            True("like prefix", CompatNames.Like("fitemss05", "FITEMSS%") && !CompatNames.Like("xfitemss05", "fitemss%"));
            True("like suffix", CompatNames.Like("T1_extradefine", "%_extradefine")
                && !CompatNames.Like("T1Xextradefine", "%_extradefine"));
            True("like middle", CompatNames.Like("aXXbYYc", "a%b%c") && !CompatNames.Like("abc", "a%bb%c")
                && !CompatNames.Like("ab", "ab%b"));
            CompatScope old = Scope("abc%", "abc1", "table", "abc1.x", "int", "abc2", "table", "abc2.x", "int");
            Same("pattern members", "", Compare(old, Scope("abc%", "abc1", "table", "abc1.x", "int", "abc3", "table")));
            Same("pattern changed", "abc1.x changed", Compare(old, Scope("abc%", "abc1", "table", "abc1.x", "char")));
            CompatScope listed = Scope("abc%,abc2", "abc2", "table");
            Same("pattern listed", "abc2 removed", Compare(listed, Scope("abc%,abc2")));
        }

        // 基线写明不存在的对象：名单改成只有名字模式之后出现仍是差异，不自动记录，改回直接监控也一样。
        static void CheckExplicit()
        {
            CompatInventory baseline = Baseline(Scope("T1,abc1", "T1", "table"));
            CompatInventory recorded = null;
            CompatEval eval = Round(baseline, ref recorded, Scope("T1,abc%", "T1", "table", "abc1", "table"), "a", "ok");
            True("explicit absent", Text(eval.Changes) == "abc1 added" && CompatAdopt.Count(recorded) == 0);
            eval = Round(baseline, ref recorded, Scope("T1,abc1", "T1", "table", "abc1", "table"), "a", "ok");
            Same("explicit absent again", "abc1 added", Text(eval.Changes));
        }

        // 名字模式匹配过的对象改成写明监控：桥的名单变了不是差异；当时在不在一起记下，之后照它比较。
        static void CheckListed()
        {
            CompatInventory baseline = Baseline(Scope("abc%", "abc1", "table", "abc1.x", "int"));
            CompatInventory recorded = null;
            CompatScope gone = Scope("abc%,abc1");
            Same("listed absent", "", Text(Round(baseline, ref recorded, gone, "a", "ok").Changes));
            CompatInventory first = recorded;
            Same("listed absent again", "", Text(Round(baseline, ref recorded, gone, "a", "ok").Changes));
            True("listed once", recorded == first);
            CompatScope present = Scope("abc%,abc1", "abc1", "table", "abc1.x", "int");
            Same("listed appears", "abc1 added", Text(Round(baseline, ref recorded, present, "a", "ok").Changes));
            recorded = null;
            CompatScope changed = Scope("abc%,abc1", "abc1", "table", "abc1.x", "char", "abc1.y", "int");
            Same("listed changed", "abc1.x changed,abc1.y added", Text(Round(baseline, ref recorded, changed, "a", "ok").Changes));
            Same("listed drift stays", "abc1.x changed,abc1.y added",
                Text(Round(baseline, ref recorded, changed, "a", "ok").Changes));
            Same("listed present", "", Text(Round(baseline, ref recorded, present, "a", "ok").Changes));
            Same("listed removed", "abc1 removed", Text(Round(baseline, ref recorded, gone, "a", "ok").Changes));
            baseline = Baseline(Scope("abc%,abc1", "abc1", "table"));
            recorded = null;
            Same("listed accepted", "abc1 removed", Text(Round(baseline, ref recorded, gone, "a", "ok").Changes));
        }

        static void CheckUserColumns()
        {
            CompatScope old = Scope("T_extradefine", "T_extradefine", "table", "T_extradefine.a", "int", "T_extradefine.b", "int");
            CompatWatch watch = Watch("db:" + Db, old, Scope("T_extradefine", "T_extradefine", "table", "T_extradefine.a", "char",
                "T_extradefine.c", "int", "T_extradefine#trigger.t", "enabled x"));
            Same("user columns", "T_extradefine#trigger.t added,T_extradefine.a changed,T_extradefine.b removed", Text(watch.Changes));
            CompatParts fresh = (CompatParts)watch.Fresh["T_extradefine"];
            True("user column recorded", fresh.Count == 1 && fresh.ContainsKey(".c"));
            CompatInventory baseline = Baseline(old);
            CompatInventory recorded = null;
            CompatScope wider = Scope("T_extradefine", "T_extradefine", "table", "T_extradefine.a", "int", "T_extradefine.b", "int",
                "T_extradefine.c", "int");
            Round(baseline, ref recorded, wider, "a", "ok");
            CompatEval eval = Round(baseline, ref recorded, old, "a", "ok");
            Same("user column dropped", "T_extradefine.c removed", Text(eval.Changes));
        }

        // 视图定义变了、触发器新增或停用。
        static void CheckViews()
        {
            CompatScope old = Scope("V1,T1", "V1", "view", "V1#body", "h1", "V1.a", "int", "T1", "table", "T1#trigger.u", "enabled h");
            Same("view body", "T1#trigger.p added,T1#trigger.u changed,V1#body changed", Compare(old, Scope("V1,T1",
                "V1", "view", "V1#body", "h2", "V1.a", "int", "T1", "table", "T1#trigger.p", "enabled z", "T1#trigger.u", "disabled h")));
            CompatScope rebuilt = Scope("V1", "V1", "view", "V1#body", CompatFacts.NotCompared, "V1.a", "bigint");
            Same("view rebuilt", "V1.a changed", Compare(Scope("V1", "V1", "view", "V1#body", "h1", "V1.a", "int"), rebuilt));
        }

        static CompatScope Depends(string watched, params string[] deps)
        {
            CompatScope scope = Scope(watched, "V1", "view");
            Dictionary<string, object> map = new Dictionary<string, object>(CompatNames.Comparer);
            for (int i = 0; i + 1 < deps.Length; i += 2)
            {
                map[deps[i]] = deps[i + 1];
            }
            ((CompatParts)scope.Items["V1"])[CompatParts.Deps] = map;
            return scope;
        }

        // 依赖的对象变了、消失了：差异在依赖它的对象上，前后值只有不同的那几个；与依赖的对象是否直接监控无关；改回来就没有差异。
        static void CheckDepends()
        {
            CompatScope old = Depends("V1", "dbo.B1", "h1", "dbo.B2", "h2");
            CompatWatch watch = Watch("db:" + Db, old, Depends("V1", "dbo.b1", "h9", "dbo.B2", "h2"));
            Same("dep changed", "V1#deps changed", Text(watch.Changes));
            Dictionary<string, object> after = (Dictionary<string, object>)watch.Changes[0].After;
            True("dep named", after.Count == 1 && (string)((Dictionary<string, object>)watch.Changes[0].Before)["dbo.B1"] == "h1");
            Same("dep gone", "V1#deps changed", Compare(old, Depends("V1", "dbo.B1", "h1")));
            Same("dep rebuilt", "", Compare(old, Depends("V1", "dbo.B1", CompatFacts.NotCompared, "dbo.B2", "h2")));
            CompatScope both = Depends("V1,B1", "dbo.B1", "h1");
            both.Items["B1"] = CompatSelfTest.DbItems("B1", "view")["B1"];
            Same("dep list shrunk and dropped", "V1#deps changed", Compare(both, Depends("V1")));
            CompatInventory baseline = Baseline(Depends("V1"));
            CompatInventory recorded = null;
            Same("dep new", "V1#deps changed", Text(Round(baseline, ref recorded, Depends("V1", "dbo.B1", "h1"), "a", "ok").Changes));
            Same("dep reverted", "", Text(Round(baseline, ref recorded, Depends("V1"), "a", "ok").Changes));
        }

        // 不比较的定义后来可以比较了：记下第一次读到的，之后照它比较；又不能比较时不算差异，也不丢掉记录。
        static void CheckLearned()
        {
            CompatInventory baseline = Baseline(Rebuilt(CompatFacts.NotCompared, CompatFacts.NotCompared));
            CompatInventory recorded = null;
            Round(baseline, ref recorded, Rebuilt(CompatFacts.NotCompared, CompatFacts.NotCompared), "a", "ok");
            True("learn nothing", CompatAdopt.Count(recorded) == 0);
            Same("learn body", "", Text(Round(baseline, ref recorded, Rebuilt("h1", CompatFacts.NotCompared), "a", "ok").Changes));
            Same("learn dep", "", Text(Round(baseline, ref recorded, Rebuilt("h1", "d1"), "a", "ok").Changes));
            CompatInventory learned = recorded;
            Same("learned same", "", Text(Round(baseline, ref recorded, Rebuilt("h1", "d1"), "a", "ok").Changes));
            Same("learned suspended", "", Text(Round(baseline, ref recorded,
                Rebuilt(CompatFacts.NotCompared, CompatFacts.NotCompared), "a", "ok").Changes));
            CompatEval eval = Round(baseline, ref recorded, Rebuilt("h2", "d2"), "a", "ok");
            Same("learned compared", "V1#body changed,V1#deps changed", Text(eval.Changes));
            True("learned kept", recorded == learned && (string)eval.Changes[0].Before == "h1"
                && ((Dictionary<string, object>)eval.Changes[1].Before).Count == 1);
        }

        static CompatScope Rebuilt(string body, string dep)
        {
            CompatScope scope = Depends("V1", "dbo.B1", dep, "dbo.B2", "h2");
            ((CompatParts)scope.Items["V1"])[CompatParts.Body] = body;
            return scope;
        }

        static CompatScope Patches(params string[] rows)
        {
            SortedDictionary<string, object> items = CompatScope.NewItems();
            for (int i = 0; i + 2 < rows.Length; i += 3)
            {
                items["64|" + rows[i]] = CompatPatches.Row("U8 补丁", rows[i + 1], rows[i + 2], "20260101");
            }
            return CompatSelfTest.Scope("patches", items);
        }

        // 厂商配置只在比较时用：改配置不产生差异，也不丢掉已装条目；同名的不同产品各是一条。
        static void CheckVendors()
        {
            CompatScope old = Patches("p1", "va vb", "1", "p2", "vb", "2", "p3", "other", "1");
            Same("vendor same", "", Text(Watch("patches", old, old, "va", "vb").Changes));
            Same("vendor others", "", Text(Watch("patches", old, Patches("p1", "va vb", "1", "p2", "vb", "2", "p4", "other", "1"),
                "va", "vb").Changes));
            Same("vendor uninstall", "64|p1 removed", Text(Watch("patches", old, Patches("p2", "vb", "2"), "vb").Changes));
            Same("vendor off", "64|p1 removed", Text(Watch("patches", old, Patches(), "va").Changes));
            Same("vendor install", "64|p5 added", Text(Watch("patches", old, Patches("p1", "va vb", "1", "p5", "va", "1"),
                "va").Changes));
            Same("vendor version", "64|p1 changed", Text(Watch("patches", old, Patches("p1", "va vb", "1.1"), "va").Changes));
        }

        // 名字只有大小写不同就是同一条；内容变了照常列出。
        static void CheckCase()
        {
            CompatScope before = CompatSelfTest.Scope("components", CompatSelfTest.Items("Demo.Component", "x"));
            Same("case same", "", Text(Watch("components", before,
                CompatSelfTest.Scope("components", CompatSelfTest.Items("DEMO.Component", "x"))).Changes));
            CompatWatch watch = Watch("components", before,
                CompatSelfTest.Scope("components", CompatSelfTest.Items("DEMO.Component", "y")));
            True("case changed", Text(watch.Changes) == "DEMO.Component changed" && watch.Fresh.Count == 0);
            Same("case objects", "", Compare(Scope("T1", "T1", "table", "T1.cCode", "int"), Scope("t1", "t1", "table", "t1.CCODE", "int")));
        }

        static Dictionary<string, object> File(string mtime, string sha)
        {
            Dictionary<string, object> facts = new Dictionary<string, object>();
            facts["size"] = 1;
            facts["mtime_utc"] = mtime;
            facts["sha256"] = sha;
            return facts;
        }

        static CompatScope Eai(object value)
        {
            SortedDictionary<string, object> items = CompatScope.NewItems();
            items["a.xml"] = value;
            return CompatSelfTest.Scope("eai", items);
        }

        static string Files(CompatScope before, CompatScope now)
        {
            return Text(Watch("eai", before, now).Changes);
        }

        static void CheckFiles()
        {
            CompatScope old = Eai(File("2026-01-01T00:00:00Z", "aa"));
            Same("file touched", "", Files(old, Eai(File("2026-02-01T00:00:00Z", "aa"))));
            Same("file changed", "a.xml changed", Files(old, Eai(File("2026-01-01T00:00:00Z", "bb"))));
            Same("file missing", "a.xml changed", Files(old, Eai(CompatFacts.Missing("文件不存在"))));
        }

        // 没读到的条目：没有上次的不比较也不记录；有上次的沿用，已有的差异还在，原因可见。
        static void CheckUnread()
        {
            Dictionary<string, object> bad = new Dictionary<string, object>();
            bad["error"] = "IOException";
            CompatScope old = Eai(File("2026-01-01T00:00:00Z", "aa"));
            Same("unread skipped", "", Files(old, Eai(bad)));
            True("unread not recorded", Watch("eai", null, Eai(bad)).Fresh.Count == 0);
            True("unread then read", Watch("eai", Eai(bad), old).Fresh.Count == 1);
            CompatScope now = Eai(bad).After(Eai(File("2026-01-01T00:00:00Z", "bb")));
            Same("unread keeps drift", "a.xml changed", Files(old, now));
            Dictionary<string, object> kept = (Dictionary<string, object>)now.Items["a.xml"];
            True("unread reason", (string)kept["error"] == "IOException" && (string)kept["sha256"] == "bb");
            CompatScope sig = CompatSelfTest.Scope("signatures", CompatSelfTest.Items("x", "unknown", "y", "unknown"));
            sig = sig.After(CompatSelfTest.Scope("signatures", CompatSelfTest.Items("x", "missing")));
            Same("unread signature", "x added", Text(Watch("signatures", null, sig).Changes));
        }

        // 只有摘要没算出来：读到的部分照常比较；接受基线时留下读到的部分，摘要沿用上次或原来的并列出，没有参照的也列出。
        static void CheckPartial()
        {
            Dictionary<string, object> partial = new Dictionary<string, object>();
            partial["assembly"] = "B";
            partial["error"] = "IOException";
            Dictionary<string, object> full = File("2026-01-01T00:00:00Z", "aa");
            full["assembly"] = "A";
            CompatScope old = Eai(full);
            CompatScope now = Eai(partial).After(old);
            Dictionary<string, object> value = (Dictionary<string, object>)now.Items["a.xml"];
            True("partial fields", (string)value["assembly"] == "B" && (string)value["sha256"] == "aa");
            Same("partial compared", "a.xml changed", Files(old, now));
            Same("partial first", "a.xml changed", Files(old, Eai(partial)));
            CompatInventory state = CompatInventory.NewState();
            state.Sections["eai"] = Eai(partial);
            CompatInventory baseline = Baseline(null);
            CompatAccept accept = new CompatAccept(state, baseline, "");
            True("partial no reference", accept.Unread[0] == "eai a.xml" && accept.Kept.Count == 0
                && accept.Baseline.Sections["eai"].Items["a.xml"] == partial);
            Dictionary<string, object> later = File("2026-01-01T00:00:00Z", "cc");
            later["assembly"] = "C";
            Same("partial metadata kept", "a.xml changed", Files(accept.Baseline.Sections["eai"], Eai(later)));
            state.Recorded.Id = baseline.Id;
            state.Recorded.Sections["eai"] = old;
            accept = new CompatAccept(state, baseline, "");
            True("partial reference kept", accept.Kept[0] == "eai a.xml" && accept.Unread.Count == 0
                && IsMixed(accept.Baseline.Sections["eai"].Items["a.xml"]));
            state.Sections["eai"] = now;
            accept = new CompatAccept(state, null, "");
            True("partial carried listed", accept.Kept.Count == 1 && accept.Kept[0] == "eai a.xml" && accept.Unread.Count == 0
                && IsMixed(accept.Baseline.Sections["eai"].Items["a.xml"]));
            state.Sections["eai"] = old;
            accept = new CompatAccept(state, baseline, "");
            True("partial read again", accept.Kept.Count == 0 && accept.Unread.Count == 0);
        }

        // 这次读到的程序集名，上次的摘要。
        static bool IsMixed(object value)
        {
            Dictionary<string, object> facts = (Dictionary<string, object>)value;
            return (string)facts["assembly"] == "B" && (string)facts["sha256"] == "aa";
        }

        static void True(string name, bool ok)
        {
            CompatSelfTest.True("watch " + name, ok);
        }

        static void Same(string name, string want, string got)
        {
            CompatSelfTest.Same("watch " + name + "：" + got, want, got);
        }
    }
}
