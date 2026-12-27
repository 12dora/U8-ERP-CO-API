using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 一张被核销单据的请求：整张项（Whole）或按行项（Lines：发票行 iBVid → 金额），两者不能混用。
    internal sealed class WriteoffDocAsk
    {
        public string Kind;
        public int Id;
        public decimal Amount;
        public bool Whole;
        public SortedDictionary<int, decimal> Lines = new SortedDictionary<int, decimal>();
    }

    // U8 的 Save 怎样落行（测试账套实测，见 docs/u8-notes.md「核销」）：
    // - 按行核销：每个 vouch 的金额落在它的 iinvid 那一行；超过该行余额时 Save 返回 false、什么都不写；iinvid 为 0 时按行先后分摊。
    //   vouch 带 hxstyle="3" 时一律如此；不带时取决于账套的核销方式（应收 iGatherVertStyle / 应付 iDealVertStyle 为 3），
    //   而这个选项 U8 在本线程第一次核销时读一次就记住（同一 STA 线程上换账套、改选项都不再重读），所以桥不依赖它。
    // - 否则：不看 iinvid，每个 vouch 都按发票行先后（iBVid 升序）冲有余额的行，同一次 Save 里各 vouch 都用 Save 之前读的余额，
    //   一张发票拆成几个 vouch 会冲重（第一行变负）。hxstyle 为其他值时不改变 U8 记住的方式。
    // hxstyle 只管它所在的 vouch：线程记住的是 2 时带 hxstyle="3" 的 vouch 照样按行，同一次 Save 里不带的 vouch 照旧按行先后，
    // 带不带的 vouch 混在一次 Save 里各按各的（实测）。
    // 桥的做法（Shape）：整张项一个 vouch、iinvid 为 0（两种方式下都按行先后分摊）；按行项只在账套核销方式为按行核销时收，
    // 每行一个 vouch；按行核销的账套上发票的每个 vouch（含整张项）都带 hxstyle="3"，与 U8 客户端在这种账套上的做法一致、
    // 不看线程记住的方式。其他账套只收恰好等于按行先后分摊的按行项（合并成整张），否则 409。
    internal static class ArapWriteoffMerge
    {
        internal const string NoLineMode = "该账套核销方式不支持按行核销";
        internal const string LineStyle = "3";

        // 按首次出现的顺序归到单据；同一单据行（含整张 0）重复 400，同一张单据整张项和按行项混用 400。
        public static List<WriteoffDocAsk> Merge(List<WriteoffAskItem> items)
        {
            List<WriteoffDocAsk> docs = new List<WriteoffDocAsk>();
            Dictionary<string, WriteoffDocAsk> byKey = new Dictionary<string, WriteoffDocAsk>(StringComparer.Ordinal);
            foreach (WriteoffAskItem item in items)
            {
                string key = item.Kind + ":" + item.Id.ToString(CultureInfo.InvariantCulture);
                WriteoffDocAsk doc;
                if (!byKey.TryGetValue(key, out doc))
                {
                    doc = new WriteoffDocAsk();
                    doc.Kind = item.Kind;
                    doc.Id = item.Id;
                    doc.Whole = item.Line <= 0;
                    byKey[key] = doc;
                    docs.Add(doc);
                }
                else if (doc.Whole != (item.Line <= 0))
                {
                    throw new BridgeException(400, "bad_request", MixedText);
                }
                else if (doc.Whole || doc.Lines.ContainsKey(item.Line))
                {
                    throw new BridgeException(400, "bad_request", "items 里有重复的单据行");
                }
                doc.Amount += item.Amount;
                if (item.Line > 0)
                {
                    doc.Lines[item.Line] = item.Amount;
                }
            }
            return docs;
        }

        internal const string MixedText = "同一张单据不能既按整张又按行核销";

        // 定这张单据的 vouch（t.Vouchs：iinvid → 金额，t.Style：vouch 的 hxstyle）和事务里逐行核对的目标（t.Expect，
        // null 表示只核对合计、不为负、不增加）。调用前 t.LineBefore、t.Before、t.Amount 已定，且 Amount 不超过 Before。
        // 不合要求时 409 state_mismatch。
        public static void Shape(WriteoffTarget t, WriteoffDocAsk doc, bool lineMode)
        {
            t.Vouchs = new List<KeyValuePair<int, decimal>>();
            t.Expect = null;
            t.Style = null;
            if (t.Kind.LineSql != null && FirstOpen(t.LineBefore) == 0)
            {
                throw ArapWriteoffGate.State(t.Kind.Title + " " + t.Code + " 没有未核销余额");
            }
            if (t.Kind.LineSql == null || doc.Lines.Count == 0)
            {
                t.Vouchs.Add(new KeyValuePair<int, decimal>(0, t.Amount));
                t.Style = lineMode && t.Kind.LineSql != null ? LineStyle : null;
                t.Line = 0;
                return;
            }
            foreach (KeyValuePair<int, decimal> kv in doc.Lines)
            {
                decimal open;
                t.LineBefore.TryGetValue(kv.Key, out open);
                if (kv.Value > open)
                {
                    throw ArapWriteoffGate.State(t.Kind.Title + " " + t.Code + LineText(t, kv.Key) + " 的核销金额超过该行未核销余额 "
                        + ArapWriteoffGate.Money(open));
                }
            }
            t.Expect = new SortedDictionary<int, decimal>(doc.Lines);
            if (lineMode)
            {
                t.Style = LineStyle;
                foreach (KeyValuePair<int, decimal> kv in doc.Lines)
                {
                    t.Vouchs.Add(kv);
                }
            }
            else if (Same(Fill(t.LineBefore, t.Amount), doc.Lines))
            {
                t.Vouchs.Add(new KeyValuePair<int, decimal>(0, t.Amount));
            }
            else
            {
                throw Reasons.State(NoLineMode, Reasons.ByLineUnsupported);
            }
            t.Line = t.Vouchs[0].Key;
        }

        // 按行先后（iBVid 升序）把 amount 分到余额大于 0 的行（同 U8 整张核销的分摊）：行 → 金额。分不完时多出的部分不分。
        public static SortedDictionary<int, decimal> Fill(SortedDictionary<int, decimal> lines, decimal amount)
        {
            SortedDictionary<int, decimal> fill = new SortedDictionary<int, decimal>();
            decimal left = amount;
            foreach (KeyValuePair<int, decimal> kv in lines)
            {
                if (left <= 0m)
                {
                    break;
                }
                if (kv.Key > 0 && kv.Value > 0m)
                {
                    decimal take = Math.Min(kv.Value, left);
                    fill[kv.Key] = take;
                    left -= take;
                }
            }
            return fill;
        }

        static bool Same(SortedDictionary<int, decimal> a, SortedDictionary<int, decimal> b)
        {
            if (a.Count != b.Count)
            {
                return false;
            }
            foreach (KeyValuePair<int, decimal> kv in a)
            {
                decimal other;
                if (!b.TryGetValue(kv.Key, out other) || other != kv.Value)
                {
                    return false;
                }
            }
            return true;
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

        // 事务里 Save 之后的核对：单据合计余额正好减了 amount，且没有一行变成负数（原本就为负、没有变动的行不算）；
        // 有逐行目标（t.Expect）时每行正好减了目标金额。逐行的负数检查是安全网：U8 分摊出错时（如在非按行核销的账套上
        // 同一张发票拆成几个 vouch）合计可能仍然对得上。符合返回 null。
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
            return t.Expect == null ? null : Missed(t, now, tolerance);
        }

        // 逐行核对（按行核销或桥拆到行时）：每行实际核销额（核销前减核销后）等于该行目标，其余行不动。
        static string Missed(WriteoffTarget t, SortedDictionary<int, decimal> now, decimal tolerance)
        {
            SortedDictionary<int, decimal> applied = Applied(t.LineBefore, now);
            SortedSet<int> keys = new SortedSet<int>(applied.Keys);
            keys.UnionWith(t.Expect.Keys);
            foreach (int line in keys)
            {
                decimal got;
                decimal want;
                applied.TryGetValue(line, out got);
                t.Expect.TryGetValue(line, out want);
                if (Math.Abs(got - want) > tolerance)
                {
                    decimal left;
                    now.TryGetValue(line, out left);
                    return t.Kind.Title + " " + t.Code + LineText(t, line) + " 余额 " + ArapWriteoffGate.Money(left);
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
            decimal sign = t.Refund ? -1m : 1m;
            if (Math.Abs(sum - sign * t.Amount) > tolerance)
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
                if (Math.Abs(one - sign * kv.Value) > tolerance)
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
