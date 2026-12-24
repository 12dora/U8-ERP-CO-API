using System;
using System.Collections.Generic;

namespace U8Co
{
    // 红字销售发票 ← 退货单：vouchers/generate type=sale_invoice、source_type=sale_return。
    // 单张给 id（退货单 DLID）+ 可选 lines；多张同客户退货单合开给 sources = [{id, lines}, ...]（SaleInvSources）。
    // 退货单必须 cVouchType 05、bReturnFlag=1、非期初、已审核、未关闭，且 bneedbill=1（已开票退货）：红字发票
    // 来自 bneedbill=1 的退货单；bneedbill=0 的未开票退货冲的是原行未开票数量（fretqtywkp），不开红字发票。
    // lines 可省（单张时全部有剩余的退货行按剩余数量生成）；quantity 传正数，DOM 写负数。剩余经唯一属主 InvoiceRemain 计算。
    // 表头另收 chdefine1–99，表体另收 cbdefine1–99（SalePins，与蓝字发票一致），不收 isum。
    // 发票类型：表头 cvouchtype 26 / 27；省略时取第一张退货单原蓝字发货行（iCorID）上蓝字发票的类型，找不到时 26。
    // 销售 CO 用 VT 1（红字专票）/ 3（红字普票），卡片同蓝字 07 / 13。
    // 单张先试 GetNegaVouchData，多张或不合用按参照视图拼（SaleGenRedDom.cs）；保存与回写核对在 SaleGenRedSave.cs。
    internal static partial class SaleGen
    {
        const string RInvLineSql = "select iDLsID, iSOsID, cSCloser, convert(varchar(40), abs(isnull(iQuantity,0))) as q, "
            + "convert(varchar(40), abs(isnull(iSettleQuantity,0))) as s from DispatchLists where DLID=? order by iRowNo, iDLsID";
        // 原蓝字发货行（退货行 iCorID）上最近一张蓝字发票的类型。
        const string RInvBlueSql = "select top 1 h.cVouchType from SaleBillVouchs b inner join SaleBillVouch h on h.SBVID=b.SBVID "
            + "where isnull(h.bReturnFlag,0)=0 and b.iDLsID in (select x.iCorID from DispatchLists x "
            + "where x.DLID=? and isnull(x.iCorID,0)<>0) order by h.SBVID desc";

        // Dispatch.GenerateSa 用：来源类型是退货单时走红字发票。
        internal static bool FromReturn(WorkItem item)
        {
            return item != null && item.Source != null && item.Source.Name == SaleReturn.KindName;
        }

        public static ApiResult RedInvoice(WorkContext ctx, VoucherKind kind, int sourceId, Dictionary<string, object> head,
            object[] lines)
        {
            if (kind == null || kind.Name != "sale_invoice")
            {
                throw new BridgeException(400, "bad_request", "该单据类型不支持生单");
            }
            if (head == null)
            {
                head = new Dictionary<string, object>();
            }
            InvSource[] sources = SaleInvSources.Of(ctx.Item, sourceId, lines);
            bool multi = ctx.Item != null && ctx.Item.GenSources != null;
            if (multi && !AllowsMixedReturn(ctx.Item))
            {
                throw BridgeException.BadField(SaleInvSources.Field, "sources 只用于参照发货单生成销售发票");
            }
            int total = SaleInvSources.LineCount(sources);
            if ((multi && total < 1) || total > LineCap.MaxLines)
            {
                throw new BridgeException(400, "bad_request", LineCap.Between(1));
            }
            CheckKeys(head, true, InvExtraHeadKeys, false);
            SaleCredit.CheckHeadDate(TextOf(head, "ddate"));
            RedJob job = new RedJob();
            job.Ctx = ctx;
            job.Kind = kind;
            job.Sources = sources;
            job.Multi = multi;
            job.SourceId = sources[0].Id;
            job.Head = head;
            job.Want = RedWant(ctx.Conn, head, job.SourceId);
            job.Lines = PlanRedSources(ctx.Conn, sources, job.Want, multi);
            return BuildRed(job);
        }

