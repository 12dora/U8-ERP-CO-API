using System;
using System.Collections.Generic;
using System.Text;

namespace U8Co
{
    // --database script：由 SqlGrants 生成建登录、建用户、授权和建台账的 T-SQL。纯函数，不连库。
    // 整个脚本是一个批处理（没有 GO），任何客户端都能执行；各库里的语句经 <库>.sys.sp_executesql 在该库执行。
    internal static class SqlGrantScript
    {
        const string Nl = "\r\n";

        public static string FileName(string login)
        {
            StringBuilder name = new StringBuilder("u8co-grant-");
            foreach (char c in login)
            {
                name.Append(char.IsLetterOrDigit(c) || c == '_' || c == '-' || c == '.' ? c : '_');
            }
            return name.Append(".sql").ToString();
        }

        public static string Build(string login, GrantFacts facts)
        {
            StringBuilder sql = new StringBuilder();
            Header(sql, login, facts);
            Declare(sql);
            Line(sql, "BEGIN TRY");
            Targets(sql, login, facts);
            Check(sql);
            Login(sql, login);
            if (facts.Ledger.Length > 0)
            {
                Ledger(sql, login, facts);
            }
            Apply(sql);
            Server(sql, login, facts);
            Line(sql, "PRINT N'脚本执行结束。请用 u8co-bridge.exe --database test 或管理工具核对。';");
            Line(sql, "END TRY");
            Catch(sql);
            return sql.ToString();
        }

        static string Names(List<string> accounts)
        {
            return accounts.Count == 0 ? "无" : string.Join("、", accounts.ToArray());
        }

        static void Header(StringBuilder sql, string login, GrantFacts facts)
        {
            Line(sql, "-- U8 CO 桥专用 SQL 登录的授权脚本，登录名 " + login);
            Line(sql, "-- 可写账套：" + Names(facts.WriteAccounts) + "；只读账套：" + Names(facts.ReadAccounts));
            Line(sql, "-- 在 U8 的 SQL Server 实例上由 sysadmin 角色的登录执行，可以重复执行。");
            Line(sql, "-- 桥用这个登录连接的数据库服务器：" + facts.Server);
            Line(sql, "-- 改了 config.json 里的账套名单或功能开关（含通用报表和幂等台账），或 U8 新建年度库后，重新生成并执行。");
            if (SqlGrants.For(SqlGrants.Temp, facts.WriteAccounts.Count > 0, facts).Count > 0)
            {
                Line(sql, "-- SQL Server 每次启动都重建 tempdb，其中的授权随之消失，重启后须再执行一次。");
            }
            if (facts.WriteAccounts.Count > 0)
            {
                Line(sql, "-- 可写账套的权限是已知的最小范围：U8 组件在同一连接上还可能访问别的对象，启用前先在测试账套上验证要用的写入。");
            }
            Line(sql, "-- 任何冲突或错误都会停止脚本；各库的用户先全部核对，有冲突时什么都不改。");
            Line(sql, "SET NOCOUNT ON;");
            Line(sql, "SET XACT_ABORT ON;");
        }

        static void Declare(StringBuilder sql)
        {
            Line(sql, "DECLARE @password nvarchar(128), @sql nvarchar(max), @db sysname, @proc nvarchar(400);");
            Line(sql, "DECLARE @why nvarchar(1000), @first nvarchar(1200), @conflicts int, @each CURSOR;");
            Line(sql, "");
            Line(sql, "-- ====== 在下一行的引号内填写密码（不能含分号；单引号写两个）。登录已存在时不用填，密码不变 ======");
            Line(sql, "SET @password = N'';");
            Line(sql, "-- ====================================================================================");
        }

        static void Login(StringBuilder sql, string login)
        {
            string name = Text(login);
            Line(sql, "");
            Line(sql, "IF SUSER_ID(" + name + ") IS NULL");
            Line(sql, "BEGIN");
            Line(sql, "  IF @password = N'' RAISERROR(N'登录不存在，请先在脚本里填写密码', 16, 1);");
            Line(sql, "  SET @sql = " + Text("CREATE LOGIN " + Ident(login) + " WITH PASSWORD = N'")
                + " + REPLACE(@password, N'''', N'''''') + N''', DEFAULT_DATABASE = [master]';");
            Line(sql, "  EXEC (@sql);");
            Line(sql, "END;");
        }

        // 台账的库、表、索引分开执行：建库之前，引用该库的语句不能编译。库是刚建的时补进待授权的清单。
        static void Ledger(StringBuilder sql, string login, GrantFacts facts)
        {
            Line(sql, "");
            Line(sql, "-- 幂等台账的库、表和索引，已存在时不改");
            foreach (string statement in IdemLedgerSql.SetupStatements())
            {
                Line(sql, "EXEC (" + Text(statement) + ");");
            }
            Line(sql, "INSERT INTO @todo (db, body) SELECT d.name, " + LedgerBody(login, facts));
            Line(sql, "  FROM sys.databases d WHERE d.state = 0 AND d.name = " + Text(facts.Ledger));
            Line(sql, "    AND NOT EXISTS (SELECT 1 FROM @todo t WHERE t.db = d.name);");
        }

