using System;
using System.Collections.Generic;
using System.Text;

namespace U8Co
{
    internal sealed class CardSqlTable
    {
        public string Name = "";
        public string Alias = "";
    }

    internal sealed class CardSqlColRef
    {
        public string Qualifier = "";
        public string Column = "";
        public bool IsOrderBy;
    }

    // 元数据只读查询的解析与参数化计划：通过严格单语句语法检查后，把 '[T,col]' / '[B,col]' 替换为 ? 参数。
    internal sealed class CardSqlPlan
    {
        public bool Safe;
        public string Sql = "";
        public List<string> Params = new List<string>();
        public List<CardSqlTable> Tables = new List<CardSqlTable>();
        public List<CardSqlColRef> ColRefs = new List<CardSqlColRef>();
        public HashSet<string> SelectAliases = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public string Reason = "";
    }

    // U8 单据元数据安全查询解析、对象/列校验与字段引用解析（与 SaleCardDefaultsExpr.cs 同属一个 partial 类）。
    internal static partial class SaleCardDefaultsExpr
    {
        // 元数据 SQL 允许读取的 U8 标准对象（销售单据新增缺省与参照回填实际引用的档案表/视图，dbo 架构，名称为 U8 通用结构）。
        // 不在名单内的对象一律跳过并记审计：既防止元数据读到密码/跨库视图等无关数据，也使可执行语句的代价有上界。
        static readonly HashSet<string> AllowedObjects = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "AA_Agreement", "AA_RequirementClass", "Bank", "ComputationUnit", "Crm_Contact", "CusDeliverAdd",
            "CusInvContrapose", "Customer", "Department", "Factory", "fitem", "ForeignCurrency", "GC_Route",
            "Inventory", "NE_Fitemss_View", "PayCondition", "Person", "SA_CustomerForVoucher", "SA_InventoryForVoucher",
            "SA_InvToFactory", "SA_SoBizFlow", "SaleType", "SettleStyle", "ShippingChoice"
        };

        // 校验元数据中的 SQL 严格符合单条只读 SELECT 语法（词法见 CardSqlLexer，语法见 CardSqlParser）。
        internal static bool IsSafeSelectSql(string sql, bool allowRefs, out string reason)
        {
            CardSqlPlan plan = ParseSelectSql(sql, allowRefs, null);
            reason = plan.Reason;
            return plan.Safe;
        }

        // 将 fillselectsql 中的 '[T,col]' / N'[T,col]' / '[B,col]' / N'[B,col]' 参数化为 ?，并做严格语法校验。
        internal static CardSqlPlan PrepareReferSql(string sql, Func<string, string, string> lookup)
        {
            return ParseSelectSql(sql, true, lookup);
        }

        internal static CardSqlPlan ParseSelectSql(string sql, bool allowRefs, Func<string, string, string> lookup)
        {
            CardSqlPlan plan = new CardSqlPlan();
            string text = sql == null ? "" : sql.Trim();
            List<SqlTok> tokens;
            string reason;
            if (!CardSqlLexer.Tokenize(text, allowRefs, out tokens, out reason))
            {
                plan.Reason = reason;
                return plan;
            }
            CardSqlParser parser = new CardSqlParser(tokens, plan);
            if (!parser.Parse())
            {
                plan.Reason = parser.Error.Length > 0 ? parser.Error : "查询语法不受支持";
                return plan;
            }
            plan.Sql = FirstRowOnly(BuildParamSql(text, tokens, lookup, plan.Params), tokens);
            plan.Safe = true;
            return plan;
        }

        // 核对解析出的所有对象名与列名都在当前账套库 sys.objects / sys.columns 中存在，否则拒绝执行。
        internal static bool VerifySqlSchema(CardSqlPlan plan, ICardDb db, out string reason)
        {
            reason = "";
            if (plan == null || !plan.Safe || db == null)
            {
                reason = "查询未通过校验";
                return false;
            }
            if (!AllObjectsAllowed(plan.Tables, out reason))
            {
                return false;
            }
            Dictionary<string, HashSet<string>> scopes;
            List<HashSet<string>> allTables;
            if (!ResolveTableScopes(plan.Tables, db, out scopes, out allTables, out reason))
            {
                return false;
            }
            for (int i = 0; i < plan.ColRefs.Count; i++)
            {
                if (!CheckColRef(plan.ColRefs[i], scopes, allTables, plan.SelectAliases, out reason))
                {
                    return false;
                }
            }
            return true;
        }

