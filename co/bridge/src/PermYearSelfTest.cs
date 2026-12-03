using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的权限年度窗口：账套主管、功能权限、操作员 / 角色档案范围都按年度库的启用年度（PermContext.DbYear）与请求年度判断。
    // 只看 SQL 文本与参数数组，不连库。由 PermSelfTest.Run 调用。
    internal static class PermYearSelfTest
    {
        public static void Run()
        {
            CheckSupervisorSql();
            CheckDbYearSql();
            CheckArgs();
            CheckWindow();
        }

        static PermContext Ctx()
        {
            PermContext p = new PermContext();
            p.Acc = "999";
            p.Operator = "U1";
            p.Year = 2026;
            p.DateYear = 2026;
            p.AcctYear = 2019;
            p.DbYear = 2024;
            return p;
        }

        // 账套主管：不再取最近一个有 admin 行的年度（没有 MAX 子查询），两个年度用 IN 一起认。
        static void CheckSupervisorSql()
        {
            string sql = PermLoad.SupervisorSql;
            Expect("year supervisor no max", sql.IndexOf("MAX(", StringComparison.OrdinalIgnoreCase) < 0);
            Expect("year supervisor window", sql.Contains("h.iYear IN (?, ?)"));
            Expect("year supervisor admin", sql.Contains("N'admin'") && sql.Contains("N'Admin'"));
            Expect("year supervisor user and role", sql.Contains("h.iIsUser=1") && sql.Contains("h.iIsUser=0"));
            Expect("year supervisor marks", Marks(sql) == 5);
            Expect("year func window", PermLoad.FuncSql.Contains("h.iYear IN (?, ?)") && Marks(PermLoad.FuncSql) == 5);
        }

        // 年度库启用年度：读 UA_AccountDatabase，取不晚于请求年度的最大启用年度。
        static void CheckDbYearSql()
        {
            string sql = PermLoad.DbYearSql;
            Expect("year db table", sql.Contains("UFSYSTEM..UA_AccountDatabase"));
            Expect("year db begin", sql.Contains("d.iBeginYear<=?") && sql.Contains("MAX(d.iBeginYear)"));
            Expect("year db acc", sql.Contains("d.cAcc_Id=?") && Marks(sql) == 2);
        }

        // 参数数组：账套主管 = (账套, 启用年度, 请求年度, 操作员 ×2)，功能 = (账套, 请求年度, 启用年度, 操作员 ×2)。
        static void CheckArgs()
        {
            PermContext p = Ctx();
            object[] sup = PermLoad.SupervisorArgs(p);
            Expect("year supervisor args", Same(sup, "999", 2024, 2026, "U1", "U1"));
            object[] funcs = PermLoad.FuncArgs(p);
            Expect("year func args", Same(funcs, "999", 2026, 2024, "U1", "U1"));
            Expect("year args not acct year", Array.IndexOf(sup, 2019) < 0 && Array.IndexOf(funcs, 2019) < 0);
        }

        // 操作员、角色档案范围的年度窗口 = FuncSql 的窗口（账套、请求年度、启用年度），不用建账年度。
        static void CheckWindow()
        {
            PermContext p = Ctx();
            Expect("year window args", Same(ArcUa.WindowArgs(p), "999", 2026, 2024));
            Expect("year window sql", ArcUa.UserAuthed.Contains("a.iYear IN (?, ?)") && ArcUa.RoleAuthed.Contains("a.iYear IN (?, ?)"));
            ResolveSrc op = ArcResolveSrc.Ua(ArcKind.Find(ArcUa.Operator), p);
            ResolveSrc role = ArcResolveSrc.Ua(ArcKind.Find(ArcUa.Role), p);
            Expect("year resolve operator", Same(op.WhereArgs.ToArray(), "999", 2026, 2024));
            Expect("year resolve role", Same(role.WhereArgs.ToArray(), "999", 2026, 2024));
        }

        static int Marks(string sql)
        {
            int n = 0;
            for (int i = 0; i < sql.Length; i++)
            {
                if (sql[i] == '?')
                {
                    n++;
                }
            }
            return n;
        }

        static bool Same(object[] actual, params object[] expected)
        {
            if (actual.Length != expected.Length)
            {
                return false;
            }
            for (int i = 0; i < actual.Length; i++)
            {
                if (!object.Equals(actual[i], expected[i]))
                {
                    return false;
                }
            }
            return true;
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("perm " + name);
            }
        }
    }
}
