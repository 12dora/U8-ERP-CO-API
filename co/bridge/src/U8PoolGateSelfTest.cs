using System;
using System.Threading;

namespace U8Co
{
    // --selftest 的 U8MPool 全机串行锁部分（U8PoolGate）：不建 Global\ 互斥量（mono 不一定支持），换成进程内无名 Mutex
    // 或假锁交给 Acquire。核对：同一线程取放、第二个等待者在放锁前一直等、等不到按 503 busy_timeout（码和文字）、
    // 看门狗不健康时不再等、持有者退出（AbandonedMutexException）按已取得、等待预算按请求截止时刻算。
    internal static class U8PoolGateSelfTest
    {
        public static void Run()
        {
            CheckBudget();
            CheckSameThread();
            CheckSecondWaiter();
            CheckTimeout();
            CheckStop();
            CheckAbandoned();
            CheckOpenFailed();
        }

        // 建锁失败（任何异常）统一成 500 internal 和固定文字，不把 CLR 原文外传。
        static void CheckOpenFailed()
        {
            BridgeException ex = U8PoolGate.OpenFailed(new System.IO.IOException("raw clr text"));
            Expect("gate open failed status", ex.Status == 500 && ex.Code == "internal");
            Expect("gate open failed text", ex.Message.IndexOf("raw clr text", StringComparison.Ordinal) < 0
                && ex.Message.IndexOf(U8PoolGate.Name, StringComparison.Ordinal) >= 0);
        }

        // 截止时刻 = 入队 + 75 秒时，刚开始执行最多等 45 秒；剩不到 MinWriteStartMs 时不等；没有截止时刻按 45 秒。
        static void CheckBudget()
        {
            long now = DateTime.UtcNow.Ticks;
            WorkItem item = new WorkItem();
            Expect("gate budget none", U8PoolGate.BudgetMs(item, now) == 45000 && U8PoolGate.BudgetMs(null, now) == 45000);
            item.DeadlineUtcTicks = now + 75000L * TimeSpan.TicksPerMillisecond;
            Expect("gate budget full", U8PoolGate.BudgetMs(item, now) == 45000);
            item.DeadlineUtcTicks = now + 20000L * TimeSpan.TicksPerMillisecond;
            Expect("gate budget late", U8PoolGate.BudgetMs(item, now) == 0);
            // 长任务（WaitMs 多 60 秒）的截止时刻也多 60 秒，开始执行要剩的时间同样多 60 秒，排队容忍度仍是 45 秒。
            item.WaitMs = WorkItem.HttpWaitMs + 60000;
            item.DeadlineUtcTicks = now + 135000L * TimeSpan.TicksPerMillisecond;
            Expect("gate budget long", U8PoolGate.BudgetMs(item, now) == 45000);
        }

        // 取得后同一线程放锁；放了以后别的线程能立刻取到；重复 Dispose 无害。
        static void CheckSameThread()
        {
            IU8PoolLock lk = new MutexLock(new Mutex(false));
            IDisposable held = U8PoolGate.Acquire(lk, 0, null, null);
            Expect("gate other blocked", !OtherGets(lk, 0));
            held.Dispose();
            held.Dispose();
            Expect("gate other after release", OtherGets(lk, 0));
        }

        // 第二个等待者（另一条线程，预算 5 秒）在放锁前一直等，放锁后取到。
        static void CheckSecondWaiter()
        {
            IU8PoolLock lk = new MutexLock(new Mutex(false));
            IDisposable held = U8PoolGate.Acquire(lk, 0, null, null);
            int got = 0;
            Thread t = new Thread(delegate()
            {
                using (U8PoolGate.Acquire(lk, 5000, null, null))
                {
                    Interlocked.Exchange(ref got, 1);
                }
            });
            t.IsBackground = true;
            t.Start();
            Thread.Sleep(300);
            Expect("gate waiter blocks", Interlocked.CompareExchange(ref got, 0, 0) == 0);
            held.Dispose();
            Expect("gate waiter joins", t.Join(5000));
            Expect("gate waiter got", Interlocked.CompareExchange(ref got, 0, 0) == 1);
        }

        // 预算 200 毫秒等不到：503 busy_timeout，文字固定，什么都没取到。
        static void CheckTimeout()
        {
            IU8PoolLock lk = new MutexLock(new Mutex(false));
            using (U8PoolGate.Acquire(lk, 0, null, null))
            {
                BridgeException ex = OtherFails(lk, 200, null);
                Expect("gate timeout thrown", ex != null);
                Expect("gate timeout status", ex.Status == 503 && ex.Code == "busy_timeout");
                Expect("gate timeout text", ex.Message == "U8 生产制造服务正被其他请求占用，可以重试");
            }
            Expect("gate free after timeout", OtherGets(lk, 0));
        }

        // 看门狗已判不健康：预算再长也不等。
        static void CheckStop()
        {
            IU8PoolLock lk = new MutexLock(new Mutex(false));
            using (U8PoolGate.Acquire(lk, 0, null, null))
            {
                DateTime start = DateTime.UtcNow;
                BridgeException ex = OtherFails(lk, 30000, delegate() { return true; });
                Expect("gate stop busy", ex != null && ex.Code == "busy_timeout");
                Expect("gate stop fast", (DateTime.UtcNow - start).TotalMilliseconds < 5000);
            }
        }

        // 持有者退出：Wait 抛 AbandonedMutexException，按已取得返回，审计 detail 记一笔，放锁照常。
        static void CheckAbandoned()
        {
            AbandonedLock lk = new AbandonedLock();
            WorkItem item = new WorkItem();
            IDisposable held = U8PoolGate.Acquire(lk, 1000, item, null);
            Expect("gate abandoned acquired", held != null);
            Expect("gate abandoned note", (item.Detail ?? "").IndexOf("已退出", StringComparison.Ordinal) >= 0);
            held.Dispose();
            Expect("gate abandoned released", lk.Released == 1);
        }

        static bool OtherGets(IU8PoolLock lk, int budgetMs)
        {
            bool ok = false;
            Thread t = new Thread(delegate()
            {
                try
                {
                    using (U8PoolGate.Acquire(lk, budgetMs, null, null))
                    {
                        ok = true;
                    }
                }
                catch (BridgeException)
                {
                    ok = false;
                }
            });
            t.Start();
            Expect("gate other joins", t.Join(10000));
            return ok;
        }

        static BridgeException OtherFails(IU8PoolLock lk, int budgetMs, Func<bool> stop)
        {
            BridgeException got = null;
            Thread t = new Thread(delegate()
            {
                try
                {
                    using (U8PoolGate.Acquire(lk, budgetMs, null, stop))
                    {
                    }
                }
                catch (BridgeException ex)
                {
                    got = ex;
                }
            });
            t.Start();
            Expect("gate fail joins", t.Join(10000));
            return got;
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException(name);
            }
        }

        // 第一次 Wait 模拟持有者退出（此时已归调用线程所有）。
        sealed class AbandonedLock : IU8PoolLock
        {
            public int Released;

            public bool Wait(int ms)
            {
                throw new AbandonedMutexException();
            }

            public void Release()
            {
                Released++;
            }
        }
    }
}
