using System;
using System.Collections.Generic;
using System.Text;

namespace U8Co
{
    // 项目档案写入的 SQL。表名只由 ArcProject.Table 从数据库里校验过的大类拼出，调用方的文本只进参数。
    // 调用方负责事务（ArcProjectWrite）；带锁的读都用 UPDLOCK, HOLDLOCK，锁到提交；删除时项目行用 XLOCK（见 Count）。
    internal static class ArcProjectSql
    {
        // 单据引用项目用：大类对应的档案表（fitem.ctable）及其列。存货核算这类大类直接借用存货档案；其余按表里有没有
        // citemcode、citemname 判断，fitemss<大类> 之外的表也可用。
        const string RefClassSql = "SELECT f.citem_class AS cls, f.citem_name AS name, LTRIM(RTRIM(f.ctable)) AS tbl,"
            + " CASE WHEN COL_LENGTH(N'dbo.' + LTRIM(RTRIM(f.ctable)), N'citemcode') IS NOT NULL"
            + " AND COL_LENGTH(N'dbo.' + LTRIM(RTRIM(f.ctable)), N'citemname') IS NOT NULL THEN '1' ELSE '0' END AS own,"
            + " CASE WHEN COL_LENGTH(N'dbo.' + LTRIM(RTRIM(f.ctable)), N'bclose') IS NOT NULL THEN '1' ELSE '0' END AS closable"
            + " FROM fitem f WHERE f.citem_class=?";
        const string RefInvSql = "SELECT cInvCode AS code, cInvName AS name, 0 AS closed FROM Inventory WHERE cInvCode=?";
        const string InvTable = "inventory";

        // 与 ArcProject 的可用大类同一条件，另要求分类表 fitemss<大类>class 存在。
        const string ClassSql = "SELECT f.citem_class AS cls FROM fitem f WITH (UPDLOCK, HOLDLOCK)"
            + " WHERE f.citem_class=? AND f.ctable = N'fitemss' + f.citem_class"
            + " AND OBJECT_ID(N'dbo.' + f.ctable, N'U') IS NOT NULL"
            + " AND OBJECT_ID(N'dbo.' + f.ctable + N'class', N'U') IS NOT NULL";
        // 项目结构（fitemstructure）里的子表行（iSubItem<>0）：这类大类的项目 U8 还要写别的表，桥不写。
        const string SubSql = "SELECT TOP 1 cfield_name AS col FROM fitemstructure WHERE citem_class=?"
            + " AND ISNULL(iSubItem, 0) <> 0";
        // 桥不写的栏目里不允许为空、又没有缺省值的列（自增、计算列、rowversion 除外）：新增时没有值可填。
        const string RequiredSql = "SELECT TOP 1 c.name AS col FROM sys.columns c WHERE c.object_id = OBJECT_ID(?, N'U')"
            + " AND c.is_nullable = 0 AND c.is_identity = 0 AND c.is_computed = 0 AND c.default_object_id = 0"
            + " AND c.system_type_id <> 189 AND c.name NOT IN (N'citemcode', N'citemname', N'bclose', N'citemccode')";
        // 项目行的锁：档案修改、单据引用（Find）共用。
        const string RowLock = " WITH (UPDLOCK, HOLDLOCK)";
        // 单据引用项目时的共享锁：引用之间兼容，挡住项目档案的修改、删除直到提交。
        const string RefLock = " WITH (HOLDLOCK, ROWLOCK)";
        const string RowCols = "SELECT citemcode AS citemcode, citemname AS citemname, bclose AS bclose, citemccode AS citemccode FROM ";

        // 锁住大类（fitem 行）并返回项目表名；大类不存在或不可用 404。
        internal static string LockClass(object conn, string code)
        {
            string cls = ArcProject.Split(code, "code")[0];
            string stored = Rows.Scalar(conn, ClassSql, new object[] { cls });
            if (stored == null || !ArcProject.IsClass(stored) || string.Equals(stored, "ch", StringComparison.OrdinalIgnoreCase))
            {
                throw new BridgeException(404, "not_found", "项目大类不存在：" + cls);
            }
            return ArcProject.Table(stored);
        }

        // 新增、修改、删除都查：表名是 LockClass 返回的 fitemss<大类>。
        internal static void RequireNoSubTable(object conn, string table)
        {
            string col = Rows.Scalar(conn, SubSql, new object[] { table.Substring("fitemss".Length) });
            if (col != null)
            {
                throw new BridgeException(409, "state_mismatch", "该项目大类有子表，请在 U8 客户端维护（" + col + "）");
            }
        }

        // 只在新增时查：已有的行这些列都有值。
        internal static void RequireDefaults(object conn, string table)
        {
            string col = Rows.Scalar(conn, RequiredSql, new object[] { "dbo." + table });
            if (col != null)
            {
                throw new BridgeException(409, "state_mismatch",
                    "项目栏目 " + col + " 必填且没有缺省值，接口不写额外栏目，请在 U8 客户端新增");
            }
        }

        // 所属分类必须存在且是末级（fitemss<大类>class.bItemCend=1）。
        internal static void RequireLeaf(object conn, string table, string classCode)
        {
            string sql = "SELECT cItemCcode AS c FROM " + table + "class WITH (UPDLOCK, HOLDLOCK) WHERE cItemCcode=? AND bItemCend=1";
            if (Rows.One(conn, sql, new object[] { classCode }) == null)
            {
                throw ArcReq.Bad("所属分类 " + classCode + " 不存在或不是末级分类");
            }
        }

