using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SqlClient;
using System.Globalization;
using System.Text;

namespace U8Co
{
    // 一个库的核对结果。服务器级权限记在 master 名下。
    internal sealed class DatabaseState
    {
        public const string Ok = "ok";
        public const string Lacking = "missing";
        public const string Unreachable = "unreachable";

        public string Name;
        public bool Required;
        public string State = Ok;
        public readonly List<string> Missing = new List<string>();
        // 缺少也不影响通过的权限。
        public readonly List<string> Optional = new List<string>();

        public Dictionary<string, object> Body()
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["name"] = Name;
            body["required"] = Required;
            body["state"] = State;
            body["missing"] = Missing;
            body["optional_missing"] = Optional;
            return body;
        }
    }

    // 登录用不了：不再试其余的库。
    internal sealed class DatabaseLoginException : Exception
    {
        public readonly string Code;

        public DatabaseLoginException(string code) : base(code)
        {
            Code = code;
        }
    }

    // --database test：用专用登录逐库连接（不登录 U8），按 SqlGrants 核对权限。每个连接和每条语句至多等 10 秒。
    internal sealed class DatabaseCheck
    {
        public const string LoginRefused = "login_refused";
        public const string ServerUnreachable = "server_unreachable";
        public const string DatabaseUnreachable = "database_unreachable";
        public const string RightMissing = "right_missing";
        public const string LedgerSchema = "ledger_schema";

        const string PermSql = "SELECT HAS_PERMS_BY_NAME(@name, @class, @right)";

        // SQL Server 错误号
        static readonly int[] LoginErrors = new int[] { 18451, 18452, 18456, 18470, 18486, 18487, 18488 };
        static readonly int[] DatabaseErrors = new int[] { 911, 916, 922, 924, 927, 942, 945, 948, 4060, 4064 };

        public readonly string Server;
        public readonly List<DatabaseState> Databases = new List<DatabaseState>();
        // 没有问题时为 null。
        public string Error;

        readonly string _seed;
        readonly GrantFacts _facts;
        // 台账表结构不可用的说明。
        string _ledger;

        DatabaseCheck(BridgeConfig cfg, GrantFacts facts)
        {
            Server = cfg.SqlAddress;
            _seed = AccConnStore.SqlFallbackSeed(cfg);
            _facts = facts;
        }

        public static DatabaseCheck Run(BridgeConfig cfg, GrantFacts facts)
        {
            DatabaseCheck check = new DatabaseCheck(cfg, facts);
            try
            {
                check.All();
                check.Error = check._ledger != null ? LedgerSchema : Judge(check.Databases);
            }
            catch (DatabaseLoginException ex)
            {
                check.Error = ex.Code;
            }
            return check;
        }

        // 必需的库连不上优先于缺少权限；非必需的库不影响结论。
        internal static string Judge(List<DatabaseState> databases)
        {
            string error = null;
            foreach (DatabaseState one in databases)
            {
                if (!one.Required || one.State == DatabaseState.Ok)
                {
                    continue;
                }
                if (one.State == DatabaseState.Unreachable)
                {
                    return DatabaseUnreachable;
                }
                error = RightMissing;
            }
            return error;
        }

        // 错误号归类：login_refused、database_unreachable，其余在连接阶段按连不上服务器。
        internal static string Classify(int number)
        {
            if (Array.IndexOf(LoginErrors, number) >= 0)
            {
                return LoginRefused;
            }
            return Array.IndexOf(DatabaseErrors, number) >= 0 ? DatabaseUnreachable : ServerUnreachable;
        }

        public string Message()
        {
            switch (Error)
            {
                case null:
                    return "登录成功，需要的权限齐全";
                case LoginRefused:
                    return "数据库拒绝登录，请核对登录名、密码和登录状态";
                case ServerUnreachable:
                    return "连不上数据库服务器 " + Server + "，请核对地址和端口（端口不是 1433 时写成 地址,端口）、"
                        + "SQL Server 是否启用 TCP/IP、防火墙是否放行";
                case LedgerSchema:
                    return _ledger;
                case DatabaseUnreachable:
                    return "登录成功，但有数据库无法访问：" + Names(DatabaseState.Unreachable);
                default:
                    return "登录成功，但缺少权限：" + Names(DatabaseState.Lacking);
            }
        }

        string Names(string state)
        {
            List<string> names = new List<string>();
            foreach (DatabaseState one in Databases)
            {
                if (one.Required && one.State == state)
                {
                    names.Add(one.Name);
                }
            }
            return string.Join("、", names.ToArray());
        }

        public Dictionary<string, object> Body()
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            List<object> rows = new List<object>();
            foreach (DatabaseState one in Databases)
            {
                rows.Add(one.Body());
            }
            body["ok"] = Error == null;
            body["server"] = Server;
            body["databases"] = rows;
            if (Error != null)
            {
                // error 与其他管理命令的 code 同值。
                body["error"] = Error;
                body["code"] = Error;
            }
            body["message"] = Message();
            return body;
        }

        public string Text()
        {
            StringBuilder text = new StringBuilder(Message());
            foreach (DatabaseState one in Databases)
            {
                text.Append("\r\n").Append(one.Name).Append(one.Required ? "" : "（非必需）").Append("：")
                    .Append(one.State == DatabaseState.Ok ? "正常" : one.State == DatabaseState.Unreachable ? "无法访问" : "缺少权限");
                Append(text, "，缺少 ", one.Missing);
                Append(text, "，可选的缺少 ", one.Optional);
            }
            return text.ToString();
        }

        static void Append(StringBuilder text, string label, List<string> rights)
        {
            if (rights.Count > 0)
            {
                text.Append(label).Append(string.Join("、", rights.ToArray()));
            }
        }

        void All()
        {
            bool writable = _facts.WriteAccounts.Count > 0;
            List<string[]> years = new List<string[]>();
            Probe(SqlGrants.UfSystem, true, SqlGrants.For(SqlGrants.UfSystem, writable, _facts), years);
            List<string> accounts = new List<string>(_facts.WriteAccounts);
            accounts.AddRange(_facts.ReadAccounts);
            foreach (string acc in accounts)
            {
                Account(acc, years, SqlGrants.ForAccount(acc, _facts));
            }
            foreach (string name in SqlGrantScript.MetaDatabases(_facts))
            {
                Probe(name, true, SqlGrants.For(SqlGrants.Meta, writable, _facts), null);
            }
            Named(SqlGrants.Temp, SqlGrants.For(SqlGrants.Temp, writable, _facts));
            Named(_facts.Ledger, SqlGrants.For(SqlGrants.Ledger, writable, _facts));
            Named("master", SqlGrants.For(SqlGrants.Server, writable, _facts));
        }

        void Named(string name, List<GrantItem> items)
        {
            if (items.Count > 0)
            {
                Probe(name, items.Exists(delegate(GrantItem x) { return x.Required; }), items, null);
            }
        }

        // 当前年度库必需，以前年度的库不影响结论。没有登记年度库的账套按无法访问列出。
        void Account(string acc, List<string[]> years, List<GrantItem> items)
        {
            bool first = true;
            foreach (string[] pair in years)
            {
                if (pair[0] == acc)
                {
                    Probe(pair[1], first, items, null);
                    first = false;
                }
            }
            if (first)
            {
                DatabaseState state = Add(AccountCopyData.Current.Naming.DataDbPattern.Replace("{acc}", acc).Replace("{year}", "*"), true);
                state.State = DatabaseState.Unreachable;
            }
        }

        DatabaseState Add(string name, bool required)
        {
            DatabaseState state = new DatabaseState();
            state.Name = name;
            state.Required = required;
            Databases.Add(state);
            return state;
        }

        void Probe(string name, bool required, List<GrantItem> items, List<string[]> years)
        {
            using (SqlConnection conn = new SqlConnection(ConnectionString(name)))
            {
                string problem = Open(conn);
                // 第一个库就连不上服务器时不再试；登录被拒绝时任何时候都不再试。
                if (problem == LoginRefused || (problem == ServerUnreachable && Databases.Count == 0))
                {
                    throw new DatabaseLoginException(problem);
                }
                DatabaseState state = Add(name, required);
                if (problem != null)
                {
                    state.State = DatabaseState.Unreachable;
                    return;
                }
                try
                {
                    Read(conn, state, items, years);
                }
                catch (SqlException)
                {
                    state.State = DatabaseState.Unreachable;
                }
            }
        }

        void Read(SqlConnection conn, DatabaseState state, List<GrantItem> items, List<string[]> years)
        {
            Rights(conn, state, items);
            if (years != null && !Lacks(state, items, "UA_AccountDatabase"))
            {
                years.AddRange(AccConnStore.YearDatabases(conn));
            }
            if (state.Name == _facts.Ledger)
            {
                _ledger = LedgerProblem(conn);
            }
        }

        static bool Lacks(DatabaseState state, List<GrantItem> items, string table)
        {
            return items.Exists(delegate(GrantItem x) { return x.Object == table && state.Missing.Contains(x.Label); });
        }

        // 台账表已经有、但结构是旧的：换哪个登录都写不进。表不存在或看不到时由权限清单报告。
        static string LedgerProblem(SqlConnection conn)
        {
            if (Scalar(conn, "SELECT OBJECT_ID(N'" + IdemLedger.QualifiedTable + "')") == null)
            {
                return null;
            }
            string problem = IdemLedgerSql.SchemaProblem(Scalar(conn, IdemLedgerSql.SchemaQuery()));
            if (problem == null && Scalar(conn, IdemLedgerSql.IndexQuery()) == "0")
            {
                return "幂等台账表缺少索引，请由数据库管理员重新执行授权脚本";
            }
            return problem;
        }

        static string Scalar(SqlConnection conn, string sql)
        {
            using (SqlCommand cmd = new SqlCommand(sql, conn))
            {
                cmd.CommandTimeout = AccConnStore.ProbeTimeoutSeconds;
                object value = cmd.ExecuteScalar();
                return value == null || value is DBNull ? null : Convert.ToString(value, CultureInfo.InvariantCulture);
            }
        }

        string ConnectionString(string name)
        {
            try
            {
                SqlConnectionStringBuilder builder = new SqlConnectionStringBuilder(AccConnStore.ToSqlClient(_seed, name));
                builder.Pooling = false;
                builder.ApplicationName = "u8co-database-test";
                return builder.ConnectionString;
            }
            catch (Exception ex)
            {
                if (ex is ArgumentException || ex is BridgeException)
                {
                    throw new AdminRefusal("bad_input", "登录名或密码含连接串不支持的写法（例如以引号开头）");
                }
                throw;
            }
        }

        static string Open(SqlConnection conn)
        {
            try
            {
                conn.Open();
                return null;
            }
            catch (SqlException ex)
            {
                return Classify(ex.Number);
            }
        }

        static void Rights(SqlConnection conn, DatabaseState state, List<GrantItem> items)
        {
            foreach (GrantItem item in items)
            {
                if (!Has(conn, state.Name, item))
                {
                    (item.Required ? state.Missing : state.Optional).Add(item.Label);
                }
            }
            if (state.Missing.Count > 0)
            {
                state.State = DatabaseState.Lacking;
            }
        }

        // 对象不存在或看不到时函数返回 NULL，按没有权限算。
        static bool Has(SqlConnection conn, string database, GrantItem item)
        {
            string name = "[" + database + "]";
            string kind = "DATABASE";
            if (item.Object == SqlGrants.Schema)
            {
                name = "dbo";
                kind = "SCHEMA";
            }
            else if (item.Object.Length > 0)
            {
                name = "dbo." + item.Object;
                kind = "OBJECT";
            }
            else if (database == "master")
            {
                name = null;
                kind = null;
            }
            using (SqlCommand cmd = new SqlCommand(PermSql, conn))
            {
                cmd.CommandTimeout = AccConnStore.ProbeTimeoutSeconds;
                cmd.Parameters.Add(Param("@name", name));
                cmd.Parameters.Add(Param("@class", kind));
                cmd.Parameters.Add(Param("@right", item.Right));
                object value = cmd.ExecuteScalar();
                return value != null && !(value is DBNull) && Convert.ToInt32(value) == 1;
            }
        }

        static SqlParameter Param(string name, string value)
        {
            SqlParameter p = new SqlParameter(name, SqlDbType.NVarChar, 256);
            p.Value = (object)value ?? DBNull.Value;
            return p;
        }
    }
}
