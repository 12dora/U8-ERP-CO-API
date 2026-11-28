using System;
using System.Collections.Generic;

namespace U8Co
{
    // 制单条件事实的一行：一张单据或一个批次的往来行的一种取值组合。
    internal sealed class PendFact
    {
        // 所在往来明细：AR / AP。
        public string Ledger = "";
        // cProcStyle。
        public string Style = "";
        public string Currency = "";
        public decimal Rate = 1m;
        public int Period;
        public int Year;
        // 外部业务号；空串表示未制单。
        public string Pz = "";
        public bool Red;
        public string CancelNo = "";
        public int Count;

        internal static PendFact Of(Dictionary<string, object> row, string ledger)
        {
            PendFact f = new PendFact();
            f.Ledger = row.ContainsKey("led") ? GlSql.Col(row, "led") : ledger;
            f.Style = GlSql.Col(row, "style");
            f.Currency = GlSql.Col(row, "cur");
            f.Rate = row.ContainsKey("rate") ? WriteoffSql.Num(GlSql.Col(row, "rate")) : 1m;
            f.Period = GlSql.Int(row, "per");
            f.Year = GlSql.Int(row, "ry");
            f.Pz = GlSql.Col(row, "pz");
            f.Red = GlSql.Int(row, "red") != 0;
            f.CancelNo = GlSql.Col(row, "cno");
            f.Count = GlSql.Int(row, "n");
            return f;
        }
    }

    // 待制单清单里「能不能制单」的判断：单据类型、批次号与处理类型、测试账套限制、计提坏账参数和票据处理记录直接用
    // arap/voucher、arap/process/voucher 自己的定义和校验；往来行上的条件（本币、红字、登记期间结账、现结等）与两个接口读单据时的
    // 闸门一致。返回 null 表示可以制单，否则是原因。依赖制单日期的检查（voucher_date、总账期间）和拼分录时的检查不在这里。
    internal sealed class PendGate
    {
        internal const string NoKind = "该单据类型暂不支持制单，请在 U8 客户端制单";
        internal const string NoStyle = "该处理类型暂不支持制单，请在 U8 客户端制单";
        internal const string NoHead = "找不到单据表头，请在 U8 客户端核对";
        internal const string Writeoff = "核销暂不支持制单，请在 U8 客户端制单";
        const int MaxBillRows = 1000;

        readonly WorkItem _item;
        readonly string _flag;
        readonly string _local;
        // (往来系统, 年度, 期间) 是否已结账。
        readonly Func<string, int, int, bool> _closed;

        internal PendGate(WorkItem item, string flag, string local, Func<string, int, int, bool> closed)
        {
            _item = item;
            _flag = flag;
            _local = local;
            _closed = closed;
        }

        // 单据类型对应的 arap/voucher type；不能制单的类型返回 null。名单和类型对应取自制单接口的定义。
        internal static string KindOf(string flag, string vtype)
        {
            foreach (string kind in flag == "AP" ? ArapVoucherReq.ApKinds : ArapVoucherReq.ArKinds)
            {
                if (Array.IndexOf(ArapVoucherDoc.Types(kind), vtype) >= 0)
                {
                    return kind;
                }
            }
            return null;
        }

        // 该类型的单据主键取页查询的哪一列（收付款单 Ap_CloseBill.iID、发票表头、应收应付单 Ap_Vouch.Auto_ID）。
        internal static string IdColumn(string kind)
        {
            if (kind == null)
            {
                return null;
            }
            if (ArapVoucherDoc.IsReceipt(kind))
            {
                return "cid";
            }
            switch (kind)
            {
                case "sale_invoice":
                    return "sid";
                case "purchase_invoice":
                    return "pid";
                case "ar_bill":
                case "ap_bill":
                    return "vid";
                default:
                    return null;
            }
        }

        // 一张单据。facts 是它的原始行、现结行、坏账收回行。
        internal string Bill(string kind, string code, int id, List<PendFact> facts)
        {
            if (kind == null)
            {
                return NoKind;
            }
            if (id <= 0)
            {
                return NoHead;
            }
            return BillRows(kind, facts) ?? BillExtra(kind, code, facts);
        }

        // 原始往来行（cProcStyle 就是单据类型）。
        string BillRows(string kind, List<PendFact> facts)
        {
            int rows = 0;
            foreach (PendFact f in facts)
            {
                if (f.Style == "XJ" || f.Style == "9H")
                {
                    continue;
                }
                rows += f.Count;
                string reason = BillRow(kind, f);
                if (reason != null)
                {
                    return reason;
                }
            }
            if (rows == 0)
            {
                return "单据没有审核登记的往来明细（未审核）";
            }
            return rows > MaxBillRows ? "单据往来明细超过 1000 行" : null;
        }

