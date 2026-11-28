using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的出纳账部分（不连库）：日记账的科目权限前置判断、资金日报显示范围、科目数超限的提示字段。
    internal static class ReportsCashierAccessSelfTest
    {
        // 操作员只有科目 801 的权限。
        const string Granted = "801";
        const string Other = "802";

        public static void Run()
        {
            CheckGranted();
            CheckDenied();
            CheckBelow();
            CheckOptionOff();
            CheckActivity();
            CheckCap("code");
            CheckCap("kind");
        }

        // 对 code 有权限：直接放行，不再查下级。
        static void CheckGranted()
        {
            List<string> asked = new List<string>();
            Expect("access granted sub", Gate(true, Granted, true, false, asked) == null && asked.Count == 0);
            Expect("access granted exact", Gate(true, Granted, false, false, asked) == null && asked.Count == 0);
        }

        // 对 code 没有权限：不含下级时直接 403；含下级且下面没有可见的末级科目时 403。
        static void CheckDenied()
        {
            List<string> asked = new List<string>();
            Expect("access denied exact", Gate(true, Other, false, true, asked) == "403 no_permission" && asked.Count == 0);
            Expect("access denied sub", Gate(true, Other, true, false, asked) == "403 no_permission" && asked.Count == 1);
        }

        // 含下级且下面有可见的末级资金科目：放行；探查语句按前缀、末级、本账标志和科目权限过滤。
        static void CheckBelow()
        {
            List<string> asked = new List<string>();
            Expect("access below", Gate(true, Other, true, true, asked) == null && asked.Count == 1);
            string sql = asked[0];
            Expect("access probe sql", sql.Contains("c.bbank=1") && sql.Contains("c.bend=1")
                && sql.Contains("c.ccode LIKE ?") && sql.Contains("c.ccode IN (?)"));
        }

        static void CheckOptionOff()
        {
            List<string> asked = new List<string>();
            Expect("access option off", Gate(false, Other, false, false, asked) == null && asked.Count == 0);
        }

        // 放行返回 null，拒绝返回「状态 错误码」；asked 记下探查过的语句。
        static string Gate(bool option, string code, bool sub, bool found, List<string> asked)
        {
            CashierScope scope = new CashierScope();
            scope.Year = 2026;
            scope.FlagCond = ReportsCashierSql.BankCond;
            scope.ValidCond = ReportsCashierSql.DiaryValid;
            scope.Code = code;
            scope.Prefix = sub;
            try
            {
                ReportsCashier.CheckAccess(Context(option), scope, delegate(string sql, object[] args)
                {
                    Expect("access probe args", sql.Length - sql.Replace("?", "").Length == args.Length
                        && args.Length == 3 && (string)args[1] == code + "%" && (string)args[2] == Granted);
                    asked.Add(sql);
                    return found;
                });
            }
            catch (BridgeException ex)
            {
                return ex.Status + " " + ex.Code;
            }
            return null;
        }

        // 只有金额或外币发生（笔数为 0）也算当日有发生；nonzero 另看设了币种科目的外币余额。
        static void CheckActivity()
        {
            FundsLine amount = Line("80101", null);
            amount.Open = -100m;
            amount.Debit = 100m;
            FundsLine foreign = Line("80102", "美元");
            foreign.CreditFc = 1m;
            FundsLine held = Line("80103", "美元");
            held.OpenFc = 5m;
            FundsLine plain = Line("80104", null);
            plain.OpenFc = 5m;
            List<FundsLine> lines = new List<FundsLine>(new FundsLine[] { amount, foreign, held, plain });
            Expect("activity amount only", Shown(lines, "moved") == "80101,80102");
            Expect("activity foreign balance", Shown(lines, "nonzero") == "80101,80102,80103");
        }

        static FundsLine Line(string code, string currency)
        {
            FundsLine line = new FundsLine();
            line.Code = code;
            line.Currency = currency;
            line.Grade = 2;
            line.Leaf = true;
            return line;
        }

        static string Shown(List<FundsLine> lines, string activity)
        {
            CashierFundsArgs q = new CashierFundsArgs();
            q.GradeFrom = 1;
            q.GradeTo = 9;
            q.Activity = activity;
            List<string> codes = new List<string>();
            foreach (FundsLine line in ReportsCashierFunds.Select(lines, q))
            {
                codes.Add(line.Code);
            }
            return string.Join(",", codes.ToArray());
        }

        // 超过上限时 400，field 和提示指向本接口能缩小范围的参数。
        static void CheckCap(string field)
        {
            ReportsCashier.CheckCap(ReportsCashierSql.MaxAccounts, field);
            try
            {
                ReportsCashier.CheckCap(ReportsCashierSql.MaxAccounts + 1, field);
            }
            catch (BridgeException ex)
            {
                Expect("cashier cap " + field, ex.Status == 400 && ex.Field == field
                    && ex.Message.Contains("请用 " + field + " "));
                return;
            }
            throw new InvalidOperationException("cashier cap not applied " + field);
        }

        static WorkContext Context(bool option)
        {
            PermContext p = new PermContext();
            p.Acc = "999";
            p.Operator = "op001";
            p.GlSubjCtl = option;
            p.On.Add(PermObj.Account);
            HashSet<string> codes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            codes.Add(Granted);
            p.Codes[PermObj.Account] = codes;
            WorkContext ctx = new WorkContext();
            ctx.Item = new WorkItem();
            ctx.Item.Path = Requests.ReportRoot + ReportsCashierReq.BankName;
            ctx.Item.Body = new Dictionary<string, object>();
            ctx.Perm = p;
            return ctx;
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException(name);
            }
        }
    }
}
