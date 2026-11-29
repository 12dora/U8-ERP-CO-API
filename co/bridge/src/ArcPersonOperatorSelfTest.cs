using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的人员对应操作员（archives/person_operator）：请求解析、响应体、冲突详情、SQL 形状（只有 ? 参数、写入只碰一张表）、
    // 权限与写入分类、预演模式、锁键、不进客户路由表。不连库。
    internal static class ArcPersonOperatorSelfTest
    {
        public static void Run()
        {
            CheckParse();
            CheckBody();
            CheckSql();
            CheckRoute();
            CheckLocks();
        }

        static void CheckParse()
        {
            ArcPersonOperatorAsk ask = ArcPersonOperator.Parse(Body("P901", "op001", "link"));
            Expect("parse link", ask.Person == "P901" && ask.Operator == "op001" && ask.Linked);
            Expect("parse unlink", !ArcPersonOperator.Parse(Body("P901", "op001", "unlink")).Linked);
            Rejected("person missing", Body(null, "op001", "link"));
            Rejected("user missing", Body("P901", null, "link"));
            Rejected("action missing", Body("P901", "op001", null));
            Rejected("action unknown", Body("P901", "op001", "replace"));
            Rejected("user long", Body("P901", new string('o', 21), "link"));
            Rejected("person long", Body(new string('P', 31), "op001", "link"));
            Rejected("person padded", Body(" P901", "op001", "link"));
            Rejected("user padded", Body("P901", "op001 ", "link"));
            Dictionary<string, object> number = Body("P901", "op001", "link");
            number["person"] = 901;
            Rejected("person number", number);
        }

        static void CheckBody()
        {
            ArcPersonOperatorAsk ask = ArcPersonOperator.Parse(Body("P901", "op001", "link"));
            Dictionary<string, object> body = ArcPersonOperator.Body(ask);
            Expect("body keys", body.Count == 4 && (bool)body["ok"] && (string)body["person"] == "P901"
                && (string)body["user"] == "op001" && (bool)body["linked"]);
            ask.Linked = false;
            Expect("body unlinked", !(bool)ArcPersonOperator.Body(ask)["linked"]);
            BridgeException mismatch = ArcPersonOperator.Mismatch("x", "user", "op002");
            Expect("mismatch 409", mismatch.Status == 409 && mismatch.Code == "state_mismatch");
        }

        // 调用方文本只进 ? 参数；写入语句只碰 UserHrPersonContro 的 cPsn_Num、cUser_Id；UFSYSTEM 只在读操作员那一句。
        static void CheckSql()
        {
            Expect("params", Count(ArcPersonOperatorSql.PersonSql) == 1 && Count(ArcPersonOperatorSql.OperatorSql) == 1
                && Count(ArcPersonOperatorSql.InsertSql) == 2 && Count(ArcPersonOperatorSql.DeleteSql) == 2
                && Count(ArcPersonOperatorSql.LogoutSql) == 0);
            Expect("insert shape", ArcPersonOperatorSql.InsertSql
                == "INSERT INTO UserHrPersonContro (cPsn_Num, cUser_Id) VALUES (?, ?)");
            Expect("delete shape", ArcPersonOperatorSql.DeleteSql.StartsWith("DELETE FROM UserHrPersonContro WHERE cPsn_Num=? AND cUser_Id=?",
                StringComparison.Ordinal));
            Expect("system read only", ArcPersonOperatorSql.OperatorSql.IndexOf("UFSYSTEM..UA_User", StringComparison.Ordinal) > 0
                && ArcPersonOperatorSql.OperatorSql.IndexOf("iAdmin", StringComparison.Ordinal) > 0
                && ArcPersonOperatorSql.InsertSql.IndexOf("UFSYSTEM", StringComparison.OrdinalIgnoreCase) < 0
                && ArcPersonOperatorSql.DeleteSql.IndexOf("UFSYSTEM", StringComparison.OrdinalIgnoreCase) < 0);
            // 账套库的人员行加锁；系统库的操作员行只做普通读取，不加任何锁提示。
            Expect("locked reads", ArcPersonOperatorSql.PersonSql.IndexOf("UPDLOCK, HOLDLOCK", StringComparison.Ordinal) > 0
                && ArcPersonOperatorSql.OperatorSql.IndexOf("LOCK", StringComparison.OrdinalIgnoreCase) < 0
                && ArcPersonOperatorSql.OperatorSql.IndexOf("WITH", StringComparison.OrdinalIgnoreCase) < 0);
        }

        static void CheckRoute()
        {
            PermRule rule = PermRegistry.ForKey(ArcPersonOperator.RuleKey);
            Expect("rule", rule != null && rule.Auths.Length == 1 && rule.Auths[0] == "AS020R");
            Expect("rule key", ArcPersonOperator.RuleKey == ArcGuard.RuleKey("person", ArcPersonOperator.Op));
            Expect("rule apart", PermRegistry.ForKey(ArcPersonOperator.RuleKey) != PermRegistry.ForKey(ArcSalesperson.RuleKey));
            Expect("write gate", WriteGate.IsWrite(ArcPersonOperator.Path));
            WriteRequestInfo info = WriteClass.Of(ArcPersonOperator.Path, Body("P901", "op001", "link"));
            Expect("write class", info != null && info.Type == "archives" && info.Op == "person_operator");
            Expect("op name", WriteClass.IsOp("person_operator"));
            Expect("not update", WriteClass.RuleOps(ArcPersonOperator.Path).Count == 1
                && WriteClass.RuleOps(ArcPersonOperator.Path)[0] == "person_operator");
            Expect("dry mode", DryRunModes.Lookup("archives/person_operator", "", "", "") == DryRunModes.Rollback);
            Expect("not customer op", !ArcCustomerOps.Is(ArcPersonOperator.Op) && !ArcCustomerOps.IsPath(ArcPersonOperator.Path));
            Expect("routed", Array.IndexOf(ArcCustomerOps.AllOps(), ArcPersonOperator.Op) >= 0);
            ArcRoutes.Check(ArcPersonOperator.Op, Body("P901", "op001", "unlink"));
        }

        static void CheckLocks()
        {
            WorkItem item = new WorkItem();
            item.Config = new BridgeConfig();
            item.Config.SerializeWrites = false;
            item.Path = ArcPersonOperator.Path;
            item.Body = Body("p901", "op001", "link");
            string[] keys = DocLocks.KeysOf(item);
            Expect("lock person", Array.IndexOf(keys, "arc:person:P901") >= 0);
            Expect("lock write", Array.IndexOf(keys, "arc:write") >= 0);
        }

        static Dictionary<string, object> Body(string person, string op, string action)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            if (person != null)
            {
                body["person"] = person;
            }
            if (op != null)
            {
                body["user"] = op;
            }
            if (action != null)
            {
                body["action"] = action;
            }
            return body;
        }

        static int Count(string text)
        {
            int n = 0;
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] == '?')
                {
                    n++;
                }
            }
            return n;
        }

        static void Rejected(string name, Dictionary<string, object> body)
        {
            try
            {
                ArcPersonOperator.Parse(body);
            }
            catch (BridgeException ex)
            {
                Expect(name, ex.Status == 400 && ex.Code == "bad_request");
                return;
            }
            throw new InvalidOperationException(name);
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("person_operator " + name);
            }
        }
    }
}
