using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // UFSystem 写入语句语法守卫（主入口 + DELETE / UPDATE / INSERT 主体；SELECT 尾部与记号辅助在 AccountSqlGuardTail.cs）。
    internal static partial class AccountSqlGuard
    {
        static readonly HashSet<string> ForbiddenKeywords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "DELETE", "UPDATE", "INSERT", "MERGE", "DROP", "TRUNCATE", "ALTER", "CREATE",
            "GRANT", "REVOKE", "DENY", "EXEC", "EXECUTE", "UNION", "EXCEPT", "INTERSECT",
            "TABLOCK", "TABLOCKX", "COMMIT", "ROLLBACK", "BACKUP", "RESTORE", "WAITFOR",
            "UPDATETEXT", "WRITETEXT", "SHUTDOWN", "KILL", "DBCC", "BULK", "OPENROWSET",
            "OPENDATASOURCE", "OPENQUERY", "USE", "SET", "DECLARE", "PRINT", "RAISERROR",
            "THROW", "BEGIN", "RETURN", "REVERT", "CHECKPOINT", "RECONFIGURE", "GO"
        };

        public static void AssertTargetFiltered(string sql, string target)
        {
            if (!AccountRange.IsAccountCode(target))
            {
                throw new InvalidOperationException("目标账套号必须是 3 位数字");
            }
            if (string.IsNullOrEmpty(sql))
            {
                throw new InvalidOperationException("UFSystem 写入语句为空");
            }
            List<SqlTok> toks;
            string reason;
            if (!SqlLexer.Tokenize(sql, SqlLexOptions.ForAccountGuard(), out toks, out reason))
            {
                throw new InvalidOperationException("UFSystem 写入语句词法校验失败：" + reason);
            }
            if (toks.Count <= 1 || toks[0].Kind == SqlTokKind.Eof)
            {
                throw new InvalidOperationException("UFSystem 写入语句为空");
            }
            RejectForbiddenAfterFirst(toks, AllowedSetIndex(toks));
            DispatchStatement(toks, target);
        }

        static void DispatchStatement(List<SqlTok> toks, string target)
        {
            if (IsWord(toks, 0, "DELETE"))
            {
                ParseDelete(toks, target);
                return;
            }
            if (IsWord(toks, 0, "INSERT"))
            {
                ParseInsert(toks, target);
                return;
            }
            if (IsWord(toks, 0, "UPDATE"))
            {
                ParseUpdateAccountName(toks, target);
                return;
            }
            throw new InvalidOperationException("UFSystem 写入只允许 INSERT、DELETE 或受限的 UA_Account 改名语句");
        }

        // 仅放行单个定向改名语句：UPDATE UFSystem.dbo.[UA_Account] WITH (ROWLOCK) SET [cAcc_Name] = @param WHERE [cAcc_Id] = N'<target>';
        static void ParseUpdateAccountName(List<SqlTok> toks, string target)
        {
            int i = 1;
            AccountTableSpec spec = ExpectUfSystemTable(toks, ref i);
            if (!string.Equals(spec.Table, "UA_Account", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("UFSystem UPDATE 仅允许作用于 UA_Account");
            }
            ExpectWord(toks, ref i, "WITH");
            ExpectKind(toks, ref i, SqlTokKind.LParen, "(");
            ExpectWord(toks, ref i, "ROWLOCK");
            ExpectKind(toks, ref i, SqlTokKind.RParen, ")");
            ExpectWord(toks, ref i, "SET");
            string setCol = ExpectIdent(toks, ref i);
            string nameCol = spec.RoleColumn("name", "cAcc_Name");
            if (!string.Equals(setCol, nameCol, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("UFSystem UPDATE 仅允许修改账套名称列：" + nameCol);
            }
            ExpectOp(toks, ref i, "=");
            ExpectParam(toks, ref i);
            ExpectAccWhere(toks, ref i, spec.AccColumn, target, "UPDATE");
            ExpectEnd(toks, ref i);
        }

        static void ParseDelete(List<SqlTok> toks, string target)
        {
            int i = 1;
            if (IsWord(toks, i, "TOP"))
            {
                i++;
                ExpectKind(toks, ref i, SqlTokKind.LParen, "(");
                ExpectPositiveInt(toks, ref i);
                ExpectKind(toks, ref i, SqlTokKind.RParen, ")");
            }
            ExpectWord(toks, ref i, "FROM");
            AccountTableSpec spec = ExpectUfSystemTable(toks, ref i);
            SkipOptionalRowLock(toks, ref i);
            ExpectAccWhere(toks, ref i, spec.AccColumn, target, "DELETE");
            ExpectEnd(toks, ref i);
        }

        static void ExpectAccWhere(List<SqlTok> toks, ref int i, string accCol, string target, string op)
        {
            ExpectWord(toks, ref i, "WHERE");
            string col = ExpectIdent(toks, ref i);
            if (!string.Equals(col, accCol, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("UFSystem " + op + " 过滤列与账套列不匹配：" + col);
            }
            ExpectOp(toks, ref i, "=");
            ExpectTargetLiteral(toks, ref i, target);
        }

        static void ParseInsert(List<SqlTok> toks, string target)
        {
            int i = 1;
            ExpectWord(toks, ref i, "INTO");
            AccountTableSpec spec = ExpectUfSystemTable(toks, ref i);
            AssertCoreTable(spec);
            SkipOptionalRowLock(toks, ref i);
            List<string> cols = ParseColumnList(toks, ref i);
            int accIdx = FindColIndex(cols, spec.AccColumn);
            if (accIdx < 0)
            {
                throw new InvalidOperationException("UFSystem INSERT 列清单缺少账套列：" + spec.AccColumn);
            }
            if (IsWord(toks, i, "VALUES"))
            {
                i++;
                List<List<SqlTok>> vals = ParseParenExprList(toks, ref i);
                VerifyAccExpr(cols.Count, vals, accIdx, target);
                ExpectEnd(toks, ref i);
                return;
            }
            if (IsWord(toks, i, "SELECT"))
            {
                i++;
                List<List<SqlTok>> exprs = ParseSelectExprList(toks, ref i);
                VerifyAccExpr(cols.Count, exprs, accIdx, target);
                ExpectWord(toks, ref i, "FROM");
                ParseInsertSelectTail(toks, ref i, spec);
                return;
            }
            throw new InvalidOperationException("UFSystem INSERT 缺少 VALUES 或 SELECT");
        }

        // 定向改名语句 UPDATE … WITH (ROWLOCK) SET … 里唯一允许的 SET 位置（其余语句返回 -1）；语句形状另由 ParseUpdateAccountName 严格核对。
        static int AllowedSetIndex(List<SqlTok> toks)
        {
            if (!IsWord(toks, 0, "UPDATE"))
            {
                return -1;
            }
            for (int i = 1; i < toks.Count; i++)
            {
                if (toks[i].Kind == SqlTokKind.Word && string.Equals(toks[i].Text, "SET", StringComparison.OrdinalIgnoreCase))
                {
                    return i;
                }
            }
            return -1;
        }

        static void RejectForbiddenAfterFirst(List<SqlTok> toks, int allowedSet)
        {
            int lastContent = toks.Count - 2;
            for (int i = 1; i < toks.Count; i++)
            {
                SqlTok t = toks[i];
                if (t.Kind == SqlTokKind.Word && i != allowedSet && ForbiddenKeywords.Contains(t.Text))
                {
                    throw new InvalidOperationException("UFSystem 写入语句含禁止关键词：" + t.Text);
                }
                if (t.Kind == SqlTokKind.Semi && i != lastContent)
                {
                    throw new InvalidOperationException("UFSystem 写入语句禁止多语句拼接");
                }
            }
        }

        static AccountTableSpec ExpectUfSystemTable(List<SqlTok> toks, ref int i)
        {
            string db = ExpectIdent(toks, ref i);
            ExpectKind(toks, ref i, SqlTokKind.Dot, ".");
            string schema = ExpectIdent(toks, ref i);
            ExpectKind(toks, ref i, SqlTokKind.Dot, ".");
            string table = ExpectIdent(toks, ref i);
            if (!string.Equals(db, "UFSystem", StringComparison.OrdinalIgnoreCase)
                || !string.Equals(schema, "dbo", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("UFSystem 写入语句必须限定为 UFSystem.dbo.<表名>");
            }
            AccountTableSpec spec = AccountCopyData.Current.FindTable(table);
            if (spec == null)
            {
                throw new InvalidOperationException("表不在允许操作的 UFSystem 清单中：" + table);
            }
            return spec;
        }

        static void AssertCoreTable(AccountTableSpec spec)
        {
            if (!AccountCopyData.Current.IsCoreTableName(spec.Table))
            {
                throw new InvalidOperationException("禁止向非核心 UFSystem 表插入行：" + spec.Table);
            }
        }

        static void SkipOptionalRowLock(List<SqlTok> toks, ref int i)
        {
            if (!IsWord(toks, i, "WITH"))
            {
                return;
            }
            i++;
            ExpectKind(toks, ref i, SqlTokKind.LParen, "(");
            ExpectWord(toks, ref i, "ROWLOCK");
            ExpectKind(toks, ref i, SqlTokKind.RParen, ")");
        }

        static List<string> ParseColumnList(List<SqlTok> toks, ref int i)
        {
            ExpectKind(toks, ref i, SqlTokKind.LParen, "(");
            List<string> cols = new List<string>();
            cols.Add(ExpectIdent(toks, ref i));
            while (IsKind(toks, i, SqlTokKind.Comma))
            {
                i++;
                cols.Add(ExpectIdent(toks, ref i));
            }
            ExpectKind(toks, ref i, SqlTokKind.RParen, ")");
            return cols;
        }

        static List<List<SqlTok>> ParseParenExprList(List<SqlTok> toks, ref int i)
        {
            ExpectKind(toks, ref i, SqlTokKind.LParen, "(");
            List<List<SqlTok>> list = new List<List<SqlTok>>();
            List<SqlTok> cur = new List<SqlTok>();
            int depth = 0;
            while (i < toks.Count && toks[i].Kind != SqlTokKind.Eof)
            {
                SqlTok t = toks[i++];
                if (t.Kind == SqlTokKind.LParen)
                {
                    depth++;
                    cur.Add(t);
                }
                else if (t.Kind == SqlTokKind.RParen)
                {
                    if (depth == 0)
                    {
                        list.Add(cur);
                        return list;
                    }
                    depth--;
                    cur.Add(t);
                }
                else if (depth == 0 && t.Kind == SqlTokKind.Comma)
                {
                    list.Add(cur);
                    cur = new List<SqlTok>();
                }
                else
                {
                    cur.Add(t);
                }
            }
            throw new InvalidOperationException("VALUES 括号未闭合");
        }

        static List<List<SqlTok>> ParseSelectExprList(List<SqlTok> toks, ref int i)
        {
            List<List<SqlTok>> list = new List<List<SqlTok>>();
            List<SqlTok> cur = new List<SqlTok>();
            int depth = 0;
            while (i < toks.Count && toks[i].Kind != SqlTokKind.Eof)
            {
                if (depth == 0 && IsWord(toks, i, "FROM"))
                {
                    list.Add(cur);
                    return list;
                }
                SqlTok t = toks[i++];
                if (t.Kind == SqlTokKind.LParen)
                {
                    depth++;
                    cur.Add(t);
                }
                else if (t.Kind == SqlTokKind.RParen)
                {
                    depth--;
                    cur.Add(t);
                }
                else if (depth == 0 && t.Kind == SqlTokKind.Comma)
                {
                    list.Add(cur);
                    cur = new List<SqlTok>();
                }
                else
                {
                    cur.Add(t);
                }
            }
            throw new InvalidOperationException("UFSystem INSERT SELECT 缺少 FROM 子句");
        }

        static void VerifyAccExpr(int colCount, List<List<SqlTok>> exprs, int accIdx, string target)
        {
            if (exprs.Count != colCount)
            {
                throw new InvalidOperationException("UFSystem INSERT 列数与表达式数不匹配");
            }
            List<SqlTok> expr = exprs[accIdx];
            if (expr.Count != 1 || expr[0].Kind != SqlTokKind.Str || !expr[0].IsUnicode
                || !string.Equals(expr[0].Text, target, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("UFSystem INSERT 账套列必须是目标账套字面量 N'" + target + "'");
            }
        }

        static int FindColIndex(List<string> cols, string accCol)
        {
            for (int i = 0; i < cols.Count; i++)
            {
                if (string.Equals(cols[i], accCol, StringComparison.OrdinalIgnoreCase))
                {
                    return i;
                }
            }
            return -1;
        }
    }
}
