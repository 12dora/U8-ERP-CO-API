using System;
using System.Collections.Generic;

namespace U8Co
{
    // 销售发票参照发货单的来源核对（单张是 n = 1 的同一路径）：每张来源都是 cVouchType 05、非期初、已审核、未关闭，
    // 蓝字发货单（bReturnFlag=0）或已开票退货单（bReturnFlag=1 且 bneedbill=1；未开票退货 bneedbill=0 返回 400 return_not_billable）。
    // 多张时必须同一客户 cCusCode、同一业务类型 cBusType、同一币种 cexch_name、同一汇率 iExchRate、
    // 同一表头税率 iTaxRate（发票表头只有一套，照第一张来源抄；协议号和立账字段按各来源的协议另行定，表头取哪张见 SaleCredit.HeadIndex）。
    // 行：属于所在来源、请求内不重复、行未关闭、数量符号与来源一致（蓝字正数、红字负数），绝对值不超过可开票余量（SaleGen.InvoiceRemain）。
    // 整张发票须至少一行蓝字行，且净数量 > 0、净价税合计 > 0（SaleGen.CheckInvoiceNet）。
    internal static partial class SaleGen
    {
        const string InvDispSql = "select cDLCode, cSOCode, cVerifier, cVouchType, bReturnFlag, bneedbill, cCloser, bFirst, "
            + "cCusCode, cBusType, cexch_name, iExchRate, iTaxRate, cGatheringPlan, bCredit, "
            + "convert(varchar(10), dDate, 23) as dDateText, convert(varchar(10), dGatheringDate, 23) as dDueText "
            + "from DispatchList where DLID=?";
        // {列, 是否按数值比较, 不一致时的说明}
        static readonly string[][] InvParty = new string[][] {
            new string[] { "cCusCode", "", "客户" },
            new string[] { "cBusType", "", "业务类型" },
            new string[] { "cexch_name", "", "币种" },
            new string[] { "iExchRate", "n", "汇率" },
            new string[] { "iTaxRate", "n", "表头税率" }
        };

        static ShipLine[] PlanInvoices(object conn, WorkItem item, InvSource[] sources, InvHead want, bool multi)
        {
            List<ShipLine> plan = new List<ShipLine>();
            Dictionary<int, bool> seen = new Dictionary<int, bool>();
            Dictionary<string, object> first = null;
            for (int s = 0; s < sources.Length; s++)
            {
                string srcField = multi ? FieldPath.Join(FieldPath.Item(SaleInvSources.Field, s), "id") : "id";
                Dictionary<string, object> disp = InvDisp(conn, item, sources[s].Id, srcField);
                bool isReturn = CoRows.FlagOf(disp, "bReturnFlag");
                if (first == null)
                {
                    first = disp;
                    want.Currency = CoRows.Col(disp, "cexch_name").Trim();
                }
                else
                {
                    SameParty(first, disp, s);
                }
                if (!isReturn && want.HeadSourceId == 0)
                {
                    want.HeadSourceId = sources[s].Id;
                    want.DlCode = CoRows.Col(disp, "cDLCode");
                    want.SoCode = CoRows.Col(disp, "cSOCode");
                }
                want.Credit.Add(CreditOf(disp, sources[s].Id, isReturn));
                Dictionary<int, Dictionary<string, object>> body = IndexBy(conn, DispLineSql, sources[s].Id, "iDLsID");
                object[] lines = sources[s].Lines;
                bool allowMixed = AllowsMixedReturn(item);
                for (int i = 0; i < lines.Length; i++)
                {
                    string at = multi
                        ? FieldPath.Join(FieldPath.Item(SaleInvSources.Field, s), FieldPath.Item("lines", i))
                        : FieldPath.Item("lines", i);
                    ShipLine line = ReadInvLine(lines[i], body, seen, isReturn, allowMixed, at);
                    line.DlId = sources[s].Id;
                    line.DlCode = CoRows.Col(disp, "cDLCode");
                    plan.Add(line);
                }
            }
            ShipLine[] planned = plan.ToArray();
            CheckInvoiceNet(planned);
            return planned;
        }

