using System;
using System.Collections.Generic;

namespace U8Co
{
    // 候选的一张被核销单据（整张余额，含为负的行）：Left 是本次分配过程中剩下的余额；Key 是币种，只与同币种的收付款单行配对。
    // Line 是第一行有余额的 iBVid（计划里的 line_id，U8 从这一行起分摊）。
    internal sealed class AutoCandidate
    {
        public string Key;
        public string Kind;
        public int Id;
        public int Line;
        public string Code;
        public string Date;
        public decimal Balance;
        public decimal Left;
    }

    // 计划里的一笔：某行被核销单据分到的金额，Before 是这笔之前（前面各批分过之后）的余额。
    internal sealed class AutoPiece
    {
        public AutoCandidate Target;
        public decimal Amount;
        public decimal Before;
    }

    // 一批 = 收付款单的一行 + 分给它的若干单据行，对应一次 Save（一个 close 下挂若干 vouch）。
    internal sealed class AutoBatch
    {
        public string Key;
        public string ReceiptKind;
        public int ReceiptId;
        public int Line;
        public string Code;
        public string Date;
        public decimal Remain;
        public decimal Amount;
        public List<AutoPiece> Pieces = new List<AutoPiece>();

        // 交给手工核销的闸门（ArapWriteoffGate.Plan）的请求：一律整张（行 0），候选本来就是整张单据的余额，
        // 由 U8 按行先后分摊（iinvid 0，ArapWriteoffMerge）。
        public WriteoffAsk Ask(string flag)
        {
            WriteoffAsk ask = new WriteoffAsk();
            ask.Flag = flag;
            ask.ReceiptKind = ReceiptKind;
            ask.ReceiptId = ReceiptId;
            ask.ReceiptLine = Line;
            ask.Items = new List<WriteoffAskItem>();
            foreach (AutoPiece p in Pieces)
            {
                WriteoffAskItem item = new WriteoffAskItem();
                item.Kind = p.Target.Kind;
                item.Id = p.Target.Id;
                item.Line = 0;
                item.Amount = p.Amount;
                ask.Items.Add(item);
            }
            return ask;
        }
    }

    // 自动核销里因并账余额归属异常或多行核销规则字段不一致而被跳过的候选。
    internal sealed class AutoSkip
    {
        public string Side;
        public string Kind;
        public int Id;
        public int Line;
        public string Code;
        public string Reason;

        public static AutoSkip Receipt(AutoBatch b, string reason)
        {
            AutoSkip s = new AutoSkip();
            s.Side = "receipt";
            s.Kind = b.ReceiptKind;
            s.Id = b.ReceiptId;
            s.Line = b.Line;
            s.Code = b.Code;
            s.Reason = reason;
            return s;
        }

        public static AutoSkip Target(AutoCandidate t, string reason)
        {
            AutoSkip s = new AutoSkip();
            s.Side = "target";
            s.Kind = t.Kind;
            s.Id = t.Id;
            s.Code = t.Code;
            s.Reason = reason;
            return s;
        }
    }

    // 自动核销的配对（支持账套 iHxRule=0 及 AR 位掩码规则 1–63）：同一往来单位，有余额的收付款单行按单据日期、主键、行先后排，
    // 有余额的发票 / 应收应付单（整张）按单据日期、单号先后排；依次拿收付款单行去冲单据，每次取两边余额（和剩余上限）的较小者，
    // 一边用完换下一行，直到任一边用完或到 max_amount。每一行收付款单是一批（一次 Save）。
    // 外币只在同币种之间配对，单据汇率不比（核销按收付款单汇率，汇兑差额留给期末汇兑损益）；max_amount 按原币累计。
    // 上限：一次最多 20 行收付款单、200 行单据；配对是两边的前缀，只取 21 / 201 行候选就能判断是否超限。
    internal static class ArapAutoWriteoffPlan
    {
        public const int MaxReceipts = 20;
        public const int MaxTargets = 200;

        public static List<AutoBatch> Build(object conn, AutoWriteoffAsk ask)
        {
            return Build(conn, ask, 0, null);
        }

