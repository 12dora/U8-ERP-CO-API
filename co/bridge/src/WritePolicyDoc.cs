using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace U8Co
{
    // 现有的策略文件。State：off（没有配置 writePolicyFile）、on、invalid（内容无效或文件缺失）。
    internal sealed class PolicyPresent
    {
        public const string Off = "off";
        public const string On = "on";
        public const string Invalid = "invalid";

        public string State = Off;
        public string Path;
        public string Document;
        public WritePolicySnapshot Snapshot;
        public string Error;
        // 文件原始字节的 SHA-256；没有文件时为 none。
        public string Revision = WritePolicyDoc.NoFile;
    }

    // 策略文档的读取、校验、差异和冻结改写（--write-policy 用），与 API write_policy_manage 同一套规则。
    internal static class WritePolicyDoc
    {
        public const int SizeLimit = 1024 * 1024;
        public const string NoFile = "none";
        static readonly Regex AccPattern = new Regex("^[0-9]{3}\\z", RegexOptions.CultureInvariant);

        // 用服务启动的解析器校验。
        public static WritePolicySnapshot SnapshotOf(string text)
        {
            if (Encoding.UTF8.GetByteCount(text) > SizeLimit)
            {
                throw new AdminRefusal("policy_invalid", "写入策略 文件超过 1 MiB");
            }
            try
            {
                return WritePolicySnapshot.Parse(text, DateTime.UtcNow);
            }
            catch (InvalidOperationException ex)
            {
                throw new AdminRefusal("policy_invalid", ex.Message);
            }
        }

        public static PolicyPresent Read(string path)
        {
            PolicyPresent present = new PolicyPresent();
            if (path == null)
            {
                return present;
            }
            present.Path = path;
            present.State = PolicyPresent.Invalid;
            if (!File.Exists(path))
            {
                present.Error = "策略文件不存在：所有写入都会被拒绝";
                return present;
            }
            byte[] raw = File.ReadAllBytes(path);
            present.Revision = RevisionOf(raw);
            try
            {
                present.Document = TextOf(raw);
                present.Snapshot = SnapshotOf(present.Document);
                present.State = PolicyPresent.On;
            }
            catch (AdminRefusal ex)
            {
                present.Error = ex.Message;
            }
            return present;
        }

        static string RevisionOf(byte[] raw)
        {
            return Crypto.Hex(Crypto.Sha256(raw));
        }

        // set 会替换的文件的 revision：没有启用策略时看缺省位置 idle 上有没有留下的文件。
        public static string Revision(PolicyPresent present, string idle)
        {
            return present.Path == null && File.Exists(idle) ? RevisionOf(File.ReadAllBytes(idle)) : present.Revision;
        }

        // set --expect：现有文件不是调用方核对过的那份时拒绝。在文件锁内调用。
        public static bool Expected(string expected, string revision)
        {
            return expected == null || string.Equals(expected, revision, StringComparison.OrdinalIgnoreCase);
        }

        // 按 UTF-8 解码（可带 BOM）。
        static string TextOf(byte[] raw)
        {
            if (raw.Length > SizeLimit)
            {
                throw new AdminRefusal("policy_invalid", "写入策略 文件超过 1 MiB");
            }
            try
            {
                return new UTF8Encoding(false, true).GetString(raw).TrimStart('\uFEFF');
            }
            catch (DecoderFallbackException)
            {
                throw new AdminRefusal("policy_invalid", "写入策略 不是 UTF-8 文本");
            }
        }

        // 新文档与现有策略的差异。
        public static List<PolicyDifference> Differences(PolicyPresent present, string text)
        {
            WritePolicySnapshot next = SnapshotOf(text);
            WritePolicySnapshot old = present.State == PolicyPresent.Off
                ? SnapshotOf(WritePolicyDiff.OpenDocument) : present.Snapshot;
            return WritePolicyDiff.Of(old, next);
        }

        // 放宽了但没有点名确认的项。
        public static List<string> Unconfirmed(List<PolicyDifference> differences, string confirm)
        {
            List<string> named = new List<string>();
            foreach (string part in (confirm ?? "").Split(','))
            {
                named.Add(part.Trim());
            }
            List<string> missing = new List<string>();
            foreach (PolicyDifference item in differences)
            {
                if (item.Widens && !named.Contains(item.Id))
                {
                    missing.Add(item.Id);
                }
            }
            return missing;
        }

        // 冻结对象：all 返回 null；none 返回空表；否则是账套号清单。
        static List<string> Target(string text)
        {
            if (text == "all")
            {
                return null;
            }
            List<string> accounts = new List<string>();
            if (text == "none")
            {
                return accounts;
            }
            foreach (string part in (text ?? "").Split(','))
            {
                string acc = part.Trim();
                if (acc.Length > 0 && !accounts.Contains(acc))
                {
                    accounts.Add(acc);
                }
            }
            if (accounts.Count == 0 || !accounts.TrueForAll(delegate(string a) { return AccPattern.IsMatch(a); }))
            {
                throw new AdminRefusal("bad_request", "冻结对象写 all、none 或逗号分隔的 3 位账套号");
            }
            return accounts;
        }

        // 只改 freeze 段生成新文档，不写文件。解除（none）而没有启用策略时返回 null。
        public static string Draft(PolicyPresent present, string target, string reason)
        {
            List<string> accounts = Target(target);
            // 缺失或无效时写入已全部拒绝；在放行全部的底稿上冻结再解除会放开一切。
            if (present.State == PolicyPresent.Invalid)
            {
                throw new AdminRefusal("current_invalid",
                    "现有策略文件缺失或无效，写入已全部拒绝，不能在它上面冻结或解除；先换回上一版或应用一份有效策略：" + present.Error);
            }
            if (present.State == PolicyPresent.Off && accounts != null && accounts.Count == 0)
            {
                return null;
            }
            return Rewrite(present, accounts, (reason ?? "").Trim());
        }

        static string Rewrite(PolicyPresent present, List<string> accounts, string reason)
        {
            string text = present.Document ?? WritePolicyDiff.OpenDocument;
            JavaScriptSerializer json = new JavaScriptSerializer();
            Dictionary<string, object> map = (Dictionary<string, object>)json.DeserializeObject(text);
            Dictionary<string, object> freeze = Requests.Field(map, "freeze") as Dictionary<string, object>
                ?? new Dictionary<string, object>();
            string before = json.Serialize(freeze);
            Apply(freeze, accounts, reason);
            string after = json.Serialize(freeze);
            if (before == after && present.Document != null)
            {
                return present.Document;
            }
            try
            {
                return JsonSplice.Set(text, new KeyValuePair<string, string>[] { new KeyValuePair<string, string>("freeze", after) });
            }
            catch (FormatException)
            {
                throw new AdminRefusal("current_invalid", "现有策略文件不是标准 JSON（键和字符串须用双引号，不能有注释），先改正");
            }
        }

        static void Apply(Dictionary<string, object> freeze, List<string> accounts, string reason)
        {
            if (accounts != null && accounts.Count == 0)
            {
                Thaw(freeze);
                return;
            }
            if (accounts == null)
            {
                freeze["global"] = true;
            }
            else
            {
                Merge(freeze, accounts);
            }
            if (reason.Length > 0)
            {
                freeze["reason"] = reason;
            }
        }

        static void Merge(Dictionary<string, object> freeze, List<string> accounts)
        {
            List<string> listed = new List<string>();
            foreach (object item in AdminRoot.List(Requests.Field(freeze, "accounts")))
            {
                listed.Add(Convert.ToString(item).Trim());
            }
            foreach (string acc in accounts)
            {
                if (!listed.Contains(acc))
                {
                    listed.Add(acc);
                }
            }
            freeze["accounts"] = listed.ToArray();
        }

        static void Thaw(Dictionary<string, object> freeze)
        {
            if (true.Equals(Requests.Field(freeze, "global")))
            {
                freeze["global"] = false;
            }
            IList listed = AdminRoot.List(Requests.Field(freeze, "accounts"));
            if (listed.Count > 0)
            {
                freeze["accounts"] = new string[0];
            }
            freeze.Remove("reason");
        }
    }
}
