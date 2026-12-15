using System;
using System.Collections.Generic;
using System.Threading;

namespace U8Co
{
    // 一份缓存的报表结果：桥自己的结果表、列、总行数和该操作员不能看的列。连接串只在内存里，用于到期删表。
    internal sealed class UapEntry
    {
        public string Token;
        public string Key;
        public string Owner;
        public string Table;
        public string ConnString;
        public int Total;
        public long Expires;
        public List<UapColumn> Columns;
        // 该操作员不可见、已去掉的列（U8 字段权限）。
        public List<string> Masked;
        public UapReport Report;
        public string ViewId;
        public string FunctionId;
        public UapView View;
        public int Busy;
        // 已移出缓存（最后一页送出），等最后一个读者用完再删表。
        public bool Retiring;
    }

    // 结果缓存（短时）：同一键在保留期内复用同一张表；多页结果的最后一页送出、到期（每分钟扫一次）时删表，
    // 有人还在读时由最后一个读者删。表名登记在 UapRegistry（运行目录 uap\tables.txt），删成功才从名单去掉。
    internal static class UapCache
    {
        static readonly object Gate = new object();
        static readonly Dictionary<string, UapEntry> ByToken = new Dictionary<string, UapEntry>(StringComparer.Ordinal);
        static readonly Dictionary<string, UapEntry> ByKey = new Dictionary<string, UapEntry>(StringComparer.Ordinal);
        static Timer _timer;
        static int _sweeping;

        // 自检用：代替删表（参数是连接串、表名）。用完设回 null。
        internal static Action<string, string> DropHook;

        // 同一键、未到期的缓存；占用计数 +1，用完调 Release。
        public static UapEntry Find(string key, long now)
        {
            lock (Gate)
            {
                UapEntry e;
                if (!ByKey.TryGetValue(key, out e) || e.Expires <= now)
                {
                    return null;
                }
                e.Busy++;
                return e;
            }
        }

        public static UapEntry ByCursor(string token, string owner, long now)
        {
            lock (Gate)
            {
                UapEntry e;
                if (!ByToken.TryGetValue(token, out e) || e.Expires <= now || e.Owner != owner)
                {
                    return null;
                }
                e.Busy++;
                return e;
            }
        }

        public static void Add(UapEntry e)
        {
            lock (Gate)
            {
                e.Busy++;
                ByToken[e.Token] = e;
                ByKey[e.Key] = e;
                if (_timer == null && !UapRegistry.Offline)
                {
                    _timer = new Timer(delegate(object s) { Tick(); }, null, 60000, 60000);
                }
            }
        }

        // 用完；last 为 true（多页结果的最后一页已送出）时移出缓存，没人再读时删表。
        public static void Release(UapEntry e, bool last)
        {
            bool drop;
            lock (Gate)
            {
                e.Busy--;
                if (last && Forget(e))
                {
                    e.Retiring = true;
                }
                drop = e.Retiring && e.Busy <= 0;
                if (drop)
                {
                    e.Retiring = false;
                }
            }
            if (drop)
            {
                DropNow(e);
            }
        }

        // 调用方持有 Gate。从两张索引里移出，返回是否由本次移出。
        static bool Forget(UapEntry e)
        {
            UapEntry cur;
            if (!ByToken.TryGetValue(e.Token, out cur) || !object.ReferenceEquals(cur, e))
            {
                return false;
            }
            ByToken.Remove(e.Token);
            if (ByKey.TryGetValue(e.Key, out cur) && object.ReferenceEquals(cur, e))
            {
                ByKey.Remove(e.Key);
            }
            return true;
        }

        // 定时器：上一轮没扫完时跳过这一轮。
        static void Tick()
        {
            if (Interlocked.CompareExchange(ref _sweeping, 1, 0) != 0)
            {
                return;
            }
            try
            {
                Sweep(DateTime.UtcNow.Ticks);
            }
            finally
            {
                Interlocked.Exchange(ref _sweeping, 0);
            }
        }

        // 到期的移出缓存；没人在用的立即删表，还有人在读的交给最后一个读者。返回本次删的张数。
        internal static int Sweep(long now)
        {
            List<UapEntry> gone = new List<UapEntry>();
            lock (Gate)
            {
                foreach (UapEntry e in new List<UapEntry>(ByToken.Values))
                {
                    if (e.Expires > now || !Forget(e))
                    {
                        continue;
                    }
                    e.Retiring = e.Busy > 0;
                    if (!e.Retiring)
                    {
                        gone.Add(e);
                    }
                }
            }
            for (int i = 0; i < gone.Count; i++)
            {
                DropNow(gone[i]);
            }
            return gone.Count;
        }

        static void DropNow(UapEntry e)
        {
            try
            {
                Action<string, string> hook = DropHook;
                if (hook != null)
                {
                    hook(e.ConnString, e.Table);
                }
                else
                {
                    DropWith(e.ConnString, e.Table);
                }
            }
            catch (Exception)
            {
                // 删不掉的表留在名单里，下次启动后再删。
                return;
            }
            UapRegistry.Dropped(e.Table);
        }

        static void DropWith(string connString, string table)
        {
            StaWorker.BeginBgSql();
            object conn = null;
            try
            {
                conn = AdoXml.Open(connString, 15, 30);
                UapTable.Drop(conn, table);
            }
            finally
            {
                AdoXml.Close(conn);
                StaWorker.EndBgSql();
            }
        }

        public static int Count
        {
            get
            {
                lock (Gate)
                {
                    return ByToken.Count;
                }
            }
        }

        // 自检用：清空内存里的缓存（不删表）。
        internal static void ResetForTest()
        {
            lock (Gate)
            {
                ByToken.Clear();
                ByKey.Clear();
            }
        }
    }
}