        public static List<AutoBatch> Build(object conn, AutoWriteoffAsk ask, int ruleMask, List<AutoSkip> skipped)
        {
            string local = WriteoffSql.LocalCurrency(conn);
            List<AutoBatch> receipts = Receipts(conn, ask, local, ruleMask, skipped);
            List<AutoCandidate> targets = Targets(conn, ask, local, ruleMask, skipped);
            List<AutoBatch> plan = Allocate(receipts, targets, ask.MaxAmount);
            int used = 0;
            foreach (AutoCandidate t in targets)
            {
                used += t.Left < t.Balance ? 1 : 0;
            }
            if (plan.Count > MaxReceipts || used > MaxTargets)
            {
                throw ArapWriteoffGate.State("一次最多自动核销 20 行收付款单、200 行单据，请用 receipt、targets 或 date_to 缩小范围");
            }
            return plan;
        }

        static List<AutoBatch> Receipts(object conn, AutoWriteoffAsk ask, string local, int ruleMask, List<AutoSkip> skipped)
        {
            List<AutoBatch> list = new List<AutoBatch>();
            foreach (Dictionary<string, object> row in AutoWriteoffSql.Receipts(conn, ask, local, MaxReceipts + 1))
            {
                AutoBatch b = new AutoBatch();
                string vtype = CoRows.Col(row, "vtype");
                b.ReceiptKind = ReceiptKindOf(ask.Flag, vtype);
                b.ReceiptId = CoRows.AsId(CoRows.Col(row, "id"));
                b.Line = CoRows.AsId(CoRows.Col(row, "line"));
                b.Code = CoRows.Col(row, "code");
                if (WriteoffSql.ReceiptOtherPartner(conn, ask.Flag, vtype, b.Code, ask.Partner) != null)
                {
                    AddSkip(skipped, AutoSkip.Receipt(b, "收付款单往来明细余额不在表头往来单位名下，可能已做并账，已跳过"));
                    continue;
                }
                b.Date = CoRows.Col(row, "vdate");
                b.Remain = WriteoffSql.Num(CoRows.Col(row, "rem"));
                b.Key = KeyOf(row, local, ArapWriteoffReq.IsRefund(b.ReceiptKind) ? "-" : "+", ruleMask);
                list.Add(b);
            }
            return list;
        }

        static string ReceiptKindOf(string flag, string vtype)
        {
            if (flag == "AP")
            {
                return vtype == "48" ? "ap_refund" : "ap_payment";
            }
            return vtype == "49" ? "ar_refund" : "ar_receipt";
        }

        static List<AutoCandidate> Targets(object conn, AutoWriteoffAsk ask, string local, int ruleMask, List<AutoSkip> skipped)
        {
            List<AutoCandidate> list = new List<AutoCandidate>();
            foreach (Dictionary<string, object> row in AutoWriteoffSql.Targets(conn, ask, local, MaxTargets + 1))
            {
                AutoCandidate t = new AutoCandidate();
                t.Kind = CoRows.Col(row, "kind");
                t.Id = CoRows.AsId(CoRows.Col(row, "id"));
                t.Line = CoRows.AsId(CoRows.Col(row, "line"));
                t.Code = CoRows.Col(row, "code");
                if (ruleMask != 0 && (CoRows.AsId(CoRows.Col(row, "r_diff")) & ruleMask) != 0)
                {
                    AddSkip(skipped, AutoSkip.Target(t, "单据各行的核销规则字段不一致，不能按当前核销规则自动核销，已跳过"));
                    continue;
                }
                t.Date = CoRows.Col(row, "vdate");
                t.Balance = WriteoffSql.Num(CoRows.Col(row, "bal"));
                t.Left = t.Balance;
                string sgn = CoRows.Col(row, "sgn") == "-" ? "-" : "+";
                t.Key = KeyOf(row, local, sgn, ruleMask);
                list.Add(t);
            }
            return list;
        }

