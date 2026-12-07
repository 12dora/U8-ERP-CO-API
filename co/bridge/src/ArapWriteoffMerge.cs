using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 合并后的一张被核销单据：同一单据（类型 + 主键）的各项金额相加；Lines 是调用方给的发票行（只校验属于本单）。
    internal sealed class WriteoffDocAsk
    {
        public string Kind;
        public int Id;
        public decimal Amount;
        public List<int> Lines = new List<int>();
    }

    // 核销按单据（发票整张）进行：U8 的 Save 不按 vouch 的 iinvid 落行，而是把每个 vouch 的金额按发票行先后
    // （iBVid 升序）冲有余额的行，且同一次 Save 里各 vouch 都用 Save 之前读的余额。测试账套实测：一张两行发票
    // 拆成两个 vouch（各行全额）后第一行余额为负的第二行金额；只点名第二行的一个 vouch 也落在第一行。
    // U8 自己的手工核销界面每张发票一个 vouch。所以同一张单据的各项先合并成一个 vouch（金额相加），由 U8 自己分摊到行。
    internal static class ArapWriteoffMerge
    {
        // 按首次出现的顺序合并；同一单据行（含整单 0）重复 400。
        public static List<WriteoffDocAsk> Merge(List<WriteoffAskItem> items)
        {
            List<WriteoffDocAsk> docs = new List<WriteoffDocAsk>();
            Dictionary<string, WriteoffDocAsk> byKey = new Dictionary<string, WriteoffDocAsk>(StringComparer.Ordinal);
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (WriteoffAskItem item in items)
            {
                string key = item.Kind + ":" + item.Id.ToString(CultureInfo.InvariantCulture);
                if (!seen.Add(key + ":" + item.Line.ToString(CultureInfo.InvariantCulture)))
                {
                    throw new BridgeException(400, "bad_request", "items 里有重复的单据行");
                }
                WriteoffDocAsk doc;
                if (!byKey.TryGetValue(key, out doc))
                {
                    doc = new WriteoffDocAsk();
                    doc.Kind = item.Kind;
                    doc.Id = item.Id;
                    byKey[key] = doc;
                    docs.Add(doc);
                }
                doc.Amount += item.Amount;
                if (item.Line > 0)
                {
                    doc.Lines.Add(item.Line);
                }
            }
            return docs;
        }

        // 合计余额（各行之和）。
        public static decimal Total(SortedDictionary<int, decimal> lines)
        {
            decimal sum = 0m;
            foreach (decimal v in lines.Values)
            {
                sum += v;
            }
            return sum;
        }

        // 第一行有余额的行（iBVid 升序），写进 vouch 的 iinvid；没有返回 0。
        public static int FirstOpen(SortedDictionary<int, decimal> lines)
        {
            foreach (KeyValuePair<int, decimal> kv in lines)
            {
                if (kv.Key > 0 && kv.Value > 0)
                {
                    return kv.Key;
                }
            }
            return 0;
        }

        // 事务里 Save 之后的核对：单据合计余额正好减了 amount，且没有一行变成负数（原本就为负、没有变动的行不算）。
        // 逐行的负数检查是安全网：U8 分摊出错时（如同一张发票拆成几个 vouch）合计可能仍然对得上。符合返回 null。
        public static string Problem(WriteoffTarget t, SortedDictionary<int, decimal> now, decimal tolerance)
        {
            decimal total = Total(now);
            if (Math.Abs(total - (t.Before - t.Amount)) > tolerance)
            {
                return t.Kind.Title + " " + t.Code + " 余额 " + ArapWriteoffGate.Money(total);
            }
            foreach (KeyValuePair<int, decimal> kv in now)
            {
                decimal before;
                t.LineBefore.TryGetValue(kv.Key, out before);
                // 核销只会减少余额：变成负数（原本就为负、没动的不算）或比核销前还多都不对。
                bool negative = kv.Value < -tolerance && Math.Abs(kv.Value - before) > tolerance;
                if (negative || kv.Value - before > tolerance)
                {
                    return t.Kind.Title + " " + t.Code + LineText(t, kv.Key) + " 余额 " + ArapWriteoffGate.Money(kv.Value);
                }
            }
            return null;
        }

        static string LineText(WriteoffTarget t, int line)
        {
            return t.Kind.LineSql == null ? "" : " 行 " + line.ToString(CultureInfo.InvariantCulture);
        }

        // 每行实际核销的金额（核销前余额减核销后余额，不为 0 的行）。
        public static SortedDictionary<int, decimal> Applied(SortedDictionary<int, decimal> before,
            SortedDictionary<int, decimal> now)
        {
            SortedDictionary<int, decimal> applied = new SortedDictionary<int, decimal>();
            foreach (KeyValuePair<int, decimal> kv in now)
            {
                decimal was;
                before.TryGetValue(kv.Key, out was);
                if (was - kv.Value != 0m)
                {
                    applied[kv.Key] = was - kv.Value;
                }
            }
            foreach (KeyValuePair<int, decimal> kv in before)
            {
                if (!now.ContainsKey(kv.Key) && kv.Value != 0m)
                {
                    applied[kv.Key] = kv.Value;
                }
            }
            return applied;
        }

        // 提交后回读：该核销号在这张单据上的核销行合计等于 amount，逐行等于事务里算出的分摊。符合返回 null。
        public static string Written(WriteoffTarget t, Dictionary<string, decimal> got, decimal tolerance)
        {
            string prefix = WriteoffSql.AmountKey(t.VType, t.Code, 0);
            prefix = prefix.Substring(0, prefix.Length - 1);
            decimal sum = 0m;
            foreach (KeyValuePair<string, decimal> kv in got)
            {
                sum += kv.Key.StartsWith(prefix, StringComparison.Ordinal) ? kv.Value : 0m;
            }
            if (Math.Abs(sum - t.Amount) > tolerance)
            {
                return t.Kind.Title + " " + t.Code + " 核销金额 " + ArapWriteoffGate.Money(sum);
            }
            if (t.Applied == null)
            {
                return null;
            }
            foreach (KeyValuePair<int, decimal> kv in t.Applied)
            {
                decimal one;
                got.TryGetValue(WriteoffSql.AmountKey(t.VType, t.Code, kv.Key), out one);
                if (Math.Abs(one - kv.Value) > tolerance)
                {
                    return t.Kind.Title + " " + t.Code + LineText(t, kv.Key) + " 核销金额 " + ArapWriteoffGate.Money(one);
                }
            }
            return null;
        }

        // 响应里的一张单据：line_id 是实际只落在一行时的那一行（应收应付单为 null）；发票另给 lines（每行核销额、核销后余额）；
        // remaining 是整张单据核销后的未核销余额。
        public static Dictionary<string, object> Out(WriteoffTarget t)
        {
            Dictionary<string, object> one = new Dictionary<string, object>();
            one["type"] = t.Kind.Name;
            one["id"] = t.Id;
            one["line_id"] = OnlyLine(t);
            one["code"] = t.Code;
            one["amount"] = t.Amount;
            one["remaining"] = t.Before - t.Amount;
            if (t.Kind.LineSql != null && t.Applied != null)
            {
                List<object> lines = new List<object>();
                foreach (KeyValuePair<int, decimal> kv in t.Applied)
                {
                    decimal before;
                    t.LineBefore.TryGetValue(kv.Key, out before);
                    Dictionary<string, object> line = new Dictionary<string, object>();
                    line["line_id"] = kv.Key;
                    line["amount"] = kv.Value;
                    line["remaining"] = before - kv.Value;
                    lines.Add(line);
                }
                one["lines"] = lines;
            }
            return one;
        }

        static object OnlyLine(WriteoffTarget t)
        {
            if (t.Kind.LineSql == null)
            {
                return null;
            }
            if (t.Applied == null)
            {
                return t.Line > 0 ? (object)t.Line : null;
            }
            if (t.Applied.Count != 1)
            {
                return null;
            }
            foreach (int line in t.Applied.Keys)
            {
                return line;
            }
            return null;
        }
    }
}
