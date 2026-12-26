using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 采购发票参照采购入库单、采购订单生成（01 专用 / 02 普通）与删除。来源的装载与核对见 PuInvSrc、PuInvPo。PU 模板 vt 4，sBillType 用 purbill / ppurbill（不是 01/02）；
    // 空白 DOM 取 GetVoucherDataById(h, b, "", 0, "") 的 schema 再挂 z:row，VoucherSave2 在 CoTrans 里保存，
    // U8 同时回写 rdrecords01.iSumBillQuantity、PO_Podetails.iInvQTY。属性按测试账套上的实测结果写。
    internal static partial class PuInv
    {
        static readonly string RdSql = "select h.cCode, h.cHandler, h.cSource, h.cBusType, h.cPTCode, t.cPTName, h.cVenCode, h.cDepCode,"
            + " h.cPersonCode, h.cExch_Name, c.cexch_code, convert(varchar(10), h.dDate, 23) as RdDate, h.cMemo,"
            + " convert(varchar(5), isnull(h.bredvouch,0)) as Red,"
            + " convert(varchar(40), convert(decimal(28,10), isnull(h.iExchRate,1))) as ExchRate" + GenDefines.HeadCols("h")
            + " from RdRecord01 h left join PurchaseType t on t.cPTCode=h.cPTCode"
            + " left join foreigncurrency c on c.cexch_name=h.cExch_Name where h.ID=?";
        static readonly string RdLineSql = "select r.cInvCode, convert(varchar(40), isnull(r.iQuantity,0)) as Qty,"
            + " convert(varchar(40), isnull(r.iSumBillQuantity,0)) as Billed, convert(varchar(20), r.iPOsID) as PoLine,"
            + " convert(varchar(5), isnull(r.bTaxCost,0)) as bTaxCost, convert(varchar(40), r.iOriTaxCost) as iTaxPrice,"
            + " convert(varchar(40), r.iOriCost) as iUnitPrice, convert(varchar(40), isnull(r.iTaxRate,0)) as iPerTaxRate,"
            + " convert(varchar(40), r.iUnitCost) as UnitCost, convert(varchar(40), isnull(r.iInvExchRate,0)) as InvRate,"
            + " p.cPOID, convert(varchar(5), isnull(i.iGroupType,0)) as GroupType, i.cGroupCode, i.cComUnitCode,"
            + " convert(varchar(5), isnull(i.bService,0)) as Service, convert(varchar(5), isnull(i.bInvBatch,0)) as InvBatch,"
            + " convert(varchar(5), isnull(i.bInvType,0)) as InvType, r.cbMemo, r.cBatch, r.cAssUnit as Unit" + GenDefines.LineCols("r")
            + " from rdrecords01 r left join PO_Podetails d on d.ID=r.iPOsID left join PO_Pomain p on p.POID=d.POID"
            + " left join Inventory i on i.cInvCode=r.cInvCode where r.AutoID=? and r.ID=?";
        const string SettledSql = "select top 1 convert(varchar(20), s.iRdsID) from PurSettleVouchs s where s.iRdsID=?";
        const string CodeSql = "select top 1 convert(varchar(20), PBVID) from PurBillVouch where cPBVCode=? and cPBVBillType=?";

        public static ApiResult Generate(WorkContext ctx, VoucherKind kind, int sourceId,
            Dictionary<string, object> head, object[] lines)
        {
            GenSource[] sources = GenSources.Of(ctx.Item, sourceId, lines);
            bool multi = ctx.Item != null && ctx.Item.GenSources != null;
            bool fromPo = ctx.Item != null && ctx.Item.Source != null && ctx.Item.Source.Name == PuInvReq.PoSource;
            PuInvReq.CheckGenerate(head, sources, multi, fromPo);
            InvJob job = NewJob(ctx, kind, head);
            job.Source = Kinds.Find(fromPo ? PuInvReq.PoSource : "purchase_in");
            LoadSources(job, sources, multi);
            RequireNew(job);
            return GenSources.WithIds(ctx.Item, Save(job));
        }

        static InvJob NewJob(WorkContext ctx, VoucherKind kind, Dictionary<string, object> head)
        {
            InvJob job = new InvJob();
            job.Ctx = ctx;
            job.Kind = kind;
            job.Head = head;
            job.Code = PuInvReq.Text(head, "cpbvcode");
            job.BillType = PuInvReq.BillType(head);
            job.Date = PuInvReq.Text(head, "dpbvdate");
            if (job.Date.Length == 0)
            {
                job.Date = ctx.Item.Date == null ? "" : ctx.Item.Date.Trim();
            }
            return job;
        }

        static void RequireNew(InvJob job)
        {
            if (Rows.Scalar(job.Ctx.Conn, CodeSql, new object[] { job.Code, job.BillType }) != null)
            {
                throw new BridgeException(409, "state_mismatch", "发票号已存在");
            }
            RequireOpen(job.Ctx, job.Date);
        }

        // 可参照的入库单来源：库存（无来源）、采购订单、来料检验单、来料不良品处理单、采购到货单。蓝字、红字相同。
        static readonly string[] RdSources = new string[] { "库存", "采购订单", "来料检验单", "来料不良品处理单", "采购到货单" };

        // 来源入库单（蓝字或红字）：已审核、普通采购、来源在 RdSources 里。
        static Dictionary<string, object> LoadRd(object conn, int rdId)
        {
            Dictionary<string, object> rd = Rows.One(conn, RdSql, new object[] { rdId });
            if (rd == null)
            {
                throw new BridgeException(404, "not_found", "单据不存在");
            }
            if (CoRows.Col(rd, "cHandler").Length == 0)
            {
                throw new BridgeException(409, "state_mismatch", "单据未审核");
            }
            if (Array.IndexOf(RdSources, CoRows.Col(rd, "cSource")) < 0)
            {
                throw new BridgeException(409, "state_mismatch",
                    "只能参照来源为库存、采购订单、来料检验单、来料不良品处理单或采购到货单的入库单");
            }
            if (CoRows.Col(rd, "cBusType") != "普通采购")
            {
                throw new BridgeException(409, "state_mismatch", "只支持普通采购的入库单");
            }
            return rd;
        }

        // 入库行：本次数量与入库数量同号、有单价，未结算；可开票数量由调用方核对（生单 LoadLine，修改 BilledCheck）。
        static void RequireLine(object conn, InvLine line, Dictionary<string, object> priced, string billType, bool hasOverride)
        {
            if (line.RdQty == 0m || (line.RdQty < 0m) != (line.Qty < 0m))
            {
                throw new BridgeException(409, "state_mismatch", "入库单行的数量方向与发票不符");
            }
            RequireLinePrice(line.Src, priced, billType, hasOverride);
            if (Rows.Scalar(conn, SettledSql, new object[] { line.RdsId }) != null)
            {
                throw new BridgeException(409, "state_mismatch", "入库单行已结算");
            }
        }

        static void RequireLinePrice(Dictionary<string, object> src, Dictionary<string, object> priced,
            string billType, bool hasOverride)
        {
            if (!PuPriceOverride.HasEffectivePrice(priced, billType)
                || (!hasOverride && CoRows.Col(src, "UnitCost").Length == 0))
            {
                throw new BridgeException(409, "state_mismatch", "入库单行没有单价");
            }
        }

        // 红字入库行（数量为负，PuInvRed）：本次数量也是负数，不能比 入库 − 已开票 更小。
        static void RequireLeft(InvLine line)
        {
            decimal left = line.RdQty - line.Billed;
            bool over = line.RdQty < 0m ? StockUnits.QtyOver(left, line.Qty) : StockUnits.QtyOver(line.Qty, left);
            if (over)
            {
                throw new BridgeException(409, "state_mismatch", "超过可生单数量");
            }
        }

        // 普通发票（02）按 U8 客户端录入的做法：税率 0、不含税价 = 含税价（有单价覆盖时按覆盖的那个单价，否则优先入库行含税单价），金额 = 价税合计。
        static Dictionary<string, object> PriceSrc(Dictionary<string, object> src, string billType)
        {
            if (billType != "02")
            {
                return src;
            }
            string mode = CoRows.Col(src, "_priceMode");
            string price = mode == "net" ? CoRows.Col(src, "iUnitPrice") : CoRows.Col(src, "iTaxPrice");
            if (price.Length == 0)
            {
                price = CoRows.Col(src, "iUnitPrice");
            }
            Dictionary<string, object> plain = new Dictionary<string, object>();
            plain["bTaxCost"] = "0";
            plain["iPerTaxRate"] = "0";
            plain["iTaxPrice"] = price;
            plain["iUnitPrice"] = price;
            return plain;
        }

        // GL_mend 上该年度、期间的采购结账标志；没有该期间的行按未结账，交给 U8。采购结算（PuSettleGate）共用。
        internal static bool PeriodClosed(object conn, int[] period)
        {
            return PeriodFlag.Read(conn, PeriodFlag.Purchase, period[0], period[1], false) == PeriodState.Closed;
        }

        // 账套没有启用采购管理时 U8 组件只回「类型不匹配」，调用前拒绝。
        internal static void RequireStarted(string startDate)
        {
            if (string.IsNullOrEmpty(startDate))
            {
                throw new BridgeException(409, "state_mismatch", "账套未启用采购管理（没有采购启用日期），不能处理采购发票");
            }
        }

        // 账套未启用采购管理，或发票日期所在的年、月采购已结账 409。
        internal static void RequireOpen(WorkContext ctx, string date)
        {
            DateTime day;
            if (!DateTime.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day))
            {
                throw new BridgeException(400, "bad_request", "发票日期必须是 yyyy-MM-dd");
            }
            RequireStarted(ReportsOpening.StartDate(ctx, "pu"));
            if (PeriodClosed(ctx.Conn, new int[] { day.Year, day.Month }))
            {
                throw new BridgeException(409, "state_mismatch", "发票日期所在期间采购已结账");
            }
        }

        static decimal Rate(string text)
        {
            decimal rate = Num(text);
            return rate <= 0m ? 1m : rate;
        }

        internal static decimal Num(string text)
        {
            decimal value;
            if (!StockUnits.Dec(text, out value))
            {
                return 0m;
            }
            return value;
        }

        // rows 里第一个来源是 head 的下标，没有时 0。
        internal static int HeadRow(object head, List<object> rows)
        {
            return Math.Max(0, rows.FindIndex(delegate(object one) { return object.ReferenceEquals(one, head); }));
        }

        sealed class InvJob
        {
            public WorkContext Ctx;
            public VoucherKind Kind;
            // 来源单据类型；新增（无来源）时为 null。
            public VoucherKind Source;
            // 第一张来源单据的主键（响应 source_id）；Rd 是表头取值的来源行（第一张蓝字，没有蓝字取第一张），列名见 RdSql。
            public int RdId;
            public Dictionary<string, object> Head;
            public string Code;
            public string BillType;
            public string Date;
            public decimal ExchRate;
            public bool Red;
            public Dictionary<string, object> Rd;
            public List<InvLine> Lines = new List<InvLine>();
            // 表头缺省税率取表头来源（Rd）的第一个参照行，没有时取第一行。
            public InvLine HeadLine()
            {
                return Lines[HeadRow(Rd, Lines.ConvertAll<object>(delegate(InvLine line) { return line.Rd; }))];
            }

            public Dictionary<int, decimal> PoInvBefore;
            public Dictionary<int, decimal> PoInvDelta;
        }

        sealed class InvLine
        {
            // 入库行 AutoID；参照采购订单和新增的行是 0。
            public int RdsId;
            // 本行来源单据的表头行和请求行。
            public Dictionary<string, object> Rd;
            public Dictionary<string, object> Raw;
            public decimal Qty;
            public decimal RdQty;
            public decimal Billed;
            public Dictionary<string, object> Src;
            public Dictionary<string, string> Amt;
        }
    }
}
