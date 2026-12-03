using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace U8Co
{
    // 一个按分类授权的对象：档案表、档案编码列（本仓库常量）和档案表上存分类编码的列（账套库 AA_AuthClassDic_Base.cBusObCCode，
    // 已按标识符校验）。ClassColumn 为 null 表示「按分类授权但分类列用不了」（不合规的列名、多个维度）：一律不放行。
    internal sealed class PermClassMap
    {
        public readonly string Obj;
        public readonly string ArchiveTable;
        public readonly string ArchiveCode;
        public readonly string ClassColumn;

        public PermClassMap(string obj, string table, string code, string classColumn)
        {
            Obj = obj;
            ArchiveTable = table;
            ArchiveCode = code;
            ClassColumn = classColumn;
        }

        public bool Usable
        {
            get { return ClassColumn != null; }
        }
    }

    // 按分类授权的对象（AA_AuthClassSet 里登记的对象，如存货、客户、供应商）：AA_HoldAuth.cACCode 是分类编码，不是档案编码。
    // 档案行按档案表上的分类列与授权的分类编码精确相等来判断：U8 授整棵子树时父节点和每个下级节点都写一行，档案只挂在末级分类上，
    // 不按前缀比（前缀会多授）。建快照时把授权展开成档案编码（PermContext.Codes 里是档案编码，内存判断、快照照旧）；
    // 授权超过 PermSql.MaxInline 个时的实时条件按档案表关联分类列（Live）。只认 Archives 里的三个对象，其他对象从不按分类处理。
    internal static class PermClass
    {
        // 两张表都在时才读（老版本 U8 没有，按没有分类授权处理）；不在时也返回一个空结果集，ADO 不会拿到关闭的记录集。
        // LEFT JOIN：登记了却查不到分类列的维度给空列名，Build 按用不了处理（不放行），不会被内连接丢掉而退回按档案编码比。
        internal const string MapSql = "IF OBJECT_ID(N'AA_AuthClassSet') IS NOT NULL AND OBJECT_ID(N'AA_AuthClassDic_Base') IS NOT NULL"
            + " SELECT DISTINCT LTRIM(RTRIM(s.cBusObId)) AS o, LTRIM(RTRIM(d.cBusObCCode)) AS c FROM AA_AuthClassSet s"
            + " LEFT JOIN AA_AuthClassDic_Base d ON d.cBusObId=s.cBusObId AND d.cClassEn=s.cClassEn"
            + " ELSE SELECT CAST(NULL AS nvarchar(50)) AS o, CAST(NULL AS nvarchar(64)) AS c WHERE 1=0";

        // 桥对象 id → { 档案表, 档案编码列 }（常量白名单）。
        static readonly Dictionary<string, string[]> Archives = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            { PermObj.Inventory, new string[] { "Inventory", "cInvCode" } },
            { PermObj.Customer, new string[] { "Customer", "cCusCode" } },
            { PermObj.Vendor, new string[] { "Vendor", "cVenCode" } }
        };

        static readonly Regex Ident = new Regex(@"^[A-Za-z_][A-Za-z0-9_]{0,63}\z", RegexOptions.CultureInvariant);

        // 分类列会拼进 SQL：只收普通标识符。
        internal static bool IsIdent(string name)
        {
            return name != null && Ident.IsMatch(name);
        }

        // 三个对象里至少一个受控时才读对照（PermLoad.LoadData，编码之前）。
        internal static void Load(object conn, PermContext p)
        {
            bool wanted = false;
            foreach (string obj in Archives.Keys)
            {
                wanted = wanted || p.Controls(obj);
            }
            if (!wanted)
            {
                return;
            }
            foreach (KeyValuePair<string, PermClassMap> pair in Build(Rows.Query(conn, MapSql, null, 1000)))
            {
                p.ClassOf[pair.Key] = pair.Value;
            }
        }

        // 对照行（o = 对象，c = 分类列）→ 对象 → 对照。对象不分大小写；同一对象有多个不同的分类列（多个维度，分不清授权码
        // 属于哪个维度）或列名不合规时，记成用不了（不放行）。
        internal static Dictionary<string, PermClassMap> Build(List<Dictionary<string, object>> rows)
        {
            Dictionary<string, HashSet<string>> cols = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < rows.Count; i++)
            {
                string obj = PermObj.Normalize(Values.Text(Get(rows[i], "o")));
                if (!Archives.ContainsKey(obj))
                {
                    continue;
                }
                HashSet<string> set;
                if (!cols.TryGetValue(obj, out set))
                {
                    set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    cols[obj] = set;
                }
                set.Add(Values.Text(Get(rows[i], "c")).Trim());
            }
            Dictionary<string, PermClassMap> maps = new Dictionary<string, PermClassMap>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, HashSet<string>> pair in cols)
            {
                string col = null;
                foreach (string c in pair.Value)
                {
                    col = c;
                }
                string[] arc = Archives[pair.Key];
                bool ok = pair.Value.Count == 1 && IsIdent(col);
                maps[pair.Key] = new PermClassMap(pair.Key, arc[0], arc[1], ok ? col : null);
            }
            return maps;
        }

        // 受控对象的分类对照；不是按分类授权的对象为 null。
        internal static PermClassMap Of(PermContext p, string obj)
        {
            PermClassMap map;
            if (p != null && obj != null && p.ClassOf.TryGetValue(obj, out map))
            {
                return map;
            }
            return null;
        }

        // 展开：分类列等于授权分类编码的档案编码。授权条件与 PermLoad.CodeSql、PermSql.Hold 的条件保持一致；
        // 参数 { 对象, 操作员, 操作员 }。分类列为空的档案行不匹配。
        internal static string ExpandSql(PermClassMap m, string roleSql)
        {
            return "SELECT DISTINCT LTRIM(RTRIM(x." + m.ArchiveCode + ")) AS code FROM " + m.ArchiveTable + " x"
                + " WHERE NULLIF(LTRIM(RTRIM(x." + m.ClassColumn + ")), N'') IS NOT NULL"
                + " AND EXISTS (SELECT 1 FROM AA_HoldAuth a WHERE a.cBusObId=? AND ISNULL(a.cFuncId, N'') LIKE N'%R%'"
                + " AND NULLIF(LTRIM(RTRIM(a.cACCode)), N'') IS NOT NULL"
                + " AND LTRIM(RTRIM(a.cACCode))=LTRIM(RTRIM(x." + m.ClassColumn + "))"
                + " AND ((a.isUserGroup=0 AND a.cUserId=?) OR (a.isUserGroup=1 AND a.cUserId IN (" + roleSql + "))))";
        }

        // 展开后的档案编码；分类列用不了时为空集合（受控时 = 一行都不给）。
        internal static HashSet<string> Expand(object conn, PermContext p, PermClassMap m, string roleSql, int maxCodes)
        {
            HashSet<string> set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!m.Usable)
            {
                return set;
            }
            object[] args = new object[] { m.Obj, p.Operator, p.Operator };
            List<Dictionary<string, object>> rows = Rows.Query(conn, ExpandSql(m, roleSql), args, maxCodes);
            for (int i = 0; i < rows.Count; i++)
            {
                string code = Values.Text(Get(rows[i], "code")).Trim();
                if (code.Length > 0)
                {
                    set.Add(code);
                }
            }
            return set;
        }

        // 实时条件：hold 是 PermSql.Hold 的结果（AA_HoldAuth 的 EXISTS 头，不含结尾括号），expr 是档案编码表达式（列或 ?）。
        // 档案表里该编码的分类列等于授权的分类编码才放行。调用方先判断 Usable（算 hold 时参数已追加，这里的 1=0 只是兜底）。
        internal static string Live(PermClassMap m, string hold, string expr)
        {
            if (!m.Usable)
            {
                return "1=0";
            }
            return "EXISTS (SELECT 1 FROM " + m.ArchiveTable + " px WHERE px." + m.ArchiveCode + "=" + expr
                + " AND " + hold + " AND pa.cACCode=px." + m.ClassColumn + "))";
        }

        static object Get(Dictionary<string, object> row, string name)
        {
            foreach (KeyValuePair<string, object> pair in row)
            {
                if (string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase))
                {
                    return pair.Value;
                }
            }
            return null;
        }
    }
}
