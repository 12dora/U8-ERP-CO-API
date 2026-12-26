using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 台账的 SQL 实现。台账是 CO 自己的库（IdemLedger.Name），和账套库在同一个实例上；不在 UFDATA_* / UFSystem 里建任何对象。
    // 库名只来自配置（已校验），调用方的值都走 ADO 参数。写行的批处理先记下会话的 NOCOUNT，结尾还原，不改请求连接的设置。
    // 主键列（caller、acc、idem_key）用二进制排序规则：与桥里按序号比较的幂等键一致，大小写不同就是不同的键、不同的调用方
    // （U8 实例的缺省排序规则多是 Chinese_PRC_CI_AS，不区分大小写）。
    // 台账表的结构不对（早先按缺省排序规则建的）。审计事件只记异常类型名，单独一个类型让运维一眼分得出来。
    internal sealed class IdemLedgerSchemaException : InvalidOperationException
    {
        public IdemLedgerSchemaException(string message) : base(message)
        {
        }
    }

    internal sealed class IdemLedgerSql : IIdemLedger
    {
        const string KeyWhere = " WHERE caller=@c AND acc=@a AND idem_key=@k";
        internal const string KeyCollation = "Latin1_General_BIN2";
        // 每次清理至多删这么多行（按 created_utc 索引，行锁、跳过被锁的行），不升级成表锁。与 PruneSql 的 TOP (500) 一致。
        internal const int PruneBatch = 500;

        // 插入或升级：没有行插 @s；claimed 且 @s 是 executed / nonatomic 时升级（单据字段只补空的）。返回之后的状态。
        // 在请求事务里调用时（MarkInTran）UPDLOCK + HOLDLOCK 的键锁持有到 U8 提交或回滚，同键的封存要等它结束。
        const string UpsertSql = "DECLARE @nc int; SET @nc = @@OPTIONS & 512; SET NOCOUNT ON;"
            + " DECLARE @c nvarchar(200), @a nvarchar(16), @k nvarchar(128), @s varchar(16), @r nvarchar(64),"
            + " @b char(64), @dk nvarchar(32), @di nvarchar(64), @dc nvarchar(64);"
            + " SELECT @c=?, @a=?, @k=?, @s=?, @r=?, @b=?, @dk=?, @di=?, @dc=?;"
            + " INSERT INTO {T} (caller, acc, idem_key, state, route, body_sha, doc_kind, doc_id, doc_code, created_utc)"
            + " SELECT @c, @a, @k, @s, @r, @b, @dk, @di, @dc, SYSUTCDATETIME()"
            + " WHERE NOT EXISTS (SELECT 1 FROM {T} WITH (UPDLOCK, HOLDLOCK)" + KeyWhere + ");"
            + " UPDATE {T} SET state=@s, body_sha=ISNULL(body_sha,@b), doc_kind=ISNULL(doc_kind,@dk),"
            + " doc_id=ISNULL(doc_id,@di), doc_code=ISNULL(doc_code,@dc)"
            + KeyWhere + " AND state='claimed' AND @s IN ('executed','nonatomic');"
            + " IF @nc = 0 SET NOCOUNT OFF;"
            + " SELECT state FROM {T}" + KeyWhere + ";";

        const string FindSql = "SELECT state, route, body_sha, doc_kind, doc_id, doc_code,"
            + " CONVERT(varchar(19), created_utc, 126) AS created_utc FROM {T} WHERE caller=? AND acc=? AND idem_key=?";

        const string DropSql = "DELETE FROM {T} WHERE caller=? AND acc=? AND idem_key=? AND state=?";

        // 多段事务的原子路由最后没有成功：executed 改回 claimed（status 报 indeterminate）。
        const string ReclaimSql = "UPDATE {T} SET state='claimed' WHERE caller=? AND acc=? AND idem_key=? AND state='executed'";

        const string FillSql = "UPDATE {T} SET doc_kind=ISNULL(doc_kind,?), doc_id=ISNULL(doc_id,?), doc_code=ISNULL(doc_code,?)"
            + " WHERE caller=? AND acc=? AND idem_key=? AND state IN ('executed','nonatomic')";

        const string CreateDbSql = "IF DB_ID(N'{D}') IS NULL CREATE DATABASE [{D}]";

        const string CreateTableSql = "IF OBJECT_ID(N'{T}', N'U') IS NULL CREATE TABLE {T} ("
            + "caller nvarchar(200) COLLATE " + KeyCollation + " NOT NULL,"
            + " acc nvarchar(16) COLLATE " + KeyCollation + " NOT NULL,"
            + " idem_key nvarchar(128) COLLATE " + KeyCollation + " NOT NULL,"
            + " state varchar(16) NOT NULL, route nvarchar(64) NULL, body_sha char(64) NULL, doc_kind nvarchar(32) NULL,"
            + " doc_id nvarchar(64) NULL, doc_code nvarchar(64) NULL, created_utc datetime2 NOT NULL,"
            + " CONSTRAINT pk_co_idem_mark PRIMARY KEY (caller, acc, idem_key))";

        const string IndexFrom = " FROM [{D}].sys.indexes WHERE object_id = OBJECT_ID(N'{T}') AND name = N'ix_co_idem_mark_created'";
        const string CreateIndexSql = "IF NOT EXISTS (SELECT 1" + IndexFrom + ")"
            + " CREATE INDEX ix_co_idem_mark_created ON {T} (created_utc)";

        // 主键三列都是二进制排序规则才算建好；不符的旧表按 docs/configuration.md「幂等台账」迁移，保留原有的行。
        const string CollationSql = "SELECT COUNT(*) AS n FROM [{D}].sys.columns WHERE object_id = OBJECT_ID(N'{T}')"
            + " AND name IN (N'caller', N'acc', N'idem_key') AND collation_name = N'" + KeyCollation + "'";

        const string PruneSql = "DECLARE @nc int; SET @nc = @@OPTIONS & 512; SET NOCOUNT ON;"
            + " DECLARE @d int, @n int; SELECT @d = ?;"
            + " DELETE TOP (500) FROM {T} WITH (ROWLOCK, READPAST) WHERE created_utc < DATEADD(day, -@d, SYSUTCDATETIME());"
            + " SET @n = @@ROWCOUNT; IF @nc = 0 SET NOCOUNT OFF; SELECT @n AS n;";

        // 自检用：建表、建索引、清理的 SQL 原文（占位符未替换）。
        internal static string DdlForSelfTest()
        {
            return CreateTableSql + "\n" + CreateIndexSql + "\n" + PruneSql;
        }

        // 由 DBA 建库建表时依次执行的语句（--database script）：建库、建表、建索引，都可以重复执行。
        internal static string[] SetupStatements()
        {
            return new string[] { Sql(CreateDbSql), Sql(CreateTableSql), Sql(CreateIndexSql) };
        }

        internal static string Sql(string text)
        {
            return text.Replace("{T}", IdemLedger.QualifiedTable).Replace("{D}", IdemLedger.Name);
        }

        // 建库要求登录有 CREATE DATABASE 权限（U8 登录对象给的连接通常是 sa）；没有时抛出，按台账不可用处理。
        // 低权限登录（sql.json）由 DBA 先用 --database script 生成的脚本建好库表并授权，这里只核对。
        public void Ensure(object conn)
        {
            GlSql.Exec(conn, Sql(CreateDbSql), new object[0]);
            GlSql.Exec(conn, Sql(CreateTableSql), new object[0]);
            GlSql.Exec(conn, Sql(CreateIndexSql), new object[0]);
            string problem = SchemaProblem(Rows.Scalar(conn, SchemaQuery(), new object[0]));
            if (problem != null)
            {
                throw new IdemLedgerSchemaException(problem);
            }
        }

        // 台账表结构的只读核对（Ensure 和 --database test 共用）：查询结果交给 SchemaProblem，表结构可用时返回 null。
        internal static string SchemaQuery()
        {
            return Sql(CollationSql);
        }

        // --database test 用：低权限登录建不了索引，缺了第一次写入就失败（Ensure），要由 DBA 再执行授权脚本。结果为 "0" 时缺。
        internal static string IndexQuery()
        {
            return Sql("SELECT COUNT(*) AS n" + IndexFrom);
        }

        internal static string SchemaProblem(string keyColumns)
        {
            return keyColumns != null && keyColumns.Trim() == "3" ? null
                : "幂等台账表的主键列不是 " + KeyCollation + " 排序规则，请按配置说明「幂等台账」迁移，不要删除旧表";
        }

        // 一批：删掉 keepDays 天前的行，返回删了几行。
        public int Prune(object conn, int keepDays)
        {
            string n = Rows.Scalar(conn, Sql(PruneSql), new object[] { keepDays });
            int count;
            return int.TryParse((n ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out count) ? count : 0;
        }

        public IdemMarkRow Find(object conn, string caller, string acc, string key)
        {
            Dictionary<string, object> got = Rows.One(conn, Sql(FindSql), new object[] { caller, acc, key });
            if (got == null)
            {
                return null;
            }
            IdemMarkRow row = new IdemMarkRow();
            row.Caller = caller;
            row.Acc = acc;
            row.Key = key;
            row.State = Cell(got, "state");
            row.Route = Cell(got, "route");
            row.BodySha = Cell(got, "body_sha");
            row.DocKind = Cell(got, "doc_kind");
            row.DocId = Cell(got, "doc_id");
            row.DocCode = Cell(got, "doc_code");
            row.CreatedUtc = Cell(got, "created_utc");
            return row;
        }

        public string MarkInTran(object conn, IdemMarkRow row)
        {
            return Required(Upsert(conn, row));
        }

        // 不在事务里时 INSERT 与最后的 SELECT 是两条自动提交的语句：中间同键的 claimed 被放掉会读不到行，再做一次。
        public string Put(object conn, IdemMarkRow row)
        {
            return Required(Upsert(conn, row) ?? Upsert(conn, row));
        }

        static string Required(string state)
        {
            if (state == null)
            {
                throw new BridgeException(500, "internal", "幂等台账写入后未能读取记录");
            }
            return state;
        }

        static string Upsert(object conn, IdemMarkRow row)
        {
            object[] args = new object[]
            {
                row.Caller, row.Acc, row.Key, row.State, Cut(row.Route, 64), row.BodySha,
                Cut(row.DocKind, 32), Cut(row.DocId, 64), Cut(row.DocCode, 64)
            };
            string state = Rows.Scalar(conn, Sql(UpsertSql), args);
            return state == null || state.Trim().Length == 0 ? null : state.Trim();
        }

        public void Drop(object conn, IdemMarkRow row, string state)
        {
            GlSql.Exec(conn, Sql(DropSql), new object[] { row.Caller, row.Acc, row.Key, state });
        }

        public void Reclaim(object conn, IdemMarkRow row)
        {
            GlSql.Exec(conn, Sql(ReclaimSql), new object[] { row.Caller, row.Acc, row.Key });
        }

        public void FillDoc(object conn, IdemMarkRow row)
        {
            GlSql.Exec(conn, Sql(FillSql), new object[]
            {
                Cut(row.DocKind, 32), Cut(row.DocId, 64), Cut(row.DocCode, 64), row.Caller, row.Acc, row.Key
            });
        }

        public int TranCount(object conn)
        {
            return AdoXml.QueryInt(conn, "SELECT @@TRANCOUNT");
        }

        public void Rollback(object conn)
        {
            try
            {
                CoTrans.Rollback(conn);
            }
            catch (Exception)
            {
                // 回滚失败时事务仍开着：本请求不会再提交，连接关闭时由数据库回滚。
            }
        }

        // 只认单据类型（Kinds）：按表头主键查一行。其余种类（核销号等）返回 null。
        public bool? DocExists(object conn, string kind, string id)
        {
            VoucherKind vk = kind == null ? null : Kinds.Find(kind);
            int num;
            if (vk == null || vk.HeadTable == null || vk.IdColumn == null
                || !int.TryParse(id ?? "", NumberStyles.Integer, CultureInfo.InvariantCulture, out num) || num <= 0)
            {
                return null;
            }
            string sql = "SELECT TOP 1 1 AS x FROM " + CoRows.Ident(vk.HeadTable) + " WHERE " + CoRows.Ident(vk.IdColumn) + "=?";
            return Rows.One(conn, sql, new object[] { num }) != null;
        }

        static string Cell(Dictionary<string, object> row, string name)
        {
            object value;
            if (row == null || !row.TryGetValue(name, out value) || value == null)
            {
                return null;
            }
            string text = Convert.ToString(value, CultureInfo.InvariantCulture).Trim();
            return text.Length == 0 ? null : text;
        }

        internal static string Cut(string text, int max)
        {
            if (text == null)
            {
                return null;
            }
            return text.Length <= max ? text : text.Substring(0, max);
        }
    }
}