        static CreditSource CreditOf(Dictionary<string, object> disp, int dlId, bool isReturn)
        {
            CreditSource src = new CreditSource();
            src.DlId = dlId;
            src.IsReturn = isReturn;
            src.DispCredit = CoRows.FlagOf(disp, "bCredit");
            src.Plan = CoRows.Col(disp, "cGatheringPlan");
            src.DispDate = CoRows.Col(disp, "dDateText");
            src.DispDue = CoRows.Col(disp, "dDueText");
            return src;
        }

        static Dictionary<string, object> InvDisp(object conn, WorkItem item, int id, string field)
        {
            Dictionary<string, object> disp = Rows.One(conn, InvDispSql, new object[] { id });
            CheckInvDisp(item, disp, field);
            return disp;
        }

        // 纯判断（--selftest 用）：开关关闭时沿用旧校验与旧文案（非 05 或退货单 400「仅支持蓝字发货单」，期初 400「不支持期初发货单」）；
        // 开关开启时允许已开票退货单（bneedbill=0 报 400 return_not_billable）。
        internal static void CheckInvDisp(WorkItem item, Dictionary<string, object> disp, string field)
        {
            if (disp == null)
            {
                throw new BridgeException(404, "not_found", "单据不存在");
            }
            bool isReturn = CoRows.FlagOf(disp, "bReturnFlag");
            if (AllowsMixedReturn(item))
            {
                CheckInvDispMixed(disp, isReturn, field);
            }
            else
            {
                CheckInvDispBlueOnly(disp, isReturn);
            }
            if (CoRows.Col(disp, "cVerifier").Length == 0)
            {
                throw new BridgeException(409, "state_mismatch", "单据未审核");
            }
            if (CoRows.Col(disp, "cCloser").Length > 0)
            {
                throw new BridgeException(409, "state_mismatch", "单据已关闭");
            }
        }

        static void CheckInvDispBlueOnly(Dictionary<string, object> disp, bool isReturn)
        {
            if (CoRows.Col(disp, "cVouchType") != "05" || isReturn)
            {
                throw new BridgeException(400, "bad_request", "仅支持蓝字发货单");
            }
            if (CoRows.FlagOf(disp, "bFirst"))
            {
                throw new BridgeException(400, "bad_request", "不支持期初发货单");
            }
        }

        static void CheckInvDispMixed(Dictionary<string, object> disp, bool isReturn, string field)
        {
            if (CoRows.Col(disp, "cVouchType") != "05")
            {
                throw BridgeException.BadField(field, "仅支持销售发货单或退货单");
            }
            if (CoRows.FlagOf(disp, "bFirst"))
            {
                throw BridgeException.BadField(field, isReturn ? "不支持期初退货单" : "不支持期初发货单");
            }
            if (isReturn && !CoRows.FlagOf(disp, "bneedbill"))
            {
                throw new BridgeException(400, ErrReturnNotBillable,
                    "退货单是未开票退货（bneedbill=0），数量已在蓝字发货行扣减（fretqtywkp），不能并入销售发票", field);
            }
        }

        // 纯比较（--selftest 用）：第 index 张来源与第一张的客户、业务类型、币种、汇率、表头税率逐项比较，不一致 400。
        internal static void SameParty(Dictionary<string, object> first, Dictionary<string, object> other, int index)
        {
            for (int i = 0; i < InvParty.Length; i++)
            {
                string a = CoRows.Col(first, InvParty[i][0]);
                string b = CoRows.Col(other, InvParty[i][0]);
                bool same = InvParty[i][1] == "n" ? Dec(a) == Dec(b) : string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);
                if (!same)
                {
                    throw BridgeException.BadField(FieldPath.Join(FieldPath.Item(SaleInvSources.Field, index), "id"),
                        "参照的发货单必须是同一" + InvParty[i][2] + "：第 1 张 " + Shown(a) + "，这一张 " + Shown(b));
                }
            }
        }