        // 带锁读一行；编码比较按库的排序规则（不分大小写）。
        internal static Dictionary<string, object> Lock(object conn, string table, string item)
        {
            return Rows.One(conn, RowCols + table + RowLock + " WHERE citemcode=?", new object[] { item });
        }

        internal static Dictionary<string, object> Read(object conn, string table, string item)
        {
            return Rows.One(conn, RowCols + table + " WHERE citemcode=?", new object[] { item });
        }

        // 删除用：带锁数出该编码的行（编码不分大小写，理应恰好一行），删除后在同一事务里再数一次（应为 0）。
        // 带锁时用 XLOCK, ROWLOCK, HOLDLOCK：从查引用到提交，别的连接按加锁的已提交读读不到、也改不了这一行（剩余窗口见 ArcProjectDel）。
        internal static int Count(object conn, string table, string item, bool locked)
        {
            string hint = locked ? " WITH (XLOCK, ROWLOCK, HOLDLOCK)" : "";
            string sql = "SELECT COUNT(*) AS n FROM " + table + hint + " WHERE citemcode=?";
            return int.Parse(Rows.Scalar(conn, sql, new object[] { item }) ?? "0", System.Globalization.CultureInfo.InvariantCulture);
        }

        internal static void Delete(object conn, string table, string item)
        {
            GlSql.Exec(conn, "DELETE FROM " + table + " WHERE citemcode=?", new object[] { item });
        }

        internal static void Insert(object conn, string table, string item, ArcBag fields)
        {
            string sql = "INSERT INTO " + table + " (citemcode, citemname, bclose, citemccode) VALUES (?, ?, ?, ?)";
            object[] args = new object[] { item, fields.Get("name"), Bit(fields.Get("bclose")), fields.Get("citemccode") };
            GlSql.Exec(conn, sql, args);
        }

        // 只改调用方给的列；列名来自固定标签表（ArcKind.SqlMap）。
        internal static void Update(object conn, string table, string item, ArcReq req)
        {
            StringBuilder sql = new StringBuilder("UPDATE ").Append(table).Append(" SET ");
            List<object> args = new List<object>();
            IList<string> tags = req.Fields.Tags;
            for (int i = 0; i < tags.Count; i++)
            {
                string column = req.Map.Column(tags[i]);
                if (i > 0)
                {
                    sql.Append(", ");
                }
                sql.Append(column).Append("=?");
                string value = req.Fields.Get(tags[i]);
                args.Add(column == "bclose" ? (object)Bit(value) : value);
            }
            sql.Append(" WHERE citemcode=?");
            args.Add(item);
            GlSql.Exec(conn, sql.ToString(), args.ToArray());
        }

        static int Bit(string value)
        {
            return value == "1" ? 1 : 0;
        }

        // 按大类 + 项目编码取项目（单据行引用）；大类或项目不存在 400。at 是错误字段的前缀。
        // locked 时在调用方的事务里给项目行加共享锁直到提交（借用存货档案的大类不锁）。
        internal static ArcProjectRef Find(object conn, string cls, string item, string at, bool locked)
        {
            Dictionary<string, object> head = Rows.One(conn, RefClassSql, new object[] { cls });
            if (head == null)
            {
                throw BridgeException.BadField(FieldPath.Join(at, "citem_class"), "项目大类不存在：" + cls);
            }
            string sql = RefSql(CoRows.Col(head, "tbl"), CoRows.FlagOf(head, "own"), CoRows.FlagOf(head, "closable"), locked);
            if (sql == null)
            {
                throw new BridgeException(409, "state_mismatch", "项目大类 " + cls + " 没有可用的项目档案表");
            }
            Dictionary<string, object> row = Rows.One(conn, sql, new object[] { item });
            if (row == null)
            {
                throw BridgeException.BadField(FieldPath.Join(at, "citemcode"), "项目不存在：" + cls + ":" + item);
            }
            ArcProjectRef found = new ArcProjectRef();
            found.Class = CoRows.Col(head, "cls");
            found.ClassName = CoRows.Col(head, "name");
            found.Code = CoRows.Col(row, "code");
            found.Name = CoRows.Col(row, "name");
            found.Closed = CoRows.FlagOf(row, "closed");
            return found;
        }

        // 没有可用档案表时返回 null。
        internal static string RefSql(string table, bool own, bool closable, bool locked)
        {
            if (string.Equals(table, InvTable, StringComparison.OrdinalIgnoreCase))
            {
                return RefInvSql;
            }
            if (!own)
            {
                return null;
            }
            return "SELECT citemcode AS code, citemname AS name, " + (closable ? "ISNULL(bclose, 0)" : "0") + " AS closed FROM dbo."
                + CoRows.Ident(table) + (locked ? RefLock : "") + " WHERE citemcode=?";
        }
    }

    // 单据行引用的一个项目：编码按档案里的写法。
    internal sealed class ArcProjectRef
    {
        public string Class;
        public string ClassName;
        public string Code;
        public string Name;
        public bool Closed;
    }
}
