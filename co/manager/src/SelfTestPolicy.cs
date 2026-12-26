using System;
using System.Collections.Generic;

namespace U8CoManager
{
    public static partial class SelfTest
    {
        const string PolicyShow = "{\"ok\":true,\"state\":\"on\",\"document\":\"{}\",\"has_previous\":true,\"freeze\":{\"global\":false,\"accounts\":[\"802\"],\"reason\":\"\"},"
            + "\"windows\":[{\"days\":\"1-3,6\",\"start\":\"08:00\",\"end\":\"20:00\"}],\"window_open\":true,\"deny_dates\":[],\"unlisted\":\"deny\","
            + "\"accounts\":[{\"acc\":\"801\",\"read_only\":false,\"allow\":[{\"type\":\"sale_order\",\"ops\":[{\"op\":\"create\"},{\"op\":\"verify\"}]},"
            + "{\"type\":\"dispatch\",\"ops\":[{\"op\":\"*\"}]}],\"operators\":{\"allow\":[],\"deny\":[\"op002\"]},"
            + "\"quotas\":{\"writesPerMinute\":0,\"writesPerDay\":1500,\"maxLines\":0,\"maxAmount\":500000.5},\"used_today\":null}],"
            + "\"catalog\":{\"types\":[{\"type\":\"sale_order\",\"label\":\"销售订单\",\"ops\":[\"create\",\"verify\",\"lock\"]},{\"type\":\"dispatch\",\"label\":\"发货单\",\"ops\":[\"create\",\"verify\"]},"
            + "{\"type\":\"new_type\",\"label\":\"新单据\",\"ops\":[\"create\"]}],"
            + "\"ops\":[{\"op\":\"create\",\"label\":\"新增\"},{\"op\":\"verify\",\"label\":\"审核\"}]}}";

        static PolicyView Policy()
        {
            return PolicyJson.View(JsonMap.Parse(PolicyShow));
        }

        static string Show(IEnumerable<Grant> grants)
        {
            List<string> parts = new List<string>();
            foreach (Grant grant in grants)
            {
                parts.Add(grant.Type + "." + grant.Op);
            }
            parts.Sort(StringComparer.Ordinal);
            return string.Join(" ", parts.ToArray());
        }

        static void ReadsPolicy()
        {
            PolicyView view = Policy();
            PolicyAccount account = view.Accounts[0];
            Same("On|True|802|dispatch.* sale_order.create sale_order.verify", view.State + "|" + view.Paused + "|" + view.FrozenAccounts[0] + "|" + Show(account.Allow));
            Same("每天 1,500 次、单张 500,000.5 元|", PolicyTexts.Limits(account.Limits) + "|" + account.UsedToday);
            Same("周一至周三、周六 08:00–20:00", PolicyTexts.Times(view));
            Same("账套 802 已暂停写入。查询不受影响。", PolicyTexts.Paused(view));
            Same("销售订单、发货单", PolicyGrants.Summary(view, account));
        }

        static void GroupsPolicyTypes()
        {
            List<PolicyGroup> groups = PolicyCatalog.Build(Policy(), new Grant[] { new Grant("sale_order", "future"), new Grant("unknown", "create") });
            Same("销售:2;其他:2", string.Join(";", groups.ConvertAll(delegate(PolicyGroup x) { return x.Name + ":" + x.Types.Count; }).ToArray()));
            string[] ops = groups[0].Types[0].Ops;
            Same("create verify lock future|unknown", string.Join(" ", ops) + "|" + groups[1].Types[1].Code);
        }

        static void KeepsWildcards()
        {
            PolicyType[] types = new PolicyType[] { new PolicyType("a", "a", new string[] { "create", "verify" }), new PolicyType("b", "b", new string[] { "create", "verify" }) };
            Grant[] before = new Grant[] { new Grant("a", "*"), new Grant("*", "verify") };
            HashSet<Grant> chosen = new HashSet<Grant> { new Grant("a", "create"), new Grant("a", "verify"), new Grant("b", "verify") };
            Same("*.verify a.*", Show(PolicyGrants.Collect(before, types, chosen)));
            chosen.Remove(new Grant("b", "verify"));
            Same("a.*", Show(PolicyGrants.Collect(before, types, chosen)));
            chosen.Remove(new Grant("a", "create"));
            Same("a.verify", Show(PolicyGrants.Collect(before, types, chosen)));
            Same("a.verify", Show(PolicyGrants.Collect(new Grant[] { new Grant("*", "*") }, types, chosen)));
        }

        static string Flat(string json)
        {
            return json.Replace("\n", "").Replace("  ", "").Replace("\": ", "\":").Replace(", ", ",");
        }

