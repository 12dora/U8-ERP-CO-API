using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;

namespace U8Co
{
    // 全机串行锁：本机所有桥进程（正式桥 + 每个测试账套一个）经 U8ApiComBroker 调 U8 API 框架（生产订单 MOrder*、物料清单 Bom*）时，
    // 整段 Connect →（填参数 / 实体）→ InvokeApi → Disconnect / Final 都在这把锁里，同一时刻全机只有一段在 U8MPool 里跑。
    // 原因（docs/u8-notes.md「U8MPool 是全机共用的一个进程」）：这些 API 都在全机唯一的 U8MPool.exe 里执行，U8MPool 把登录和数据库连接
    // 放在进程级静态变量里（UAPMetaDbAccessor 连接串、ConnectionPool.GetConnection(token) 不加锁地遍历所有线程、Cryptography.LoginInfo），
    // 不区分调用方；实测两个账套并发修改各自的生产订单报「指定的生产订单[单号:…]数据不存在」，修改与删除并发时 InvokeApi 永远不返回。
    // 一把锁管全机（不按操作员、账套分）：这些静态状态都不按操作员或账套区分，分开加锁仍会互相串。
    // 锁只包 U8MPool 交互；桥自己的 SQL（闸门、回读、重映射、恢复）在锁外，不让别的请求等我们的 SQL。
    // 不包：质量管理（QM，不经 U8ApiComBroker）；生产订单参照生单、子件增删改（MoGenU8 / MoCompU8）经 MOMExecutor 在桥进程里执行
    // （ThreadContext.SetLoginInfo 之后 IsRunAtServer → RealBFHelper），不进 U8MPool，不受这些静态变量影响。
    // 互斥量与线程绑定：取锁和放锁必须在同一条线程（调用方的 STA）上，用法是 using (U8PoolGate.Enter(ctx)) { … }。
    // 等待按请求剩余时间：最多到截止时刻前 WorkItem.MinStartMs（写入开始执行至少要剩的时间），等不到在调 U8 之前
    // 返回 503 busy_timeout（什么都没调，可以重试；API 补 Retry-After），不让 HTTP 线程先答 504。
    // 持有者进程死了（AbandonedMutexException）按已取得处理，写一行审计事件。
    // 本机之外的 U8 客户端仍可能同时调 U8MPool，桥只能串行自己的调用；卡住的 U8 调用一直占着锁，直到看门狗让进程退出（系统随之释放）。
    internal static class U8PoolGate
    {
        public const string Name = "Global\\u8co-u8mpool";
        const int SliceMs = 1000;
        // 等待超过这么久才在审计 detail 里记一笔，免得每个请求都多一段。
        const int NoteMs = 100;
        static readonly object Sync = new object();
        static IU8PoolLock _shared;
        // 建锁的工厂；自检（U8PoolGateSelfTest）不经这里，直接把自己的锁交给 Acquire。
        internal static Func<IU8PoolLock> Factory = OpenGlobal;

        public static IDisposable Enter(WorkContext ctx)
        {
            WorkItem item = ctx == null ? null : ctx.Item;
            return Acquire(Shared(), BudgetMs(item, DateTime.UtcNow.Ticks), item, Watchdog.Unhealthy);
        }

        // 等待预算：请求剩余时间减去开始执行 U8 调用至少要剩的时间；没有截止时刻时按写入最长排队时间。
        internal static int BudgetMs(WorkItem item, long nowTicks)
        {
            if (item == null || item.DeadlineUtcTicks == 0)
            {
                return WorkItem.HttpWaitMs - WorkItem.MinWriteStartMs;
            }
            long left = (item.DeadlineUtcTicks - nowTicks) / TimeSpan.TicksPerMillisecond - WorkItem.MinStartMs(item);
            if (left <= 0)
            {
                return 0;
            }
            return left > int.MaxValue ? int.MaxValue : (int)left;
        }

        // 先试一次不等；再分段等，每段之间看 stop（看门狗已判不健康就不再等）。等不到抛 503 busy_timeout。
        internal static IDisposable Acquire(IU8PoolLock lk, int budgetMs, WorkItem item, Func<bool> stop)
        {
            Stopwatch watch = Stopwatch.StartNew();
            bool got;
            try
            {
                got = WaitBounded(lk, budgetMs, stop);
            }
            catch (AbandonedMutexException)
            {
                // 互斥量已归本线程所有（持有者退出时没放），照常往下走。
                got = true;
                Abandoned(item);
            }
            if (!got)
            {
                throw Busy();
            }
            long waited = watch.ElapsedMilliseconds;
            if (waited >= NoteMs && item != null)
            {
                CoRows.Note(item, "U8MPool 等锁 " + waited + " ms");
            }
            return new Held(lk);
        }

