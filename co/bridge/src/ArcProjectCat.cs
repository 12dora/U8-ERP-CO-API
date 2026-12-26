using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace U8Co
{
    // 项目分类（fitemss<大类>class）：编码 "<项目大类>:<分类编码>"。U8 的 EAI（IFitem）按整个大类导入结构和分类，没有单个分类的
    // 修改、删除，所以同项目档案一样用受控 SQL。分类编码按大类的编码规则 fitem.crule（每位数字是一级的长度）分级：
    // 新增末级分类并把上级改为非末级；删除只删没有下级、没有项目、没有被引用的分类，上级没有下级后改回末级。
    internal static class ArcProjectCat
    {
        internal const string Name = "project_category";
        // 大类 2 位 + 冒号 + 分类编码 22 位（cItemCcode nvarchar(22)）。
        internal const int MaxCode = 25;
        const int MaxClassCode = 22;
        const int MaxName = 20;
        const string RuleSql = "SELECT crule FROM fitem WHERE citem_class=?";

        internal static bool Is(ArcKind kind)
        {
            return kind != null && kind.Name == Name;
        }

        internal static string[] Split(string code, string label)
        {
            string[] parts = ArcProject.Split(code, label);
            if (parts[1].Length > MaxClassCode)
            {
                throw ArcReq.Bad(label + " 的分类编码长度必须在 1 到 22 之间", FieldPath.Clean(label));
            }
            return parts;
        }

        // 登录前：新增、修改、删除的格式。
        internal static void Check(ArcReq req)
        {
            if (req.Template != null)
            {
                throw ArcReq.Bad("项目分类不支持 template", "template");
            }
            if (string.Equals(Split(req.Code, "code")[0], "ch", StringComparison.OrdinalIgnoreCase))
            {
                throw ArcReq.Bad("项目大类 ch（存货核算）借用存货分类，不能经此接口维护", "code");
            }
            string name = req.Fields.Get("name");
            if (name != null && (name.Trim().Length == 0 || name.Length > MaxName))
            {
                throw ArcReq.Bad("name 长度必须在 1 到 20 之间且不能全是空白", "fields.name");
            }
        }

        public static ApiResult Get(WorkContext ctx, ArcReq req)
        {
            string[] parts = Split(req.Code, "code");
            List<string> classes = ArcProject.CategoryClasses(ctx.Conn, parts[0]);
            if (classes.Count == 0)
            {
                throw new BridgeException(404, "not_found", "项目大类不存在");
            }
            Dictionary<string, object> row = Read(ctx.Conn, ArcProject.Table(classes[0]) + "class", parts[1], "");
            if (row == null)
            {
                throw new BridgeException(404, "not_found", "档案不存在");
            }
            Dictionary<string, object> body = ArcRead.Head(req);
            body["project_class"] = classes[0];
            body["fields"] = ArcReadRo.Fields(row, null);
            return ApiResult.Ok(body);
        }

        public static ApiResult List(WorkContext ctx, ArcReq req)
        {
            List<string> classes = ArcProject.CategoryClasses(ctx.Conn, req.ProjectClass);
            if (classes.Count == 0 && req.ProjectClass != null)
            {
                throw new BridgeException(404, "not_found", "项目大类不存在");
            }
            List<Dictionary<string, object>> rows = new List<Dictionary<string, object>>();
            if (classes.Count > 0)
            {
                List<object> args = new List<object>();
                string sql = ListSql(req, classes, args);
                rows = Rows.Query(ctx.Conn, sql, args.ToArray(), req.Limit + 1);
            }
            return ApiResult.Ok(ArcReadRo.Page(req, rows, null));
        }

        // class_code 是上级分类编码（一级为 NULL）。
        internal static string ListSql(ArcReq req, List<string> classes, List<object> args)
        {
            args.Add(req.Limit + 1);
            StringBuilder sql = new StringBuilder("SELECT TOP (?) (u.cls + ':' + u.code) AS code, u.name AS name, u.parent AS class_code,");
            sql.Append(" u.cls AS project_class, u.leaf AS leaf FROM (");
            for (int i = 0; i < classes.Count; i++)
            {
                string table = ArcProject.Table(classes[i]) + "class";
                sql.Append(i > 0 ? " UNION ALL " : "").Append("SELECT CAST(? AS nvarchar(2)) AS cls, c.cItemCcode AS code,")
                    .Append(" c.cItemCname AS name, c.bItemCend AS leaf, (")
                    .Append(ParentSql(table, "c.iItemCgrade - 1", "c.cItemCcode", "")).Append(") AS parent")
                    .Append(" FROM ").Append(table).Append(" c");
                args.Add(classes[i]);
            }
            sql.Append(") u WHERE 1=1");
            ArcRead.AddFilter(sql, args, " AND (u.cls + ':' + u.code) > ?", req.After);
            ArcRead.AddFilter(sql, args, " AND (u.cls + ':' + u.code) LIKE ? ESCAPE '\\'", ArcRead.Like(req.Prefix, false));
            ArcRead.AddFilter(sql, args, " AND u.name LIKE ? ESCAPE '\\'", ArcRead.Like(req.NameLike, true));
            return sql.Append(" ORDER BY code").ToString();
        }

        // 上级分类：级次少一级、编码是本分类编码的前缀（按库里的级次，不依赖现行编码规则）。grade、child 是 SQL 表达式或 ?。
        static string ParentSql(string table, string grade, string child, string hint)
        {
            return "SELECT TOP 1 p.cItemCcode FROM " + table + " p" + hint + " WHERE p.iItemCgrade = " + grade
                + " AND LEFT(" + child + ", LEN(p.cItemCcode)) = p.cItemCcode ORDER BY LEN(p.cItemCcode) DESC";
        }

        static Dictionary<string, object> Read(object conn, string table, string code, string hint)
        {
            return Rows.One(conn, "SELECT * FROM " + table + hint + " WHERE cItemCcode=?", new object[] { code });
        }

        public static ApiResult Write(WorkContext ctx, ArcReq req)
        {
            ArcProjectWrite.Permit(ctx, req);
            string[] parts = Split(req.Code, "code");
            object conn = ctx.Conn;
            string table;
            bool open = false;
            try
            {
                CoTrans.Begin(conn);
                open = true;
                ctx.Item.TranBefore = CoTrans.Count(conn);
                table = ArcProjectSql.LockClass(conn, req.Code) + "class";
                Apply(ctx, req, table, parts[1]);
                object after = req.Op == "delete" ? null
                    : ArcDryRun.Preview(delegate { return ArcGl.Texts(Read(conn, table, parts[1], "")); });
                ArcDryRun.Set(req.Kind.Name, req.Code, req.Op, after);
                ctx.Item.TranAfter = CoTrans.Count(conn);
                CoTrans.Commit(conn);
                open = false;
            }
            catch (Exception)
            {
                CoRows.CatchTran(conn, ctx.Item, open);
                throw;
            }
            CoRows.Note(ctx.Item, "项目分类 " + req.Op + " " + table + " " + parts[1]);
            Verify(ctx, req, table, parts[1]);
            Dictionary<string, object> body = ArcRead.Head(req);
            if (req.Op == "delete")
            {
                body["deleted"] = true;
            }
            return ApiResult.Ok(body);
        }

        static void Apply(WorkContext ctx, ArcReq req, string table, string code)
        {
            object conn = ctx.Conn;
            Dictionary<string, object> row = Read(conn, table, code, " WITH (UPDLOCK, HOLDLOCK)");
            if (req.Op == "create")
            {
                if (row != null)
                {
                    throw new BridgeException(409, "state_mismatch", "档案编码已存在：" + req.Code);
                }
                Create(conn, table, code, req.Fields.Get("name"));
                return;
            }
            if (row == null)
            {
                throw new BridgeException(404, "not_found", "档案不存在");
            }
            if (req.Op == "update")
            {
                GlSql.Exec(conn, "UPDATE " + table + " SET cItemCname=? WHERE cItemCcode=?", new object[] { req.Fields.Get("name"), code });
                return;
            }
            Delete(ctx, table, code, CoRows.AsId(CoRows.Col(row, "iItemCgrade")));
        }

        static void Create(object conn, string table, string code, string name)
        {
            string cls = ClassOf(table);
            string rule = Rows.Scalar(conn, RuleSql, new object[] { cls });
            int parentLength;
            int grade = Grade(rule, code.Length, out parentLength);
            if (grade == 0)
            {
                throw ArcReq.Bad("分类编码长度不符合项目大类的编码规则 " + rule, "code");
            }
            if (grade > 1)
            {
                Demote(conn, table, code.Substring(0, parentLength), grade - 1);
            }
            GlSql.Exec(conn, "INSERT INTO " + table + " (cItemCcode, cItemCname, iItemCgrade, bItemCend) VALUES (?, ?, ?, 1)",
                new object[] { code, name, grade });
        }

        // 编码规则的级次：长度等于前 n 级之和时返回 n（parentLength 是前 n-1 级之和），不符合返回 0。
        internal static int Grade(string rule, int length, out int parentLength)
        {
            parentLength = 0;
            int total = 0;
            for (int i = 0; rule != null && i < rule.Length; i++)
            {
                if (rule[i] < '1' || rule[i] > '9')
                {
                    return 0;
                }
                parentLength = total;
                total += rule[i] - '0';
                if (total >= length)
                {
                    return total == length ? i + 1 : 0;
                }
            }
            return 0;
        }

        // 上级分类必须存在；还是末级时其下不能有项目（项目只能挂末级分类），改为非末级。
        static void Demote(object conn, string table, string parent, int grade)
        {
            Dictionary<string, object> row = Read(conn, table, parent, " WITH (UPDLOCK, HOLDLOCK)");
            if (row == null || CoRows.AsId(CoRows.Col(row, "iItemCgrade")) != grade)
            {
                throw ArcReq.Bad("上级分类 " + parent + " 不存在", "code");
            }
            if (!CoRows.FlagOf(row, "bItemCend"))
            {
                return;
            }
            if (HasItems(conn, table, parent))
            {
                throw new BridgeException(409, "state_mismatch", "上级分类 " + parent + " 下已有项目，不能增加下级分类");
            }
            SetLeaf(conn, table, parent, 0);
        }

        static void Delete(WorkContext ctx, string table, string code, int grade)
        {
            object conn = ctx.Conn;
            if (Below(conn, table, code, grade + 1))
            {
                throw new BridgeException(409, "state_mismatch", "分类有下级分类，不能删除");
            }
            if (HasItems(conn, table, code))
            {
                throw new BridgeException(409, "state_mismatch", "分类下有项目，不能删除");
            }
            ArcProjectUse.RequireCategory(ctx, ClassOf(table), code);
            string parent = grade > 1 ? Parent(conn, table, code, grade - 1) : null;
            GlSql.Exec(conn, "DELETE FROM " + table + " WHERE cItemCcode=?", new object[] { code });
            if (parent != null && !Below(conn, table, parent, grade))
            {
                SetLeaf(conn, table, parent, 1);
                if (!CoRows.FlagOf(Read(conn, table, parent, ""), "bItemCend"))
                {
                    throw new BridgeException(500, "internal", "上级分类未改回末级，已回滚");
                }
            }
        }

        // 带锁找出上级分类；找不到返回 null。
        static string Parent(object conn, string table, string code, int grade)
        {
            string sql = ParentSql(table, "?", "?", " WITH (UPDLOCK, HOLDLOCK)");
            return Rows.Scalar(conn, sql, new object[] { grade, code });
        }

        // 是否有编码以 prefix 开头、级次不小于 grade 的分类。
        static bool Below(object conn, string table, string prefix, int grade)
        {
            string sql = "SELECT TOP 1 1 AS x FROM " + table + " WITH (UPDLOCK, HOLDLOCK) WHERE iItemCgrade>=? AND LEFT(cItemCcode, ?)=?";
            return Rows.One(conn, sql, new object[] { grade, prefix.Length, prefix }) != null;
        }

        static bool HasItems(object conn, string table, string code)
        {
            string items = table.Substring(0, table.Length - "class".Length);
            string sql = "SELECT TOP 1 1 AS x FROM " + items + " WITH (UPDLOCK, HOLDLOCK) WHERE citemccode=?";
            return Rows.One(conn, sql, new object[] { code }) != null;
        }

        static void SetLeaf(object conn, string table, string code, int leaf)
        {
            GlSql.Exec(conn, "UPDATE " + table + " SET bItemCend=? WHERE cItemCcode=?", new object[] { leaf, code });
        }

        static string ClassOf(string table)
        {
            return table.Substring("fitemss".Length, table.Length - "fitemss".Length - "class".Length);
        }

        // 已提交；新连接上回读，不符 504 outcome_unknown。
        static void Verify(WorkContext ctx, ArcReq req, string table, string code)
        {
            Dictionary<string, object> row;
            object conn = null;
            try
            {
                conn = ctx.OpenFresh();
                CoTrans.LockWait(conn);
                row = Read(conn, table, code, "");
            }
            catch (Exception ex)
            {
                CoRows.Note(ctx.Item, "项目分类回读 " + ex.Message);
                throw new BridgeException(504, "outcome_unknown", "项目分类 " + req.Code + " 已提交，但回读失败，结果未知");
            }
            finally
            {
                AdoXml.Close(conn);
            }
            bool ok = req.Op == "delete" ? row == null : row != null && ArcRead.Cell(row, "cItemCname") == req.Fields.Get("name");
            if (!ok)
            {
                throw new BridgeException(504, "outcome_unknown", "项目分类 " + req.Code + " 已提交，但回读与写入不一致，结果未知");
            }
        }
    }

    // --selftest：项目分类的编码规则、编码格式和列表 SQL，不连库。
    internal static class ArcProjectCatSelfTest
    {
        public static void Run()
        {
            int parent;
            Expect("grade one", ArcProjectCat.Grade("22", 2, out parent) == 1 && parent == 0);
            Expect("grade two", ArcProjectCat.Grade("12", 3, out parent) == 2 && parent == 1);
            Expect("grade between", ArcProjectCat.Grade("22", 3, out parent) == 0);
            Expect("grade beyond", ArcProjectCat.Grade("22", 6, out parent) == 0);
            Expect("grade no rule", ArcProjectCat.Grade(null, 2, out parent) == 0 && ArcProjectCat.Grade("x", 1, out parent) == 0);
            ArcKind kind = ArcKind.Find(ArcProjectCat.Name);
            Expect("kind", kind != null && !kind.ReadOnly && kind.Ts == null);
            Expect("split", ArcProjectCat.Split("00:0101", "code")[1] == "0101");
            try
            {
                ArcProjectCat.Split("00:" + new string('1', 23), "code");
                Expect("long", false);
            }
            catch (BridgeException ex)
            {
                Expect("long", ex.Status == 400);
            }
            ArcReq req = new ArcReq();
            req.Kind = kind;
            req.After = "00:01";
            List<object> args = new List<object>();
            string sql = ArcProjectCat.ListSql(req, new List<string> { "00", "98" }, args);
            Expect("list", args.Count == 4 && sql.Contains("fitemss98class c") && sql.Contains(" UNION ALL "));
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("project category " + name);
            }
        }
    }
}
