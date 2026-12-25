// SQL 门禁：列引用和函数调用，在作用域里找来源。
using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace U8CoSqlGate
{
    public partial class Resolver
    {
        static readonly HashSet<string> DateParts = new HashSet<string>(
            new string[] { "DATEADD", "DATEDIFF", "DATEPART", "DATENAME", "DATEDIFF_BIG" }, StringComparer.OrdinalIgnoreCase);

        // 2014 之后才有的函数：U8 的库可能是 100 / 120 兼容级别，服务器可能是 2014。
        static readonly HashSet<string> Newer = new HashSet<string>(
            ("STRING_AGG STRING_SPLIT TRIM CONCAT_WS TRANSLATE JSON_VALUE JSON_QUERY JSON_MODIFY ISJSON STRING_ESCAPE COMPRESS DECOMPRESS"
            + " DATEDIFF_BIG GREATEST LEAST GENERATE_SERIES DATETRUNC APPROX_COUNT_DISTINCT").Split(' '), StringComparer.OrdinalIgnoreCase);

        public override void ExplicitVisit(ColumnReferenceExpression node)
        {
            if (node.ColumnType != ColumnType.Regular || node.MultiPartIdentifier == null || scope == null)
            {
                return;
            }
            IList<Identifier> ids = node.MultiPartIdentifier.Identifiers;
            string column = ids[ids.Count - 1].Value;
            if (IsHole(column) || column.StartsWith("$", StringComparison.Ordinal))
            {
                return;
            }
            if (ids.Count > 1)
            {
                Qualified(node, ids[ids.Count - 2].Value, column);
                return;
            }
            Plain(node, column);
        }

        void Qualified(TSqlFragment node, string alias, string column)
        {
            if (IsHole(alias))
            {
                return;
            }
            for (Scope s = scope; s != null; s = s.Parent)
            {
                Source source = s.Sources.FirstOrDefault(x => Same(x.Alias, alias)) ?? s.Sources.FirstOrDefault(x => Same(x.Table, alias));
                if (source != null)
                {
                    Member(node, source, alias, column);
                    return;
                }
            }
            if (!All().Any(x => x.Alias == null ? !job.Shell : Filler.IsSpliced(x.Alias)))
            {
                loose.Ask(job, node.StartOffset, alias, column, open);
            }
        }

        void Member(TSqlFragment node, Source source, string alias, string column)
        {
            if (source.Columns != null && !source.Has(column) && !job.Guards.Contains(column))
            {
                Report("SQL-COLUMN", node, (source.Table ?? alias) + " 没有列 " + column);
            }
        }

        void Plain(TSqlFragment node, string column)
        {
            for (Scope s = scope; s != null; s = s.Parent)
            {
                bool aliased = s.SelectAliases != null && s.SelectAliases.Contains(column);
                if (aliased || s.Sources.Any(x => x.Columns == null))
                {
                    Hidden(node, s, aliased ? null : column);
                    return;
                }
                List<Source> hits = s.Sources.Where(x => x.Has(column)).ToList();
                if (hits.Count > 1 && !Snapshot.CustomColumn.IsMatch(column))
                {
                    Report("SQL-AMBIGUOUS", node, "列 " + column + " 同时在 " + string.Join("、", hits.Select(h => h.Alias)) + " 中");
                }
                if (hits.Count > 0)
                {
                    return;
                }
            }
            Missing(node, column);
        }

        // 有来源的列不可知：表名是拼接进来的时候，至少要有一个表有这个列。
        void Hidden(TSqlFragment node, Scope at, string column)
        {
            if (column != null && at.Sources.Any(x => x.Unknown))
            {
                loose.Ask(job, node.StartOffset, null, column, open);
            }
        }

        void Missing(TSqlFragment node, string column)
        {
            if (open || !All().Any())
            {
                loose.Ask(job, node.StartOffset, null, column, open);
            }
            else if (!job.Guards.Contains(column))
            {
                Report("SQL-COLUMN", node, string.Join("、", All().Select(x => x.Table ?? x.Alias).Distinct()) + " 没有列 " + column);
            }
        }

        IEnumerable<Source> All()
        {
            for (Scope s = scope; s != null; s = s.Parent)
            {
                foreach (Source source in s.Sources)
                {
                    yield return source;
                }
            }
        }

        void Function(TSqlFragment node, string schema, string name)
        {
            bool known = IsHole(name) || snap.Exists("UFDATA", name) || job.Guards.Contains(name) || temps.Created(name);
            if (Same(schema, "dbo") && !known)
            {
                Report("SQL-OBJECT", node, "没有函数 dbo." + name);
            }
        }

        public override void ExplicitVisit(FunctionCall node)
        {
            string name = node.FunctionName.Value;
            MultiPartIdentifierCallTarget target = node.CallTarget as MultiPartIdentifierCallTarget;
            if (node.CallTarget == null && Newer.Contains(name))
            {
                Report("SQL-VERSION", node, "函数 " + name + " 需要 SQL Server 2016 或更高版本");
            }
            if (snap != null && target != null && target.MultiPartIdentifier.Identifiers.Count == 1)
            {
                Function(node, target.MultiPartIdentifier.Identifiers[0].Value, name);
            }
            for (int i = DateParts.Contains(name) ? 1 : 0; i < node.Parameters.Count; i++)
            {
                Walk(node.Parameters[i]);
            }
            Walk(node.OverClause);
            Walk(node.WithinGroupClause);
            if (node.CallTarget != null && target == null)
            {
                Walk(node.CallTarget);
            }
        }
    }
}