        static void EditsPolicyDocument()
        {
            const string Text = "\uFEFF{\"version\":1,\"comment\":\"说明\\\"\",\"accounts\":{\"801\":{\"allow\":[{\"type\":\"gl\",\"ops\":[\"create\"]},"
                + "{\"type\":\"sale_order\",\"ops\":[\"create\"],\"comment\":\"c\"}]}},\"unlisted\":\"deny\"}";
            PolicyAccount before = new PolicyAccount { Account = "801" };
            before.Allow.AddRange(new Grant[] { new Grant("gl", "create"), new Grant("sale_order", "create") });
            PolicyAccount after = new PolicyAccount { Account = "801", DenyOperators = new string[] { "op002" }, Limits = new PolicyLimits { PerDay = 200 } };
            after.Allow.AddRange(new Grant[] { new Grant("dispatch", "*"), new Grant("sale_order", "create"), new Grant("sale_order", "verify") });
            Same("{\"version\":1,\"comment\":\"说明\\\"\",\"accounts\":{\"801\":{\"allow\":[{\"type\":\"sale_order\",\"ops\":[\"create\",\"verify\"],\"comment\":\"c\"},"
                + "{\"type\":\"dispatch\",\"ops\":[\"*\"]}],\"operators\":{\"allow\":[],\"deny\":[\"op002\"]},\"quotas\":{\"writesPerDay\":200}}},\"unlisted\":\"deny\"}",
                Flat(PolicyDocument.Account(Text, before, after)));
            PolicyAccount open = new PolicyAccount { Account = "802" };
            open.Allow.Add(new Grant("*", "*"));
            Same("{\"version\":1,\"unlisted\":\"allow\",\"accounts\":{\"802\":{\"allow\":[]}}}",
                Flat(PolicyDocument.Account(PolicyDocument.Open, open, new PolicyAccount { Account = "802" })));
        }

        static void EditsPolicyTimes()
        {
            PolicyWindow window = new PolicyWindow { Days = "1,2", Start = "08:00", End = "20:00" };
            string text = PolicyDocument.Times(PolicyDocument.Open, new PolicyWindow[] { window }, new string[] { "2026-12-31" });
            Same("{\"version\":1,\"unlisted\":\"allow\",\"windows\":[{\"days\":\"1,2\",\"start\":\"08:00\",\"end\":\"20:00\"}],\"denyDates\":[\"2026-12-31\"]}", Flat(text));
            Same(Flat(PolicyDocument.Open), Flat(PolicyDocument.Times(text, new PolicyWindow[0], new string[0])));
            Same("{\"version\":1,\"unlisted\":\"deny\"}", Flat(PolicyDocument.Unlisted(PolicyDocument.Open, false)));
        }

        static void Refused(Action work)
        {
            try
            {
                work();
            }
            catch (ToolException)
            {
                return;
            }
            throw new InvalidOperationException("应当拒绝");
        }

        static void ReadsPolicyInput()
        {
            Same("1500|0|12.5", PolicyTexts.ReadLimit("1,500", "n", true) + "|" + PolicyTexts.ReadLimit(" ", "n", true) + "|" + PolicyTexts.ReadLimit("12.50", "n", false).ToString("0.##"));
            Refused(delegate { PolicyTexts.ReadLimit("1.5", "n", true); });
            Refused(delegate { PolicyTexts.ReadLimit("-1", "n", true); });
            Same("08:05|2026-01-02", PolicyTexts.ReadTime("8：05") + "|" + PolicyTexts.ReadDates("2026/1/2")[0]);
            Refused(delegate { PolicyTexts.ReadTime("24:00"); });
            Same("1,2,3,6|周一、周二|周日", PolicyTexts.WriteDays(PolicyTexts.ReadDays("1-3,6")) + "|" + PolicyTexts.Days("1,2") + "|" + PolicyTexts.Days("7"));
        }

        static void GroupsWidening()
        {
            PolicyChange[] changes = new PolicyChange[]
            {
                new PolicyChange("801.add.sale_order.create", true, "x"), new PolicyChange("801.remove.dispatch.create", false, "去掉"),
                new PolicyChange("801.add.sale_order.verify", true, "y"), new PolicyChange("801.quota.writesPerDay", true, "上限"), new PolicyChange("802.add.*.*", true, "z")
            };
            List<PolicyChangeGroup> groups = PolicyTexts.Widening(changes, Policy());
            Same("账套 801：允许销售订单的新增、审核|上限|账套 802：允许全部单据的全部操作",
                string.Join("|", groups.ConvertAll(delegate(PolicyChangeGroup x) { return x.Text; }).ToArray()));
            List<PolicyChange> merged = new List<PolicyChange> { new PolicyChange("a", false, "1"), new PolicyChange("b", true, "2") };
            PolicyJson.Merge(merged, new List<PolicyChange> { new PolicyChange("a", true, "3"), new PolicyChange("b", false, "4"), new PolicyChange("c", true, "5") });
            Same("325", merged[0].Text + merged[1].Text + merged[2].Text);
            Same("801.add.sale_order.create,801.add.sale_order.verify|去掉", string.Join(",", groups[0].Ids.ToArray()) + "|" + PolicyTexts.Narrowing(changes)[0]);
        }

