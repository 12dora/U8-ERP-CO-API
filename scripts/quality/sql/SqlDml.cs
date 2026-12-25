// SQL 门禁：写语句、过程调用、CTE 与临时表登记，以及危险写法。
using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace U8CoSqlGate
{
    // 临时表和脚本自建表的列。先扫一遍全部语句登记，再逐条检查。
    public sealed class TempTables
    {
        readonly Dictionary<string, HashSet<string>> all = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> open = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<int, HashSet<string>> local = new Dictionary<int, HashSet<string>>();

        public void Add(Job job, string name, IEnumerable<string> columns)
        {
            HashSet<string> mine;
            if (!local.TryGetValue(job.Id, out mine))
            {
                local[job.Id] = mine = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            }
            mine.Add(name);
            HashSet<string> set;
            if (!all.TryGetValue(name, out set))
            {
                all[name] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            }
            if (columns == null)
            {
                open.Add(name);
                return;
            }
            set.UnionWith(columns);
        }

        public bool Created(string name)
        {
            return all.ContainsKey(name);
        }

        public bool Local(Job job, string name)
        {
            HashSet<string> mine;
            return local.TryGetValue(job.Id, out mine) && mine.Contains(name);
        }

        // 列不可知（没有登记、或有一处登记的列不可知）时 null。
        public IEnumerable<string> Columns(Job job, string name)
        {
            HashSet<string> set;
            return open.Contains(name) || !all.TryGetValue(name, out set) || set.Any(c => c.Contains(Filler.Mark)) ? null : set;
        }
    }

    // 第一遍：CREATE TABLE、DECLARE @t TABLE、ALTER TABLE ADD、SELECT … INTO。
    public sealed class Collector : TSqlFragmentVisitor
    {
        readonly Job job;
        readonly TempTables temps;
        readonly Loose loose;

        public Collector(Job job, TempTables temps, Loose loose)
        {
            this.loose = loose;
            this.job = job;
            this.temps = temps;
        }

        static IEnumerable<string> Names(TableDefinition table)
        {
            return table == null ? null : table.ColumnDefinitions.Select(c => c.ColumnIdentifier.Value);
        }

        public override void Visit(CreateTableStatement node)
        {
            temps.Add(job, node.SchemaObjectName.BaseIdentifier.Value, Names(node.Definition));
        }

        public override void Visit(ColumnDefinition node)
        {
            loose.Name(node.ColumnIdentifier.Value);
        }

        public override void Visit(DeclareTableVariableBody node)
        {
            temps.Add(job, node.VariableName.Value, Names(node.Definition));
        }

        public override void Visit(AlterTableAddTableElementStatement node)
        {
            string name = node.SchemaObjectName.BaseIdentifier.Value;
            if (name.StartsWith("#", StringComparison.Ordinal))
            {
                temps.Add(job, name, Names(node.Definition));
            }
        }

        public override void Visit(SelectStatement node)
        {
            if (node.Into == null)
            {
                return;
            }
            QueryExpression query = node.QueryExpression;
            while (query is BinaryQueryExpression)
            {
                query = ((BinaryQueryExpression)query).FirstQueryExpression;
            }
            QuerySpecification spec = query as QuerySpecification;
            List<string> names = new List<string>();
            foreach (SelectElement element in spec == null ? new List<SelectElement>() : spec.SelectElements)
            {
                SelectScalarExpression one = element as SelectScalarExpression;
                string name = one == null ? "" : Resolver.NameOf(one);
                names.Add(name.Length == 0 ? null : name);
            }
            temps.Add(job, node.Into.BaseIdentifier.Value, spec == null || names.Contains(null) ? null : names);
        }

        // 别的片段里可能引用；本语句里由 Resolver 按作用域解析。
        public override void Visit(CommonTableExpression node)
        {
            temps.Add(job, node.ExpressionName.Value, null);
        }

        public override void Visit(CreateFunctionStatement node)
        {
            temps.Add(job, node.Name.BaseIdentifier.Value, null);
        }

        public override void Visit(CreateProcedureStatement node)
        {
            temps.Add(job, node.ProcedureReference.Name.BaseIdentifier.Value, null);
        }

        public override void Visit(CreateViewStatement node)
        {
            temps.Add(job, node.SchemaObjectName.BaseIdentifier.Value, null);
        }
    }

    public partial class Resolver
    {
        // ---- CTE ----
        void With(WithCtesAndXmlNamespaces with)
        {
            if (with == null)
            {
                return;
            }
            foreach (CommonTableExpression cte in with.CommonTableExpressions)
            {
                List<string> named = cte.Columns.Count > 0 ? cte.Columns.Select(c => c.Value).ToList() : null;
                ctes[cte.ExpressionName.Value] = named;
                ctes[cte.ExpressionName.Value] = Merge(Columns(cte.QueryExpression), named);
            }
        }

        static List<string> Merge(List<string> found, List<string> named)
        {
            return named ?? found;
        }

        public override void ExplicitVisit(SelectStatement node)
        {
            With(node.WithCtesAndXmlNamespaces);
            Columns(node.QueryExpression);
            Isolation(node.OptimizerHints);
            ctes.Clear();
        }

        void Isolation(IList<OptimizerHint> hints)
        {
            foreach (OptimizerHint hint in hints)
            {
                TableHintsOptimizerHint table = hint as TableHintsOptimizerHint;
                foreach (TableHint one in table == null ? new List<TableHint>() : table.TableHints)
                {
                    Hint(one, hint);
                }
            }
        }

        void Hint(TableHint hint, TSqlFragment at)
        {
            if (empty)
            {
                return;
            }
            if (hint.HintKind == TableHintKind.NoLock || hint.HintKind == TableHintKind.ReadUncommitted)
            {
                Dirty(at);
            }
        }

        void Dirty(TSqlFragment at)
        {
            Report("SQL-DIRTY", at, "脏读（NOLOCK / READ UNCOMMITTED）");
        }

        public override void ExplicitVisit(SetTransactionIsolationLevelStatement node)
        {
            if (node.Level == IsolationLevel.ReadUncommitted)
            {
                Dirty(node);
            }
        }

        // ---- 写 ----
        bool IsReal(Source target)
        {
            return target != null && target.Table != null && !target.Table.StartsWith("#", StringComparison.Ordinal);
        }

        // 目标是 FROM 里的别名时取那个来源，否则按表名解析并加进作用域。
        Source Target(TableReference table, FromClause from)
        {
            foreach (TableReference one in from == null ? new List<TableReference>() : from.TableReferences)
            {
                Add(one);
            }
            NamedTableReference named = table as NamedTableReference;
            if (named != null && named.SchemaObject.Identifiers.Count == 1)
            {
                Source hit = scope.Sources.FirstOrDefault(s => Same(s.Alias, named.SchemaObject.BaseIdentifier.Value));
                if (hit != null)
                {
                    return hit;
                }
            }
            Source target = Leaf(table);
            if (named != null && target.Table != null && from != null)
            {
                Source same = scope.Sources.FirstOrDefault(s => Same(s.Table, target.Table));
                if (same != null)
                {
                    return same;
                }
            }
            scope.Sources.Add(target);
            return target;
        }

        void Written(Source target)
        {
            job.Writes |= IsReal(target) && !(job.Shell && IsHole(target.Table));
        }

        void NoCondition(TSqlFragment node, string verb, Source target, FromClause from, WhereClause where, TopRowFilter top)
        {
            bool joined = from != null && from.TableReferences.Any(t => t is QualifiedJoin || t is UnqualifiedJoin);
            if (IsReal(target) && where == null && !joined && top == null && !IsHole(target.Table)
                && !job.Shell && !job.Reading.OpenIn(node.StartOffset, node.StartOffset + node.FragmentLength + 2))
            {
                Report("SQL-WHERE", node, verb + " " + target.Table + " 没有条件");
            }
        }

        public override void ExplicitVisit(UpdateStatement node)
        {
            With(node.WithCtesAndXmlNamespaces);
            UpdateSpecification spec = node.UpdateSpecification;
            Scope keep = scope;
            scope = new Scope(keep);
            Source target = Target(spec.Target, spec.FromClause);
            Written(target);
            NoCondition(node, "UPDATE", target, spec.FromClause, spec.WhereClause, spec.TopRowFilter);
            Walk(spec.TopRowFilter);
            Sets(spec.SetClauses, target);
            Walk(spec.WhereClause);
            Outputs(spec.OutputClause, spec.OutputIntoClause, target);
            scope = keep;
            ctes.Clear();
        }

        void Sets(IList<SetClause> clauses, Source target)
        {
            foreach (SetClause clause in clauses)
            {
                AssignmentSetClause set = clause as AssignmentSetClause;
                if (set == null)
                {
                    Walk(clause);
                    continue;
                }
                TargetColumn(set.Column, target);
                Walk(set.NewValue);
            }
        }

        void TargetColumn(ColumnReferenceExpression column, Source target)
        {
            if (column == null || column.MultiPartIdentifier == null)
            {
                return;
            }
            string name = column.MultiPartIdentifier.Identifiers.Last().Value;
            if (target.Columns != null && !IsHole(name) && !target.Has(name) && !job.Guards.Contains(name))
            {
                Report("SQL-COLUMN", column, (target.Table ?? target.Alias) + " 没有列 " + name);
            }
        }

        public override void ExplicitVisit(DeleteStatement node)
        {
            With(node.WithCtesAndXmlNamespaces);
            DeleteSpecification spec = node.DeleteSpecification;
            Scope keep = scope;
            scope = new Scope(keep);
            Source target = Target(spec.Target, spec.FromClause);
            Written(target);
            NoCondition(node, "DELETE", target, spec.FromClause, spec.WhereClause, spec.TopRowFilter);
            Walk(spec.TopRowFilter);
            Walk(spec.WhereClause);
            Outputs(spec.OutputClause, spec.OutputIntoClause, target);
            scope = keep;
            ctes.Clear();
        }

        void Outputs(OutputClause output, OutputIntoClause into, Source target)
        {
            IList<SelectElement> elements = output != null ? output.SelectColumns : into != null ? into.SelectColumns : null;
            if (elements == null)
            {
                return;
            }
            Scope keep = scope;
            scope = new Scope(keep);
            scope.Sources.Add(new Source("inserted", null, target.Columns));
            scope.Sources.Add(new Source("deleted", null, target.Columns));
            foreach (SelectElement element in elements)
            {
                Walk(element);
            }
            scope = keep;
        }

        public override void ExplicitVisit(InsertStatement node)
        {
            With(node.WithCtesAndXmlNamespaces);
            InsertSpecification spec = node.InsertSpecification;
            Scope keep = scope;
            scope = new Scope(keep);
            Source target = Leaf(spec.Target);
            scope = keep;
            Written(target);
            foreach (ColumnReferenceExpression column in spec.Columns)
            {
                TargetColumn(column, target);
            }
            SelectInsertSource select = spec.InsertSource as SelectInsertSource;
            ValuesInsertSource values = spec.InsertSource as ValuesInsertSource;
            if (select != null)
            {
                Count(spec, target, Columns(select.Select), select);
                Star(spec, target, select);
            }
            else if (values != null)
            {
                foreach (RowValue row in values.RowValues)
                {
                    Count(spec, target, row.ColumnValues.Select(v => "").ToList(), row);
                    Walk(row);
                }
            }
            else
            {
                Walk(spec.InsertSource);
            }
            scope = new Scope(keep);
            Outputs(spec.OutputClause, spec.OutputIntoClause, target);
            scope = keep;
            ctes.Clear();
        }

        void Count(InsertSpecification spec, Source target, List<string> given, TSqlFragment at)
        {
            bool unsure = given == null || spec.Columns.Any(c => IsHole(c.MultiPartIdentifier.Identifiers.Last().Value)) || HasHole(at);
            if (!unsure && spec.Columns.Count > 0 && spec.Columns.Count != given.Count)
            {
                Report("SQL-COUNT", at, "INSERT 写 " + spec.Columns.Count + " 列，给了 " + given.Count + " 个值");
            }
        }

        static bool HasHole(TSqlFragment node)
        {
            HoleFinder finder = new HoleFinder();
            node.Accept(finder);
            return finder.Found;
        }

        void Star(InsertSpecification spec, Source target, SelectInsertSource select)
        {
            QuerySpecification query = select.Select as QuerySpecification;
            if (query != null && (IsReal(target) || spec.Columns.Count > 0) && query.SelectElements.Any(e => e is SelectStarExpression))
            {
                Report("SQL-STAR", select, "INSERT 用 SELECT *，目标 " + (target.Table ?? target.Alias) + " 的列是固定的");
            }
        }

        public override void ExplicitVisit(MergeStatement node)
        {
            With(node.WithCtesAndXmlNamespaces);
            MergeSpecification spec = node.MergeSpecification;
            Scope keep = scope;
            scope = new Scope(keep);
            Source bare = Leaf(spec.Target);
            Source target = new Source(spec.TableAlias == null ? bare.Alias : spec.TableAlias.Value, bare.Table, bare.Columns);
            scope.Sources.Add(target);
            Written(target);
            Add(spec.TableReference);
            Walk(spec.SearchCondition);
            ColumnFinder finder = new ColumnFinder();
            spec.SearchCondition.Accept(finder);
            if (IsReal(target) && !finder.Found)
            {
                Report("SQL-WHERE", spec.SearchCondition, "MERGE " + target.Table + " 的 ON 没有比较任何列");
            }
            foreach (MergeActionClause clause in spec.ActionClauses)
            {
                Action(clause, target);
            }
            Outputs(spec.OutputClause, spec.OutputIntoClause, target);
            scope = keep;
            ctes.Clear();
        }

        void Action(MergeActionClause clause, Source target)
        {
            Walk(clause.SearchCondition);
            UpdateMergeAction update = clause.Action as UpdateMergeAction;
            InsertMergeAction insert = clause.Action as InsertMergeAction;
            if (clause.Condition == MergeCondition.NotMatchedBySource && clause.SearchCondition == null && IsReal(target))
            {
                Report("SQL-WHERE", clause, "MERGE " + target.Table + " 的 NOT MATCHED BY SOURCE 分支没有条件，会改到来源以外的所有行");
            }
            if (update != null)
            {
                Sets(update.SetClauses, target);
            }
            if (insert != null)
            {
                foreach (ColumnReferenceExpression column in insert.Columns)
                {
                    TargetColumn(column, target);
                }
                Walk(insert.Source);
            }
        }

        // ---- 过程 ----
        public override void ExplicitVisit(ExecutableProcedureReference node)
        {
            ProcedureReferenceName wrap = node.ProcedureReference;
            SchemaObjectName name = wrap == null || wrap.ProcedureReference == null ? null : wrap.ProcedureReference.Name;
            if (snap != null && name != null)
            {
                Procedure(node, name);
            }
            foreach (ExecuteParameter p in node.Parameters)
            {
                if (!(p.ParameterValue is ColumnReferenceExpression))
                {
                    Walk(p.ParameterValue);
                }
            }
        }

        void Procedure(ExecutableProcedureReference node, SchemaObjectName name)
        {
            string proc = name.BaseIdentifier.Value;
            string db = IsHole(proc) || IsHole(Part(name.DatabaseIdentifier)) ? null : Database(name);
            if (db != null && snap.Exists(db, proc))
            {
                Arguments(node, proc, snap.Members(db, proc));
            }
            else if (db != null && !job.Guards.Contains(proc) && !temps.Created(proc))
            {
                Report("SQL-OBJECT", name, "没有存储过程 " + proc);
            }
        }

        void Arguments(ExecutableProcedureReference node, string proc, string[] known)
        {
            if (node.Parameters.Count > known.Length)
            {
                Report("SQL-PARAM", node, proc + " 只有 " + known.Length + " 个参数，给了 " + node.Parameters.Count + " 个");
            }
            foreach (ExecuteParameter p in node.Parameters)
            {
                if (p.Variable != null && !IsHole(p.Variable.Name) && !known.Contains(p.Variable.Name, StringComparer.OrdinalIgnoreCase))
                {
                    Report("SQL-PARAM", p, proc + " 没有参数 " + p.Variable.Name);
                }
            }
        }
    }

    sealed class HoleFinder : TSqlFragmentVisitor
    {
        public bool Found;

        public override void Visit(Identifier node)
        {
            Found |= node.Value.Contains(Filler.Mark);
        }
    }

    sealed class ColumnFinder : TSqlFragmentVisitor
    {
        public bool Found;

        public override void Visit(ColumnReferenceExpression node)
        {
            Found = true;
        }
    }
}