        // 解析 [T,col] / [B,col] 单个字段引用。
        internal static bool TryParseFieldRef(string text, out string section, out string field)
        {
            section = "";
            field = "";
            string t = text == null ? "" : text.Trim();
            if (t.Length < 5 || t[0] != '[' || t[t.Length - 1] != ']')
            {
                return false;
            }
            int comma = t.IndexOf(',');
            if (comma != 2)
            {
                return false;
            }
            string sec = t.Substring(1, 1).ToUpperInvariant();
            string col = t.Substring(3, t.Length - 4).Trim();
            if ((sec != "T" && sec != "B") || !IsIdent(col))
            {
                return false;
            }
            section = sec;
            field = col;
            return true;
        }

        internal static bool IsIdent(string text)
        {
            if (text == null || text.Length == 0 || text.Length > 64)
            {
                return false;
            }
            for (int i = 0; i < text.Length; i++)
            {
                if (!IsIdentChar(text[i]))
                {
                    return false;
                }
            }
            return true;
        }

        static bool AllObjectsAllowed(List<CardSqlTable> tables, out string reason)
        {
            reason = "";
            for (int i = 0; i < tables.Count; i++)
            {
                if (!AllowedObjects.Contains(tables[i].Name))
                {
                    reason = "查询对象不在允许范围";
                    return false;
                }
            }
            return true;
        }

        // 只取第一行：缺 TOP 时补 TOP 1，已有 TOP n 时改为 1，避免整表读入内存（调用方只用首行）。
        // TOP 数字与 SELECT 词都在第一个参数之前，参数替换不会使这两处偏移失效。
        static string FirstRowOnly(string sql, List<SqlTok> tokens)
        {
            SqlTok first = tokens[0];
            SqlTok next = tokens.Count > 1 ? tokens[1] : first;
            if (next.Kind != SqlTokKind.Word || !string.Equals(next.Text, "top", StringComparison.OrdinalIgnoreCase))
            {
                return sql.Substring(0, first.End) + " top 1" + sql.Substring(first.End);
            }
            SqlTok num = tokens[2].Kind == SqlTokKind.LParen ? tokens[3] : tokens[2];
            return sql.Substring(0, num.Start) + "1" + sql.Substring(num.End);
        }

        static string BuildParamSql(string text, List<SqlTok> tokens,
            Func<string, string, string> lookup, List<string> args)
        {
            StringBuilder sb = new StringBuilder(text.Length);
            int cursor = 0;
            for (int i = 0; i < tokens.Count; i++)
            {
                SqlTok tok = tokens[i];
                if (tok.Kind != SqlTokKind.Param)
                {
                    continue;
                }
                if (tok.Start > cursor)
                {
                    sb.Append(text, cursor, tok.Start - cursor);
                }
                sb.Append('?');
                args.Add(lookup == null ? "" : (lookup(tok.RefSec, tok.RefCol) ?? ""));
                cursor = tok.End;
            }
            if (cursor < text.Length)
            {
                sb.Append(text, cursor, text.Length - cursor);
            }
            return sb.ToString();
        }

        static bool ResolveTableScopes(List<CardSqlTable> tables, ICardDb db,
            out Dictionary<string, HashSet<string>> scopes, out List<HashSet<string>> allTables, out string reason)
        {
            scopes = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            allTables = new List<HashSet<string>>();
            reason = "";
            if (tables.Count == 0)
            {
                reason = "查询未指定对象";
                return false;
            }
            for (int i = 0; i < tables.Count; i++)
            {
                CardSqlTable t = tables[i];
                HashSet<string> cols = db.ResolveColumns(t.Name);
                if (cols == null || cols.Count == 0)
                {
                    reason = "查询对象不存在或不可解析";
                    return false;
                }
                string qual = string.IsNullOrEmpty(t.Alias) ? t.Name : t.Alias;
                if (scopes.ContainsKey(qual))
                {
                    reason = "查询表别名重复";
                    return false;
                }
                scopes[qual] = cols;
                allTables.Add(cols);
            }
            return true;
        }

        static bool CheckColRef(CardSqlColRef col, Dictionary<string, HashSet<string>> scopes,
            List<HashSet<string>> allTables, HashSet<string> aliases, out string reason)
        {
            reason = "";
            if (col.Qualifier.Length > 0)
            {
                HashSet<string> cols;
                if (!scopes.TryGetValue(col.Qualifier, out cols) || !cols.Contains(col.Column))
                {
                    reason = "查询列不存在";
                    return false;
                }
                return true;
            }
            for (int i = 0; i < allTables.Count; i++)
            {
                if (allTables[i].Contains(col.Column))
                {
                    return true;
                }
            }
            if (col.IsOrderBy && aliases.Contains(col.Column))
            {
                return true;
            }
            reason = "查询列不存在";
            return false;
        }

        static bool IsIdentChar(char c)
        {
            return (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '_';
        }
    }
}
