using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace U8Co
{
    // 改单号（CodeKeep）的流水号闸门和提交前的「别的没变」核对。
    // 流水号：单号末尾 GlideLen 位数字是流水号（VoucherNumber 卡片的 GlideLen），其前是前缀加种子（如日期），可以为空（规则没有前缀）。
    // 编号历史 VoucherHistory 按（卡片，种子）记已取到的最大流水号 cNumber；种子为空的一行是不分种子的全局流水。
    // 改成的单号的流水号必须不大于已取到的（否则以后 U8 自动编号可能取到同一个号，单号列又没有唯一索引）：
    // 找不到对应的历史行或更大时 409 code_unissued。自动编号取不到的单号（手工输入的别的格式）不查：不是「…+GlideLen 位数字」
    // 形状的，或规则为定长（bUnfixLen=0）而总长与「各前缀长 + GlideLen」不同的。
    // 提交前核对：编号历史与调用 U8 之前一样；只改条码的行（CodeKeep 标 M 的行）数量、金额、成本、批号、货位不变。
    internal static partial class CodeKeep
    {
        const string GlideSql = "select convert(varchar(10), isnull(GlideLen,0)) as glide,"
            + " convert(varchar(10), isnull(Prefix1Len,0)+isnull(Prefix2Len,0)+isnull(Prefix3Len,0)+isnull(GlideLen,0)) as total,"
            + " convert(varchar(10), isnull(bUnfixLen,0)) as unfix from VoucherNumber where CardNumber=?";
        const string HistorySql = "select isnull(cSeed,N'') as seed, convert(varchar(40), cNumber) as num"
            + " from VoucherHistory where CardNumber=? order by cSeed";

        const int HistoryMax = 5000;

        static void RefuseUnissued(object conn, CodeKeepAsk ask)
        {
            if (Unissued(conn, ask))
            {
                throw new BridgeException(409, "code_unissued", ask.Spec[4] + "单号 " + ask.Code
                    + " 的流水号还没有被编号规则用过，改成它以后可能与自动编号重号")
                    .WithField(FieldPath.Join(FieldPath.Side(true), ask.Spec[1]));
            }
        }

        // 单号符合编号规则的样子，而流水号大于编号历史里已取到的。
        internal static bool Unissued(object conn, CodeKeepAsk ask)
        {
            List<Dictionary<string, object>> rule = Rows.Query(conn, GlideSql, new object[] { ask.Card }, 1);
            Dictionary<string, object> card = rule != null && rule.Count > 0 ? rule[0] : null;
            string head;
            long serial;
            if (!SplitSerial(ask.Code, Int(card, "glide"), out head, out serial)
                || (Int(card, "unfix") == 0 && !AutoLength(ask.Code, Int(card, "total"))))
            {
                return false;
            }
            long issued;
            return !Issued(HistoryRows(conn, ask.Card), head, out issued) || serial > issued;
        }

        static int Int(Dictionary<string, object> row, string name)
        {
            int value;
            int.TryParse(row == null ? "" : CoRows.Col(row, name) ?? "", NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
            return value;
        }

        // 定长规则取出的单号总是 total 位；total 不大于 0（没有规则）按可能取到处理。
        internal static bool AutoLength(string code, int total)
        {
            return total <= 0 || (code != null && code.Length == total);
        }

        // 单号拆成前缀（含种子）和末尾 len 位数字的流水号；len 不大于 0、单号短于 len 或末尾不是数字时 false。
        internal static bool SplitSerial(string code, int len, out string head, out long serial)
        {
            head = "";
            serial = 0;
            if (code == null || len <= 0 || len > 18 || code.Length < len)
            {
                return false;
            }
            string tail = code.Substring(code.Length - len);
            for (int i = 0; i < tail.Length; i++)
            {
                if (tail[i] < '0' || tail[i] > '9')
                {
                    return false;
                }
            }
            head = code.Substring(0, code.Length - len);
            serial = long.Parse(tail, CultureInfo.InvariantCulture);
            return true;
        }

        // 对应的历史行：种子非空时前缀以种子结尾（取最长的），否则用种子为空的全局行。找不到 false。
        internal static bool Issued(List<Dictionary<string, object>> rows, string head, out long issued)
        {
            issued = 0;
            int best = -1;
            for (int i = 0; rows != null && i < rows.Count; i++)
            {
                string seed = CoRows.Col(rows[i], "seed");
                long num;
                bool fits = seed.Length == 0 || head.EndsWith(seed, StringComparison.OrdinalIgnoreCase);
                if (!fits || seed.Length <= best || !long.TryParse(CoRows.Col(rows[i], "num"), NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out num))
                {
                    continue;
                }
                best = seed.Length;
                issued = num;
            }
            return best >= 0;
        }

        // 该卡片的编号历史，拼成「种子=流水号;」，只用于前后比较。
        static string HistoryText(object conn, string card)
        {
            return HistoryText(HistoryRows(conn, card));
        }

        // 全部编号历史，不设行数上限（少读一行就可能把取过的流水号当成没取过）。
        static List<Dictionary<string, object>> HistoryRows(object conn, string card)
        {
            List<Dictionary<string, object>> rows = new List<Dictionary<string, object>>();
            Rows.Each(conn, HistorySql, new object[] { card }, 45, rows.Add);
            return rows;
        }

        // 同上，行数超过读取上限时为空串（只读到一部分，不能据此说没有变），供应收单预览单号（ArapPreviewCode）用。
        internal static string WholeHistory(object conn, string card)
        {
            return WholeHistory(Rows.Query(conn, HistorySql, new object[] { card }, HistoryMax + 1), HistoryMax);
        }

        internal static string WholeHistory(List<Dictionary<string, object>> rows, int max)
        {
            return rows != null && rows.Count > max ? "" : HistoryText(rows);
        }

        static string HistoryText(List<Dictionary<string, object>> rows)
        {
            StringBuilder text = new StringBuilder();
            for (int i = 0; rows != null && i < rows.Count; i++)
            {
                text.Append(CoRows.Col(rows[i], "seed")).Append('=').Append(CoRows.Col(rows[i], "num")).Append(';');
            }
            return text.ToString();
        }

        static Dictionary<string, string> Snapshot(object conn, CodeKeepAsk ask)
        {
            Dictionary<string, string> snap = new Dictionary<string, string>(StringComparer.Ordinal);
            EachLine(conn, ask, SnapSql, delegate(Dictionary<string, object> row)
            {
                snap[Key(CoRows.Col(row, "k"))] = CoRows.Col(row, "v");
            });
            return snap;
        }

        static void VerifyKept(object conn, WorkItem item, CodeKeepAsk ask)
        {
            VerifyHistory(conn, item, ask);
            if (ask.Snap == null || ask.Marked.Count == 0)
            {
                return;
            }
            Dictionary<string, string> after = Snapshot(conn, ask);
            foreach (string key in ask.Marked)
            {
                string was;
                string got;
                ask.Snap.TryGetValue(key, out was);
                after.TryGetValue(key, out got);
                if (!string.Equals(was, got, StringComparison.Ordinal))
                {
                    Fail(item, "改单号 行" + key + " " + (was ?? "无") + "→" + (got ?? "无"), "U8 改单号时改动了明细行");
                }
            }
        }

        static void VerifyHistory(object conn, WorkItem item, CodeKeepAsk ask)
        {
            if (ask.History == null)
            {
                return;
            }
            string now = HistoryText(conn, ask.Card);
            if (!string.Equals(now, ask.History, StringComparison.Ordinal))
            {
                Fail(item, "改单号 编号历史 " + ask.History + "→" + now, "U8 改单号时改动了编号历史");
            }
        }
    }
}
