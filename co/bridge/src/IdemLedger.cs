using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading;

namespace U8Co
{
    // 幂等台账（co_idem_mark）的一行。键是 caller + acc + idem_key（与路由无关：status 只按账套和键查）。
    internal sealed class IdemMarkRow
    {
        public string Caller;
        public string Acc;
        public string Key;
        public string State;
        public string Route;
        public string BodySha;
        public string DocKind;
        public string DocId;
        public string DocCode;
        // 读出来时是 yyyy-MM-ddTHH:mm:ss（UTC），写入时不用（库里取 SYSUTCDATETIME()）。
        public string CreatedUtc;
    }

    // 台账的读写。生产实现是 IdemLedgerSql；自检换成内存假实现（IdemMarkSelfTest）。
    // conn 都是请求连接（ADO），台账库用三段名访问，和账套库在同一个 SQL Server 实例上。
    internal interface IIdemLedger
    {
        // 建库、建表（幂等）并核对主键列的排序规则。
        void Ensure(object conn);
        // 清理一批 keepDays 天前的行（至多 IdemLedgerSql.PruneBatch 行），返回删了几行。
        int Prune(object conn, int keepDays);
        IdemMarkRow Find(object conn, string caller, string acc, string key);
        // 在请求连接的事务里：没有行插 executed；claimed 改 executed；其余不动。返回这之后的状态（fenced 由调用方回滚）。
        string MarkInTran(object conn, IdemMarkRow row);
        // 自己一条语句（不在事务里）：没有行按 row.State 插入；claimed 且 row.State 是 nonatomic 时升级。返回这之后的状态。
        string Put(object conn, IdemMarkRow row);
        // 只删状态仍为 state 的行（自提交路由执行前占的 claimed，请求确定没有执行时放掉）。
        void Drop(object conn, IdemMarkRow row, string state);
        // executed 改回 claimed（多段事务的原子路由最后没有成功）。
        void Reclaim(object conn, IdemMarkRow row);
        // 补上空着的单据字段（成功响应里的 type / id / code），不改已有的值。
        void FillDoc(object conn, IdemMarkRow row);
        int TranCount(object conn);
        // 只在 MarkInTran 返回 fenced、或写台账失败时调用：回滚请求连接上的事务，绝不提交。
        void Rollback(object conn);
        // 单据是否还在；种类不认识返回 null。
        bool? DocExists(object conn, string kind, string id);
    }


    // 台账的设置：config.json 的 idemLedger（库名，缺省 U8CoLedger；空串关闭）、idemLedgerKeepDays（缺省 180）。
    // 进程启动时读一次。建库建表在第一次用到时做（桥启动时没有数据库连接：连接串来自 U8 登录），成功一次之后不再做。
    // 过期行清理与建表分开：不在全局锁里，同一时刻只有一个请求做一批（PruneBatch 行，行锁、跳过被锁的行），
    // 失败只记审计并推迟一小时，不影响写请求和查询。
    internal static class IdemLedger
    {
        internal const string NameKey = "idemLedger";
        internal const string KeepKey = "idemLedgerKeepDays";
        internal const string DefaultName = "U8CoLedger";
        internal const string Table = "co_idem_mark";
        static readonly Regex NamePattern = new Regex("^[A-Za-z][A-Za-z0-9_]{0,63}$", RegexOptions.CultureInvariant);
        static readonly object Gate = new object();

        static string _name = DefaultName;
        static int _keepDays = 180;
        static volatile bool _ready;
        // 下次清理的时刻（UTC ticks）；0 表示马上可以清理。
        static long _pruneDue;
        static int _pruning;
        static IIdemLedger _store = new IdemLedgerSql();

        public static bool Enabled
        {
            get { return _name.Length > 0; }
        }

        public static string Name
        {
            get { return _name; }
        }

        public static int KeepDays
        {
            get { return _keepDays; }
        }

        // 三段名 [库].dbo.co_idem_mark。库名只来自配置且已按 NamePattern 校验。
        public static string QualifiedTable
        {
            get { return "[" + _name + "].dbo." + Table; }
        }

        internal static IIdemLedger Store
        {
            get { return _store; }
        }

        public static void Load(Dictionary<string, object> map)
        {
            object raw;
            string name = DefaultName;
            if (map != null && map.TryGetValue(NameKey, out raw))
            {
                name = raw as string;
                if (name == null || (name.Length > 0 && !NamePattern.IsMatch(name)))
                {
                    throw new InvalidOperationException(NameKey + " 必须是空串或字母开头的库名（字母、数字、下划线，至多 64 个字符）");
                }
            }
            _name = name;
            _keepDays = BridgeConfig.OptionalInt(map ?? new Dictionary<string, object>(), KeepKey, 180, 90, 3650);
            Restart();
        }

        // 自检用：换台账实现和库名（保留天数回到缺省），用完 Reset。
        internal static void Use(IIdemLedger store, string name)
        {
            _store = store;
            _name = name ?? "";
            _keepDays = 180;
            Restart();
        }

        internal static void Reset()
        {
            Use(new IdemLedgerSql(), DefaultName);
        }

        static void Restart()
        {
            _ready = false;
            Interlocked.Exchange(ref _pruneDue, 0);
            Interlocked.Exchange(ref _pruning, 0);
        }

        // 第一次用到时建库建表（在锁里做：两个线程同时 CREATE DATABASE 会有一个失败），失败抛出（调用方按台账不可用处理），下次再试。
        // 之后只做到期的清理（Prune，从不抛出）。调用方保证请求连接上没有开着的事务。
        public static void Ensure(object conn)
        {
            if (!_ready)
            {
                lock (Gate)
                {
                    if (!_ready)
                    {
                        _store.Ensure(conn);
                        _ready = true;
                    }
                }
            }
            Prune(conn, DateTime.UtcNow.Ticks);
        }

        // 到期才清理一批；删满一批时一分钟后再清下一批，否则一天后。失败记审计、一小时后再试。
        internal static void Prune(object conn, long now)
        {
            if (now < Interlocked.Read(ref _pruneDue) || Interlocked.CompareExchange(ref _pruning, 1, 0) != 0)
            {
                return;
            }
            long next = now + TimeSpan.TicksPerHour;
            try
            {
                int n = _store.Prune(conn, _keepDays);
                next = now + (n >= IdemLedgerSql.PruneBatch ? TimeSpan.TicksPerMinute : TimeSpan.TicksPerDay);
            }
            catch (Exception ex)
            {
                Dictionary<string, object> fields = new Dictionary<string, object>();
                fields["error"] = ex.GetType().Name;
                AuditEvent.Write("idem_prune_failed", fields);
            }
            finally
            {
                Interlocked.Exchange(ref _pruneDue, next);
                Interlocked.Exchange(ref _pruning, 0);
            }
        }

        // 自检用：下次清理的时刻。
        internal static long PruneDue
        {
            get { return Interlocked.Read(ref _pruneDue); }
        }
    }
}