        static string Shown(string value)
        {
            string text = value == null ? "" : value.Trim();
            return text.Length == 0 ? "空" : text;
        }

        static ShipLine ReadInvLine(
            object raw, Dictionary<int, Dictionary<string, object>> body, Dictionary<int, bool> seen,
            bool isReturn, bool allowMixed, string at)
        {
            Dictionary<string, object> map = raw as Dictionary<string, object>;
            if (map == null)
            {
                throw new BridgeException(400, "bad_request", "表体行必须是对象");
            }
            CheckKeys(map, false, InvBlueLineKeys, false);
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
            decimal srcQty = Dec(CoRows.Col(src, "iQuantity"));
            decimal remain = InvoiceRemain(isReturn, srcQty, Dec(CoRows.Col(src, "iSettleQuantity")), Dec(CoRows.Col(src, "fretqtywkp")));
            decimal qty = ReadInvQty(RawKey(map, "quantity"), isReturn, allowMixed, remain, FieldPath.Join(at, "quantity"));
            ShipLine line = new ShipLine();
            line.LineId = lineId;
            line.SoLine = CoRows.AsId(CoRows.Col(src, "iSOsID"));
            line.IsReturn = isReturn;
            line.Qty = qty;
            line.Sum = LineSumOf(map, isReturn, FieldPath.Join(at, "isum"));
            line.EstSum = line.Sum != 0m ? line.Sum : ScaledSum(srcQty, Dec(CoRows.Col(src, "iSum")), qty);
            line.Fields = map;
            return line;
        }

        static decimal ReadInvQty(object value, bool isReturn, bool allowMixed, decimal remain, string field)
        {
            if (!allowMixed)
            {
                decimal blueQty = QtyOf(value);
                if (blueQty > remain)
                {
                    throw new BridgeException(409, "state_mismatch", "超过可生单数量");
                }
                return blueQty;
            }
            decimal qty = SignedQtyOf(value, isReturn, field);
            if (!WithinRemain(isReturn, RoundQty(qty), remain))
            {
                throw new BridgeException(409, "state_mismatch", "超过可生单数量");
            }
            return qty;
        }

        static decimal SignedQtyOf(object value, bool isReturn, string field)
        {
            decimal qty;
            if (!TryDec(Text(value), out qty) || qty == 0m || RoundQty(qty) == 0m)
            {
                throw BridgeException.BadField(field, "数量必须是非 0 数值");
            }
            if (!SignMatches(isReturn, qty))
            {
                string msg = isReturn ? "红字退货行的数量必须为负数" : "蓝字发货行的数量必须为正数";
                throw new BridgeException(400, ErrQtySignMismatch, msg, field);
            }
            return qty;
        }

        // 给 SalePins.ForInvoice / ForDispatch：每行的来源行（发货行 iDLsID / 订单行 iSOsID）、数量和请求字段。
        static List<InvPinLine> PinLines(ShipLine[] plan)
        {
            List<InvPinLine> lines = new List<InvPinLine>();
            for (int i = 0; i < plan.Length; i++)
            {
                InvPinLine one = new InvPinLine();
                one.SrcLine = plan[i].LineId;
                one.Qty = plan[i].Qty;
                one.Sum = plan[i].Sum;
                one.Fields = plan[i].Fields;
                lines.Add(one);
            }
            return lines;
        }

        // 请求用 sources 时响应另带 source_ids（按请求顺序）；source_id 是第一张。
        static ApiResult WithSources(WorkItem item, ApiResult result, InvSource[] sources)
        {
            if (item != null && item.GenSources != null && result != null && result.Body != null)
            {
                result.Body["source_ids"] = SaleInvSources.Ids(sources);
            }
            return result;
        }
    }
}
