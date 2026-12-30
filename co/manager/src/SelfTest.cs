using System;
using System.Collections.Generic;
using System.IO;

namespace U8CoManager
{
    /// <summary>纯逻辑的自检，不接触本机的服务和配置。</summary>
    public static partial class SelfTest
    {
        public static int Run(TextWriter output)
        {
            Action[] tests = new Action[]
            {
                QuotesArguments, SplitsImagePath, WritesScriptParameters, ReadsLastJsonLine, PairsInstallations, PairsSingleServices, BuildsKeyArguments,
                BuildsRotateArguments, BuildsAccessArguments, DescribesAccessChanges, ReadsKeys, ReadsErrors, ReadsChecks, ReadsU8Checks, ProbesConfiguredHome, BuildsCompatReportArguments,
                BuildsAddresses, SummarizesChecks, DescribesErrors, WritesOidc, ReadsOidcResults,
                ReadsPolicy, GroupsPolicyTypes, KeepsWildcards, EditsPolicyDocument, EditsPolicyTimes, ReadsPolicyInput, GroupsWidening, KeepsPolicyLimits, KeepsUnwritablePolicyReadOnly, BuildsPolicyArguments,
                ReadsUsage, DescribesU8Changes, ReadsBackup, BuildsRestoreArguments, ChecksKeyNames, ReadsPeers, DescribesPeers, PicksOwnRow, DescribesLink,
                ReadsDatabase, ReadsDatabaseSave, BuildsDatabaseArguments, FindsBridgeWithoutRoot, FindsLogFolders,
                ReadsAppServer, ReadsAppServerSave, BuildsAppServerArguments, AppServerDialogClearsResultOnEdit, SavesAppServerAndOffersRestart,
                BuildsGuideCalls, ChecksGuideAddress, WritesGuideExamples, ReadsGuideReplies, DescribesGuideErrors, RejectsMalformedGuideReplies,
                LimitsGuideReplies, SuggestsGuideAddress, IgnoresLateGuideAnswers,
                ReadsRootSwitchInAnyCase, KeepsTestForItsSettings, DropsOutdatedTestOnPage, DropsRestartForOtherInstallation,
                PairsEvents, OffersEventsPage, BuildsEventsArguments, ReadsEventsSettings, DescribesEventsState, DescribesBlockedEvent, MergesEventErrors,
                KeepsSecretWithItsInstallation, RejectsKnownEventAccount, ReadsWindowArguments, ChecksLiveReport, MarksStoredReport, ShowsOnlyOrigin, DescribesScriptResult,
                ShowsSecretOnRequest, ShowsOnlyLatestEvents, DropsEventTestOfOtherSettings, ReadsListenerSwitch, ReadsTestExitCodes, PrefersStructuredHead, KeepsWaitingEventsOnRemove,
                ReadsAccountNames, DescribesAccessChangesWithNames, ShowsAccountNamesOnPages,
                BuildsPairArguments, ReadsPairEvents, FindsClientConnection, TransitionsLinuxConnectStates, CancelsLinuxConnectOnCloseAndEdit, HandlesLinuxConnectFailuresAndTest,
                RequiresFreshProbeAfterPairing, DisablesTestWhilePairingOrVerifying, KeepsAllowedHostInAccessPage, WarnsBeforeGeneratingAuthCode,
                ReissuesLinuxCodeAnyTime
            };
            int failed = 0;
            foreach (Action test in tests)
            {
                try
                {
                    test();
                    output.WriteLine("OK   " + test.Method.Name);
                }
                catch (Exception ex)
                {
                    failed++;
                    output.WriteLine("FAIL " + test.Method.Name + ": " + ex.Message);
                }
            }
            output.Flush();
            return failed == 0 ? 0 : 1;
        }

        static void Same(string expected, string actual)
        {
            if (expected != actual)
            {
                throw new InvalidOperationException("应为 [" + expected + "]，实为 [" + actual + "]");
            }
        }

        static void Line(string expected, List<string> actual)
        {
            Same(expected, string.Join(" ", actual.ToArray()));
        }

