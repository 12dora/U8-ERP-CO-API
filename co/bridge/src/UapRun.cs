using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;

namespace U8Co
{
    // reports/uap/run：在操作员的登录上跑 U8 报表组件（写线程池，要登录对象），结果复制到桥自己的 tempdb 表后分页返回。
    // 护栏：同一调用方 + 账套并发 1（含翻页）、组件执行每分钟上限、时间预算、稀缺产品包登录即用即退、只读账套只放行已验证的组件。
    internal static class UapRun
    {
        sealed class Timing
        {
            // 本次运行起点（UTC 刻度），时间预算从这里算。
            public long Start;
            public long LoginWait;
            // 下一页游标里的请求摘要：第一页按本次请求算，翻页沿用传入游标里的。
            public string CursorKey;
            public long GetSql;
            public long Read;
            public string Where;
            public Dictionary<string, object> ReadonlyCheck;
        }

        public static ApiResult Run(WorkContext ctx)
        {
            UapArgs a = UapReq.Parse(UapReq.RunName, ctx.Item.Body);
            string key = UapGuard.Enter(UapGuard.KeyOf(ctx.Item));
            try
            {
                UapRegistry.DropLeftovers(ctx.Conn);
                UapCache.Sweep(DateTime.UtcNow.Ticks);
                return a.After != null ? NextPage(ctx, a) : First(ctx, a, key);
            }
            finally
            {
                UapGuard.Leave(key);
            }
        }

        static string Owner(WorkItem item)
        {
            return item.Acc + "|" + item.Year + "|" + (item.Operator ?? "").ToLowerInvariant();
        }

        static ApiResult First(WorkContext ctx, UapArgs a, string guardKey)
        {
            Timing t = new Timing();
            t.LoginWait = (long)(DateTime.UtcNow - ctx.Item.Started).TotalMilliseconds;
            t.Start = DateTime.UtcNow.Ticks;
            t.CursorKey = UapFilters.RequestKey(a.Report, a.View, a.Filters);
            UapSpec spec = UapCatalog.Load(ctx, a);
            if (!UapCatalog.Runnable(spec.Report))
            {
                throw new BridgeException(422, "report_not_runnable", "该报表没有可调用的报表组件，不能通过接口运行");
            }
            if (BridgeConfig.IsReadOnlyAccount(ctx.Config, ctx.Item.Acc) && !UapConfig.Verified(spec.Report.ClassName))
            {
                throw new BridgeException(403, "report_not_verified", "只读账套上只开放已验证不写账套库的报表组件");
            }
            List<UapValue> values = UapFilters.Normalize(spec.Items, a.Filters);
            WorkItem item = ctx.Item;
            string cacheKey = UapFilters.CacheKey(new string[] { item.Acc, item.Year, Owner(item), spec.Report.Id, spec.View.Id }, values);
            UapEntry hit = a.VerifyReadonly ? null : UapCache.Find(cacheKey, DateTime.UtcNow.Ticks);
            if (hit != null)
            {
                return Serve(ctx, a, hit, 0, true, t);
            }
            UapGuard.Count(guardKey, UapConfig.Current.RatePerMinute, DateTime.UtcNow.Ticks);
            UapEntry entry = Execute(ctx, a, spec, values, cacheKey, t);
            return Serve(ctx, a, entry, 0, false, t);
        }

        static ApiResult NextPage(WorkContext ctx, UapArgs a)
        {
            Timing t = new Timing();
            t.LoginWait = (long)(DateTime.UtcNow - ctx.Item.Started).TotalMilliseconds;
            string[] parts = Reports.Uncursor(a.After, 3);
            CheckCursor(a, parts[1]);
            t.CursorKey = parts[1];
            int rn;
            if (!int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out rn) || rn < 0)
            {
                throw GlReq.Bad("after 游标无效", "after");
            }
            UapEntry e = UapCache.ByCursor(parts[0], Owner(ctx.Item), DateTime.UtcNow.Ticks);
            if (e == null)
            {
                throw new BridgeException(400, "cursor_expired", "结果已过期，请不带 after 重新运行", "after");
            }
            try
            {
                RequireAgain(ctx, e);
            }
            catch
            {
                UapCache.Release(e, false);
                throw;
            }
            return Serve(ctx, a, e, rn, false, t);
        }