        static string LedgerBody(string login, GrantFacts facts)
        {
            return Body(login, SqlGrants.For(SqlGrants.Ledger, facts.WriteAccounts.Count > 0, facts));
        }

        static void Targets(StringBuilder sql, string login, GrantFacts facts)
        {
            bool writable = facts.WriteAccounts.Count > 0;
            Line(sql, "");
            Line(sql, "-- 每个库要执行的语句");
            Line(sql, "DECLARE @todo TABLE (db sysname NOT NULL, body nvarchar(max) NOT NULL);");
            Accounts(sql, login, facts);
            Named(sql, MetaDatabases(facts), Body(login, SqlGrants.For(SqlGrants.Meta, writable, facts)));
            Named(sql, new string[] { SqlGrants.UfSystem }, Body(login, SqlGrants.For(SqlGrants.UfSystem, writable, facts)));
            Named(sql, new string[] { SqlGrants.Temp }, Body(login, SqlGrants.For(SqlGrants.Temp, writable, facts)));
            Named(sql, new string[] { facts.Ledger }, LedgerBody(login, facts));
        }

        // 权限相同的账套合成一句。
        static void Accounts(StringBuilder sql, string login, GrantFacts facts)
        {
            List<string> all = new List<string>(facts.WriteAccounts);
            all.AddRange(facts.ReadAccounts);
            List<string> bodies = new List<string>();
            Dictionary<string, List<string>> groups = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (string acc in all)
            {
                string body = Body(login, SqlGrants.ForAccount(acc, facts));
                if (!groups.ContainsKey(body))
                {
                    bodies.Add(body);
                    groups[body] = new List<string>();
                }
                groups[body].Add(acc);
            }
            foreach (string body in bodies)
            {
                YearDatabases(sql, groups[body], body);
            }
        }

        // 启用通用报表时要读的 UFMeta 库。
        internal static string[] MetaDatabases(GrantFacts facts)
        {
            List<string> names = new List<string>();
            if (facts.Reports)
            {
                foreach (string acc in facts.WriteAccounts)
                {
                    names.Add(AccountCopyData.Current.FormatMetaDb(acc));
                }
                foreach (string acc in facts.ReadAccounts)
                {
                    names.Add(AccountCopyData.Current.FormatMetaDb(acc));
                }
            }
            return names.ToArray();
        }

        // 账套的全部年度库，执行时从 UA_AccountDatabase 取。
        static void YearDatabases(StringBuilder sql, List<string> accounts, string body)
        {
            string name = Text(AccountCopyData.Current.Naming.DataDbPattern)
                .Replace("{acc}", "' + RTRIM(a.cAcc_Id) + N'").Replace("{year}", "' + CONVERT(varchar(4), a.iBeginYear) + N'");
            Line(sql, "INSERT INTO @todo (db, body) SELECT DISTINCT d.name, " + body);
            Line(sql, "  FROM UFSystem.dbo.UA_AccountDatabase a JOIN sys.databases d");
            Line(sql, "    ON d.name = (" + name + ") COLLATE DATABASE_DEFAULT");
            Line(sql, "  WHERE d.state = 0 AND a.cAcc_Id IN (" + TextList(accounts.ToArray()) + ");");
        }

        static void Named(StringBuilder sql, string[] databases, string body)
        {
            if (databases.Length == 0 || body == null)
            {
                return;
            }
            Line(sql, "INSERT INTO @todo (db, body) SELECT d.name, " + body);
            Line(sql, "  FROM sys.databases d WHERE d.state = 0 AND d.name IN (" + TextList(databases) + ");");
        }

        // 一个库里的语句。先按登录的 SID 和同名用户判断有没有冲突（写进 @why）；@apply = 1 且没有冲突时才建用户、授权。
        // 登录是库的属主（dbo）时已有全部权限。同名用户只有是失去登录的 SQL 用户（16 字节 SID，没有登录用这个 SID）时
        // 才重新对应。没有要授的权限时返回 null。
        static string Body(string login, List<GrantItem> items)
        {
            if (items.Count == 0)
            {
                return null;
            }
            StringBuilder body = new StringBuilder();
            Conflicts(body, Text(login));
            string name = Text(login);
            string user = Ident(login);
            Line(body, "IF @why IS NOT NULL OR @apply = 0 RETURN;");
            Line(body, "IF @user IS NULL AND USER_ID(" + name + ") IS NULL CREATE USER " + user + " FOR LOGIN " + user
                + " WITH DEFAULT_SCHEMA = dbo;");
            Line(body, "ELSE IF @user IS NULL ALTER USER " + user + " WITH LOGIN = " + user + ";");
            foreach (GrantItem item in items)
            {
                Line(body, Grant(item, user));
            }
            return Text(body.ToString());
        }

