using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 单条只读 SELECT 严格语法解析器（顶层子句：SELECT / TOP / FROM / JOIN / WHERE / ORDER BY；
    // 谓词与表达式部分见 SaleCardDefaultsSqlExpr.cs）。
    internal sealed partial class CardSqlParser
    {
        const int MaxDepth = 16;
        const int MaxJoins = 2;

        // T-SQL 保留字（含 RETURN / REVERT 等语句起始词）：不得作为表别名、列名或对象名，
        // 否则语句尾部的别名位置可能被服务端解析为第二条语句。
        static readonly HashSet<string> Reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "add", "all", "alter", "and", "any", "as", "asc", "authorization", "backup", "begin", "between", "break",
            "browse", "bulk", "by", "cascade", "case", "check", "checkpoint", "close", "clustered", "coalesce",
            "collate", "column", "commit", "compute", "constraint", "contains", "containstable", "continue",
            "convert", "create", "cross", "current", "current_date", "current_time", "current_timestamp",
            "current_user", "cursor", "database", "dbcc", "deallocate", "declare", "default", "delete", "deny",
            "desc", "disable", "disk", "distinct", "distributed", "double", "drop", "dump", "else", "enable", "end",
            "errlvl", "escape", "except", "exec", "execute", "exists", "exit", "external", "fetch", "file",
            "fillfactor", "for", "foreign", "freetext", "freetexttable", "from", "full", "function", "goto", "grant",
            "group", "having", "holdlock", "identity", "identity_insert", "identitycol", "if", "in", "index",
            "inner", "insert", "intersect", "into", "is", "join", "key", "kill", "left", "like", "lineno", "load",
            "merge", "national", "nocheck", "nonclustered", "not", "null", "nullif", "of", "off", "offsets", "on",
            "open", "opendatasource", "openquery", "openrowset", "openxml", "option", "or", "order", "outer", "over",
            "percent", "pivot", "plan", "precision", "primary", "print", "proc", "procedure", "public", "raiserror",
            "read", "readtext", "reconfigure", "references", "replication", "restore", "restrict", "return",
            "revert", "revoke", "right", "rollback", "rowcount", "rowguidcol", "rule", "save", "schema",
            "securityaudit", "select", "session_user", "set", "setuser", "shutdown", "some", "statistics",
            "system_user", "table", "tablesample", "textsize", "then", "to", "top", "tran", "transaction", "trigger",
            "truncate", "try_convert", "tsequal", "union", "unique", "unpivot", "update", "updatetext", "use",
            "user", "values", "varying", "view", "waitfor", "when", "where", "while", "with", "within", "writetext"
        };

        readonly List<SqlTok> tokens;
        readonly CardSqlPlan plan;
        int pos;
        int depth;
        internal string Error = "";

        internal CardSqlParser(List<SqlTok> tokens, CardSqlPlan plan)
        {
            this.tokens = tokens;
            this.plan = plan;
        }

        internal bool Parse()
        {
            if (!ConsumeWord("select"))
            {
                return Fail("非只读查询");
            }
            if (!ParseOptionalTop() || !ParseSelectList())
            {
                return false;
            }
            if (!ConsumeWord("from"))
            {
                return Fail("查询缺少 FROM 子句");
            }
            if (!ParseTableSpec() || !ParseJoins())
            {
                return false;
            }
            return ParseTail();
        }

        // WHERE / ORDER BY 子句与结尾检查（必须恰好到达输入末尾）。
        bool ParseTail()
        {
            if (ConsumeWord("where") && !ParseOr())
            {
                return false;
            }
            if (IsWord("order") && !ParseOrderBy())
            {
                return false;
            }
            if (Cur().Kind != SqlTokKind.Eof)
            {
                return Fail("查询尾部存在多余语句或记号");
            }
            return true;
        }

        bool ParseOptionalTop()
        {
            if (!ConsumeWord("top"))
            {
                return true;
            }
            bool paren = ConsumeKind(SqlTokKind.LParen);
            if (!ReadPositiveInt())
            {
                return Fail("TOP 数量非法");
            }
            if (paren && !ConsumeKind(SqlTokKind.RParen))
            {
                return Fail("TOP 缺少右括号");
            }
            return true;
        }

        bool ReadPositiveInt()
        {
            SqlTok n = Cur();
            int count;
            if (n.Kind != SqlTokKind.Num || !int.TryParse(n.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out count) || count <= 0)
            {
                return false;
            }
            pos++;
            return true;
        }

        bool ParseSelectList()
        {
            if (!ParseSelectItem())
            {
                return false;
            }
            while (ConsumeKind(SqlTokKind.Comma))
            {
                if (!ParseSelectItem())
                {
                    return false;
                }
            }
            return true;
        }

        bool ParseSelectItem()
        {
            if (ConsumeKind(SqlTokKind.Star))
            {
                return true;
            }
            if (!ParseValExpr())
            {
                return false;
            }
            string alias;
            if (ConsumeWord("as"))
            {
                if (!TryReadName(out alias))
                {
                    return Fail("列别名非法");
                }
                plan.SelectAliases.Add(alias);
                return true;
            }
            if (TryReadName(out alias))
            {
                plan.SelectAliases.Add(alias);
            }
            return true;
        }

        bool ParseTableSpec()
        {
            string table;
            if (!ReadTableObject(out table))
            {
                return false;
            }
            string alias;
            if (!ReadOptionalAlias(out alias))
            {
                return false;
            }
            CardSqlTable item = new CardSqlTable();
            item.Name = table;
            item.Alias = alias;
            plan.Tables.Add(item);
            return true;
        }

        bool ReadTableObject(out string table)
        {
            table = "";
            string first;
            if (!TryReadName(out first))
            {
                return Fail("表名非法");
            }
            table = first;
            if (ConsumeKind(SqlTokKind.Dot))
            {
                if (!string.Equals(first, "dbo", StringComparison.OrdinalIgnoreCase))
                {
                    return Fail("禁止跨库或非 dbo 对象引用");
                }
                if (!TryReadName(out table))
                {
                    return Fail("表名非法");
                }
            }
            if (Cur().Kind == SqlTokKind.Dot)
            {
                return Fail("禁止三段式对象引用");
            }
            return true;
        }

        bool ReadOptionalAlias(out string alias)
        {
            alias = "";
            if (ConsumeWord("as"))
            {
                return TryReadName(out alias) ? true : Fail("表别名非法");
            }
            TryReadName(out alias);
            return true;
        }

        bool ParseJoins()
        {
            int count = 0;
            while (IsWord("inner") || IsWord("left"))
            {
                if (count >= MaxJoins)
                {
                    return Fail("连接表数量超出限制");
                }
                if (!ParseOneJoin())
                {
                    return false;
                }
                count++;
            }
            return true;
        }

        bool ParseOneJoin()
        {
            if (ConsumeWord("left"))
            {
                ConsumeWord("outer");
            }
            else if (!ConsumeWord("inner"))
            {
                return Fail("仅支持 INNER/LEFT JOIN");
            }
            if (!ConsumeWord("join"))
            {
                return Fail("缺少 JOIN 关键字");
            }
            if (!ParseTableSpec())
            {
                return false;
            }
            if (!ConsumeWord("on"))
            {
                return Fail("JOIN 缺少 ON 条件");
            }
            return ParseOr();
        }

        bool ParseOrderBy()
        {
            pos++;
            if (!ConsumeWord("by"))
            {
                return Fail("ORDER 缺少 BY");
            }
            if (!ParseOrderItem())
            {
                return false;
            }
            while (ConsumeKind(SqlTokKind.Comma))
            {
                if (!ParseOrderItem())
                {
                    return false;
                }
            }
            return true;
        }

        bool ParseOrderItem()
        {
            if (!ParseColRef(true))
            {
                return false;
            }
            if (!ConsumeWord("asc"))
            {
                ConsumeWord("desc");
            }
            return true;
        }

        bool TryReadName(out string name)
        {
            name = "";
            SqlTok t = Cur();
            if (t.Kind == SqlTokKind.Ident)
            {
                name = t.Text;
                pos++;
                return true;
            }
            if (t.Kind == SqlTokKind.Word && !Reserved.Contains(t.Text))
            {
                name = t.Text;
                pos++;
                return true;
            }
            return false;
        }

        bool EnterDepth()
        {
            if (depth >= MaxDepth)
            {
                return Fail("查询嵌套层数过多");
            }
            depth++;
            return true;
        }

        void TrimCols(int targetCount)
        {
            while (plan.ColRefs.Count > targetCount)
            {
                plan.ColRefs.RemoveAt(plan.ColRefs.Count - 1);
            }
        }

        SqlTok Cur() { return pos < tokens.Count ? tokens[pos] : tokens[tokens.Count - 1]; }
        SqlTok Peek(int delta) { int i = pos + delta; return i < tokens.Count ? tokens[i] : tokens[tokens.Count - 1]; }
        bool IsWord(string kw) { SqlTok t = Cur(); return t.Kind == SqlTokKind.Word && string.Equals(t.Text, kw, StringComparison.OrdinalIgnoreCase); }

        bool ConsumeWord(string kw)
        {
            if (!IsWord(kw)) { return false; }
            pos++;
            return true;
        }

        bool ConsumeKind(SqlTokKind kind)
        {
            if (Cur().Kind != kind) { return false; }
            pos++;
            return true;
        }

        bool Fail(string msg)
        {
            if (Error.Length == 0) { Error = msg; }
            return false;
        }
    }
}
