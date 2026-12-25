// SQL 门禁：别名、CTE、派生表、临时表的解析，对照快照查对象和列。
using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace U8CoSqlGate
{
    public sealed class Scope
    {
        public readonly List<Source> Sources = new List<Source>();
        public readonly Scope Parent;
        public HashSet<string> SelectAliases;

        public Scope(Scope parent)
        {
            Parent = parent;
        }
    }

    // 遍历语法树：进入查询时建作用域，遇到列引用时在作用域里找。
    public partial class Resolver : TSqlFragmentVisitor
    {
        readonly Job job;
        readonly Snapshot snap;
        readonly TempTables temps;
        readonly Loose loose;
        readonly Dictionary<string, List<string>> ctes = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        readonly bool open;
        Scope scope;

        public Resolver(Job job, Snapshot snap, TempTables temps, Loose loose)
        {
            this.job = job;
            this.snap = snap;
            this.temps = temps;
            this.loose = loose;
            open = job.Reading.Open;
        }

        void Report(string rule, TSqlFragment at, string message)
        {
            if (job.Blind)
            {
                return;
            }
            job.Findings.Add(new Finding { Rule = rule, Message = message, At = at.StartOffset });
        }

        static bool IsHole(string name)
        {
            return name != null && name.IndexOf(Filler.Mark, StringComparison.Ordinal) >= 0;
        }

        // ---- 查询 ----
        public override void ExplicitVisit(QuerySpecification node)
        {
            Columns(node);
        }

        public override void ExplicitVisit(BinaryQueryExpression node)
        {
            Columns(node);
        }

        // 遍历一个查询并给出它的输出列；null 表示不可知。
        List<string> Columns(QueryExpression query)
        {
            QueryParenthesisExpression inner = query as QueryParenthesisExpression;
            if (inner != null)
            {
                return Columns(inner.QueryExpression);
            }
            BinaryQueryExpression pair = query as BinaryQueryExpression;
            if (pair != null)
            {
                List<string> first = Columns(pair.FirstQueryExpression);
                List<string> second = Columns(pair.SecondQueryExpression);
                if (first != null && second != null && first.Count != second.Count)
                {
                    Report("SQL-UNION", pair.SecondQueryExpression, "UNION / EXCEPT 两边列数不同：" + first.Count + " 与 " + second.Count);
                }
                return first;
            }
            QuerySpecification spec = query as QuerySpecification;
            return spec == null ? null : Specification(spec);
        }

        List<string> Specification(QuerySpecification node)
        {
            Scope keep = scope;
            scope = new Scope(keep);
            bool wasEmpty = empty;
            empty |= Never(node.WhereClause);
            if (node.FromClause != null)
            {
                foreach (TableReference table in node.FromClause.TableReferences)
                {
                    Add(table);
                }
            }
            Walk(node.TopRowFilter);
            List<string> output = Output(node.SelectElements);
            Walk(node.WhereClause);
            Walk(node.GroupByClause);
            Walk(node.HavingClause);
            if (node.OrderByClause != null)
            {
                scope.SelectAliases = new HashSet<string>(output ?? new List<string>(), StringComparer.OrdinalIgnoreCase);
                Walk(node.OrderByClause);
            }
            scope = keep;
            empty = wasEmpty;
            return output;
        }

        bool empty;

        // WHERE 1=2 这类取空结构的查询：一行也不读。
        static bool Never(WhereClause where)
        {
            BooleanComparisonExpression one = where == null ? null : where.SearchCondition as BooleanComparisonExpression;
            Literal a = one == null ? null : one.FirstExpression as Literal;
            Literal b = one == null ? null : one.SecondExpression as Literal;
            return a != null && b != null && one.ComparisonType == BooleanComparisonType.Equals && a.Value != b.Value;
        }

        void Walk(TSqlFragment node)
        {
            if (node != null)
            {
                node.Accept(this);
            }
        }

        List<string> Output(IList<SelectElement> elements)
        {
            List<string> names = new List<string>();
            TSqlFragment last = elements[elements.Count - 1];
            bool open = job.Reading.OpenIn(elements[0].StartOffset, last.StartOffset + last.FragmentLength + 2);
            foreach (SelectElement element in elements)
            {
                Walk(element);
                SelectStarExpression star = element as SelectStarExpression;
                if (star != null)
                {
                    List<string> all = Star(star);
                    open |= all == null;
                    names.AddRange(all ?? new List<string>());
                    continue;
                }
                SelectScalarExpression one = element as SelectScalarExpression;
                if (one != null)
                {
                    string name = NameOf(one);
                    open |= IsHole(name);
                    if (one.ColumnName != null)
                    {
                        loose.Name(name);
                    }
                    names.Add(name);
                }
            }
            return open ? null : names;
        }

        internal static string NameOf(SelectScalarExpression one)
        {
            if (one.ColumnName != null)
            {
                return one.ColumnName.Value;
            }
            ColumnReferenceExpression column = one.Expression as ColumnReferenceExpression;
            return column != null && column.MultiPartIdentifier != null ? column.MultiPartIdentifier.Identifiers.Last().Value : "";
        }

        List<string> Star(SelectStarExpression star)
        {
            string alias = star.Qualifier == null ? null : star.Qualifier.Identifiers.Last().Value;
            List<string> all = new List<string>();
            List<Source> from = scope.Sources.Where(s => alias == null || Same(s.Alias, alias)).ToList();
            if (from.Count == 0 && alias != null && !IsHole(alias))
            {
                loose.Ask(job, star.StartOffset, alias, null, open);
            }
            foreach (Source source in from)
            {
                if (source.Columns == null || source.Table != null)
                {
                    return null;
                }
                all.AddRange(source.Columns);
            }
            return from.Count == 0 ? null : all;
        }

        static bool Same(string a, string b)
        {
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }

        // ---- 表来源 ----
        void Add(TableReference table)
        {
            QualifiedJoin join = table as QualifiedJoin;
            if (join != null)
            {
                Add(join.FirstTableReference);
                Add(join.SecondTableReference);
                Walk(join.SearchCondition);
                return;
            }
            UnqualifiedJoin cross = table as UnqualifiedJoin;
            if (cross != null)
            {
                Add(cross.FirstTableReference);
                bool apply = cross.UnqualifiedJoinType == UnqualifiedJoinType.CrossApply || cross.UnqualifiedJoinType == UnqualifiedJoinType.OuterApply;
                lateral = apply;
                Add(cross.SecondTableReference);
                lateral = false;
                return;
            }
            JoinParenthesisTableReference paren = table as JoinParenthesisTableReference;
            if (paren != null)
            {
                Add(paren.Join);
                return;
            }
            Source source = Leaf(table);
            loose.Define(job, source);
            scope.Sources.Add(source);
        }

        bool lateral;

        Source Leaf(TableReference table)
        {
            NamedTableReference named = table as NamedTableReference;
            if (named != null)
            {
                foreach (TableHint hint in named.TableHints)
                {
                    Hint(hint, hint);
                }
                return Named(named.SchemaObject, named.Alias == null ? null : named.Alias.Value);
            }
            QueryDerivedTable derived = table as QueryDerivedTable;
            if (derived != null)
            {
                return Derived(derived);
            }
            InlineDerivedTable values = table as InlineDerivedTable;
            if (values != null)
            {
                foreach (RowValue row in values.RowValues)
                {
                    Walk(row);
                }
                return new Source(values.Alias.Value, null, values.Columns.Select(c => c.Value));
            }
            return Other(table);
        }

        Source Derived(QueryDerivedTable derived)
        {
            Scope keep = scope;
            if (!lateral)
            {
                scope = scope.Parent;
            }
            bool side = lateral;
            lateral = false;
            List<string> columns = Columns(derived.QueryExpression);
            lateral = side;
            scope = keep;
            if (derived.Columns.Count > 0)
            {
                columns = derived.Columns.Select(c => c.Value).ToList();
            }
            return new Source(derived.Alias == null ? null : derived.Alias.Value, null, columns);
        }

        Source Other(TableReference table)
        {
            SchemaObjectFunctionTableReference fn = table as SchemaObjectFunctionTableReference;
            VariableTableReference variable = table as VariableTableReference;
            TableReferenceWithAlias aliased = table as TableReferenceWithAlias;
            string alias = aliased == null || aliased.Alias == null ? null : aliased.Alias.Value;
            if (fn != null && Same(fn.SchemaObject.BaseIdentifier.Value, "nodes"))
            {
                return new Source(alias, null, fn.Columns.Select(c => c.Value));
            }
            if (fn != null)
            {
                foreach (ScalarExpression p in fn.Parameters)
                {
                    Walk(p);
                }
                Source found = Named(fn.SchemaObject, alias);
                return fn.Columns.Count > 0 ? new Source(alias, null, fn.Columns.Select(c => c.Value)) : new Source(alias ?? found.Alias, null, found.Columns);
            }
            if (variable != null)
            {
                return new Source(alias ?? variable.Variable.Name, null, temps.Columns(job, variable.Variable.Name));
            }
            return new Source(alias, null, null);
        }

        Source Named(SchemaObjectName name, string alias)
        {
            string table = name.BaseIdentifier.Value;
            string label = alias ?? table;
            if (IsHole(table) || IsHole(Part(name.SchemaIdentifier)))
            {
                return new Source(label, table, null) { Unknown = true };
            }
            List<string> cte;
            if (name.Identifiers.Count == 1 && ctes.TryGetValue(table, out cte))
            {
                return new Source(label, null, cte);
            }
            if (table.StartsWith("#", StringComparison.Ordinal) || temps.Local(job, table))
            {
                return new Source(label, null, temps.Columns(job, table));
            }
            return new Source(label, table, Real(name, table));
        }

        static string Part(Identifier id)
        {
            return id == null ? null : id.Value;
        }

        // 先判断存在再用，但判断和使用在同一个条件或语句里：SQL Server 编译整条语句，表不存在时照样报「对象名无效」。
        bool SameStatement(string table)
        {
            for (int i = root == null ? 0 : root.FirstTokenIndex; root != null && i <= root.LastTokenIndex; i++)
            {
                TSqlParserToken token = root.ScriptTokenStream[i];
                bool text = token.TokenType == TSqlTokenType.AsciiStringLiteral || token.TokenType == TSqlTokenType.UnicodeStringLiteral;
                if (text && Same(token.Text.TrimStart('N', 'n').Trim('\'').Split('.').Last().Trim('[', ']'), table))
                {
                    return true;
                }
            }
            return false;
        }

        TSqlFragment root;

        public override void ExplicitVisit(IfStatement node)
        {
            root = node.Predicate;
            Walk(node.Predicate);
            root = null;
            Walk(node.ThenStatement);
            Walk(node.ElseStatement);
        }

        // 真实表 / 视图 / 表函数的列。快照没有对应的库时不查。
        IEnumerable<string> Real(SchemaObjectName name, string table)
        {
            string db = Database(name);
            if (snap == null || db == null || IsHole(Part(name.DatabaseIdentifier)) && !snap.Exists(db, table))
            {
                return null;
            }
            if (!snap.Exists(db, table))
            {
                if (!job.Guards.Contains(table) && !temps.Created(table))
                {
                    Report("SQL-OBJECT", name, "没有对象 " + table);
                }
                else if (SameStatement(table))
                {
                    Report("SQL-GUARD", name, "先判断 " + table + " 存在再读它，但写在同一个条件里，表不存在时仍会报错，应分成两层 IF");
                }
                return null;
            }
            return snap.Members(db, table);
        }

        internal static string Database(SchemaObjectName name)
        {
            string schema = Part(name.SchemaIdentifier);
            if (Same(schema, "sys") || Same(schema, "INFORMATION_SCHEMA") || name.ServerIdentifier != null)
            {
                return null;
            }
            string db = Part(name.DatabaseIdentifier);
            if (db == null)
            {
                return name.BaseIdentifier.Value.StartsWith("sp_", StringComparison.OrdinalIgnoreCase)
                    || name.BaseIdentifier.Value.StartsWith("sys", StringComparison.OrdinalIgnoreCase) ? null : "UFDATA";
            }
            if (IsHole(db))
            {
                return "UFDATA";
            }
            return db.StartsWith("UFMeta", StringComparison.OrdinalIgnoreCase) ? "UFMeta"
                : db.StartsWith("UFDATA", StringComparison.OrdinalIgnoreCase) ? "UFDATA" : null;
        }
    }
}
