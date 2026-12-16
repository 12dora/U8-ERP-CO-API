using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 销售发票制单的按行摘要（arap/voucher、arap/voucher/redo 的 line_digests = {发票表体 SaleBillVouchs.AutoID: 摘要}）。
    // 一行分录的摘要（Of）：
    // - 只从一行发票表体拼出的分录（通常是收入行）：给了该行就用它，没给用整张摘要；
    // - 汇总了几行发票表体的分录（往来行、税金行、合并后的行）：这些行都给了、而且完全相同就用它，否则用整张摘要
    //   （调用方的 digest 或按单据取的缺省摘要）。桥不拼「几行各自摘要的组合」，需要时由调用方按行算好；
    // - 有一部分不是从发票表体行拼出的分录：整张摘要；
    // - 所含的表体行里本币无税金额为 0 的（没有收入分录，不能出现在 line_digests 里）不参与判断。
    // 本单内合并（销售发票总合并）：给了 line_digests 时收入行按上面得出的摘要分组，摘要不同的收入行不合并；往来、税金行照旧合并后再按规则定摘要。
    // 没给 line_digests 时与原来逐字相同（每行都是整张摘要，合并键不变）。VoucherPlan.Digest 仍是整张摘要。
    // 给的行不属于本次制单的发票、或该行本币无税金额为 0（没有收入分录）时 400（field line_digests.<AutoID>），同 income_accounts。
    internal static class ArapVoucherLineDigest
    {
        public const string Field = "line_digests";
        public static int Max { get { return ArapVoucherIncome.Max; } }

        // 登录前校验（400）：不给或 JSON null 是空表；必须是对象、最多 Max 项；支持全部可制单单据类型；
        // 键是正整数（发票 / 应收应付单表体主键，或收付款单表体 / 往来明细行主键），值是 1 到 DigestMax 字、不含控制字符的摘要。
        public static Dictionary<int, string> Parse(object value, string kind)
        {
            return Parse(value, kind, null);
        }

        public static Dictionary<int, string> Parse(object value, string kind, List<VoucherDocRef> refs)
        {
            Dictionary<int, string> map = new Dictionary<int, string>();
            if (value == null)
            {
                return map;
            }
            Dictionary<string, object> body = value as Dictionary<string, object>;
            if (body == null)
            {
                throw BridgeException.BadField(Field, "line_digests 必须是 {行主键: 摘要} 对象");
            }
            if (ArapVoucherReq.MixedKinds(refs))
            {
                throw BridgeException.BadField(Field, "混合类型合并制单不支持 line_digests（不同单据表的行主键可能冲突）");
            }
            if (ArapVoucherReq.FlagOf(kind) == null)
            {
                throw BridgeException.BadField(Field, "line_digests 不支持单据类型 " + (kind ?? ""));
            }
            if (body.Count > Max)
            {
                throw BridgeException.BadField(Field, "line_digests 最多 " + Max.ToString(CultureInfo.InvariantCulture) + " 行");
            }
            foreach (KeyValuePair<string, object> pair in body)
            {
                string at = FieldPath.Join(Field, pair.Key);
                int line = ArapVoucherIncome.LineId(pair.Key);
                if (line <= 0)
                {
                    throw BridgeException.BadField(at, "line_digests 的键必须是单据行主键（正整数）");
                }
                string text = Text(pair.Value as string);
                if (text == null)
                {
                    throw BridgeException.BadField(at, "line_digests 的值必须是 1 到 " + ArapVoucherReq.DigestMax.ToString(CultureInfo.InvariantCulture)
                        + " 字、不含控制字符的摘要");
                }
                if (map.ContainsKey(line))
                {
                    throw BridgeException.BadField(at, "line_digests 有重复的行 " + line.ToString(CultureInfo.InvariantCulture));
                }
                map[line] = text;
            }
            return map;
        }

        static string Text(string raw)
        {
            string text = raw == null ? "" : raw.Trim();
            if (text.Length == 0 || text.Length > ArapVoucherReq.DigestMax)
            {
                return null;
            }
            foreach (char c in text)
            {
                if (char.IsControl(c))
                {
                    return null;
                }
            }
            return text;
        }

        // 一行分录的摘要（规则见类注释）。given 为空时就是整张摘要 document。
        public static string Of(VoucherRow row, Dictionary<int, string> given, string document)
        {
            return Of(row, given, document, null);
        }

        // body：本单有收入分录的表体行（VoucherDoc.BodyLines）；所含的行里不在其中的（本币无税金额为 0、不会出现在 line_digests 里）
        // 不参与判断。null 表示不过滤。过滤后一行都不剩时用整张摘要。
        public static string Of(VoucherRow row, Dictionary<int, string> given, string document, List<string> body)
        {
            if (given == null || given.Count == 0 || row.Loose || row.Src.Count == 0)
            {
                return document;
            }
            string common = null;
            foreach (string id in Counted(row.Src, body))
            {
                string text = Given(given, id);
                if (text == null || (common != null && common != text))
                {
                    return document;
                }
                common = text;
            }
            return common ?? document;
        }

        static List<string> Counted(List<string> src, List<string> body)
        {
            return body == null ? src : src.FindAll(delegate(string id) { return body.Contains(id); });
        }

        // 合并键的附加项：给了 line_digests 时收入行（row.Income 非空）按自己的摘要分组；往来、税金行和没给时返回 null（合并键不变）。
        // 收入行只来自有收入分录的表体行，不用过滤。
        public static string MergeTag(VoucherRow row, Dictionary<int, string> given, string document)
        {
            if (given == null || given.Count == 0 || row.Income.Count == 0)
            {
                return null;
            }
            return Of(row, given, document);
        }

        static string Given(Dictionary<int, string> given, string id)
        {
            int line;
            string text;
            if (!int.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out line) || !given.TryGetValue(line, out text))
            {
                return null;
            }
            return text;
        }

        // 拼完全部单据后：line_digests 的每一行都要是本次制单单据可按行给摘要的行，否则 400（同 income_accounts）。
        public static void CheckUsed(List<VoucherDoc> docs)
        {
            Dictionary<int, string> asked = docs[0].Ask.LineDigests;
            if (asked.Count == 0)
            {
                return;
            }
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            HashSet<string> cidKeys = new HashSet<string>(StringComparer.Ordinal);
            HashSet<string> aidKeys = new HashSet<string>(StringComparer.Ordinal);
            foreach (VoucherDoc doc in docs)
            {
                seen.UnionWith(doc.DigestLines.Count > 0 ? doc.DigestLines : doc.BodyLines);
                cidKeys.UnionWith(doc.DigestCidKeys);
                aidKeys.UnionWith(doc.DigestAidKeys);
            }
            foreach (int line in asked.Keys)
            {
                string key = line.ToString(CultureInfo.InvariantCulture);
                if (cidKeys.Contains(key) && aidKeys.Contains(key))
                {
                    throw BridgeException.BadField(FieldPath.Join(Field, key), "单据行 " + key
                        + " 同时匹配表体行主键（iCoClosesID）与往来明细主键（Auto_ID），存在歧义，无法按行指定摘要");
                }
                if (!seen.Contains(key))
                {
                    throw BridgeException.BadField(FieldPath.Join(Field, key), "单据行 " + key
                        + " 不属于本次制单的单据，或该行金额为 0、没有对应分录");
                }
            }
        }
    }
}
