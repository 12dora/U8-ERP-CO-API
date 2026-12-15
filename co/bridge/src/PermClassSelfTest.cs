using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace U8Co
{
    // --selftest 的分类授权部分（PermClass：存货、客户、供应商按分类授权）：分类列校验、对照行合并（多维度不放行）、
    // 展开 SQL 的形状、实时条件经档案表关联分类列、非分类对象（仓库）不变。不连库。由 PermSelfTest.Run 调用。
    internal static class PermClassSelfTest
    {
        const string RoleSql = "SELECT r.cGroup_Id FROM UFSYSTEM..UA_Role r WHERE r.cUser_Id=?";

        public static void Run()
        {
            CheckIdent();
            CheckBuild();
            CheckExpandSql();
            CheckLive();
            CheckLiveCode();
            CheckUnchanged();
        }

        static void CheckIdent()
        {
            Expect("ident plain", PermClass.IsIdent("cInvCCode") && PermClass.IsIdent("_c1") && PermClass.IsIdent(new string('c', 64)));
            Expect("ident bad", !PermClass.IsIdent(null) && !PermClass.IsIdent("") && !PermClass.IsIdent("1c")
                && !PermClass.IsIdent("c;DROP") && !PermClass.IsIdent("c x") && !PermClass.IsIdent("x.c")
                && !PermClass.IsIdent("cInvCCode\n") && !PermClass.IsIdent(new string('c', 65)));
        }

        // 对象不分大小写；同一列重复算一个；多个维度、列名不合规不放行；别的对象（仓库）不收。
        static void CheckBuild()
        {
            List<Dictionary<string, object>> rows = new List<Dictionary<string, object>>();
            rows.Add(Row("Inventory", "cInvCCode"));
            rows.Add(Row("INVENTORY ", "cinvccode"));
            rows.Add(Row("Customer", "cCCCode"));
            rows.Add(Row("Customer", "cDCCode"));
            rows.Add(Row("Vendor", "cVCCode;--"));
            rows.Add(Row("Warehouse", "cWhCode"));
            Dictionary<string, PermClassMap> maps = PermClass.Build(rows);
            PermClassMap inv = maps[PermObj.Inventory];
            Expect("build inventory", inv.Usable && inv.ClassColumn == "cInvCCode" && inv.ArchiveTable == "Inventory"
                && inv.ArchiveCode == "cInvCode");
            Expect("build multi deny", !maps[PermObj.Customer].Usable && maps[PermObj.Customer].ArchiveCode == "cCusCode");
            Expect("build bad ident deny", !maps[PermObj.Vendor].Usable && maps[PermObj.Vendor].ArchiveTable == "Vendor");
            Expect("build others", maps.Count == 3 && !maps.ContainsKey(PermObj.Warehouse));
            Expect("build empty", PermClass.Build(new List<Dictionary<string, object>>()).Count == 0);
            List<Dictionary<string, object>> unmapped = new List<Dictionary<string, object>>();
            unmapped.Add(Row("Inventory", null));
            unmapped.Add(Row("Customer", "cCCCode"));
            unmapped.Add(Row("Customer", null));
            Dictionary<string, PermClassMap> left = PermClass.Build(unmapped);
            Expect("build unmapped deny", !left[PermObj.Inventory].Usable && !left[PermObj.Customer].Usable);
            Expect("map sql left join", PermClass.MapSql.Contains(" LEFT JOIN AA_AuthClassDic_Base d"));
        }

        static void CheckExpandSql()
        {
            string sql = PermClass.ExpandSql(Map(), RoleSql);
            Expect("expand table", sql.StartsWith("SELECT DISTINCT LTRIM(RTRIM(x.cInvCode)) AS code FROM Inventory x", StringComparison.Ordinal));
            Expect("expand class eq", sql.Contains("LTRIM(RTRIM(a.cACCode))=LTRIM(RTRIM(x.cInvCCode))")
                && sql.Contains("NULLIF(LTRIM(RTRIM(x.cInvCCode)), N'') IS NOT NULL"));
            Expect("expand hold", sql.Contains("a.cBusObId=? AND ISNULL(a.cFuncId, N'') LIKE N'%R%'")
                && sql.Contains("(a.isUserGroup=0 AND a.cUserId=?) OR (a.isUserGroup=1 AND a.cUserId IN (" + RoleSql + "))"));
            Expect("expand no prefix", !sql.Contains("LIKE x.") && !sql.Contains("+ N'%'") && Count(sql, "?") == 3);
            Expect("map sql guard", PermClass.MapSql.StartsWith("IF OBJECT_ID(N'AA_AuthClassSet') IS NOT NULL", StringComparison.Ordinal)
                && PermClass.MapSql.Contains(" ELSE SELECT "));
        }

        // 列表：授权超过 MaxInline 个时经档案表关联分类列，不拿授权码直接比单据上的档案编码；不超过时照旧 IN。
        static void CheckLive()
        {
            PermContext p = Controlled(PermObj.Inventory, PermSql.MaxInline + 1);
            p.ClassOf[PermObj.Inventory] = Map();
            StringBuilder sb = new StringBuilder();
            List<object> ps = new List<object>();
            PermSql.AppendArchiveCode(sb, ps, p, PermObj.Inventory, "b.cInvCode", false);
            string sql = sb.ToString();
            Expect("live class archive", sql.Contains("EXISTS (SELECT 1 FROM Inventory px WHERE px.cInvCode=b.cInvCode AND EXISTS (SELECT 1 FROM AA_HoldAuth pa"));
            Expect("live class column", sql.EndsWith("AND ((pa.isUserGroup=0 AND pa.cUserId=?)) AND pa.cACCode=px.cInvCCode))", StringComparison.Ordinal));
            Expect("live class no code eq", !sql.Contains("pa.cACCode=b.cInvCode"));
            Expect("live class params", ps.Count == 2 && (string)ps[0] == PermObj.Inventory && (string)ps[1] == "U1");
            Expect("live class balanced", Count(sql, "(") == Count(sql, ")"));
            PermContext small = Controlled(PermObj.Inventory, 2);
            small.ClassOf[PermObj.Inventory] = Map();
            sb.Length = 0;
            ps.Clear();
            PermSql.AppendArchiveCode(sb, ps, small, PermObj.Inventory, "b.cInvCode", false);
            Expect("inline class", sb.ToString() == " AND b.cInvCode IN (?, ?)" && ps.Count == 2);
            Expect("allow expanded", small.Allow(PermObj.Inventory, " I1 ") && !small.Allow(PermObj.Inventory, "C1"));
            PermContext deny = Controlled(PermObj.Customer, 0);
            deny.ClassOf[PermObj.Customer] = new PermClassMap(PermObj.Customer, "Customer", "cCusCode", null);
            sb.Length = 0;
            ps.Clear();
            PermSql.AppendArchiveCode(sb, ps, deny, PermObj.Customer, "h.cCusCode", false);
            Expect("deny unusable", sb.ToString() == " AND 1=0" && ps.Count == 0);
            PermContext many = Controlled(PermObj.Customer, PermSql.MaxInline + 1);
            many.ClassOf[PermObj.Customer] = new PermClassMap(PermObj.Customer, "Customer", "cCusCode", null);
            sb.Length = 0;
            ps.Clear();
            PermSql.AppendArchiveCode(sb, ps, many, PermObj.Customer, "h.cCusCode", false);
            Expect("deny unusable live", sb.ToString() == " AND 1=0" && ps.Count == 0);
        }

        // 单个编码的实时判断：编码的 ? 在最前面，参数顺序与 SQL 一致；角色在后。
        static void CheckLiveCode()
        {
            PermContext p = Controlled(PermObj.Inventory, PermSql.MaxInline + 1);
            p.ClassOf[PermObj.Inventory] = Map();
            p.Roles.Add("R1");
            List<object> ps = new List<object>();
            string sql = PermSql.LiveCodeSql(ps, p, PermObj.Inventory, "A01");
            Expect("live code shape", sql.StartsWith("SELECT 1 AS x WHERE EXISTS (SELECT 1 FROM Inventory px WHERE px.cInvCode=? AND ", StringComparison.Ordinal)
                && sql.EndsWith(" AND pa.cACCode=px.cInvCCode))", StringComparison.Ordinal) && !sql.Contains("pa.cACCode=?"));
            Expect("live code params", ps.Count == 4 && (string)ps[0] == "A01" && (string)ps[1] == PermObj.Inventory
                && (string)ps[2] == "U1" && (string)ps[3] == "R1" && Count(sql, "?") == 4);
            PermContext deny = Controlled(PermObj.Vendor, 0);
            deny.ClassOf[PermObj.Vendor] = new PermClassMap(PermObj.Vendor, "Vendor", "cVenCode", null);
            ps.Clear();
            Expect("live code unusable", PermSql.LiveCodeSql(ps, deny, PermObj.Vendor, "V1") == "SELECT 1 AS x WHERE 1=0" && ps.Count == 0);
        }

        // 不按分类授权的对象不变：仓库仍按 pa.cACCode=h.cWhCode。
        static void CheckUnchanged()
        {
            PermContext p = Controlled(PermObj.Warehouse, PermSql.MaxInline + 1);
            p.ClassOf[PermObj.Inventory] = Map();
            StringBuilder sb = new StringBuilder();
            List<object> ps = new List<object>();
            PermSql.AppendArchiveCode(sb, ps, p, PermObj.Warehouse, "h.cWhCode", false);
            Expect("warehouse unchanged", sb.ToString().EndsWith(" AND pa.cACCode=h.cWhCode)", StringComparison.Ordinal)
                && !sb.ToString().Contains(" px "));
            ps.Clear();
            Expect("warehouse live code", PermSql.LiveCodeSql(ps, p, PermObj.Warehouse, "W1").EndsWith(" AND pa.cACCode=?)", StringComparison.Ordinal)
                && (string)ps[ps.Count - 1] == "W1");
            Expect("of none", PermClass.Of(p, PermObj.Warehouse) == null && PermClass.Of(p, null) == null && PermClass.Of(null, PermObj.Inventory) == null);
        }

        static PermClassMap Map()
        {
            return new PermClassMap(PermObj.Inventory, "Inventory", "cInvCode", "cInvCCode");
        }

        // 只打开 obj 的开关、给 n 个编码（I0、I1…）的非主管快照。
        static PermContext Controlled(string obj, int n)
        {
            PermContext p = new PermContext();
            p.Acc = "999";
            p.Operator = "U1";
            p.Year = 2024;
            p.DateYear = 2024;
            p.AcctYear = 2024;
            p.On.Add(obj);
            HashSet<string> codes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < n; i++)
            {
                codes.Add("I" + i.ToString(CultureInfo.InvariantCulture));
            }
            p.Codes[obj] = codes;
            return p;
        }

        static Dictionary<string, object> Row(string obj, string col)
        {
            Dictionary<string, object> row = new Dictionary<string, object>();
            row["o"] = obj;
            row["c"] = col;
            return row;
        }

        static int Count(string text, string part)
        {
            int n = 0;
            for (int at = text.IndexOf(part, StringComparison.Ordinal); at >= 0; at = text.IndexOf(part, at + part.Length, StringComparison.Ordinal))
            {
                n++;
            }
            return n;
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("perm class " + name);
            }
        }
    }
}
