using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 一页里的一行：类别序号、两个键、单据类型对应的制单 type 和主键（只单据行有），以及不能制单的原因。
    internal sealed class PendEntry
    {
        public Dictionary<string, object> Row;
        public int Rank;
        public string Key1 = "";
        public string Key2 = "";
        public string Kind;
        public int Id;
        public string Reason;

        public bool IsBill
        {
            get { return Rank == 1; }
        }

        // 单据：单号；批次：批次号。
        public string Code
        {
            get { return IsBill ? Key2 : Key1; }
        }

        // 单据：单据类型；批次：处理类型。
        public string Style
        {
            get { return IsBill ? Key1 : Key2; }
        }

        internal static PendEntry Of(string flag, Dictionary<string, object> row)
        {
            PendEntry e = new PendEntry();
            e.Row = row;
            e.Rank = GlSql.Int(row, "cls");
            e.Key1 = GlSql.Col(row, "k1");
            e.Key2 = GlSql.Col(row, "k2");
            if (e.IsBill)
            {
                e.Kind = PendGate.KindOf(flag, e.Key1);
                string column = PendGate.IdColumn(e.Kind);
                e.Id = column == null ? 0 : GlSql.Int(row, column);
            }
            return e;
        }
    }

    // 待制单清单 arap_pending_vouchers（只读，U8「生成凭证」的工作清单）：已审核登记、还没生成凭证的应收 / 应付单据、
    // 往来处理批次和核销批次。每行直接给出制单接口要的入参（单据 {kind, id}，批次 cancel_no），不能制单的标
    // voucherable=false、route 空并给原因。判断只读不加锁，是查询时刻的快照；真正制单时接口在事务里带锁重查。
    internal static class ReportsArapPend
    {
        internal const string BillRoute = "arap/voucher";
        internal const string BatchRoute = "arap/process/voucher";

        public static ApiResult Run(WorkContext ctx, ReportArgs a)
        {
            PendListArgs q = ReportsArapPendReq.Parse(ctx.Item.Body);
            ReportsArapPendReq.Range(q, GlState.LoginDate(ctx));
            List<Dictionary<string, object>> page = ArapPendSql.Page(ctx, q);
            List<PendEntry> entries = new List<PendEntry>();
            for (int i = 0; i < page.Count && i < q.Limit; i++)
            {
                entries.Add(PendEntry.Of(q.Flag, page[i]));
            }
            Judge(ctx, q.Flag, entries);
            List<object> items = new List<object>();
            foreach (PendEntry e in entries)
            {
                items.Add(Item(q.Flag, e));
            }
            Dictionary<string, object> body = Reports.Body();
            body["flag"] = q.Flag;
            body["date_from"] = q.DateFrom;
            body["date_to"] = q.DateTo;
            body["items"] = items;
            body["counts"] = Counts(q, ArapPendSql.Counts(ctx, q));
            body["next"] = page.Count > q.Limit ? Next(entries[entries.Count - 1]) : null;
            return ApiResult.Ok(body);
        }

        internal static string Next(PendEntry last)
        {
            return Reports.Cursor(GlSql.Col(last.Row, "rd"), last.Rank.ToString(CultureInfo.InvariantCulture), last.Key1,
                last.Key2);
        }

        // 逐行定原因：先按类型、批次号判断，剩下可能制单的整页批量查往来行事实（计提坏账、票据处理另查明细）再判断。
        static void Judge(WorkContext ctx, string flag, List<PendEntry> entries)
        {
            if (entries.Count == 0)
            {
                return;
            }
            PendGate gate = new PendGate(ctx.Item, flag, WriteoffSql.LocalCurrency(ctx.Conn), ClosedCache(ctx.Conn));
            JudgeBills(ctx.Conn, flag, gate, entries);
            JudgeBatches(ctx.Conn, flag, gate, entries);
        }

        static void JudgeBills(object conn, string flag, PendGate gate, List<PendEntry> entries)
        {
            List<string[]> keys = new List<string[]>();
            foreach (PendEntry e in entries)
            {
                if (e.IsBill && e.Kind != null && e.Id > 0)
                {
                    keys.Add(new string[] { e.Key1, e.Key2 });
                }
            }
            Dictionary<string, List<PendFact>> facts = keys.Count == 0 ? new Dictionary<string, List<PendFact>>()
                : Group(ArapPendSql.Bills(conn, flag, keys), flag, true);
            foreach (PendEntry e in entries)
            {
                if (e.IsBill)
                {
                    e.Reason = gate.Bill(e.Kind, e.Key2, e.Id, Of(facts, BillKey(e.Key1, e.Key2)));
                }
            }
        }

        static void JudgeBatches(object conn, string flag, PendGate gate, List<PendEntry> entries)
        {
            List<PendEntry> open = new List<PendEntry>();
            List<string> nos = new List<string>();
            bool? hxNeedZd = null;
            foreach (PendEntry e in entries)
            {
                if (e.IsBill)
                {
                    continue;
                }
                if (e.Rank == 3)
                {
                    if (!hxNeedZd.HasValue)
                    {
                        hxNeedZd = AccOption.Bool(conn, flag, "bHXNeedZd", false);
                    }
                    e.Reason = hxNeedZd.Value ? gate.Route(e.Style, e.Code) : ArapZdRoute.WriteoffDisabled;
                }
                else
                {
                    e.Reason = gate.Route(e.Style, e.Code);
                }
                if (e.Reason == null)
                {
                    open.Add(e);
                    nos.Add(e.Code);
                }
            }
            if (open.Count == 0)
            {
                return;
            }
            Dictionary<string, List<PendFact>> facts = Group(ArapPendSql.Batches(conn, nos), "", false);
            Dictionary<string, PendDetail> details = PendDetail.Load(conn, open);
            foreach (PendEntry e in open)
            {
                e.Reason = gate.Batch(e.Style, e.Code, Of(facts, e.Code), PendDetail.Of(details, e.Code));
            }
        }

        // 事实行按单据（类型、单号）或批次号归组。
        static Dictionary<string, List<PendFact>> Group(List<Dictionary<string, object>> rows, string ledger, bool bill)
        {
            Dictionary<string, List<PendFact>> map = new Dictionary<string, List<PendFact>>(StringComparer.OrdinalIgnoreCase);
            foreach (Dictionary<string, object> row in rows)
            {
                string key = bill ? BillKey(GlSql.Col(row, "k1"), GlSql.Col(row, "k2")) : GlSql.Col(row, "k1");
                List<PendFact> list;
                if (!map.TryGetValue(key, out list))
                {
                    list = new List<PendFact>();
                    map.Add(key, list);
                }
                list.Add(PendFact.Of(row, ledger));
            }
            return map;
        }

        static string BillKey(string type, string code)
        {
            return type + "\u0001" + code;
        }

        static List<PendFact> Of(Dictionary<string, List<PendFact>> map, string key)
        {
            List<PendFact> list;
            return map.TryGetValue(key, out list) ? list : new List<PendFact>();
        }

        // 应收 / 应付结账标志，按（系统、年度、期间）缓存。
        static Func<string, int, int, bool> ClosedCache(object conn)
        {
            Dictionary<string, bool> seen = new Dictionary<string, bool>(StringComparer.Ordinal);
            return delegate(string ledger, int year, int period)
            {
                string key = ledger + "|" + year.ToString(CultureInfo.InvariantCulture) + "|"
                    + period.ToString(CultureInfo.InvariantCulture);
                bool closed;
                if (!seen.TryGetValue(key, out closed))
                {
                    closed = WriteoffSql.Closed(conn, ledger, year, period);
                    seen.Add(key, closed);
                }
                return closed;
            };
        }

        internal static Dictionary<string, object> Item(string flag, PendEntry e)
        {
            bool ok = e.Reason == null;
            Dictionary<string, object> item = new Dictionary<string, object>();
            item["class"] = ReportsArapPendReq.Classes[e.Rank - 1];
            item["vouch_type"] = e.IsBill ? e.Style : null;
            item["proc_style"] = e.IsBill ? null : e.Style;
            item["kind"] = e.Kind;
            item["id"] = e.Id > 0 ? (object)e.Id : null;
            item["cancel_no"] = e.IsBill ? null : e.Code;
            item["code"] = e.Code;
            item["partner"] = Partner(e.Row);
            item["reg_date"] = Reports.Text(e.Row, "rd");
            item["period"] = GlSql.Int(e.Row, "per");
            item["amount"] = e.IsBill ? BillAmount(flag, e.Kind, e.Row) : BatchAmount(flag, e.Style, e.Row);
            item["voucherable"] = ok;
            item["route"] = ok ? (e.IsBill ? BillRoute : BatchRoute) : null;
            item["reason"] = e.Reason;
            return item;
        }

        // 整张（整批）只有一个往来单位时给出，多个或没有为空。
        static string Partner(Dictionary<string, object> row)
        {
            string low = GlSql.Col(row, "p_min");
            return low.Length > 0 && low == GlSql.Col(row, "p_max") ? low : null;
        }

        // 单据本币金额：往来行（iFlag 0）按单据自身方向取正（红字单据为负），收付款单、退款单按单据金额记正数。
        internal static decimal BillAmount(string flag, string kind, Dictionary<string, object> row)
        {
            decimal value = GlSql.Money(row, "dm0") - GlSql.Money(row, "cm0");
            if (flag == "AP")
            {
                value = -value;
            }
            // 收付款单记在往来的另一方；退款单的审核登记行是负数。
            if (ArapVoucherDoc.IsReceipt(kind))
            {
                value = -value;
            }
            return ArapVoucherRule.IsRefund(kind) ? -value : value;
        }

        // 批次本币金额：计提坏账是本次计提额；汇兑损益是往来余额调整额（应收借减贷、应付贷减借）；
        // 其余取借方、贷方两列正数合计中较大的一个（对冲类两列各自轧平，取一方发生额），全是负数时取负数合计。
        internal static decimal BatchAmount(string flag, string style, Dictionary<string, object> row)
        {
            decimal dp = GlSql.Money(row, "dp");
            decimal dn = GlSql.Money(row, "dn");
            decimal cp = GlSql.Money(row, "cp");
            decimal cn = GlSql.Money(row, "cn");
            if (style == "9F")
            {
                return dp + dn;
            }
            if (style == "9M")
            {
                decimal net = (dp + dn) - (cp + cn);
                return flag == "AP" ? -net : net;
            }
            decimal positive = Math.Max(dp, cp);
            return positive > 0 ? positive : Math.Min(dn, cn);
        }

        // 请求的各类别个数（没有的记 0）。
        internal static Dictionary<string, object> Counts(PendListArgs q, List<Dictionary<string, object>> rows)
        {
            Dictionary<string, object> counts = new Dictionary<string, object>();
            foreach (string cls in ReportsArapPendReq.Classes)
            {
                if (ArapPendSql.Wants(q, cls))
                {
                    counts[cls] = 0;
                }
            }
            foreach (Dictionary<string, object> row in rows)
            {
                int rank = GlSql.Int(row, "cls");
                if (rank >= 1 && rank <= ReportsArapPendReq.Classes.Length)
                {
                    counts[ReportsArapPendReq.Classes[rank - 1]] = GlSql.Int(row, "n");
                }
            }
            return counts;
        }
    }
}
