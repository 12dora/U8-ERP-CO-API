using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 写入前给来源行加锁（UPDLOCK, HOLDLOCK）：先按构造时给的表顺序，同表按主键从小到大、每行一次，与请求里各行的顺序无关，
    // 避免两个并发事务以相反顺序锁同一批来源行而死锁。加锁之后各处再读基准、核对上限。
    // 各业务的表顺序：采购 PuSrcLock，生产 MfgSrcLock，销售订单 SoSrcLock。
    internal abstract class SrcLock
    {
        readonly string[] _sql;
        readonly HashSet<int>[] _ids;

        // sql 来自 Read，下标就是 Add 的 table。
        protected SrcLock(string[] sql)
        {
            _sql = sql;
            _ids = new HashSet<int>[sql.Length];
            for (int i = 0; i < _ids.Length; i++)
            {
                _ids[i] = new HashSet<int>();
            }
        }

        protected static string Read(string table, string key)
        {
            return "select convert(varchar(20), " + key + ") from " + table + " with (updlock, holdlock) where " + key + "=?";
        }

        // 回写核对读基准前确认来源行。must（生单）时缺行 409；否则（删除）返回 null，调用方不核对该项。
        // 行存在而累计列为 NULL 时返回非 null。
        internal static Dictionary<string, object> SourceRow(object conn, string sql, int id, bool must)
        {
            Dictionary<string, object> row = Rows.One(conn, sql, new object[] { id });
            if (row == null && must)
            {
                throw new BridgeException(409, "state_mismatch", "来源明细不存在，请重新读取");
            }
            return row;
        }

        // 主键不大于 0（该行没有这类来源）的忽略。
        internal SrcLock Add(int table, int id)
        {
            if (id > 0)
            {
                _ids[table].Add(id);
            }
            return this;
        }

        internal SrcLock Add(int table, IEnumerable<int> ids)
        {
            foreach (int id in ids)
            {
                Add(table, id);
            }
            return this;
        }

        // 加锁顺序："<表下标>:<主键>"。
        internal List<string> Plan()
        {
            List<string> plan = new List<string>();
            Walk(delegate(int table, int id) { plan.Add(table.ToString(CultureInfo.InvariantCulture) + ":" + id.ToString(CultureInfo.InvariantCulture)); });
            return plan;
        }

        internal void Take(object conn)
        {
            Walk(delegate(int table, int id) { Rows.Scalar(conn, _sql[table], new object[] { id }); });
        }

        delegate void Visit(int table, int id);

        void Walk(Visit act)
        {
            for (int table = 0; table < _ids.Length; table++)
            {
                List<int> ids = new List<int>(_ids[table]);
                ids.Sort();
                for (int i = 0; i < ids.Count; i++)
                {
                    act(table, ids[i]);
                }
            }
        }
    }
}
