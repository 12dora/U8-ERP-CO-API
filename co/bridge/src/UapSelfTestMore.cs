using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的通用报表（UAP）第二部分：护栏（并发、每分钟上限）、稀缺产品包、功能与视图权限、字段权限串、
    // 结果缓存与遗留表名单、uapReports 配置、连接串改写与消息清理。
    internal static class UapSelfTestMore
    {
        const long Sec = TimeSpan.TicksPerSecond;

        public static void Run()
        {
            CheckRate();
            CheckScarce();
            CheckAuth();
            CheckColAuth();
            CheckViewPick();
            CheckCache();
            CheckConfig();
            CheckText();
        }

        static void CheckRate()
        {
            UapGuard.ResetForTest();
            long t0 = 1000L * Sec;
            for (int i = 0; i < 6; i++)
            {
                UapGuard.Count("801|c:a", 6, t0 + i * Sec);
            }
            BridgeException ex = UapSelfTest.Catch(delegate { UapGuard.Count("801|c:a", 6, t0 + 10 * Sec); });
            Expect("rate limited", ex != null);
            Expect("rate limited detail", UapSelfTest.All(ex.Status == 429, ex.Code == "rate_limited",
                (int)ex.Detail["retry_after_seconds"] == 50));
            UapGuard.Count("801|c:b", 6, t0 + 10 * Sec);
            UapGuard.Count("801|c:a", 6, t0 + 61 * Sec);
            string k = UapGuard.Enter("801|c:a");
            UapSelfTest.Refuses("concurrency", "rate_limited", delegate { UapGuard.Enter("801|c:a"); });
            UapGuard.Leave(k);
            UapGuard.Leave(UapGuard.Enter("801|c:a"));
            WorkItem item = new WorkItem();
            item.Acc = "801";
            item.Operator = "op001";
            Expect("guard key operator", UapGuard.KeyOf(item) == "801|o:op001");
            item.Caller = "app:client";
            Expect("guard key caller", UapGuard.KeyOf(item) == "801|c:app:client");
            UapGuard.ResetForTest();
        }

        static void CheckScarce()
        {
            string[] packs = new string[] { "HK" };
            Dictionary<string, LicensePack> none = new Dictionary<string, LicensePack>();
            Expect("scarce fallback", UapSelfTest.All(UapGuard.IsScarce("CA", packs, none),
                UapGuard.IsScarce("ca", packs, null), !UapGuard.IsScarce("IA", packs, none),
                !UapGuard.IsScarce("CA", new string[0], none)));
            Dictionary<string, LicensePack> live = new Dictionary<string, LicensePack>();
            LicensePack hm = new LicensePack();
            hm.Modules.Add("MO");
            live["HM"] = hm;
            LicensePack hk = new LicensePack();
            hk.Modules.Add("XX");
            live["HK"] = hk;
            Expect("scarce live", UapSelfTest.All(UapGuard.IsScarce("MO", new string[] { "HM" }, live),
                UapGuard.IsScarce("XX", packs, live), !UapGuard.IsScarce("CA", packs, live)));
        }

        static void CheckAuth()
        {
            UapReport r = new UapReport();
            r.Id = "SA[__]示例";
            r.Name = "示例报表";
            r.AuthPrefix = "SA040405";
            UapView v = new UapView();
            v.Id = "v1";
            v.AuthPrefix = "SA040405";
            v.ViewIndex = "01";
            PermContext p = new PermContext();
            UapSelfTest.Refuses("no func", "no_permission", delegate { UapAuth.Require(p, r, v); });
            p.Funcs.Add("SA040405_01");
            UapSelfTest.Refuses("no view", "no_permission", delegate { UapAuth.Require(p, r, v); });
            p.Funcs.Add("SA04040501");
            UapAuth.Require(p, r, v);
            UapView v77 = new UapView();
            v77.AuthPrefix = "IA3004";
            v77.ViewIndex = "77";
            PermContext q = new PermContext();
            q.Funcs.Add("IA300401");
            Expect("view 77 rule", UapSelfTest.All(UapAuth.ViewAllowed(q, v77), !UapAuth.ViewAllowed(new PermContext(), v77)));
            PermContext boss = new PermContext();
            boss.Supervisor = true;
            UapReport guid = new UapReport();
            guid.AuthPrefix = "IA[__]00000000-0000-0000-0000-000000000000_001";
            UapAuth.Require(boss, guid, null);
            UapSelfTest.Refuses("guid prefix needs exact id", "no_permission", delegate { UapAuth.Require(p, guid, null); });
            UapReport bare = new UapReport();
            UapSelfTest.Refuses("no prefix", "no_permission", delegate { UapAuth.Require(p, bare, null); });
            bare.AuthControl = false;
            UapAuth.Require(new PermContext(), bare, null);
            List<UapView> views = new List<UapView> { v, v77 };
            Expect("visible views", UapSelfTest.All(UapAuth.Visible(p, r, views).Count == 1,
                UapAuth.Visible(boss, r, views).Count == 2));
            List<UapView> list = new List<UapView> { View("a"), View("b") };
            UapMeta.MarkDefault(list, "B");
            Expect("default view", UapSelfTest.All(!list[0].Default, list[1].Default, UapMeta.PickView(list, null).Id == "b",
                UapMeta.PickView(list, "A").Id == "a"));
            UapSelfTest.Refuses("unknown view", "bad_request", delegate { UapMeta.PickView(list, "c"); });
            UapSelfTest.Refuses("no views", "report_not_runnable", delegate { UapMeta.PickView(new List<UapView>(), null); });
        }

        static UapView View(string id)
        {
            UapView v = new UapView();
            v.Id = id;
            return v;
        }

        static void CheckColAuth()
        {
            HashSet<string> denied = UapAuth.Parse(" 发货金额本币 ,cdefine1,,");
            Expect("col parse", UapSelfTest.All(denied.Count == 2, denied.Contains("CDEFINE1"), UapAuth.Parse(null).Count == 0));
            List<UapColumn> cols = new List<UapColumn>
            {
                UapSelfTest.Col("发货数量", "number"), UapSelfTest.Col("发货金额本币", "number"), UapSelfTest.Col("cDefine1", "string")
            };
            List<string> gone = UapAuth.Apply(cols, denied);
            Expect("col apply", UapSelfTest.All(cols.Count == 1, cols[0].Name == "发货数量", gone.Count == 2, gone[0] == "发货金额本币"));
            Expect("col none", UapSelfTest.All(UapAuth.Apply(cols, new HashSet<string>()).Count == 0, cols.Count == 1));
            Expect("col request", UapAuth.Request("a'b<c") == "<u8ColAuth cBusObId='a&apos;b&lt;c' cFuncId='N'/>");
        }

        // 没指定视图时在有权的视图里选；指定了无权视图 403；取不到权限时不放行。
        static void CheckViewPick()
        {
            UapReport r = new UapReport();
            r.AuthPrefix = "R";
            UapView v1 = View("v1");
            v1.AuthPrefix = "R";
            v1.ViewIndex = "01";
            v1.Default = true;
            UapView v2 = View("v2");
            v2.AuthPrefix = "R";
            v2.ViewIndex = "02";
            List<UapView> all = new List<UapView> { v1, v2 };
            PermContext p = new PermContext();
            p.Funcs.Add("R_01");
            p.Funcs.Add("R02");
            List<UapView> visible = UapAuth.Visible(p, r, all);
            Expect("pick visible", object.ReferenceEquals(UapCatalog.ChooseView(all, visible, null), v2));
            UapView asked = UapCatalog.ChooseView(all, visible, "v1");
            UapSelfTest.Refuses("asked view denied", "no_permission", delegate { UapAuth.Require(p, r, asked); });
            UapSelfTest.Refuses("no perm context", "no_permission", delegate { UapAuth.Require(null, r, v2); });
            Expect("no perm context views", UapAuth.Visible(null, r, all).Count == 0);
            List<UapColumn> cols = UapCatalog.CaptionColumns(new List<string[]>
            {
                new string[] { "cInvCode", "存货编码" }, new string[] { "CINVCODE", "重复" }, new string[] { "iPrice", "单价" }
            });
            List<string> masked = UapAuth.Apply(cols, UapAuth.Parse("iprice"));
            Expect("describe columns masked", UapSelfTest.All(cols.Count == 1, cols[0].Caption == "存货编码", masked.Count == 1));
        }

        static void CheckCache()
        {
            UapRegistry.Offline = true;
            UapRegistry.ResetForTest();
            UapCache.ResetForTest();
            List<string> dropped = new List<string>();
            UapCache.DropHook = delegate(string cs, string table) { dropped.Add(table); };
            try
            {
                long now = DateTime.UtcNow.Ticks;
                CheckReaders(now, dropped);
                CheckExpiry(now, dropped);
                CheckRegistry();
            }
            finally
            {
                UapCache.DropHook = null;
                UapCache.ResetForTest();
                UapRegistry.ResetForTest();
                UapRegistry.Offline = false;
            }
        }

        // 两个读者共用一张表：最后一页送出时另一个还在读，不删；最后一个读者用完才删。
        static void CheckReaders(long now, List<string> dropped)
        {
            UapEntry e = Entry("k1", "801|2026|op001", now + 600 * Sec);
            UapCache.Add(e);
            UapCache.Release(e, false);
            UapEntry hit = UapCache.Find("k1", now);
            Expect("cache hit", UapSelfTest.All(object.ReferenceEquals(hit, e), e.Busy == 1, UapCache.Find("k2", now) == null));
            Expect("cursor owner", UapCache.ByCursor(e.Token, "801|2026|op002", now) == null);
            UapEntry page = UapCache.ByCursor(e.Token, "801|2026|op001", now);
            UapCache.Release(page, true);
            Expect("last page waits for reader", UapSelfTest.All(dropped.Count == 0, e.Retiring, UapCache.Find("k1", now) == null));
            UapCache.Release(hit, false);
            Expect("last reader drops", UapSelfTest.All(dropped.Count == 1, dropped[0] == e.Table, !e.Retiring));
        }

        static void CheckExpiry(long now, List<string> dropped)
        {
            UapEntry old = Entry("k3", "o", now + 10 * Sec);
            UapCache.Add(old);
            UapCache.Release(old, false);
            Expect("expired not found", UapCache.Find("k3", now + 11 * Sec) == null);
            Expect("ttl sweep", UapSelfTest.All(UapCache.Sweep(now + 11 * Sec) == 1, dropped.Count == 2, UapCache.Count == 0));
            UapEntry busy = Entry("k4", "o", now + 10 * Sec);
            UapCache.Add(busy);
            Expect("ttl sweep busy waits", UapSelfTest.All(UapCache.Sweep(now + 11 * Sec) == 0, dropped.Count == 2, busy.Retiring));
            UapCache.Release(busy, false);
            Expect("ttl busy dropped on release", dropped.Count == 3);
        }

        static void CheckRegistry()
        {
            string a = UapTable.NewName();
            UapRegistry.Reserve(a);
            UapRegistry.Reserve("tempdb..UFTmpTable0001");
            Expect("registry reserve", UapRegistry.Count == 1);
            UapRegistry.Dropped(a);
            Expect("registry dropped", UapRegistry.Count == 0);
            string[] listed = new string[] { a, " " + a, "x", "tempdb..UFTmpTable0001", "tempdb..u8co_uap_x", "" };
            HashSet<string> mem = new HashSet<string> { "x" };
            List<string> orphans = UapRegistry.OrphanNames(listed, mem);
            Expect("orphans own only", UapSelfTest.All(orphans.Count == 1, orphans[0] == a));
        }

        static UapEntry Entry(string key, string owner, long expires)
        {
            UapEntry e = new UapEntry();
            e.Token = Guid.NewGuid().ToString("N");
            e.Key = key;
            e.Owner = owner;
            e.Table = UapTable.NewName();
            e.Expires = expires;
            return e;
        }

        static void CheckConfig()
        {
            UapSettings d = UapConfig.Parse(new Dictionary<string, object>());
            Expect("config defaults", UapSelfTest.All(!d.Enabled, d.RatePerMinute == 6, d.TimeBudgetSeconds == 60,
                d.CacheMinutes == 10, d.ScarcePacks.Length == 1, d.ScarcePacks[0] == "HK",
                d.ReadonlyVerifiedFamilies.Length == 4, !d.DebugWhere));
            Dictionary<string, object> m = new Dictionary<string, object>();
            m["enabled"] = true;
            m["ratePerMinute"] = 3;
            m["readonlyVerifiedFamilies"] = new object[] { "IARep.ClsWtInfo" };
            UapSettings s = UapConfig.Parse(m);
            Expect("config parse", UapSelfTest.All(s.Enabled, s.RatePerMinute == 3, s.ReadonlyVerifiedFamilies.Length == 1));
            Dictionary<string, object> bad = new Dictionary<string, object>();
            bad["nope"] = 1;
            Expect("config unknown", Throws(delegate { UapConfig.Parse(bad); }));
            Dictionary<string, object> big = new Dictionary<string, object>();
            big["timeBudgetSeconds"] = 200;
            Expect("config budget cap", Throws(delegate { UapConfig.Parse(big); }));
            Expect("config not object", Throws(delegate { UapConfig.Parse("x"); }));
            UapSettings keep = UapConfig.Current;
            UapConfig.Use(s);
            Expect("verified family", UapSelfTest.All(UapConfig.Verified("iarep.clswtinfo"),
                !UapConfig.Verified("SaleReport.ClsReportDaoConsignment")));
            UapConfig.Use(keep);
        }

        static void CheckText()
        {
            string ole = "Provider=SQLOLEDB;Data Source=198.51.100.10;User ID=u1;Password=\"p;w1\";Initial Catalog=UFDATA_801_2026";
            string net = UapConn.NetString(ole, "UFMeta_801");
            Expect("net string", UapSelfTest.All(Has(net, "Data Source=198.51.100.10"), Has(net, "Initial Catalog=UFMeta_801"),
                Has(net, "User ID=u1"), !Has(net, "Provider")));
            Expect("net password kept", UapSelfTest.All(UapConn.PasswordOf(ole) == "p;w1", UapConn.PasswordOf(net) == "p;w1"));
            Expect("net data db", UapConn.NetString(ole, null).IndexOf("Initial Catalog=UFDATA_801_2026", StringComparison.Ordinal) > 0);
            UapSelfTest.Refuses("net bad", "internal", delegate { UapConn.NetString("Data Source=x;Password=a;b", null); });
            UapCall c = new UapCall();
            c.MetaConn = net;
            c.RawOle = ole;
            c.Password = UapConn.PasswordOf(ole);
            string msg = UapText.Clean("连接失败 " + net + " | " + ole + " 口令 p;w1 password=abc;x", c);
            Expect("clean secrets", UapSelfTest.All(msg.IndexOf("u1", StringComparison.Ordinal) < 0,
                msg.IndexOf("abc", StringComparison.Ordinal) < 0, msg.IndexOf("p;w1", StringComparison.Ordinal) < 0,
                msg.IndexOf("w1", StringComparison.Ordinal) < 0));
            Expect("clean trims", UapText.Clean(new string('x', 500), null).Length == 300);
            Expect("failed code", UapSelfTest.All(UapText.Failed("", null).Code == "report_failed",
                UapText.Failed("", null).Status == 502));
        }

        static bool Has(string text, string part)
        {
            return text.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        static bool Throws(Action act)
        {
            try
            {
                act();
            }
            catch (InvalidOperationException)
            {
                return true;
            }
            return false;
        }

        static void Expect(string name, bool ok)
        {
            UapSelfTest.Expect(name, ok);
        }
    }
}