        static void Conflicts(StringBuilder body, string name)
        {
            Line(body, "");
            Line(body, "DECLARE @user sysname, @type char(1), @sid varbinary(85);");
            Line(body, "SET @why = NULL;");
            Line(body, "SELECT @user = name FROM sys.database_principals WHERE sid = SUSER_SID(" + name + ");");
            Line(body, "IF @user = N'dbo' RETURN;");
            Line(body, "IF @user <> " + name + " SET @why = N'登录在这个库里已对应到另一个用户 ' + @user + N'，请先处理';");
            Line(body, "IF @user IS NULL SELECT @type = type, @sid = sid FROM sys.database_principals WHERE name = " + name + ";");
            Line(body, "IF @type <> 'S' OR DATALENGTH(@sid) <> 16 OR EXISTS (SELECT 1 FROM sys.server_principals WHERE sid = @sid)");
            Line(body, "  SET @why = N'已有同名的数据库用户或角色，它不是失去登录的用户；换一个登录名，或由 DBA 处理它';");
        }

        static string Grant(GrantItem item, string user)
        {
            if (item.Object.Length == 0)
            {
                return "GRANT " + item.Right + " TO " + user + ";";
            }
            if (item.Object == SqlGrants.Schema)
            {
                return "GRANT " + item.Right + " ON " + item.Object + " TO " + user + ";";
            }
            return "IF OBJECT_ID(N'dbo." + item.Object + "') IS NOT NULL GRANT " + item.Right + " ON dbo." + item.Object
                + " TO " + user + ";";
        }

        // 第一遍只核对，任何一个库有冲突就停止。
        static void Check(StringBuilder sql)
        {
            Line(sql, "");
            Line(sql, "-- 核对各库的用户，这一步不做改动");
            Line(sql, "SET @conflicts = 0;");
            Open(sql, "0");
            Line(sql, "  IF @why IS NOT NULL");
            Line(sql, "  BEGIN");
            Line(sql, "    SET @first = @db + N'：' + @why;");
            Line(sql, "    SET @conflicts = @conflicts + 1;");
            Line(sql, "    PRINT @first;");
            Line(sql, "  END;");
            Close(sql);
            Line(sql, "IF @conflicts > 0 RAISERROR(N'%d 个库里的用户有冲突，例如 %s', 16, 1, @conflicts, @first);");
        }

        static void Apply(StringBuilder sql)
        {
            Line(sql, "");
            Line(sql, "-- 建用户、授权");
            Open(sql, "1");
            Line(sql, "  IF @why IS NOT NULL RAISERROR(N'%s：%s', 16, 1, @db, @why);");
            Line(sql, "  PRINT @db;");
            Close(sql);
        }

        // 逐库执行 @todo 里的语句。
        static void Open(StringBuilder sql, string apply)
        {
            Line(sql, "SET @each = CURSOR LOCAL STATIC FOR SELECT db, body FROM @todo ORDER BY db;");
            Line(sql, "OPEN @each;");
            Line(sql, "FETCH NEXT FROM @each INTO @db, @sql;");
            Line(sql, "WHILE @@FETCH_STATUS = 0");
            Line(sql, "BEGIN");
            Line(sql, "  SET @proc = QUOTENAME(@db) + N'.sys.sp_executesql';");
            Line(sql, "  EXEC @proc @sql, N'@apply bit, @why nvarchar(1000) OUTPUT', " + apply + ", @why OUTPUT;");
        }

        static void Close(StringBuilder sql)
        {
            Line(sql, "  FETCH NEXT FROM @each INTO @db, @sql;");
            Line(sql, "END;");
            Line(sql, "CLOSE @each;");
            Line(sql, "DEALLOCATE @each;");
        }

        static void Catch(StringBuilder sql)
        {
            Line(sql, "BEGIN CATCH");
            Line(sql, "  SET @why = LEFT(ERROR_MESSAGE(), 1000);");
            Line(sql, "  RAISERROR(N'脚本已停止，后面的语句没有执行。%s', 16, 1, @why);");
            Line(sql, "END CATCH;");
        }

        // 服务器级权限只能在 master 里授予。
        static void Server(StringBuilder sql, string login, GrantFacts facts)
        {
            List<GrantItem> items = SqlGrants.For(SqlGrants.Server, facts.WriteAccounts.Count > 0, facts);
            if (items.Count == 0)
            {
                return;
            }
            Line(sql, "");
            Line(sql, "-- 服务器级权限：组合写入和通用报表的只读核对用；都不用时可以删去这一段");
            foreach (GrantItem item in items)
            {
                Line(sql, "EXEC master.sys.sp_executesql " + Text(Grant(item, Ident(login))) + ";");
            }
        }

        static void Line(StringBuilder sql, string text)
        {
            sql.Append(text).Append(Nl);
        }

        static string Text(string value)
        {
            return "N'" + value.Replace("'", "''") + "'";
        }

        static string TextList(string[] values)
        {
            string[] quoted = new string[values.Length];
            for (int i = 0; i < values.Length; i++)
            {
                quoted[i] = Text(values[i]);
            }
            return string.Join(", ", quoted);
        }

        static string Ident(string name)
        {
            return "[" + name.Replace("]", "]]") + "]";
        }
    }
}
