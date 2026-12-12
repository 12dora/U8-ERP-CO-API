using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace U8Co
{
    // 写入策略的 sameMonth 段（跨月检查，DocMonthGate 判定）：{rules: [{acc, type, op, mode}]}。
    // acc 为 "*" 或账套号；type 为有单据日期的类型（DocMonthDates.Names）；op 为 "*" 或 OpNames；mode 为 off、warn、block。
    // 同一 (acc, type, op) 出现两次整份无效。与 API write_policy_parse / write_policy_month 同一套规则。
    internal sealed partial class WritePolicySnapshot
    {
        public static readonly string[] SameMonthModes = new string[] { "off", "warn", "block" };
        static readonly string[] SameMonthKeys = new string[] { "comment", "rules" };
        static readonly string[] SameMonthRowKeys = new string[] { "comment", "acc", "type", "op", "mode" };

        // sameMonth 段；没写为 null（不判断）。
        public SameMonthPolicy SameMonth { get; private set; }

        static SameMonthPolicy ReadSameMonth(Dictionary<string, object> map)
        {
            if (!map.ContainsKey("sameMonth"))
            {
                return null;
            }
            Dictionary<string, object> sec = AsObject(map["sameMonth"], "sameMonth");
            CheckKeys(sec, SameMonthKeys, "sameMonth");
            if (!sec.ContainsKey("rules"))
            {
                throw Error("缺少 sameMonth.rules");
            }
            IList list = AsList(sec, "rules", "sameMonth.rules");
            SameMonthRule[] rules = new SameMonthRule[list.Count];
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < list.Count; i++)
            {
                string at = "sameMonth.rules[" + i.ToString(CultureInfo.InvariantCulture) + "]";
                rules[i] = ReadMonthRow(list[i], at);
                if (!seen.Add(rules[i].Acc + "|" + rules[i].Type + "|" + rules[i].Op))
                {
                    throw Error(at + " 与前面的行重复（acc、type、op 相同）");
                }
            }
            return new SameMonthPolicy(rules);
        }

        static SameMonthRule ReadMonthRow(object raw, string at)
        {
            Dictionary<string, object> row = AsObject(raw, at);
            CheckKeys(row, SameMonthRowKeys, at);
            string acc = Need(row, "acc", at + ".acc");
            if (acc != "*" && !AccPattern.IsMatch(acc))
            {
                throw Error(at + ".acc 必须是 \"*\" 或 3 位数字的账套号：'" + acc + "'");
            }
            string type = Need(row, "type", at + ".type");
            if (Array.IndexOf(DocMonthDates.Names, type) < 0)
            {
                throw Error(at + ".type 必须是有单据日期的类型：'" + type + "'；可用：" + string.Join("、", DocMonthDates.Names));
            }
            string op = Need(row, "op", at + ".op");
            if (op != "*" && Array.IndexOf(OpNames, op) < 0)
            {
                throw Error(at + ".op 含未知操作 '" + op + "'；可用：* 或 " + string.Join("、", OpNames));
            }
            string mode = Need(row, "mode", at + ".mode");
            if (Array.IndexOf(SameMonthModes, mode) < 0)
            {
                throw Error(at + ".mode 只能是 off、warn、block：'" + mode + "'");
            }
            return new SameMonthRule(acc, type, op, mode);
        }
    }

    internal sealed class SameMonthRule
    {
        public readonly string Acc;
        public readonly string Type;
        public readonly string Op;
        public readonly string Mode;

        public SameMonthRule(string acc, string type, string op, string mode)
        {
            Acc = acc;
            Type = type;
            Op = op;
            Mode = mode;
        }

        // 健康检查和摘要用的一行（键 acc、type、op、mode）。
        public Dictionary<string, object> Body()
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["acc"] = Acc;
            body["type"] = Type;
            body["op"] = Op;
            body["mode"] = Mode;
            return body;
        }
    }

    // 解析后的 sameMonth 段（按文件里的顺序，不含 comment）。
    internal sealed class SameMonthPolicy
    {
        public readonly SameMonthRule[] Rules;

        public SameMonthPolicy(SameMonthRule[] rules)
        {
            Rules = rules;
        }

        // 最具体的一行生效：具体账套优先于 "*"，其次具体操作优先于 "*"；没有匹配的行为 off。
        public string Mode(string acc, string type, string op)
        {
            int best = -1;
            string mode = "off";
            for (int i = 0; i < Rules.Length; i++)
            {
                SameMonthRule rule = Rules[i];
                if (rule.Type != type || (rule.Acc != "*" && rule.Acc != acc) || (rule.Op != "*" && rule.Op != op))
                {
                    continue;
                }
                int rank = (rule.Acc != "*" ? 2 : 0) + (rule.Op != "*" ? 1 : 0);
                if (rank > best)
                {
                    best = rank;
                    mode = rule.Mode;
                }
            }
            return mode;
        }

        // 规范 JSON：{"rules":[{"acc":…,"mode":…,"op":…,"type":…}]}，键按字母排序、无空白。各值已校验为 ASCII、不含引号和反斜杠。
        public string Canonical()
        {
            StringBuilder sb = new StringBuilder("{\"rules\":[");
            for (int i = 0; i < Rules.Length; i++)
            {
                SameMonthRule r = Rules[i];
                sb.Append(i == 0 ? "" : ",").Append("{\"acc\":\"").Append(r.Acc).Append("\",\"mode\":\"").Append(r.Mode)
                    .Append("\",\"op\":\"").Append(r.Op).Append("\",\"type\":\"").Append(r.Type).Append("\"}");
            }
            return sb.Append("]}").ToString();
        }

        // 规范 JSON 的 SHA-256，小写十六进制（与 API 相同）。
        public string Hash()
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] digest = sha.ComputeHash(Encoding.UTF8.GetBytes(Canonical()));
                return BitConverter.ToString(digest).Replace("-", "").ToLowerInvariant();
            }
        }

        // 健康检查 write_policy.same_month：{hash, rules}。
        public Dictionary<string, object> HealthJson()
        {
            List<object> rows = new List<object>();
            for (int i = 0; i < Rules.Length; i++)
            {
                rows.Add(Rules[i].Body());
            }
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["hash"] = Hash();
            body["rules"] = rows;
            return body;
        }
    }
}