        // 表头 cvouchtype 26 / 27 → VT 1 / 3；省略时按原蓝字发票类型，缺省 26。
        static InvHead RedWant(object conn, Dictionary<string, object> head, int sourceId)
        {
            string text = TextOf(head, "cvouchtype");
            if (text.Length == 0)
            {
                string blue = Rows.Scalar(conn, RInvBlueSql, new object[] { sourceId });
                text = blue == null || blue.Trim().Length == 0 ? "26" : blue.Trim();
            }
            InvHead want = new InvHead();
            want.DlCode = "";
            want.SoCode = "";
            if (SameQty(text, 26m))
            {
                want.Vt = 1;
                want.Card = "07";
                want.Vouch = "26";
                return want;
            }
            if (SameQty(text, 27m))
            {
                want.Vt = 3;
                want.Card = "13";
                want.Vouch = "27";
                return want;
            }
            throw new BridgeException(400, "bad_request", "该发票类型不支持");
        }

        static List<RedLine> PlanRedSources(object conn, InvSource[] sources, InvHead want, bool multi)
        {
            List<RedLine> plan = new List<RedLine>();
            Dictionary<int, bool> seen = new Dictionary<int, bool>();
            Dictionary<string, object> first = null;
            for (int s = 0; s < sources.Length; s++)
            {
                string srcField = multi ? FieldPath.Join(FieldPath.Item(SaleInvSources.Field, s), "id") : "id";
                Dictionary<string, object> disp = RedDisp(conn, sources[s].Id, srcField);
                if (first == null)
                {
                    first = disp;
                    want.DlCode = CoRows.Col(disp, "cDLCode");
                    want.SoCode = CoRows.Col(disp, "cSOCode");
                }
                else
                {
                    SameParty(first, disp, s);
                }
                want.Credit.Add(CreditOf(disp, sources[s].Id, true));
                string dlCode = CoRows.Col(disp, "cDLCode");
                List<RedLine> one = PlanRedOne(conn, sources[s], dlCode, seen, multi);
                for (int i = 0; i < one.Count; i++)
                {
                    plan.Add(one[i]);
                }
            }
            return plan;
        }

        static Dictionary<string, object> RedDisp(object conn, int sourceId, string field)
        {
            Dictionary<string, object> src = Rows.One(conn, InvDispSql, new object[] { sourceId });
            if (src == null)
            {
                throw new BridgeException(404, "not_found", "单据不存在");
            }
            if (!CoRows.FlagOf(src, "bReturnFlag") || CoRows.Col(src, "cVouchType") != "05")
            {
                throw new BridgeException(400, "bad_request", "该单据不是退货单（红字发货单）");
            }
            if (CoRows.FlagOf(src, "bFirst"))
            {
                throw new BridgeException(400, "bad_request", "不支持期初退货单");
            }
            if (CoRows.Col(src, "cVerifier").Length == 0)
            {
                throw new BridgeException(409, "state_mismatch", "单据未审核");
            }
            if (CoRows.Col(src, "cCloser").Length > 0)
            {
                throw new BridgeException(409, "state_mismatch", "单据已关闭");
            }
            if (!CoRows.FlagOf(src, "bneedbill"))
            {
                throw new BridgeException(400, ErrReturnNotBillable,
                    "退货单是未开票退货（bneedbill=0），不开红字发票", field);
            }
            return src;
        }

        static List<RedLine> PlanRedOne(
            object conn, InvSource source, string dlCode, Dictionary<int, bool> seen, bool multi)
        {
            List<Dictionary<string, object>> rows = LineCap.QueryLines(conn, RInvLineSql, new object[] { source.Id });
            Dictionary<int, Dictionary<string, object>> body = new Dictionary<int, Dictionary<string, object>>();
            for (int i = 0; i < rows.Count; i++)
            {
                int lineId = CoRows.AsId(CoRows.Col(rows[i], "iDLsID"));
                if (lineId > 0 && !body.ContainsKey(lineId))
                {
                    body[lineId] = rows[i];
                }
            }
            if (!multi && source.Lines.Length == 0)
            {
                return RedWhole(rows, source.Id, dlCode);
            }
            List<RedLine> plan = new List<RedLine>();
            for (int i = 0; i < source.Lines.Length; i++)
            {
                plan.Add(ReadRedLine(source.Lines[i], body, seen, source.Id, dlCode));
            }
            return plan;
        }