        static void QuotesArguments()
        {
            Same("a \"b c\" \"\" \"x\\\"y\" \"C:\\d e\\\\\"", CommandLine.Join(new string[] { "a", "b c", "", "x\"y", "C:\\d e\\" }));
        }

        static void SplitsImagePath()
        {
            string[] args = CommandLine.Split("\"C:\\A B\\u8co-bridge.exe\" --root \"D:\\数据 1\\u8co\" --service-name u8co");
            Same("C:\\A B\\u8co-bridge.exe", args[0]);
            Same("D:\\数据 1\\u8co", CommandLine.Option(args, "--root"));
            Same(null, CommandLine.Option(args, "--port"));
            args = CommandLine.Split("u8co-bridge.exe\t--root\t\"D:\\数据 1\\u8co\"");
            Same("D:\\数据 1\\u8co", CommandLine.Option(args, "--root"));
        }

        static void WritesScriptParameters()
        {
            IList<string> args = CommandLine.ScriptParameters(new string[] { "-In", "a.u8co-backup", "-PasswordFile", "-", "-Json" });
            Same("-In a.u8co-backup -PasswordFile:- -Json", string.Join(" ", args));
        }

        static void ReadsLastJsonLine()
        {
            Same("b", JsonMap.LastLine("说明\r\n{\"x\":\"a\"}\r\n{\"x\":\"b\"}\r\n").Text("x"));
            if (JsonMap.LastLine("{\"x\":1}\n错误") != null || JsonMap.LastLine(null) != null || JsonMap.LastLine("{坏") != null)
            {
                throw new InvalidOperationException("不是 JSON 时应为 null");
            }
        }

        static InstallationList Services(params string[] names)
        {
            InstallationList list = new InstallationList();
            foreach (string name in names)
            {
                string file = name.IndexOf("api", StringComparison.Ordinal) >= 0 ? "u8co-api-service.exe" : "u8co-bridge.exe";
                list.Add(name, "\"C:\\x\\" + file + "\" --root \"C:\\x\"");
            }
            list.Add("other", "C:\\Windows\\svchost.exe -k netsvcs");
            return list;
        }

        static string Show(InstallationList list)
        {
            return string.Join(";", list.Pair().ConvertAll(delegate(Installation x) { return x.BridgeService + "+" + x.ApiService; }).ToArray());
        }

        static void PairsInstallations()
        {
            Same("u8co+u8co-api;demo+demo-api;test+", Show(Services("demo", "demo-api", "test", "u8co", "u8co-api")));
        }

        static void PairsSingleServices()
        {
            Same("demo+my-api", Show(Services("demo", "my-api")));
            Same("+u8co-api", Show(Services("u8co-api")));
            Same("demo+;+my-api;test+", Show(Services("demo", "test", "my-api")));
        }

        static void BuildsKeyArguments()
        {
            KeyRequest request = new KeyRequest { Name = " app-a ", Read = true, Accounts = "801，802", Clients = "192.0.2.10", Days = 90 };
            Line("keys create --json --name=app-a --accounts=801,802 --read --allow-ips=192.0.2.10 --expires-days=90", Arguments.CreateKey(request));
        }

        static void ChecksKeyNames()
        {
            string longest = "a" + new string('9', 62);
            Same("True|True|False|False|False|False|False", KeyRequest.NameAllowed("app-a") + "|" + KeyRequest.NameAllowed(longest) + "|" + KeyRequest.NameAllowed(longest + "9") + "|"
                + KeyRequest.NameAllowed("1a") + "|" + KeyRequest.NameAllowed("示例") + "|" + KeyRequest.NameAllowed("a b") + "|" + KeyRequest.NameAllowed(null));
        }

        static void BuildsRotateArguments()
        {
            Line("keys rotate k1 --json --old-valid-hours=0", Arguments.RotateKey(new RotateRequest { Id = "k1", OldHours = 0 }));
            Line("keys rotate k1 --json --no-expiry", Arguments.RotateKey(new RotateRequest { Id = "k1", HadExpiry = true }));
            Line("keys rotate k1 --json --expires-days=90", Arguments.RotateKey(new RotateRequest { Id = "k1", HadExpiry = true, Days = 90 }));
        }

