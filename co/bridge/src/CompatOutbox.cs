using System;
using System.Collections.Generic;
using System.Threading;

namespace U8Co
{
    // 兼容性自检的 I/O 出口：审计事件与 latest.json 的写入先记在这里（只做内存操作），由 u8co-compat 线程在锁外写出
    // （命令行模式没有这个线程，由 CompatState 在调用线程上、锁外写出）。审计至多积压 64 条，满了丢最早的；
    // latest.json 只留最新的一份（不可变快照），每次写出时序列化。
    internal static class CompatOutbox
    {
        const int MaxEvents = 64;
        static readonly object Gate = new object();
        static readonly object FlushGate = new object();
        static readonly List<KeyValuePair<string, Dictionary<string, object>>> Events =
            new List<KeyValuePair<string, Dictionary<string, object>>>();
        static CompatInventory _save;
        static bool _saveClears;

        public static void Post(string name, Dictionary<string, object> fields)
        {
            if (fields == null)
            {
                return;
            }
            lock (Gate)
            {
                if (Events.Count >= MaxEvents)
                {
                    Events.RemoveAt(0);
                }
                Events.Add(new KeyValuePair<string, Dictionary<string, object>>(name, fields));
            }
        }

        // clears：这份清单来自一轮成功的服务器侧探测，写成功后 latest.json 的读取问题算已恢复。还没写出的那份带着这个标志时，
        // 取代它的新一份是在它之上改出来的（含修好的那轮），标志沿用。
        public static void Save(CompatInventory inv, bool clears)
        {
            lock (Gate)
            {
                _saveClears = clears || (_save != null && _saveClears);
                _save = inv;
            }
        }

        // 只给自检用：还没写出的那份是否带恢复标志。
        internal static bool PendingClears
        {
            get
            {
                lock (Gate)
                {
                    return _save != null && _saveClears;
                }
            }
        }

        internal static int Pending
        {
            get
            {
                lock (Gate)
                {
                    return Events.Count + (_save == null ? 0 : 1);
                }
            }
        }

        // 写出积压的审计与 latest.json。不持有 CompatState 的任何锁；同一时刻只有一个线程在写。
        public static void Flush()
        {
            if (!Monitor.TryEnter(FlushGate))
            {
                return;
            }
            try
            {
                List<KeyValuePair<string, Dictionary<string, object>>> events;
                CompatInventory save;
                bool clears;
                lock (Gate)
                {
                    events = new List<KeyValuePair<string, Dictionary<string, object>>>(Events);
                    Events.Clear();
                    save = _save;
                    clears = _saveClears;
                    _save = null;
                }
                for (int i = 0; i < events.Count; i++)
                {
                    AuditEvent.Write(events[i].Key, events[i].Value);
                }
                if (save != null)
                {
                    WriteLatest(save, clears);
                }
            }
            finally
            {
                Monitor.Exit(FlushGate);
            }
        }

        static void WriteLatest(CompatInventory inv, bool clears)
        {
            try
            {
                if (CompatStore.Write(CompatStore.LatestName, inv, false) && clears)
                {
                    CompatState.LatestSaved();
                }
            }
            catch (Exception ex)
            {
                // 写不进去只影响重启后的快照，不影响本进程的状态。
                AuditEvent.Write("compat_store_error", CompatState.StoreErrorEvent(
                    CompatStore.LatestName + " 写入失败（" + ex.GetType().Name + "）"));
            }
        }

        // 只给自检用：清空积压。
        internal static void Clear()
        {
            lock (Gate)
            {
                Events.Clear();
                _save = null;
            }
        }
    }
}