        // 不带 lines：全部未关闭、有剩余的退货行，按剩余数量。
        static List<RedLine> RedWhole(List<Dictionary<string, object>> rows, int dlId, string dlCode)
        {
            List<RedLine> plan = new List<RedLine>();
            for (int i = 0; i < rows.Count; i++)
            {
                decimal left = RedLeft(rows[i]);
                if (left <= 0m || CoRows.Col(rows[i], "cSCloser").Length > 0)
                {
                    continue;
                }
                plan.Add(NewRedLine(rows[i], left, new Dictionary<string, object>(), dlId, dlCode));
            }
            if (plan.Count == 0)
            {
                throw new BridgeException(409, "state_mismatch", "退货单没有可开票数量");
            }
            if (plan.Count > LineCap.MaxLines)
            {
                throw new BridgeException(400, "bad_request", LineCap.Between(1));
            }
            return plan;
        }

        static RedLine ReadRedLine(
            object raw, Dictionary<int, Dictionary<string, object>> body, Dictionary<int, bool> seen, int dlId, string dlCode)
        {
            Dictionary<string, object> map = raw as Dictionary<string, object>;
            if (map == null)
            {
                throw new BridgeException(400, "bad_request", "表体行必须是对象");
            }
            CheckKeys(map, false, InvRedLineKeys, false);
            int lineId = CoRows.AsId(RawKey(map, "source_line_id"));
            Dictionary<string, object> src;
            if (lineId <= 0 || !body.TryGetValue(lineId, out src))
            {
                throw new BridgeException(400, "bad_request", "明细行不存在");
            }
            if (seen.ContainsKey(lineId))
            {
                throw new BridgeException(400, "bad_request", "明细行重复");
            }
            seen[lineId] = true;
            if (CoRows.Col(src, "cSCloser").Length > 0)
            {
                throw new BridgeException(409, "state_mismatch", "单据已关闭");
            }
            decimal qty = QtyOf(RawKey(map, "quantity"));
            if (qty > RedLeft(src))
            {
                throw new BridgeException(409, "state_mismatch", "超过可生单数量");
            }
            return NewRedLine(src, qty, map, dlId, dlCode);
        }

        static RedLine NewRedLine(
            Dictionary<string, object> src, decimal qty, Dictionary<string, object> fields, int dlId, string dlCode)
        {
            RedLine line = new RedLine();
            line.LineId = CoRows.AsId(CoRows.Col(src, "iDLsID"));
            line.SoLine = CoRows.AsId(CoRows.Col(src, "iSOsID"));
            line.DlId = dlId;
            line.DlCode = dlCode ?? "";
            line.Qty = qty;
            line.Fields = fields;
            return line;
        }

        static decimal RedLeft(Dictionary<string, object> row)
        {
            decimal srcQty = -PuInv.Num(CoRows.Col(row, "q"));
            decimal settled = -PuInv.Num(CoRows.Col(row, "s"));
            return Math.Abs(InvoiceRemain(true, srcQty, settled, 0m));
        }

        // 给 SalePins.ForInvoice：红字发票保存后的 iQuantity 为负数，这里记 −line.Qty 以匹配 SaleBillVouchs。
        static List<InvPinLine> RedPinLines(List<RedLine> lines)
        {
            List<InvPinLine> pins = new List<InvPinLine>();
            for (int i = 0; i < lines.Count; i++)
            {
                InvPinLine one = new InvPinLine();
                one.SrcLine = lines[i].LineId;
                one.Qty = -lines[i].Qty;
                one.Sum = 0m;
                one.Fields = lines[i].Fields;
                pins.Add(one);
            }
            return pins;
        }