        // 只带 after 的翻页不核对条件；带了 report / view / filters 的须与第一页一致（verify_readonly 不参与）。
        internal static void CheckCursor(UapArgs a, string key)
        {
            bool bare = a.Report == null && a.View == null && a.Filters.Count == 0;
            if (!bare && key != UapFilters.RequestKey(a.Report, a.View, a.Filters))
            {
                throw new BridgeException(400, "cursor_mismatch", "翻页时 report、view、filters 须与第一页一致", "after");
            }
        }

        // 翻页时再核一次查询功能号与视图功能号（权限快照可能已刷新）。
        static void RequireAgain(WorkContext ctx, UapEntry e)
        {
            UapAuth.Require(PermCheck.Of(ctx), e.Report, e.View);
        }

        // 跑组件、复制结果、取列、去掉不可见列，登记进缓存（占用计数已加 1）。
        static UapEntry Execute(WorkContext ctx, UapArgs a, UapSpec spec, List<UapValue> values, string cacheKey, Timing t)
        {
            U8Session own = null;
            try
            {
                Stopwatch sw = Stopwatch.StartNew();
                own = UapLogin.ForReport(ctx, spec.Report.Sub);
                t.LoginWait += sw.ElapsedMilliseconds;
                object login = own != null ? own.Login : ctx.Session.Login;
                UapCall c = CallOf(ctx, spec, values, login);
                string table = Produce(ctx, a, c, login, t);
                return Register(ctx, spec, cacheKey, table, login);
            }
            finally
            {
                if (own != null)
                {
                    own.Dispose();
                }
            }
        }

        static UapCall CallOf(WorkContext ctx, UapSpec spec, List<UapValue> values, object login)
        {
            string ole = Values.Text(ComUtil.Get(login, "UfDbName"));
            UapCall c = new UapCall();
            c.Report = spec.Report;
            c.ViewId = spec.View.Id;
            c.Acc = ctx.Item.Acc;
            c.User = ctx.Item.Operator;
            c.MetaConn = UapConn.NetString(ole, AccountCopyData.Current.FormatMetaDb(ctx.Item.Acc));
            c.DataConn = UapConn.NetString(ole, null);
            c.Values = values;
            c.Conn = ctx.Conn;
            c.RawOle = ole;
            c.Password = UapConn.PasswordOf(ole);
            return c;
        }

        // GetSql → （可选）只读核对 → 复制到桥的表 → 删组件表。超出时间预算时丢弃结果，504。
        static string Produce(WorkContext ctx, UapArgs a, UapCall c, object login, Timing t)
        {
            int budget = UapConfig.Current.TimeBudgetSeconds;
            // 元数据、登录已用完预算时不再跑组件。
            Left(t.Start, budget);
            UapSnap before = a.VerifyReadonly ? UapReadonly.Snap(ctx.Conn) : null;
            Stopwatch sw = Stopwatch.StartNew();
            UapOutcome o = UapEngine.Run(login, ctx.Config.U8Home, c, UapConfig.Current.DebugWhere);
            t.GetSql = sw.ElapsedMilliseconds;
            t.Where = o.Where;
            string dst = UapTable.NewName();
            try
            {
                // 先登记再建表：复制中途进程被杀，表名也在名单里，重启后删掉。
                UapRegistry.Reserve(dst);
                if (before != null)
                {
                    t.ReadonlyCheck = UapReadonly.Result(before, UapReadonly.Snap(ctx.Conn));
                }
                int left = Left(t.Start, budget);
                UapTable.Copy(ctx.Conn, o.Table, dst, left);
                Left(t.Start, budget);
                CoRows.Note(ctx.Item, "uap_getsql_ms=" + t.GetSql.ToString(CultureInfo.InvariantCulture));
                return dst;
            }
            catch
            {
                SafeDrop(ctx.Conn, dst);
                throw;
            }
            finally
            {
                UapTable.DropComponent(o.Table, c);
            }
        }