        static void KeepsPolicyLimits()
        {
            Same("12.344|0.0000000000000000000000000001||1500", PolicyTexts.Limit(12.344m) + "|" + PolicyTexts.Limit(0.0000000000000000000000000001m) + "|"
                + PolicyTexts.Limit(0) + "|" + PolicyTexts.Limit(1500));
            Same("12.344", PolicyTexts.ReadLimit(PolicyTexts.Limit(12.3440m), "x", false).ToString());
            Same("单张 1,012.344 元", PolicyTexts.Limits(new PolicyLimits { Amount = 1012.344m }));
            string document = "{\"accounts\":{\"801\":{\"quotas\":{\"maxAmount\":12.344,\"writesPerDay\":1},\"operators\":{\"deny\":[\"\u00c9\"]},\"x\":1.2345678901234567e1}}}";
            PolicyAccount before = new PolicyAccount { Account = "801", AllowOperators = new string[0], DenyOperators = new string[] { "\u00c9" }, Limits = new PolicyLimits { Amount = 12.344m, PerDay = 1 } };
            PolicyAccount after = new PolicyAccount { Account = "801", AllowOperators = new string[0], DenyOperators = new string[] { "\u00e9" }, Limits = new PolicyLimits { Amount = 12.344m, PerDay = 2 } };
            string changed = PolicyDocument.Account(document, before, after);
            Same("True|True|True|True", changed.Contains("\"maxAmount\": 12.344,") + "|" + changed.Contains("\"writesPerDay\": 2") + "|" + changed.Contains("\u00e9") + "|"
                + changed.Contains("12.345678901234567"));
            before.DenyOperators = new string[] { "Op001" };
            after.DenyOperators = new string[] { " oP001 " };
            Same("False", PolicyDocument.Account(document, before, after).Contains("001").ToString());
        }

        static void KeepsUnwritablePolicyReadOnly()
        {
            const string Quota = "{\"x\":\"1.5\\\"2\",\"maxAmount\":";
            string found = "";
            foreach (string number in new string[] { "12.344", "12.50", "1e3", "0.0", "-7", "100", "1.00000000000000000000000000001", "123456789012345678901234567890123" })
            {
                found += JsonText.Exact(Quota + number + "}") ? "1" : "0";
            }
            Same("11111100", found);
            PolicyView view = PolicyJson.View(JsonMap.Parse("{\"state\":\"on\",\"revision\":\"ab\",\"document\":\"{\\\"a\\\":1.00000000000000000000000000001}\"}"));
            Same("True|ab|False", view.ReadOnly + "|" + view.Revision + "|" + Policy().ReadOnly);
            Same("True", (PolicyJson.View(JsonMap.Parse("{\"state\":\"off\",\"revision\":\"none\"}")).Revision == null).ToString());
        }

        static void BuildsPolicyArguments()
        {
            Installation place = new Installation { BridgeService = "u8co", BridgeRoot = "R" };
            Line("-Policy - -Confirm a,b -Expect none -BridgeRoot R -BridgeServiceName u8co -Root none -Json", Arguments.SetPolicy(place, new string[] { "-Policy", "-" }, "none", new string[] { "a", "b" }));
            Line("-Unfreeze -BridgeRoot R -BridgeServiceName u8co -Root none -Json", Arguments.SetPolicy(place, new string[] { "-Unfreeze" }, null, new string[0]));
            Refused(delegate { Arguments.SetPolicy(place, new string[] { "-Undo" }, null, new string[] { new string('x', 30000) }); });
            Line("-Target Bridge -BridgeRoot R -BridgeServiceName u8co -Root none -EventsRoot none -Json", Arguments.RotateSecret(place));
        }