        // 单来源红字发票且未带扩展自定义项（chdefineN / cbdefineN）时保持旧行为：不建 SalePins、不跑 SalePins.Settle。
        // 带了扩展自定义项或走多来源（sources）时启用 SalePins 补写与逐行核对。
        static bool NeedsRedPins(Dictionary<string, object> head, List<RedLine> lines, bool multi)
        {
            Dictionary<string, object>[] fields = new Dictionary<string, object>[lines == null ? 0 : lines.Count];
            for (int i = 0; i < fields.Length; i++)
            {
                fields[i] = lines[i].Fields;
            }
            return NeedsRedPins(head, fields, multi);
        }

        // 纯判断（--selftest 用）：单来源且无 chdefineN / cbdefineN 返回 false。
        internal static bool NeedsRedPins(
            Dictionary<string, object> head, Dictionary<string, object>[] lineFields, bool multi)
        {
            if (multi || HasInvoiceExtra(head, true))
            {
                return true;
            }
            for (int i = 0; lineFields != null && i < lineFields.Length; i++)
            {
                if (HasInvoiceExtra(lineFields[i], false))
                {
                    return true;
                }
            }
            return false;
        }

        static bool HasInvoiceExtra(Dictionary<string, object> map, bool head)
        {
            if (map == null)
            {
                return false;
            }
            foreach (string key in map.Keys)
            {
                string low = key == null ? "" : key.ToLowerInvariant();
                if (SalePins.Find(SalePins.Invoice, head, low) != null)
                {
                    return true;
                }
            }
            return false;
        }

        // 红冲蓝字发票（source_type=sale_invoice）：表头不收 chdefineN，表体不收 cbdefineN、isum，lines 可为 0 行。
        internal static Dictionary<string, object> MetaRedInvoice()
        {
            Dictionary<string, object> spec = MetaWritable.Spec(
                delegate(string low) { return RedInvoiceHead(low); },
                delegate(string low) { return RedInvoiceLine(low); }, 0, LineCap.MaxLines, MetaWritable.Control());
            spec["required"] = MetaWritable.Required(new string[0], MetaWritable.Control());
            return spec;
        }

        // 参照退货单生成的红字销售发票表头 / 表体白名单（收 chdefineN / cbdefineN，不收 isum）。
        internal static bool RedReturnInvoiceHead(string key)
        {
            return Allowed(key, true, InvExtraHeadKeys, false);
        }

        internal static bool RedReturnInvoiceLine(string key)
        {
            return Allowed(key, false, InvRedLineKeys, false);
        }

        // 参照退货单的红字发票（source_type=sale_return）：表头另收 chdefine1–99，表体另收 cbdefine1–99，lines 可为 0 行。
        internal static Dictionary<string, object> MetaRedReturnInvoice()
        {
            Dictionary<string, object> spec = MetaWritable.Spec(
                delegate(string low) { return RedReturnInvoiceHead(low); },
                delegate(string low) { return RedReturnInvoiceLine(low); }, 0, LineCap.MaxLines, MetaWritable.Control());
            spec["required"] = MetaWritable.Required(new string[0], MetaWritable.Control());
            return spec;
        }

        sealed class RedJob
        {
            internal WorkContext Ctx;
            internal VoucherKind Kind;
            internal InvSource[] Sources;
            internal bool Multi;
            internal int SourceId;
            internal Dictionary<string, object> Head;
            internal InvHead Want;
            internal SalePins Pins;
            internal List<OutLink> Outs = new List<OutLink>();
            internal List<RedLine> Lines;
            // 新发票号（取号后填）。
            internal string Code;
        }

        sealed class RedLine
        {
            internal int LineId;
            internal int SoLine;
            internal int DlId;
            internal string DlCode;
            internal decimal Qty;
            internal Dictionary<string, object> Fields;
        }
    }
}