        static void AddSkip(List<AutoSkip> skipped, AutoSkip item)
        {
            if (skipped != null)
            {
                skipped.Add(item);
            }
        }

        // 配对键：币种，为空按本位币；带方向（+ 蓝字收付款 / - 退款红字）和账套 iHxRule 位掩码字段。
        public static string KeyOf(Dictionary<string, object> row, string local)
        {
            string cur = CoRows.Col(row, "cur");
            return cur.Length == 0 ? local : cur;
        }

        static readonly string[] RuleCols = new string[] { "r_dept", "r_person", "r_contract", "r_order", "r_item", "r_dl" };

        // 手工核销与自动核销共用的 iHxRule 位掩码键（RuleFields 字典：dept/person/contract/ord/item_class/item_code/dl）。
        public static string RuleKey(Dictionary<string, string> fields, int ruleMask)
        {
            if (ruleMask == 0)
            {
                return "";
            }
            string[] vals = new string[]
            {
                Val(fields, "dept"),
                Val(fields, "person"),
                Val(fields, "contract"),
                Val(fields, "ord"),
                Val(fields, "item_class") + "|" + Val(fields, "item_code"),
                Val(fields, "dl")
            };
            System.Text.StringBuilder key = new System.Text.StringBuilder();
            for (int bit = 0; bit < vals.Length; bit++)
            {
                if ((ruleMask & (1 << bit)) != 0)
                {
                    key.Append('\x1f').Append(vals[bit].ToUpperInvariant());
                }
            }
            return key.ToString();
        }

        static string Val(Dictionary<string, string> fields, string key)
        {
            string val;
            return fields != null && fields.TryGetValue(key, out val) && val != null ? val.Trim() : "";
        }

        public static string KeyOf(Dictionary<string, object> row, string local, string sign, int ruleMask)
        {
            System.Text.StringBuilder key = new System.Text.StringBuilder(KeyOf(row, local));
            key.Append('\x1f').Append(sign ?? "+");
            for (int bit = 0; bit < RuleCols.Length; bit++)
            {
                if ((ruleMask & (1 << bit)) != 0)
                {
                    key.Append('\x1f').Append(CoRows.Col(row, RuleCols[bit]).Trim().ToUpperInvariant());
                }
            }
            return key.ToString();
        }

        // 先进先出的贪心分配，只在同 Key 之间配对（每个 Key 各自一个单据游标）；cap 为 0 表示不限。只返回分到金额的批。
        public static List<AutoBatch> Allocate(List<AutoBatch> receipts, List<AutoCandidate> targets, decimal cap)
        {
            List<AutoBatch> plan = new List<AutoBatch>();
            decimal room = cap > 0 ? cap : decimal.MaxValue;
            Dictionary<string, int> next = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (AutoBatch b in receipts)
            {
                if (room <= 0)
                {
                    break;
                }
                string key = b.Key ?? "";
                int at;
                next.TryGetValue(key, out at);
                room -= Fill(b, targets, ref at, room);
                next[key] = at;
                if (b.Pieces.Count > 0)
                {
                    plan.Add(b);
                }
            }
            return plan;
        }

        // 用一行收付款单从游标 at 起冲同 Key 的单据行，返回分掉的金额；用完的单据行游标后移。
        static decimal Fill(AutoBatch b, List<AutoCandidate> targets, ref int at, decimal room)
        {
            decimal left = b.Remain;
            decimal used = 0m;
            while (left > 0 && used < room && at < targets.Count)
            {
                AutoCandidate t = targets[at];
                if ((t.Key ?? "") != (b.Key ?? "") || t.Left <= 0)
                {
                    at++;
                    continue;
                }
                decimal amount = Math.Min(Math.Min(left, t.Left), room - used);
                AutoPiece p = new AutoPiece();
                p.Target = t;
                p.Amount = amount;
                p.Before = t.Left;
                b.Pieces.Add(p);
                b.Amount += amount;
                left -= amount;
                used += amount;
                t.Left -= amount;
                at += t.Left <= 0 ? 1 : 0;
            }
            return used;
        }
    }
}
