using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Web.Script.Serialization;

namespace U8Co
{
    // --selftest 的写入策略管理部分：与 API 共用的差异、冻结向量（res/write-policy-diff-vectors.json）、命令行、
    // 确认清单、显示结构、中文名称是否齐全。不连库。
    internal static class WritePolicyCliSelfTest
    {
        const string Vectors = "res/write-policy-diff-vectors.json";

        public static void Run()
        {
            Dictionary<string, object> root = Obj(EmbeddedText.Read(Vectors));
            CheckDifferences(AdminRoot.List(root["cases"]));
            CheckOperators(AdminRoot.List(root["operators"]));
            CheckDrafts(AdminRoot.List(root["drafts"]));
            CheckDraftText();
            CheckArgs();
            CheckView();
            CheckLabels();
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("write policy cli " + name);
            }
        }

        static Dictionary<string, object> Obj(string json)
        {
            return (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(json);
        }

        static string Json(object value)
        {
            return new JavaScriptSerializer().Serialize(value);
        }

        static void CheckDifferences(IList cases)
        {
            Expect("cases", cases.Count > 0);
            foreach (Dictionary<string, object> one in cases)
            {
                string name = (string)one["name"];
                object old = one["old"];
                WritePolicySnapshot before = "unavailable".Equals(old) ? null
                    : WritePolicyDoc.SnapshotOf(old == null ? WritePolicyDiff.OpenDocument : Json(old));
                List<PolicyDifference> got = WritePolicyDiff.Of(before, WritePolicyDoc.SnapshotOf(Json(one["new"])));
                IList want = AdminRoot.List(one["expect"]);
                Expect(name + " count " + got.Count.ToString(), got.Count == want.Count);
                for (int i = 0; i < got.Count; i++)
                {
                    Dictionary<string, object> row = (Dictionary<string, object>)want[i];
                    Expect(name + " " + got[i].Id, got[i].Id == (string)row["id"] && got[i].Widens == (bool)row["widens"]
                        && got[i].Text == (string)row["text"]);
                }
            }
        }

        // 名单匹配的共用向量。
        static void CheckOperators(IList cases)
        {
            Expect("operator cases", cases.Count > 0);
            foreach (Dictionary<string, object> one in cases)
            {
                List<string> deny = new List<string>();
                foreach (object item in AdminRoot.List(one["deny"]))
                {
                    deny.Add((string)item);
                }
                PolicyOperators operators = new PolicyOperators(new string[0], deny.ToArray());
                Expect((string)one["name"], operators.Permits((string)one["operator"]) == (bool)one["permits"]);
            }
        }

        static PolicyPresent Present(string document)
        {
            PolicyPresent present = new PolicyPresent();
            if (document != null)
            {
                present.State = PolicyPresent.On;
                present.Path = "x";
                present.Document = document;
                present.Snapshot = WritePolicyDoc.SnapshotOf(document);
            }
            return present;
        }

        static void CheckDrafts(IList cases)
        {
            foreach (Dictionary<string, object> one in cases)
            {
                string document = one["document"] == null ? null : Json(one["document"]);
                string made = WritePolicyDoc.Draft(Present(document), (string)one["freeze"], (string)one["reason"]);
                Expect((string)one["name"], Same(Obj(made), one["expect"]));
            }
        }

        static bool Same(object a, object b)
        {
            Dictionary<string, object> map = a as Dictionary<string, object>;
            if (map != null)
            {
                return SameMap(map, b as Dictionary<string, object>);
            }
            IList list = a as IList;
            return list == null ? object.Equals(a, b) : SameList(list, b as IList);
        }

        static bool SameMap(Dictionary<string, object> a, Dictionary<string, object> b)
        {
            if (b == null || b.Count != a.Count)
            {
                return false;
            }
            foreach (KeyValuePair<string, object> pair in a)
            {
                if (!b.ContainsKey(pair.Key) || !Same(pair.Value, b[pair.Key]))
                {
                    return false;
                }
            }
            return true;
        }

        static bool SameList(IList a, IList b)
        {
            if (b == null || b.Count != a.Count)
            {
                return false;
            }
            for (int i = 0; i < a.Count; i++)
            {
                if (!Same(a[i], b[i]))
                {
                    return false;
                }
            }
            return true;
        }

        static string Refused(Action act)
        {
            try
            {
                act();
                return "";
            }
            catch (AdminRefusal ex)
            {
                return ex.Code;
            }
        }

        // 只换 freeze 段，其余字符原样；没有启用时解除不生成文档。
        static void CheckDraftText()
        {
            string text = "{\r\n  \"version\": 1,\r\n  \"comment\": \"保留\",\r\n  \"unlisted\": \"allow\"\r\n}";
            string made = WritePolicyDoc.Draft(Present(text), "all", null);
            Expect("keeps text", made.StartsWith(text.Substring(0, text.Length - 3), StringComparison.Ordinal));
            Expect("thaw unfrozen", WritePolicyDoc.Draft(Present(text), "none", null) == text);
            Expect("thaw off", WritePolicyDoc.Draft(Present(null), "none", null) == null);
            Expect("bad target", Refused(delegate { WritePolicyDoc.Draft(Present(null), "80", null); }) == "bad_request");
            PolicyPresent broken = Present(text);
            broken.State = PolicyPresent.Invalid;
            Expect("broken", Refused(delegate { WritePolicyDoc.Draft(broken, "all", null); }) == "current_invalid");
            // 文件缺失（没有内容）同样不生成文档。
            PolicyPresent missing = new PolicyPresent();
            missing.State = PolicyPresent.Invalid;
            missing.Path = "x";
            Expect("missing", Refused(delegate { WritePolicyDoc.Draft(missing, "all", null); }) == "current_invalid"
                && Refused(delegate { WritePolicyDoc.Draft(missing, "none", null); }) == "current_invalid");
            Expect("invalid document", Refused(delegate { WritePolicyDoc.SnapshotOf("{}"); }) == "policy_invalid");
            List<PolicyDifference> found = WritePolicyDoc.Differences(Present(made), text);
            Expect("unconfirmed", WritePolicyDoc.Unconfirmed(found, null).Count == 1
                && WritePolicyDoc.Unconfirmed(found, " freeze.global ,x").Count == 0);
        }

        static void CheckRevision()
        {
            string path = Path.Combine(Path.GetTempPath(), "u8co-policy-" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                Expect("no file", WritePolicyDoc.Read(path).Revision == "none" && WritePolicyDoc.Revision(new PolicyPresent(), path) == "none");
                byte[] raw = new byte[] { 0xEF, 0xBB, 0xBF, (byte)'{', (byte)'}' };
                File.WriteAllBytes(path, raw);
                string hash = Crypto.Hex(Crypto.Sha256(raw));
                Expect("revision", WritePolicyDoc.Read(path).Revision == hash && WritePolicyDoc.Revision(new PolicyPresent(), path) == hash);
                Expect("expected", WritePolicyDoc.Expected(null, hash) && WritePolicyDoc.Expected(hash.ToUpperInvariant(), hash)
                    && !WritePolicyDoc.Expected("none", hash) && !WritePolicyDoc.Expected("", hash));
            }
            finally
            {
                File.Delete(path);
            }
        }

        static void CheckArgs()
        {
            CheckRevision();
            BridgeArgs args = BridgeArgs.Parse("--write-policy set --root C:\\x\\y --confirm a,b --expect none --json".Split(' '));
            Expect("args set", args != null && args.Mode == WritePolicyCli.Mode && args.Json
                && args.Value(WritePolicyCli.Mode) == "set" && args.Value("--confirm") == "a,b"
                && args.Value("--expect") == "none");
            Expect("args draft", BridgeArgs.Parse("--write-policy draft --freeze all".Split(' ')) != null);
            Expect("args verb", BridgeArgs.Parse("--write-policy drop".Split(' ')) == null
                && BridgeArgs.Parse("--write-policy".Split(' ')) == null);
            Expect("args foreign", BridgeArgs.Parse("--errors --confirm a".Split(' ')) == null);
            Expect("args admin", AdminCli.NeedsAdmin(WritePolicyCli.Mode));
        }

        static void CheckView()
        {
            BridgeConfig cfg = new BridgeConfig();
            cfg.AllowedAccounts = new string[] { "801", "802" };
            cfg.ReadOnlyAccounts = new string[] { "802" };
            QuotaBook quotas = new QuotaBook();
            DateTime now = new DateTime(2026, 10, 5, 10, 0, 0, DateTimeKind.Local);
            quotas.Commit("801", now, 3);
            PolicyPresent present = Present("{\"version\":1,\"accounts\":{\"801\":{\"allow\":"
                + "[{\"type\":\"sale_order\",\"ops\":[\"verify\",\"create\"]}]}}}");
            Dictionary<string, object> body = WritePolicyView.Body(present, cfg, quotas, now);
            string json = Json(body);
            Expect("view used", json.Contains("\"used_today\":3"));
            Expect("view read only", json.Contains("\"read_only\":true"));
            Expect("view labels", json.Contains("\"label\":\"销售订单\"")
                && json.IndexOf("\"label\":\"新增\"", StringComparison.Ordinal)
                    < json.IndexOf("\"label\":\"审核\"", StringComparison.Ordinal));
            Expect("view unlisted", ((List<object>)body["accounts"]).Count == 2);
            // 每种类型只列实际有的操作；与 api/tests/test_write_policy_manage.py 同一份期望。
            ExpectOps(json, "sale_order", "create update delete verify unverify close open generate lock unlock so_defines change");
            ExpectOps(json, "qm_product_check", "update delete generate workflow");
            ExpectOps(json, "production_order", "create update delete verify unverify close open generate");
            ExpectOps(json, "periods", "close open");
            Expect("view type without ops", !json.Contains("\"ops\":[]"));
        }

        static void ExpectOps(string json, string type, string ops)
        {
            string label = WriteOperations.TypeLabel(type);
            string list = "\"" + string.Join("\",\"", ops.Split(' ')) + "\"";
            Expect("view ops " + type, json.Contains("{\"type\":\"" + type + "\",\"label\":\"" + label + "\",\"ops\":[" + list + "]}"));
        }

        static void CheckLabels()
        {
            foreach (string op in WritePolicySnapshot.OpNames)
            {
                Expect("op label " + op, WriteOperations.OpLabel(op) != op);
            }
            foreach (string type in DocMonthDates.Names)
            {
                Expect("type label " + type, WriteOperations.TypeLabel(type) != type);
            }
            foreach (string id in WriteOperations.Ids())
            {
                int colon = id.IndexOf(':');
                if (colon < 0 || !(id.StartsWith("vouchers/", StringComparison.Ordinal)
                    || id.StartsWith("workflow/", StringComparison.Ordinal)))
                {
                    continue;
                }
                string type = id.Substring(colon + 1).Split('<', '+')[0];
                Expect("kind label " + type, type == "?" || WriteOperations.TypeLabel(type) != type);
            }
        }
    }
}