        // 预算剩余秒数；用完抛 504。
        static int Left(long start, int budget)
        {
            long left = budget - (DateTime.UtcNow.Ticks - start) / TimeSpan.TicksPerSecond;
            if (left <= 0)
            {
                throw Late();
            }
            return (int)left;
        }

        static BridgeException Late()
        {
            return new BridgeException(504, "report_timeout", "报表运行超出时间预算，请缩小过滤范围后重试");
        }

        static UapEntry Register(WorkContext ctx, UapSpec spec, string cacheKey, string table, object login)
        {
            try
            {
                UapEntry e = new UapEntry();
                e.Token = Guid.NewGuid().ToString("N");
                e.Key = cacheKey;
                e.Owner = Owner(ctx.Item);
                e.Table = table;
                e.ConnString = AdoXml.ConnectionString(ctx.Session.Login, ctx.Config);
                e.Total = CountOf(ctx.Conn, table);
                e.Columns = UapTable.Columns(ctx.Conn, table);
                Captions(e.Columns, UapMeta.Captions(ctx.Conn, ctx.Item.Acc, spec.View.Id));
                e.Masked = UapAuth.Apply(e.Columns, UapAuth.Denied(login, spec.View.Id, ctx.Item.Operator));
                e.Report = spec.Report;
                e.ViewId = spec.View.Id;
                e.View = spec.View;
                e.FunctionId = UapAuth.FunctionId(spec.Report, spec.View);
                e.Expires = DateTime.UtcNow.AddMinutes(UapConfig.Current.CacheMinutes).Ticks;
                UapCache.Add(e);
                return e;
            }
            catch
            {
                SafeDrop(ctx.Conn, table);
                throw;
            }
        }

        static int CountOf(object conn, string table)
        {
            int n;
            string text = Rows.Scalar(conn, "SELECT CONVERT(varchar(20), COUNT(*)) AS n FROM " + UapTable.Checked(table), null);
            return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out n) ? n : 0;
        }

        static void Captions(List<UapColumn> cols, List<string[]> captions)
        {
            Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < captions.Count; i++)
            {
                if (!map.ContainsKey(captions[i][0]) && captions[i][1] != null)
                {
                    map[captions[i][0]] = captions[i][1];
                }
            }
            for (int i = 0; i < cols.Count; i++)
            {
                string caption;
                cols[i].Caption = map.TryGetValue(cols[i].Name, out caption) ? caption : null;
            }
        }

        static void SafeDrop(object conn, string table)
        {
            try
            {
                UapTable.Drop(conn, table);
            }
            catch (Exception)
            {
                // 删不掉的留在名单里，下次启动后再删。
                return;
            }
            UapRegistry.Dropped(table);
        }

        static ApiResult Serve(WorkContext ctx, UapArgs a, UapEntry e, int afterRn, bool cacheHit, Timing t)
        {
            bool last = false;
            try
            {
                Stopwatch sw = Stopwatch.StartNew();
                UapPage page = UapTable.Page(ctx.Conn, e.Table, e.Columns, afterRn, a.Limit);
                t.Read = sw.ElapsedMilliseconds;
                // 只在多页结果读完时删表；一页就能读完的结果留到到期，供同条件重跑命中缓存。
                last = afterRn > 0 && !page.More;
                Dictionary<string, object> body = UapRunJson.Body(e, page, cacheHit);
                body["next"] = page.More ? Reports.Cursor(e.Token, t.CursorKey, page.LastRn.ToString(CultureInfo.InvariantCulture))
                    : null;
                body["timing"] = UapRunJson.TimingJson(t.LoginWait, t.GetSql, t.Read);
                UapRunJson.Extras(body, t.Where, t.ReadonlyCheck);
                CoRows.Note(ctx.Item, "uap_report=" + e.Report.Id + " rows=" + page.Rows.Count.ToString(CultureInfo.InvariantCulture)
                    + " cache_hit=" + (cacheHit ? "1" : "0"));
                return ApiResult.Ok(body);
            }
            finally
            {
                UapCache.Release(e, last);
            }
        }
    }
}
