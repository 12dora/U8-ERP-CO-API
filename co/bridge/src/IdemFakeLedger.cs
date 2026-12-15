using System;
using System.Collections.Generic;

namespace U8Co
{
    // 自检用的内存幂等台账：语义同 IdemLedgerSql（没有行插入；claimed 升级为 executed / nonatomic；其余不动）。
    internal sealed class IdemFakeLedger : IIdemLedger
    {
        // 按序号比较（同 IdemLedgerSql 的二进制排序规则）：大小写不同是不同的键。
        public readonly Dictionary<string, IdemMarkRow> Rows = new Dictionary<string, IdemMarkRow>(StringComparer.Ordinal);
        public int Tran = 1;
        // 先按顺序给出这些 @@TRANCOUNT（模拟 ADO 延迟开事务：第一次读 0、之后 1），用完再给 Tran。
        public readonly Queue<int> TranReads = new Queue<int>();
        public bool Down;
        // 只让写行（Put / MarkInTran）失败，读 @@TRANCOUNT、查行照常。
        public bool PutDown;
        // 模拟已被 KILL 的死连接：在该连接上调任何台账方法都抛出。
        public object DeadConn;
        public int Rollbacks;
        public int Ensures;
        public int Prunes;
        // 下一次 Prune 返回的行数（负数表示抛出）。
        public int PruneRows;
        public bool Exists = true;

        static string Id(string caller, string acc, string key)
        {
            return caller + "\n" + acc + "\n" + key;
        }

        void Check(object conn)
        {
            if (Down)
            {
                throw new InvalidOperationException("台账连不上");
            }
            if (DeadConn != null && object.ReferenceEquals(conn, DeadConn))
            {
                throw new InvalidOperationException("请求连接已断开");
            }
        }

        public void Ensure(object conn)
        {
            Check(conn);
            Ensures++;
        }

        public int Prune(object conn, int keepDays)
        {
            Check(conn);
            Prunes++;
            if (PruneRows < 0)
            {
                throw new InvalidOperationException("清理超时");
            }
            return PruneRows;
        }

        public void Reclaim(object conn, IdemMarkRow row)
        {
            Check(conn);
            IdemMarkRow cur = Find(conn, row.Caller, row.Acc, row.Key);
            if (cur != null && cur.State == IdemMark.Executed)
            {
                cur.State = IdemMark.ClaimedState;
            }
        }

        public IdemMarkRow Find(object conn, string caller, string acc, string key)
        {
            Check(conn);
            IdemMarkRow row;
            return Rows.TryGetValue(Id(caller, acc, key), out row) ? row : null;
        }

        public string MarkInTran(object conn, IdemMarkRow row)
        {
            return Put(conn, row);
        }

        // 同 IdemLedgerSql.UpsertSql：没有行插入；claimed 升级为 executed / nonatomic；其余不动。
        public string Put(object conn, IdemMarkRow row)
        {
            Check(conn);
            if (PutDown)
            {
                throw new InvalidOperationException("台账写不进去");
            }
            string id = Id(row.Caller, row.Acc, row.Key);
            IdemMarkRow cur;
            if (!Rows.TryGetValue(id, out cur))
            {
                Rows[id] = Copy(row);
                return row.State;
            }
            if (cur.State == IdemMark.ClaimedState && (row.State == IdemMark.Executed || row.State == IdemMark.NonAtomic))
            {
                cur.State = row.State;
                cur.DocKind = cur.DocKind ?? row.DocKind;
                cur.DocId = cur.DocId ?? row.DocId;
                cur.DocCode = cur.DocCode ?? row.DocCode;
            }
            return cur.State;
        }

        public void Drop(object conn, IdemMarkRow row, string state)
        {
            Check(conn);
            IdemMarkRow cur = Find(conn, row.Caller, row.Acc, row.Key);
            if (cur != null && cur.State == state)
            {
                Rows.Remove(Id(row.Caller, row.Acc, row.Key));
            }
        }

        public void FillDoc(object conn, IdemMarkRow row)
        {
            IdemMarkRow cur = Find(conn, row.Caller, row.Acc, row.Key);
            if (cur != null)
            {
                cur.DocKind = cur.DocKind ?? row.DocKind;
                cur.DocId = cur.DocId ?? row.DocId;
                cur.DocCode = cur.DocCode ?? row.DocCode;
            }
        }

        public int TranCount(object conn)
        {
            Check(conn);
            return TranReads.Count > 0 ? TranReads.Dequeue() : Tran;
        }

        public void Rollback(object conn)
        {
            Rollbacks++;
            Tran = 0;
        }

        public bool? DocExists(object conn, string kind, string id)
        {
            return Exists;
        }

        public string StateOf(string key)
        {
            IdemMarkRow row = Find(null, "tool:client-a", "801", key);
            return row == null ? null : row.State;
        }

        static IdemMarkRow Copy(IdemMarkRow row)
        {
            IdemMarkRow c = new IdemMarkRow();
            c.Caller = row.Caller;
            c.Acc = row.Acc;
            c.Key = row.Key;
            c.State = row.State;
            c.Route = row.Route;
            c.BodySha = row.BodySha;
            c.DocKind = row.DocKind;
            c.DocId = row.DocId;
            c.DocCode = row.DocCode;
            c.CreatedUtc = "2026-12-08T08:00:00";
            return c;
        }
    }
}
