using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // all_or_nothing 关联销售订单版本守卫（related_versions）：仅调用方显式传入时启用，
    // 在同一事务里把目标订单与关联订单按 ID 升序经 VoucherSoDefinesSql.HeadSql 加 UPDLOCK 读出，
    // 逐张过 VoucherSoDefines.Permit，再核对关联订单是否存在且 ufts 一致（在检查目标快照之前）；
    // 任一缺失或不符即回滚并返 409 cascade_changed（预演与正式一致），从不修改关联订单。
    internal static class VoucherSoDefinesRelated
    {
        public const string Key = "related_versions";
        internal const int MaxCount = 50;
        internal const int UftsMaxLen = 20;
        internal const int IdMaxLen = 10;
        const string ChangedMessage = "关联销售订单已变化，请重新预演";

        // 从请求体读取目标订单 ID（登录前 Parse(body) 用；未传或非正 32 位整数时返回 0）。
        internal static int TargetId(Dictionary<string, object> body)
        {
            object raw = Requests.Field(body, "id");
            if (raw is int && (int)raw > 0)
            {
                return (int)raw;
            }
            if (raw is long && (long)raw > 0 && (long)raw <= int.MaxValue)
            {
                return (int)(long)raw;
            }
            return 0;
        }

        // related_versions：可省（省略返回 null，保持既有行为）；给了就只能在 cascade_mode=all_or_nothing 时使用，
        // 须为非空对象（1 到 50 项），键为无前导零的正 32 位十进制订单 ID 字符串（不能是目标 ID），
        // 值为 1 到 20 位无符号十进制 ufts 字符串。
        internal static SortedDictionary<int, string> Parse(Dictionary<string, object> body, bool allOrNothing, int targetId)
        {
            if (!body.ContainsKey(Key))
            {
                return null;
            }
            if (!allOrNothing)
            {
                throw ArcReq.Bad(Key + " 只能在 " + VoucherSoDefines.CascadeModeKey + "="
                    + VoucherSoDefines.CascadeAllOrNothing + " 时使用", Key);
            }
            Dictionary<string, object> raw = body[Key] as Dictionary<string, object>;
            if (raw == null || raw.Count == 0 || raw.Count > MaxCount)
            {
                throw ArcReq.Bad(Key + " 必须是 1 到 " + MaxCount.ToString(CultureInfo.InvariantCulture) + " 项的对象", Key);
            }
            SortedDictionary<int, string> map = new SortedDictionary<int, string>();
            foreach (KeyValuePair<string, object> pair in raw)
            {
                int id = ParseId(pair.Key, targetId);
                map[id] = ParseUfts(pair.Value, Key + "." + pair.Key);
            }
            return map;
        }

        internal static bool TryParseCanonicalId(string text, out int id)
        {
            id = 0;
            if (!IsCanonicalIdShape(text))
            {
                return false;
            }
            return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out id) && id > 0;
        }

        static bool IsCanonicalIdShape(string text)
        {
            if (text == null || text.Length == 0 || text.Length > IdMaxLen)
            {
                return false;
            }
            if (text[0] < '1' || text[0] > '9')
            {
                return false;
            }
            return AllAsciiDigits(text);
        }

        internal static bool IsValidUfts(string text)
        {
            return text != null && text.Length > 0 && text.Length <= UftsMaxLen && AllAsciiDigits(text);
        }

        static bool AllAsciiDigits(string text)
        {
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] < '0' || text[i] > '9')
                {
                    return false;
                }
            }
            return true;
        }

        static int ParseId(string rawKey, int targetId)
        {
            int id;
            if (!TryParseCanonicalId(rawKey, out id))
            {
                throw ArcReq.Bad(Key + " 的键必须是无前导零的正整数订单 ID", Key);
            }
            if (targetId > 0 && id == targetId)
            {
                throw ArcReq.Bad(Key + " 不能包含当前目标订单", Key + "." + rawKey);
            }
            return id;
        }

        static string ParseUfts(object raw, string field)
        {
            string text = raw as string;
            if (!IsValidUfts(text))
            {
                throw ArcReq.Bad(Key + " 的值必须是 1 到 "
                    + UftsMaxLen.ToString(CultureInfo.InvariantCulture) + " 位无符号十进制 ufts 字符串", field);
            }
            return text;
        }

        // 目标订单与全部关联订单的固定加锁顺序（严格升序、去重）。
        internal static List<int> LockOrder(int targetId, SortedDictionary<int, string> related)
        {
            SortedSet<int> ids = new SortedSet<int>();
            ids.Add(targetId);
            if (related != null)
            {
                foreach (int id in related.Keys)
                {
                    ids.Add(id);
                }
            }
            return new List<int>(ids);
        }

        // 在事务内按固定升序加 UPDLOCK 读目标和全部关联订单，先核对目标存在性与权限，再逐张核对已存在关联订单权限，
        // 最后核对关联订单存在性与 ufts（缺失或不符均抛通用 409 cascade_changed，不泄露任何行值）。
        internal static Dictionary<string, object> LockAndVerify(
            SoDefinesAsk ask,
            Func<int, Dictionary<string, object>> readRow,
            Action<Dictionary<string, object>> permit)
        {
            List<int> order = LockOrder(ask.Id, ask.RelatedVersions);
            Dictionary<int, Dictionary<string, object>> rows = new Dictionary<int, Dictionary<string, object>>(order.Count);
            for (int i = 0; i < order.Count; i++)
            {
                int id = order[i];
                rows[id] = readRow(id);
            }
            Dictionary<string, object> target = rows[ask.Id];
            if (target == null)
            {
                throw new BridgeException(404, "not_found", "销售订单不存在");
            }
            permit(target);
            VerifyRelated(ask.RelatedVersions, rows, permit);
            return target;
        }

        static void VerifyRelated(
            SortedDictionary<int, string> related,
            Dictionary<int, Dictionary<string, object>> rows,
            Action<Dictionary<string, object>> permit)
        {
            foreach (KeyValuePair<int, string> pair in related)
            {
                Dictionary<string, object> row;
                if (rows.TryGetValue(pair.Key, out row) && row != null)
                {
                    permit(row);
                }
            }
            foreach (KeyValuePair<int, string> pair in related)
            {
                Dictionary<string, object> row;
                if (!rows.TryGetValue(pair.Key, out row) || !SameTs(row, pair.Value))
                {
                    throw Changed();
                }
            }
        }

        internal static bool SameTs(Dictionary<string, object> row, string expected)
        {
            if (row == null || expected == null)
            {
                return false;
            }
            string actual = GlSql.Col(row, "ts");
            return actual.Length > 0 && string.Equals(actual, expected, StringComparison.Ordinal);
        }

        static BridgeException Changed()
        {
            return new BridgeException(409, VoucherSoDefinesSnapshot.ChangedCode, ChangedMessage);
        }
    }
}
