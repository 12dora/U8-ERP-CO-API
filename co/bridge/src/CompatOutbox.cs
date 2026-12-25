using System;
using System.Collections.Generic;
using System.Threading;

namespace U8Co
{
    // 兼容性自检的 I/O 出口：审计事件与 state.json 的写入先记在这里（只做内存操作），由 u8co-compat 线程在锁外写出
    // （命令行模式没有这个线程，由 CompatState 在调用线程上、锁外写出）。审计至多积压 64 条，满了丢最早的；
    // state.json 只留最新的一份（不可变快照），写成功才算写出，写不进去的留着下次再写。
    internal static class CompatOutbox
    {
        const int MaxEvents = 64;
        static readonly object Gate = new object();
        static readonly object FlushGate = new object();
        static readonly List<KeyValuePair<string, Dictionary<string, object>>> Events =
            new List<KeyValuePair<string, Dictionary<string, object>>>();
        static CompatInventory _save;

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

        public static void Save(CompatInventory state)
        {
            lock (Gate)
            {
                _save = state;
            }
        }

        // 还没写出的那份；没有为 null。
        internal static CompatInventory Unsaved
        {
            get
            {
                lock (Gate)
                {
                    return _save;
                }
            }
        }

        // 写出 state.json 与积压的审计。不持有 CompatState 的任何锁；同一时刻只有一个线程在写。
        public static void Flush()
        {
            if (!Monitor.TryEnter(FlushGate))
            {
                return;
            }
            try
            {
                WriteState(delegate(CompatInventory state) { return CompatStore.Write(state, false); });
                List<KeyValuePair<string, Dictionary<string, object>>> events;
                lock (Gate)
                {
                    events = new List<KeyValuePair<string, Dictionary<string, object>>>(Events);
                    Events.Clear();
                }
                for (int i = 0; i < events.Count; i++)
                {
                    AuditEvent.Write(events[i].Key, events[i].Value);
                }
            }
            finally
            {
                Monitor.Exit(FlushGate);
            }
        }

        // write 返回写不进去的原因，成功为 null。
        internal static void WriteState(Func<CompatInventory, string> write)
        {
            CompatInventory save = Unsaved;
            if (save == null)
            {
                return;
            }
            string problem = write(save);
            lock (Gate)
            {
                if (problem == null && _save == save)
                {
                    _save = null;
                }
            }
            CompatState.Written(problem);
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