        static AccessSettings Access(string accounts, string readOnly, string bridge, string api)
        {
            AccessSettings settings = new AccessSettings { Network = api != null };
            Readers.AddAccounts(settings, Texts.Split(accounts), Texts.Split(readOnly));
            settings.BridgeClients.AddRange(Texts.Split(bridge));
            settings.ApiClients.AddRange(Texts.Split(api));
            return settings;
        }

        static void BuildsAccessArguments()
        {
            Installation place = new Installation { BridgeService = "u8co", BridgeRoot = "R" };
            Line("-BridgeRoot R -BridgeServiceName u8co -Root none -ReadOnlyAccounts none -MakeWritable 802 -Json",
                Arguments.SaveAccess(place, Access("801,802", "802", "", null), Access("801,802", "", "", null)));
            AccessSettings checkedNow = Access("801", "", "", null);
            checkedNow.WritePermission = "enforce";
            Line("-BridgeRoot R -BridgeServiceName u8co -Root none -WritePermission enforce -Json",
                Arguments.SaveAccess(place, Access("801", "", "", null), checkedNow));
            place = new Installation { ApiService = "u8co-api", ApiRoot = "A" };
            Line("-BridgeRoot none -Root A -ServiceName u8co-api -Accounts 801,803 -ListenScope Network -ApiClients 192.0.2.10 -Json",
                Arguments.SaveAccess(place, Access("801", "", "", null), Access("801,803", "", "", "192.0.2.10")));
        }

        static void DescribesAccessChanges()
        {
            string[] lines = AccessDiff.Describe(Access("801,802", "802", "127.0.0.1", "192.0.2.10"), Access("802,803", "803", "127.0.0.1", "192.0.2.11"));
            Same("账套 802 由只读改为可读写;开放账套 803（只读）;不再开放账套 801;允许 192.0.2.11 访问 API 服务;不再允许 192.0.2.10 访问 API 服务",
                string.Join(";", lines));
            AccessSettings off = Access("801", "", "", null);
            AccessSettings on = Access("801", "", "", null);
            off.WritePermission = "off";
            on.WritePermission = "log";
            Same("操作员的 U8 功能权限由「不检查」改为「只记录」", string.Join(";", AccessDiff.Describe(off, on)));
            Same("0", AccessDiff.Describe(Access("801", "", "a", "b"), Access("801", "", "a", "b")).Length.ToString());
        }

        static void ReadsKeys()
        {
            KeyInfo key = Readers.Key(JsonMap.Parse("{\"id\":\"k\",\"name\":\"app-a\",\"state\":\"active\",\"read\":true,\"mgmt\":true,\"accounts\":\"all\","
                + "\"operators\":{\"allow\":[\"op001\"],\"deny\":[]},\"expires_at\":null}"));
            Same("只读、经营数据|全部|长期|op001", Texts.Rights(key) + "|" + Texts.Accounts(key.Accounts) + "|" + Texts.Day(key.ExpiresAt) + "|" + key.AllowOperators[0]);
        }

        static void ReadsErrors()
        {
            ErrorReport report = Readers.Errors(JsonMap.Parse("{\"start_error\":{\"message\":\"m\"},\"errors\":[{\"ts\":\"?\",\"outcome\":\"login_failed\",\"acc\":\"801\"}]}"));
            Same("m|?|login_failed|801|", report.StartError + "|" + report.Items[0].Time + "|" + report.Items[0].Code + "|" + report.Items[0].Account + "|" + report.Items[0].Operator);
        }

