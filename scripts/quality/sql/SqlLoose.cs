// SQL 门禁：一段文本里看不全的名字。片段和之后还会拼接的语句，别名或来源表可能写在同一文件的另一段里，
// 所以先记下，全部文本解析完再对照同一文件里出现过的别名、列名判断。
using System;
using System.Collections.Generic;
using System.Linq;

namespace U8CoSqlGate
{
    public sealed class Loose
    {
        sealed class Pending
        {
            public Job Job;
            public int At;
            public string Alias;
            public string Column;
            public bool Open;
        }

        readonly Snapshot snap;
        readonly Dictionary<string, List<Source>> aliases = new Dictionary<string, List<Source>>(StringComparer.OrdinalIgnoreCase);

        // 文件 → 按文字找到的别名（单独成一个字符串的名字前面有单引号）；文件 → 互相引用的文件。
        public Dictionary<string, HashSet<string>> Names;
        public Dictionary<string, HashSet<string>> Links;

        readonly HashSet<string> columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> prefixes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly List<Pending> pending = new List<Pending>();

        public Loose(Snapshot snap)
        {
            this.snap = snap;
        }

        public void Define(Job job, Source source)
        {
            if (source.Alias == null)
            {
                return;
            }
            lock (pending)
            {
                List<Source> list;
                string key = job.File + " " + source.Alias;
                if (!aliases.TryGetValue(key, out list))
                {
                    aliases[key] = list = new List<Source>();
                }
                list.Add(source);
            }
        }

        // 查询输出、临时表等自定的列名；AS k_ + 变量 这样拼出来的名字记前半段。
        public void Name(string column)
        {
            lock (pending)
            {
                int cut = Filler.IsSpliced(column) ? column.IndexOf(Filler.Mark, StringComparison.Ordinal) : -1;
                (cut > 1 ? prefixes : columns).Add(cut > 1 ? column.Substring(0, cut) : column);
            }
        }

        public void Ask(Job job, int at, string alias, string column, bool open)
        {
            lock (pending)
            {
                if (!job.Blind && !(column != null && job.Guards.Contains(column)))
                {
                    pending.Add(new Pending { Job = job, At = at, Alias = alias, Column = column, Open = open });
                }
            }
        }

        public void Settle()
        {
            foreach (Pending p in pending)
            {
                Finding found = p.Alias == null ? Bare(p) : Qualified(p);
                if (found != null)
                {
                    found.At = p.At;
                    p.Job.Findings.Add(found);
                }
            }
        }

        bool Known(string column)
        {
            return snap == null || column == null || snap.AnyColumn(column) || columns.Contains(column) || Spliced(column);
        }

        bool Spliced(string column)
        {
            return prefixes.Any(p => column.StartsWith(p, StringComparison.OrdinalIgnoreCase));
        }

        bool Written(string file, string alias)
        {
            return Has(file, alias) || Has(file, "'" + alias) || Nearby(file, alias, 2);
        }

        // 引用这个文件或被它引用的文件里有没有这个别名；hops 为 2 时隔一层的也算。
        bool Nearby(string file, string alias, int hops)
        {
            HashSet<string> links;
            return Links.TryGetValue(file, out links) && links.Any(f => Has(f, alias) || hops > 1 && (Has(f, "'" + alias) || Nearby(f, alias, 1)));
        }

        bool Has(string file, string alias)
        {
            HashSet<string> names;
            return Names.TryGetValue(file, out names) && names.Contains(alias);
        }

        Finding Bare(Pending p)
        {
            return Known(p.Column) ? null : new Finding { Rule = "SQL-COLUMN", Message = "没有哪个表有列 " + p.Column };
        }

        Finding Qualified(Pending p)
        {
            List<Source> list;
            if (!aliases.TryGetValue(p.Job.File + " " + p.Alias, out list))
            {
                return Written(p.Job.File, p.Alias) ? Bare(p)
                    : new Finding { Rule = "SQL-ALIAS", Message = "没有别名 " + p.Alias + "（" + p.Alias + "." + (p.Column ?? "*") + "）" };
            }
            bool foreign = list.Any(s => s.Columns == null && !s.Unknown);
            bool vague = p.Open || list.Any(s => s.Unknown) || Nearby(p.Job.File, p.Alias, 1);
            return foreign ? null : vague ? Bare(p) : Member(p, list);
        }

        // 别名只在本文件里出现过，来源表都看得到：其中至少一个要有这个列。
        Finding Member(Pending p, List<Source> list)
        {
            string tables = string.Join("、", list.Select(s => s.Table ?? s.Alias).Distinct());
            return p.Column == null || list.Any(s => s.Has(p.Column)) || Spliced(p.Column) ? null
                : new Finding { Rule = "SQL-COLUMN", Message = "别名 " + p.Alias + "（" + tables + "）没有列 " + p.Column };
        }
    }
}
