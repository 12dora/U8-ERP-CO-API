using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的固定资产卡片修改部分（FaCardEditReq、FaCardEditSql 的纯逻辑）：请求校验、expect、UPDATE 语句、
    // 版本一致性与回读判断、预演模式、写入分类、权限登记。不连库、不建 COM。
    internal static class FaCardEditSelfTest
    {
        public static void Run()
        {
            CheckRequest();
            CheckRejections();
            CheckSql();
            CheckVersions();
            CheckWiring();
        }

        static void CheckRequest()
        {
            ArcKind fa = ArcKind.Find(ArcFa.Name);
            Expect("fa edit kind", !fa.ReadOnly && !fa.NoUpdate && !fa.NoDelete);
            ArcReq req = Parse(Fields("name", " 空压机 ", "location", "", "keeper", "P901"), Fields("name", "旧名称", "location", null));
            FaEditPlan plan = FaCardEditReq.Plan(req);
            Expect("fa edit plan", plan.Fields.Count == 3 && plan.Fields[0].Column == "sAssetName" && plan.Fields[1].Column == "sSite"
                && plan.Want["name"] == "空压机" && plan.Want["location"] == "" && plan.Want["keeper"] == "P901");
            Expect("fa edit expect", plan.Expect != null && plan.Expect["name"] == "旧名称" && plan.Expect["location"] == "");
            Expect("fa edit no expect", FaCardEditReq.Plan(Parse(Fields("spec", "X"), null)).Expect == null);
            Expect("fa edit clear spec", FaCardEditReq.Plan(Parse(Fields("spec", ""), null)).Want["spec"] == "");
        }

        static void CheckRejections()
        {
            Rejected("fa edit value", Fields("original_value", 1), null, "变动单");
            Rejected("fa edit status", Fields("name", "x", "status_code", "1001"), null, "变动单");
            Rejected("fa edit unknown", Fields("dept", "D901"), null, "未知字段");
            Rejected("fa edit name blank", Fields("name", "  "), null, "不能为空");
            Rejected("fa edit name long", Fields("name", new string('名', 256)), null, "最长 255");
            Rejected("fa edit spec long", Fields("spec", new string('x', 256)), null, "最长 255");
            Rejected("fa edit site long", Fields("location", new string('址', 51)), null, "最长 50");
            Rejected("fa edit keeper long", Fields("keeper", new string('人', 21)), null, "最长 20");
            Rejected("fa edit control", Fields("spec", "a\tb"), null, "控制字符");
            Rejected("fa edit old pur_date", Fields("pur_date", "1700-01-01"), null, "1900-01-01");
            Rejected("fa edit expect field", Fields("name", "x"), Fields("spec", "y"), "不在 fields 里");
            Rejected("fa edit expect name", Fields("name", "x"), Fields("dept", "y"), "无法识别的字段");
            Rejected("fa edit expect type", Fields("name", "x"), Fields("name", 5), "字符串");
            ArcReq other = new ArcReq();
            other.Op = "update";
            other.Kind = ArcKind.Find("project");
            Expect("fa edit expect other", Status(delegate { FaCardEditReq.Parse(other, Fields("name", "x")); }) == 400);
        }

        static void CheckSql()
        {
            FaEditPlan plan = FaCardEditReq.Plan(Parse(Fields("name", "n", "spec", "s", "location", "l", "keeper", "k"), null));
            Expect("fa edit sql", FaCardEditSql.UpdateSql(plan) == "UPDATE fa_Cards SET sAssetName=?, sStyle=NULLIF(?, N''), sSite=NULLIF(?, N''),"
                + " sKeeper=? WHERE sCardID=? AND sCardNum=?");
            FaEditPlan one = FaCardEditReq.Plan(Parse(Fields("location", ""), null));
            Expect("fa edit sql one", FaCardEditSql.UpdateSql(one) == "UPDATE fa_Cards SET sSite=NULLIF(?, N'') WHERE sCardID=? AND sCardNum=?");
        }

        static void CheckVersions()
        {
            FaEditPlan plan = FaCardEditReq.Plan(Parse(Fields("name", "新", "location", ""), Fields("name", "旧")));
            List<Dictionary<string, object>> rows = new List<Dictionary<string, object>>();
            rows.Add(Row("1", "旧", "A"));
            rows.Add(Row("2", "旧", "A"));
            Dictionary<string, string> now = FaCardEditSql.Current("00001", rows, plan);
            Expect("fa edit current", now["name"] == "旧" && now["location"] == "A");
            Expect("fa edit differs", FaCardEditSql.Differs(plan, now));
            FaCardEditSql.CheckExpect(plan, now);
            Expect("fa edit same", !FaCardEditSql.Differs(FaCardEditReq.Plan(Parse(Fields("name", "旧", "location", "A"), null)), now));
            Expect("fa edit expect mismatch", Status(delegate
            {
                FaCardEditSql.CheckExpect(plan, Fields2("name", "别人改的", "location", "A"));
            }) == 409);
            rows.Add(Row("3", "不同", "A"));
            Expect("fa edit versions differ", Status(delegate { FaCardEditSql.Current("00001", rows, plan); }) == 409);
            plan.Versions = 2;
            List<Dictionary<string, object>> after = new List<Dictionary<string, object>>();
            after.Add(Row("1", "新", ""));
            after.Add(Row("2", "新", ""));
            Expect("fa edit landed", FaCardEditSql.Landed(after, plan));
            after[1] = Row("2", "旧", "");
            Expect("fa edit not landed", !FaCardEditSql.Landed(after, plan));
            after.RemoveAt(1);
            Expect("fa edit rows lost", !FaCardEditSql.Landed(after, plan));
            CheckNumericReadback();
        }

        // 浮点列（build_area、machin_w）按数值比较，覆盖超过 6 位有效数字与 >= 1e6 的回读和 expect。
        static void CheckNumericReadback()
        {
            FaEditPlan p = FaCardEditReq.Plan(Parse(
                Fields("build_area", "1234.5678", "machin_w", "1000000"),
                Fields("build_area", "1234.50", "machin_w", "0")));
            p.Versions = 1;
            List<Dictionary<string, object>> before = new List<Dictionary<string, object>>();
            Dictionary<string, object> r0 = Row("1", "旧", "");
            r0["build_area"] = "1234.500000";
            r0["machin_w"] = "0.000000";
            before.Add(r0);
            Dictionary<string, string> cur = FaCardEditSql.Current("00001", before, p);
            Expect("fa edit num cur", cur["build_area"] == "1234.5" && cur["machin_w"] == "0");
            FaCardEditSql.CheckExpect(p, cur);
            List<Dictionary<string, object>> after = new List<Dictionary<string, object>>();
            Dictionary<string, object> r1 = Row("1", "旧", "");
            r1["build_area"] = "1234.567800";
            r1["machin_w"] = "1000000.000000";
            after.Add(r1);
            Expect("fa edit num landed", FaCardEditSql.Landed(after, p));
            r1["build_area"] = "1234.570000";
            Expect("fa edit num mismatch", !FaCardEditSql.Landed(after, p));
        }

        static void CheckWiring()
        {
            Expect("fa edit dry", DryRunModes.Lookup("archives/update", ArcFa.Name, "", "") == DryRunModes.Rollback
                && DryRunModes.Lookup("archives/create", ArcFa.Name, "", "") == DryRunModes.Validate);
            Dictionary<string, object> body = Body(Fields("name", "x"), null);
            Expect("fa edit class", WriteClass.Of(Requests.ArcRoot + "update", body).Type == ArcFa.Name);
            PermRule rule = PermRegistry.ForKey(ArcGuard.RuleKey(ArcFa.Name, "update"));
            PermRule create = PermRegistry.ForKey(ArcGuard.RuleKey(ArcFa.Name, "create"));
            Expect("fa edit perm", rule != null && Array.IndexOf(rule.Auths, "FA1505") >= 0 && Array.IndexOf(rule.Auths, "FA1502") < 0
                && create != null && Array.IndexOf(create.Auths, "FA1505") < 0);
        }

        static Dictionary<string, object> Row(string id, string name, string location)
        {
            Dictionary<string, object> row = new Dictionary<string, object>();
            row["id"] = id;
            row["name"] = name;
            row["spec"] = "";
            row["location"] = location;
            row["keeper"] = "";
            return row;
        }

        static Dictionary<string, string> Fields2(params string[] pairs)
        {
            Dictionary<string, string> map = new Dictionary<string, string>();
            for (int i = 0; i + 1 < pairs.Length; i += 2)
            {
                map[pairs[i]] = pairs[i + 1];
            }
            return map;
        }

        static Dictionary<string, object> Fields(params object[] pairs)
        {
            Dictionary<string, object> map = new Dictionary<string, object>();
            for (int i = 0; i + 1 < pairs.Length; i += 2)
            {
                map[(string)pairs[i]] = pairs[i + 1];
            }
            return map;
        }

        static Dictionary<string, object> Body(Dictionary<string, object> fields, Dictionary<string, object> expect)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["archive"] = ArcFa.Name;
            body["code"] = "00001";
            body["fields"] = fields;
            if (expect != null)
            {
                body["expect"] = expect;
            }
            return body;
        }

        // 解析并整体校验（ArcReq.Parse 会调 FaCardReq.Check → FaCardEditReq.Check）。
        static ArcReq Parse(Dictionary<string, object> fields, Dictionary<string, object> expect)
        {
            return ArcReq.Parse("update", Body(fields, expect));
        }

        static void Rejected(string name, Dictionary<string, object> fields, Dictionary<string, object> expect, string text)
        {
            try
            {
                Parse(fields, expect);
            }
            catch (BridgeException ex)
            {
                Expect(name, ex.Status == 400 && (ex.Message ?? "").IndexOf(text, StringComparison.Ordinal) >= 0);
                return;
            }
            throw new InvalidOperationException(name);
        }

        static int Status(Action act)
        {
            try
            {
                act();
            }
            catch (BridgeException ex)
            {
                return ex.Status;
            }
            return 0;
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