        static void ReadsChecks()
        {
            List<CheckItem> host = Readers.Host(JsonMap.Parse("{\"checks\":[{\"id\":\"dotnet\",\"state\":\"fail\",\"text\":\"t\"},{\"id\":\"port\",\"state\":\"warn\"}]}"));
            Same("1|.NET Framework|Bad", host.Count + "|" + host[0].Name + "|" + host[0].Level);
            List<CheckItem> parts = Readers.Components(JsonMap.Parse(
                "{\"summary\":\"mismatch:1\",\"features\":{\"a\":{\"status\":\"ok\"},\"b\":{\"status\":\"missing\",\"routes\":[\"/x\",\"/y\"]}}}"));
            Same("1|b|组件与接口程序不匹配，涉及 2 个接口", parts.Count + "|" + parts[0].Name + "|" + parts[0].Text);
            Same("Good", Readers.Components(JsonMap.Parse("{\"summary\":\"ok\",\"features\":{}}"))[0].Level.ToString());
        }

        static void BuildsAddresses()
        {
            Same("http://192.0.2.1:18089/u8co", Readers.PublicAddress("http://+:18089/u8co/", "192.0.2.1"));
            Same("https://127.0.0.1:18090", Readers.PublicAddress("https://127.0.0.1:18090", "192.0.2.1"));
            Same("192.0.2.10 198.51.100.0/255.255.255.0", string.Join(" ", Readers.FirewallClients("192.0.2.10/255.255.255.255,198.51.100.0/255.255.255.0").ToArray()));
            Same("0", Readers.FirewallClients("*").Count.ToString());
        }

        static void SummarizesChecks()
        {
            CheckItem good = new CheckItem("a", Level.Good, "");
            CheckItem bad = new CheckItem("b", Level.Bad, "");
            Same("共 1 项，全部正常|共 2 项，1 项异常|Bad", Texts.Summary(new CheckItem[] { good }) + "|" + Texts.Summary(new CheckItem[] { good, bad }) + "|"
                + Texts.Worst(new CheckItem[] { bad, good }));
        }

        static void DescribesErrors()
        {
            Same("账套未开放|单据：新增|总账凭证：记账|报表查询", ErrorTexts.Code("account_not_allowed") + "|" + ErrorTexts.Operation("/u8co/v1/vouchers/create") + "|"
                + ErrorTexts.Operation("/u8co/v1/gl/vouchers/post") + "|" + ErrorTexts.Operation("/u8co/v1/reports/stock"));
            Same(null, ErrorTexts.Code("other"));
            Same(null, ErrorTexts.Operation("/other"));
        }

        static void WritesOidc()
        {
            JsonMap map = JsonMap.Parse("{\"name\":\"app-a\",\"source\":\"file\",\"issuer\":\"https://idp.example.com\",\"audience\":\"u8co-api\",\"write_claim\":\"u8co_write\","
                + "\"read_claim\":\"u8co_read\",\"read_role\":\"reader\",\"read_scope\":\"s\",\"roles_claim\":\"roles\",\"accounts\":[\"801\"],\"operators\":{\"allow\":[],\"deny\":[\"op002\"]}}");
            OidcEntry before = OidcJson.Entry(map);
            Same("Role|reader|Listed", before.Rights + "|" + before.Read + "|" + before.AccountsFrom);
            Same("{}", OidcJson.Changes(before, before.Copy()));
            OidcEntry after = before.Copy();
            after.AccountsFrom = AccountsKind.All;
            after.AllowOperators = "op001";
            Same("{\"accounts\":null,\"operators\":{\"allow\":[\"op001\"],\"deny\":[\"op002\"]}}", OidcJson.Changes(before, after));
            Same("{\"name\":\"n\",\"read_scope\":\"r\"}", OidcJson.New(new OidcEntry { Name = " n ", Read = "r" }));
        }

        static void ReadsOidcResults()
        {
            OidcResult good = OidcJson.Token(JsonMap.Parse("{\"ok\":true,\"result\":{\"entry\":\"app-a\",\"read\":true,\"accounts\":\"all\"},\"claims\":{\"names\":[\"aud\",\"iss\"]}}"));
            Same("True|4|aud、iss", good.Good + "|" + good.Lines.Count + "|" + good.Lines[3].Value);
            OidcResult bad = OidcJson.Discovery(JsonMap.Parse("{\"ok\":false,\"error\":{\"code\":\"unreachable\",\"message\":\"不能连接\"}}"));
            Same("False|不能连接", bad.Good + "|" + bad.Text);
        }
    }
}
