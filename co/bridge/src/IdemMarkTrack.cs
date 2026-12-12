using System;
using System.Collections.Generic;
using System.Threading;

namespace U8Co
{
    // 本进程里排队或正在执行的带键请求（idempotency/status 的 in_flight），以及 status 正在核对（可能写 fenced）的键。
    // 两者在同一把锁（TrackGate）里互斥：status 登记核对（EnterFence）时同键没有在跑；之后同键的写请求在 Track 里等核对结束
    // （至多 FenceWaitMs），再由 IdemMark.Start 看到 fenced 而 409。这样「判定没有执行并封存」和「同键开始执行」不会交错。
    // IdemFlow 入队前登记；排队中（未过截止时刻）或执行中算在跑，结束、放弃、过了排队截止的在下次查询时清掉。
    internal static partial class IdemMark
    {
        // 等 status 核对结束的上限（另不超过本请求的截止时刻）：等不到就 503 busy_timeout，不开始执行。
        const int FenceWaitMs = 60000;

        static readonly object TrackGate = new object();
        static readonly List<WorkItem> Tracked = new List<WorkItem>();
        static readonly Dictionary<string, int> Fencing = new Dictionary<string, int>(StringComparer.Ordinal);

        // deadlineTicks：本请求的截止时刻（UTC ticks），等核对不超过它。
        public static void Track(WorkItem item, long deadlineTicks)
        {
            if (item == null || item.Idem == null)
            {
                return;
            }
            string id = TrackId(item.Idem.Caller, item.Acc, item.Idem.Key);
            lock (TrackGate)
            {
                if (!WaitFence(id, deadlineTicks))
                {
                    throw new BridgeException(503, "busy_timeout", "同一幂等键正在核对执行状态，请求没有执行，请稍后重试");
                }
                Sweep(null, null, null);
                Tracked.Add(item);
            }
        }

        // 调用方持有 TrackGate。核对结束（或本来就没有）返回 true；到上限仍在核对返回 false。
        static bool WaitFence(string id, long deadlineTicks)
        {
            long deadline = Math.Min(deadlineTicks, DateTime.UtcNow.Ticks + FenceWaitMs * TimeSpan.TicksPerMillisecond);
            while (Fencing.ContainsKey(id))
            {
                int left = IdemFlow.RemainingMs(deadline);
                if (left <= 0)
                {
                    return false;
                }
                Monitor.Wait(TrackGate, left);
            }
            return true;
        }

        public static bool Running(string caller, string acc, string key)
        {
            lock (TrackGate)
            {
                return Sweep(caller, acc, key);
            }
        }

        // idempotency/status：本进程没有在跑这个键时登记「正在核对」并返回 true（必须配一次 LeaveFence）；在跑返回 false。
        public static bool EnterFence(string caller, string acc, string key)
        {
            lock (TrackGate)
            {
                if (Sweep(caller, acc, key))
                {
                    return false;
                }
                string id = TrackId(caller, acc, key);
                int n;
                Fencing.TryGetValue(id, out n);
                Fencing[id] = n + 1;
                return true;
            }
        }

        public static void LeaveFence(string caller, string acc, string key)
        {
            lock (TrackGate)
            {
                string id = TrackId(caller, acc, key);
                int n;
                if (Fencing.TryGetValue(id, out n))
                {
                    if (n <= 1)
                    {
                        Fencing.Remove(id);
                    }
                    else
                    {
                        Fencing[id] = n - 1;
                    }
                }
                Monitor.PulseAll(TrackGate);
            }
        }

        // 自检用：清空登记（--selftest 里别的检查留下的项不影响判定）。
        internal static void ResetTrack()
        {
            lock (TrackGate)
            {
                Tracked.Clear();
                Fencing.Clear();
                Monitor.PulseAll(TrackGate);
            }
        }

        internal static bool FencingNow(string caller, string acc, string key)
        {
            lock (TrackGate)
            {
                return Fencing.ContainsKey(TrackId(caller, acc, key));
            }
        }

        static string TrackId(string caller, string acc, string key)
        {
            return (caller ?? IdemReq.DirectCaller) + "\n" + (acc ?? "") + "\n" + (key ?? "");
        }

        // 清掉不在跑的登记，顺带看有没有同键的（key 为 null 时只清理）。调用方持有 TrackGate。
        static bool Sweep(string caller, string acc, string key)
        {
            long now = DateTime.UtcNow.Ticks;
            bool found = false;
            for (int i = Tracked.Count - 1; i >= 0; i--)
            {
                WorkItem item = Tracked[i];
                if (item == null || item.Idem == null || !Live(item, now))
                {
                    Tracked.RemoveAt(i);
                    continue;
                }
                found = found || (key != null && Same(item, caller, acc, key));
            }
            return found;
        }

        // 截止时刻还没设（IdemFlow.Lead 入队前才设）的排队项也算在跑；入队失败的由 Lead 标成 Abandoned。
        internal static bool Live(WorkItem item, long now)
        {
            int phase = Thread.VolatileRead(ref item.Phase);
            if (phase == WorkItem.Running)
            {
                return true;
            }
            return phase == WorkItem.Queued && (item.DeadlineUtcTicks == 0 || now <= item.DeadlineUtcTicks);
        }

        static bool Same(WorkItem item, string caller, string acc, string key)
        {
            return string.Equals(TrackId(item.Idem.Caller, item.Acc, item.Idem.Key), TrackId(caller, acc, key), StringComparison.Ordinal);
        }
    }
}