        string BillRow(string kind, PendFact f)
        {
            if (f.Period <= 0)
            {
                return "单据没有审核登记的往来明细（未审核）";
            }
            if (f.Pz.Length > 0)
            {
                return "凭证已生成，不能重复制单。";
            }
            if (f.Currency != _local || f.Rate != 1m)
            {
                return "外币单据制单暂不支持";
            }
            if (f.Red && !ArapVoucherRule.IsRefund(kind))
            {
                return "红字（负数）单据制单暂不支持";
            }
            return _closed(_flag, f.Year, f.Period) ? ArapProcVoucherLoad.Side(_flag) + "已结账（单据登记期间）" : null;
        }

        // 现结发票、坏账收回用过的收款单。
        static string BillExtra(string kind, string code, List<PendFact> facts)
        {
            bool invoice = kind == "sale_invoice" || kind == "purchase_invoice";
            foreach (PendFact f in facts)
            {
                if (invoice && f.Style == "XJ")
                {
                    return "现结发票请在 U8 客户端制单";
                }
                if (kind == "ar_receipt" && f.Style == "9H")
                {
                    return ArapVoucherDoc.BadRecoveredText(code, f.CancelNo);
                }
            }
            return null;
        }

        // 批次号和处理类型能否交给 arap/process/voucher（含只对测试账套开放的处理），不看库里的行。
        internal string Route(string style, string no)
        {
            if (!ArapProcVoucherReq.IsStyle(style))
            {
                return NoStyle;
            }
            try
            {
                ProcVoucherAsk ask = ArapProcVoucherReq.Parse(Probe(_flag, no));
                // 坏账处理共用批次号前缀，解析结果是占位的 HZ。
                bool bad = ask.Style == "HZ" && ArapProcVoucherReq.IsBadStyle(style);
                if (ask.Style != style && !bad)
                {
                    return NoStyle;
                }
                ask.Style = style;
                ArapProcVoucherReq.TestGate(_item, ask);
                return null;
            }
            catch (BridgeException ex)
            {
                return ex.Message;
            }
        }

        // 只用来过 arap/process/voucher 的请求校验；汇兑损益另要 pl_code，这里随意占位。
        static Dictionary<string, object> Probe(string flag, string no)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["flag"] = flag;
            body["cancel_nos"] = new object[] { no };
            if (ArapProcVoucherReq.StyleOf(no) == "9M")
            {
                body["pl_code"] = "0";
            }
            return body;
        }

        // 一个批次。facts 是它在两张往来明细（计提坏账是参数行）上的行，detail 是计提坏账、票据处理另查的明细；Route 已通过。
        // 检查先后同 arap/process/voucher：批次、坏账准备参数、逐行、票据处理记录。
        internal string Batch(string style, string no, List<PendFact> facts, PendDetail detail)
        {
            ProcVoucherAsk ask = new ProcVoucherAsk();
            ask.Flag = _flag;
            ask.Style = style;
            ask.CancelNos.Add(no);
            List<ProcVoucherRow> rows = new List<ProcVoucherRow>();
            foreach (PendFact f in facts)
            {
                rows.Add(RowOf(no, f));
            }
            try
            {
                ArapProcVoucherLoad.CheckBatch(ask, no, rows);
                if (style == "9F")
                {
                    ArapProcVoucherBad.CheckPara(detail.Lines);
                }
            }
            catch (BridgeException ex)
            {
                return ex.Message;
            }
            string reason = BatchRows(ask, no, facts);
            return reason != null || !ask.Notes ? reason : NoteRecords(ask, detail);
        }

        // 票据处理记录与往来明细的核对（制单接口的同一个检查）。
        static string NoteRecords(ProcVoucherAsk ask, PendDetail detail)
        {
            try
            {
                ArapProcVoucherNotes.Check(ask, detail.Lines, detail.Subs);
                return null;
            }
            catch (BridgeException ex)
            {
                return ex.Message;
            }
        }

        static ProcVoucherRow RowOf(string no, PendFact f)
        {
            ProcVoucherRow row = new ProcVoucherRow();
            row.Ledger = f.Ledger;
            row.CancelNo = no;
            row.Style = f.Style;
            row.Pz = f.Pz;
            return row;
        }

        string BatchRows(ProcVoucherAsk ask, string no, List<PendFact> facts)
        {
            int rows = 0;
            foreach (PendFact f in facts)
            {
                rows += f.Count;
                string reason = BatchRow(ask, no, f);
                if (reason != null)
                {
                    return reason;
                }
            }
            return rows > ArapProcVoucherLoad.MaxRows ? "批次往来明细超过 2000 行，请在 U8 客户端制单" : null;
        }

        string BatchRow(ProcVoucherAsk ask, string no, PendFact f)
        {
            if (f.Period <= 0)
            {
                return "批次 " + no + " 的往来明细没有登记期间";
            }
            if (!ask.ExchangeGain && f.Currency.Length > 0 && f.Currency != _local)
            {
                return "批次 " + no + " 是外币（" + f.Currency + "），外币处理制单暂不支持";
            }
            return _closed(f.Ledger, f.Year, f.Period)
                ? ArapProcVoucherLoad.Side(f.Ledger) + "已结账（批次 " + no + " 的处理登记期间）" : null;
        }
    }
}
