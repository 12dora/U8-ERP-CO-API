using System;
using System.Collections.Generic;
using System.Text;
using System.Web.Script.Serialization;

namespace U8Co
{
    // all_or_nothing 乐观并发守卫（cascade_snapshot）：对已加锁订单及下游单据按 (type, id) 排序后
    // 以有序数组作规范 JSON 序列化并取 SHA-256（64 位小写十六进制）；缺 ufts 时补入请求各列原值。
    internal static class VoucherSoDefinesSnapshot
    {
        public const string Key = "cascade_snapshot";
        public const string ChangedCode = "cascade_changed";
        internal const int HexLength = 64;

        internal static bool IsValidHex(string value)
        {
            return value != null && value.Length == HexLength && Crypto.ParseHexLower(value) != null;
        }

        internal static string Compute(SoDefinesAsk ask, SoDefinesSnap snap, List<SoDownDoc> docs)
        {
            return Crypto.Hex(Crypto.Sha256(Encoding.UTF8.GetBytes(Canonical(ask, snap, docs))));
        }

        internal static string Canonical(SoDefinesAsk ask, SoDefinesSnap snap, List<SoDownDoc> docs)
        {
            List<string> keys = SortedKeys(ask);
            List<SoDownDoc> sorted = docs == null ? new List<SoDownDoc>() : new List<SoDownDoc>(docs);
            sorted.Sort(CompareDocs);
            object[] docNodes = new object[sorted.Count];
            for (int i = 0; i < sorted.Count; i++) { docNodes[i] = DocNode(sorted[i], keys); }
            return new JavaScriptSerializer().Serialize(new object[] { 1, SoNode(ask, snap, keys), docNodes });
        }

        // all_or_nothing 统一门禁：先核对可选 cascade_snapshot（409 cascade_changed），再全量检查；best_effort 返回 null。
        internal static string VerifyAllOrNothing(SoDefinesAsk ask, SoDefinesSnap snap, List<SoDownDoc> docs)
        {
            if (docs == null) { return null; }
            string actual = ask.AllOrNothing ? Compute(ask, snap, docs) : null;
            Check(ask, actual);
            VoucherSoDefinesCascade.Validate(ask, docs);
            return actual;
        }

        internal static void Check(SoDefinesAsk ask, string actual)
        {
            if (!ask.AllOrNothing || ask.CascadeSnapshot == null || string.Equals(ask.CascadeSnapshot, actual, StringComparison.Ordinal)) { return; }
            Dictionary<string, object> detail = new Dictionary<string, object>();
            detail["expected"] = ask.CascadeSnapshot;
            detail["current"] = actual;
            throw new BridgeException(409, ChangedCode,
                "订单或下游单据已变化，请重新预演").WithDetail(detail);
        }

        internal static Dictionary<string, object> Attach(Dictionary<string, object> body, string snapshot)
        {
            if (snapshot != null) { body[Key] = snapshot; }
            return body;
        }

        static List<string> SortedKeys(SoDefinesAsk ask)
        {
            List<string> keys = new List<string>(ask.Keys);
            keys.Sort(StringComparer.Ordinal);
            return keys;
        }

        static int CompareDocs(SoDownDoc a, SoDownDoc b)
        {
            int c = string.CompareOrdinal(TypeOf(a), TypeOf(b));
            return c != 0 ? c : a.Id.CompareTo(b.Id);
        }

        static object[] SoNode(SoDefinesAsk ask, SoDefinesSnap snap, List<string> keys)
        {
            int id = ask == null ? 0 : ask.Id;
            string code = snap == null ? "" : (snap.Code ?? "");
            string ufts = snap == null || snap.Ts == null ? "" : snap.Ts.Trim();
            return ufts.Length > 0 ? new object[] { id, code, ufts }
                : new object[] { id, code, ufts, ValuesNode(keys, snap == null ? null : snap.Values) };
        }

        static object[] DocNode(SoDownDoc doc, List<string> keys)
        {
            string ufts = doc.Ts == null ? "" : doc.Ts.Trim();
            return ufts.Length > 0 ? new object[] { TypeOf(doc), doc.Id, doc.Code ?? "", ufts }
                : new object[] { TypeOf(doc), doc.Id, doc.Code ?? "", ufts, ValuesNode(keys, doc.Values) };
        }

        static object[] ValuesNode(List<string> keys, Dictionary<string, string> values)
        {
            object[] pairs = new object[keys.Count];
            for (int i = 0; i < keys.Count; i++) { pairs[i] = new object[] { keys[i], VoucherSoDefines.Get(values, keys[i]) }; }
            return pairs;
        }

        static string TypeOf(SoDownDoc doc) { return doc != null && doc.Kind != null && doc.Kind.Type != null ? doc.Kind.Type : ""; }
    }
}