        internal static BridgeException Busy()
        {
            return new BridgeException(503, "busy_timeout", "U8 生产制造服务正被其他请求占用，可以重试");
        }

        static bool WaitBounded(IU8PoolLock lk, int budgetMs, Func<bool> stop)
        {
            if (lk.Wait(0))
            {
                return true;
            }
            long until = DateTime.UtcNow.Ticks + (long)Math.Max(0, budgetMs) * TimeSpan.TicksPerMillisecond;
            while (stop == null || !stop())
            {
                int left = IdemFlow.RemainingMs(until);
                if (left <= 0)
                {
                    return false;
                }
                if (lk.Wait(Math.Min(left, SliceMs)))
                {
                    return true;
                }
            }
            return false;
        }

        static void Abandoned(WorkItem item)
        {
            Dictionary<string, object> fields = new Dictionary<string, object>();
            fields["lock"] = Name;
            if (item != null)
            {
                fields["path"] = item.Path ?? "";
                CoRows.Note(item, "U8MPool 锁的上一个持有者已退出，按已取得继续");
            }
            AuditEvent.Write("u8pool_lock_abandoned", fields);
        }

        // 第一次用时建（或打开）；失败不缓存，下次再试。
        static IU8PoolLock Shared()
        {
            lock (Sync)
            {
                if (_shared == null)
                {
                    _shared = Factory();
                }
                return _shared;
            }
        }

        // 已认证用户、SYSTEM、管理员都能同步和放锁，各桥的服务账户不同也能打开同一把。
        // 别的进程已建（我们没有全部权限）时按 Synchronize | Modify 打开；打开时它恰好被最后一个持有者关掉（不存在）就再建一次。
        // 其余任何失败（Global\ 下建不了又打不开、名字被非互斥量占着、IO 错误）写审计事件 u8pool_lock_failed 并报 500，
        // 不退回进程内或会话内的锁（那样各桥又各管各的，竞态回来）。
        static IU8PoolLock OpenGlobal()
        {
            MutexRights rights = MutexRights.Synchronize | MutexRights.Modify;
            try
            {
                MutexSecurity sec = new MutexSecurity();
                Allow(sec, WellKnownSidType.AuthenticatedUserSid, rights);
                Allow(sec, WellKnownSidType.LocalSystemSid, MutexRights.FullControl);
                Allow(sec, WellKnownSidType.BuiltinAdministratorsSid, MutexRights.FullControl);
                return CreateOrOpen(sec, rights, true);
            }
            catch (Exception ex)
            {
                throw OpenFailed(ex);
            }
        }

        static IU8PoolLock CreateOrOpen(MutexSecurity sec, MutexRights rights, bool retry)
        {
            try
            {
                bool created;
                return new MutexLock(new Mutex(false, Name, out created, sec));
            }
            catch (UnauthorizedAccessException)
            {
                try
                {
                    return new MutexLock(Mutex.OpenExisting(Name, rights));
                }
                catch (WaitHandleCannotBeOpenedException)
                {
                    if (!retry)
                    {
                        throw;
                    }
                    return CreateOrOpen(sec, rights, false);
                }
            }
        }

        internal static BridgeException OpenFailed(Exception ex)
        {
            Dictionary<string, object> fields = new Dictionary<string, object>();
            fields["lock"] = Name;
            fields["error"] = ex.GetType().Name + " " + (ex.Message ?? "");
            AuditEvent.Write("u8pool_lock_failed", fields);
            return new BridgeException(500, "internal", "无法建立 U8 生产制造服务的全机串行锁（" + Name + "）");
        }

        static void Allow(MutexSecurity sec, WellKnownSidType sid, MutexRights rights)
        {
            sec.AddAccessRule(new MutexAccessRule(new SecurityIdentifier(sid, null), rights, AccessControlType.Allow));
        }

        // 一次取得；Dispose 在取锁的同一条线程上放锁，重复 Dispose 无害。
        sealed class Held : IDisposable
        {
            IU8PoolLock _lock;

            public Held(IU8PoolLock lk)
            {
                _lock = lk;
            }

            public void Dispose()
            {
                IU8PoolLock lk = _lock;
                _lock = null;
                if (lk != null)
                {
                    lk.Release();
                }
            }
        }
    }

    // 锁的最小接口（自检可换成进程内的锁）。Wait 在持有者退出未放锁时抛 AbandonedMutexException（此时已取得）。
    internal interface IU8PoolLock
    {
        bool Wait(int ms);
        void Release();
    }

    internal sealed class MutexLock : IU8PoolLock
    {
        readonly Mutex _mutex;

        public MutexLock(Mutex mutex)
        {
            _mutex = mutex;
        }

        public bool Wait(int ms)
        {
            return _mutex.WaitOne(ms);
        }

        public void Release()
        {
            _mutex.ReleaseMutex();
        }
    }
}
