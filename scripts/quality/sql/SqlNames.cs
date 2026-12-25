// SQL 门禁：库结构快照和名字集合。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace U8CoSqlGate
{
    // 一个表来源：别名和列名；Columns 为 null 表示列不可知，不查。
    public sealed class Source
    {
        public string Alias;
        public string Table;
        public HashSet<string> Columns;

        // 表名是空位：来源是哪个表不知道（区别于快照不收的库和没有登记列的临时表）。
        public bool Unknown;

        public Source(string alias, string table, IEnumerable<string> columns)
        {
            Alias = alias;
            Table = table;
            Columns = columns == null ? null : new HashSet<string>(columns, StringComparer.OrdinalIgnoreCase);
        }

        public bool Has(string column)
        {
            return Columns.Contains(column) || Snapshot.CustomColumn.IsMatch(column);
        }
    }

    // 快照一行一个对象：「库 类型 名字 列,列,…」（制表符分隔）；存储过程的列位置放参数名。
    public sealed class Snapshot
    {
        // 自定义项的扩展列随账套而定，不进快照。
        public static readonly Regex CustomColumn = new Regex("^c[hb]define[0-9]+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        readonly Dictionary<string, string[]> objects = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);

        HashSet<string> columns;

        public static Snapshot Load(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                return null;
            }
            Snapshot s = new Snapshot { columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase) };
            foreach (string line in File.ReadLines(path))
            {
                if (line.Length == 0 || line[0] == '#')
                {
                    continue;
                }
                string[] cells = line.Split('\t');
                string key = cells[0] + " " + cells[2];
                s.objects[key] = cells.Length > 3 && cells[3].Length > 0 ? cells[3].Split(',') : new string[0];
                s.columns.UnionWith(s.objects[key]);
            }
            return s;
        }

        public bool AnyColumn(string column)
        {
            return columns.Contains(column) || CustomColumn.IsMatch(column);
        }

        public bool Exists(string db, string name)
        {
            return objects.ContainsKey(db + " " + name);
        }

        public string[] Members(string db, string name)
        {
            string[] list;
            return objects.TryGetValue(db + " " + name, out list) ? list : null;
        }
    }

    public sealed class Finding
    {
        public string Rule;
        public string Message;
        public int At;
    }

    // 本门禁检查的一段文本和结果。
    public sealed class Job
    {
        public int Id;
        public List<Piece> Raw;
        public HashSet<string> Guards;
        public Reading Reading;
        public List<Finding> Findings = new List<Finding>();
        public string File;

        // 以语句关键字开头；否则是片段，拼不成语句时套外壳再试。
        public bool Whole;
        public bool Writes;
        public bool Shell;

        // 外壳只是猜的来源表（FROM 后面），名字不能下结论。
        public bool Blind;
    }
}