        static void ReadsUsage()
        {
            List<CallerUsage> callers = UsageJson.Callers(JsonMap.Parse("{\"callers\":[{\"name\":\"app-a\",\"kind\":\"oidc\",\"calls\":12345,\"writes\":3,\"failures\":0,"
                + "\"operations\":[{\"endpoint\":\"co:x\",\"title\":\"读取单据\",\"calls\":9}]},{\"name\":null,\"kind\":\"other\",\"calls\":1,\"failures\":1}]}"));
            Same("统一登录|12,345|False|读取单据 9 次|未通过认证|True", callers[0].Kind + "|" + callers[0].Calls + "|" + callers[0].HasFailures + "|"
                + callers[0].Operations[0].Title + " " + callers[0].Operations[0].Calls + "|" + callers[1].Kind + "|" + callers[1].HasFailures);
            JsonMap recent = JsonMap.Parse("{\"failures\":[{\"time\":\"?\",\"caller\":\"app-a\",\"endpoint\":\"co:x\",\"accounts\":[\"801\"],\"code\":\"conflict\",\"message\":\"冲突\"},"
                + "{\"caller\":null,\"message\":\"未认证\"}]}");
            Same("1|co:x|冲突|801", UsageJson.Failures(recent, "app-a", 5).Count + "|" + UsageJson.Failures(recent, "app-a", 5)[0].Operation + "|"
                + UsageJson.Failures(recent, "app-a", 5)[0].Reason + "|" + UsageJson.Failures(recent, "app-a", 5)[0].Account);
            Same("未认证", UsageJson.Failures(recent, null, 5)[0].Reason);
            KeyInfo used = Readers.Key(JsonMap.Parse("{\"last_used_at\":null}"));
            Same("True|False|False", used.UsageKnown + "|" + (used.LastUsedAt != null) + "|" + Readers.Key(JsonMap.Parse("{}")).UsageKnown);
        }

        static void DescribesU8Changes()
        {
            List<CheckItem> items = MaintenanceJson.Changes(JsonMap.Parse("{\"summary\":\"drift\",\"changes\":["
                + "{\"scope\":\"components\",\"key\":\"A.B\",\"change\":\"changed\",\"before\":{\"file_version\":\"1\",\"size\":5},\"after\":{\"file_version\":\"2\",\"size\":6}},"
                + "{\"scope\":\"patches\",\"key\":\"32|x\",\"change\":\"removed\",\"before\":{\"name\":\"补丁\",\"version\":\"3\"},\"after\":null},"
                + "{\"scope\":\"signatures\",\"key\":\"s\",\"change\":\"changed\",\"before\":\"a\",\"after\":\"b\"}],\"sections\":[{\"name\":\"eai\",\"error\":\"读不了\"}]}"));
            Same("A.B：文件版本由 1 变为 2|补丁：已不存在（版本 3）|s：内容已变化|没有检查成功：读不了",
                string.Join("|", items.ConvertAll(delegate(CheckItem x) { return x.Text; }).ToArray()));
            Same("Bad|Warn|Good", items[3].Level + "|" + MaintenanceJson.Changes(JsonMap.Parse("{\"summary\":\"no_baseline\"}"))[0].Level + "|"
                + MaintenanceJson.Changes(JsonMap.Parse("{\"summary\":\"ok\"}"))[0].Level);
        }

        static void ReadsBackup()
        {
            BackupInfo info = MaintenanceJson.Backup(JsonMap.Parse("{\"backup\":{\"computer\":\"HOST\",\"parts\":[{\"name\":\"api\",\"version\":\"0.2.0\",\"files\":[\"a\",\"b\"]}]},"
                + "\"differences\":[{\"part\":\"api\",\"name\":\"U8CO_API_PORT\",\"backup\":\"1\",\"present\":\"2\"}]}"));
            Same("HOST|API 服务 0.2.0，共 2 个配置文件|API 服务端口：备份为 1，本机为 2", info.Lines[0].Value + "|" + info.Lines[1].Value + "|" + info.Differences[0]);
            Same("False", MaintenanceJson.Backup(JsonMap.Parse("{\"differences\":[]}")).HasDifferences.ToString());
            BackupInfo wider = MaintenanceJson.Backup(JsonMap.Parse("{\"widening\":[\"甲\",\"乙\"]}"));
            Same("True|乙|False", wider.HasWidening + "|" + wider.Widening[1] + "|" + info.HasWidening);
        }

        static void BuildsRestoreArguments()
        {
            Installation place = new Installation { BridgeService = "u8co", BridgeRoot = "R" };
            RestoreRequest request = new RestoreRequest { File = "F", Password = "p", KeepMachineSettings = true, ConfirmWidening = true };
            const string Common = "-In F -PasswordFile - -Json -BridgeRoot R -BridgeServiceName u8co -Root none -EventsRoot none ";
            Line(Common + "-Inspect -KeepMachineSettings", Arguments.Restore(place, request, true));
            Line(Common + "-KeepMachineSettings -ConfirmWidening", Arguments.Restore(place, request, false));
            request.KeepMachineSettings = false;
            request.ConfirmWidening = false;
            Line(Common.Trim(), Arguments.Restore(place, request, false));
            // 只有查看备份是只读的，其余脚本调用不设时限。
            const string Restore = "api\\windows\\restore-config.ps1";
            Same("600|0|0", Scripts.Seconds(Restore, Arguments.Restore(place, request, true)) + "|"
                + Scripts.Seconds(Restore, Arguments.Restore(place, request, false)) + "|"
                + Scripts.Seconds("api\\windows\\rotate-secret.ps1", Arguments.RotateSecret(place)));
        }
    }
}
