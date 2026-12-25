using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 到货单参照采购订单生成（已在测试账套核对），可多张（GenSources）：表头照第一张抄，各行的订单号、时间戳、缺省税率取自己的订单。
    // VoucherCO_PU.Init(2, …, "0", …)：sBillType 必须是 "0"，
    // 空串时 U8 跳过订单回写（PU_CheckPOByArr 的临时表是空的）。空白 DOM 同采购发票取 GetVoucherDataById(…, 0, …)，
    // GetVoucherNO(ah, "26") 取号，VoucherSave2 在 CoTrans 里保存；U8 回写 PO_Podetails.iArrQTY / fPoArrQuantity / iArrMoney，
    // 提交前在同一事务里核对 iArrQTY。删除沿用 PurchaseEdit.Delete（U8 回退 iArrQTY，已实测）。
    internal static partial class PuArr
    {
        static readonly string PoSql = "select m.cPOID, m.cVerifier, m.cCloser, m.cVenCode, m.cDepCode, m.cPersonCode, m.cPTCode,"
            + " m.cBusType, m.cexch_name, convert(varchar(40), convert(decimal(28,10), isnull(m.nflat,1))) as nflat,"
            + " convert(varchar(40), isnull(m.iTaxRate,0)) as iTaxRate, convert(varchar(30), convert(money, m.ufts), 2) as PoUfts, m.cMemo" + GenDefines.HeadCols("m")
            + " from PO_Pomain m where m.POID=?";
        static readonly string LineSql = "select d.cInvCode, convert(varchar(40), isnull(d.iQuantity,0)) as Qty,"
            + " convert(varchar(40), isnull(d.iArrQTY,0)) as Arrived, d.cbCloser,"
            + " convert(varchar(5), isnull(d.bTaxCost,0)) as bTaxCost, convert(varchar(40), d.iTaxPrice) as iTaxPrice,"
            + " convert(varchar(40), d.iUnitPrice) as iUnitPrice, convert(varchar(40), d.iPerTaxRate) as iPerTaxRate,"
            + " convert(varchar(5), isnull(i.bPropertyCheck,0)) as PropCheck, i.cDefWareHouse,"
            + " d.cUnitID, convert(varchar(40), d.iNum) as PoNum, convert(varchar(5), isnull(i.iGroupType,0)) as GroupType,"
            + " convert(varchar(40), c.iChangRate) as ChangRate,"
            + " case when isnull(d.cFree1,N'')+isnull(d.cFree2,N'')+isnull(d.cFree3,N'')+isnull(d.cFree4,N'')+isnull(d.cFree5,N'')+isnull(d.cFree6,N'')+isnull(d.cFree7,N'')+isnull(d.cFree8,N'')+isnull(d.cFree9,N'')+isnull(d.cFree10,N'')<>N'' then '1' else '0' end as HasFree, d.cbMemo" + GenDefines.LineCols("d")
            + " from PO_Podetails d left join Inventory i on i.cInvCode=d.cInvCode"
            + " left join ComputationUnit c on c.cComunitCode=d.cUnitID where d.ID=? and d.POID=?";
        const string ArrivedSql = "select convert(varchar(40), isnull(iArrQTY,0)) from PO_Podetails where ID=?";
        const string PoArrQtySql = "select convert(varchar(40), isnull(fPoArrQuantity,0)) from PO_Podetails where ID=?";
        const string PoArrMoneySql = "select convert(varchar(40), isnull(iArrMoney,0)) from PO_Podetails where ID=?";
        const string ArrWbSql = "select convert(varchar(40), isnull(iArrQTY,0)) as iArrQTY,"
            + " convert(varchar(40), isnull(fPoArrQuantity,0)) as fPoArrQuantity,"
            + " convert(varchar(40), isnull(iArrMoney,0)) as iArrMoney from PO_Podetails where ID=?";
        const string IdByCodeSql = "select convert(varchar(20), ID) from PU_ArrivalVouch where cCode=?";
        static readonly string[] HeadKeys = new string[] { "cwhcode", "ddate", "cmemo", "cdepcode" };
        // 参照采购订单时表头另收的 U8 界面可填字段（退货单、拒收单不收）。
        static readonly string[] GenHeadKeys = new string[] { "cpersoncode", "cptcode", "cpaycode", "csccode", RateKey, ExchKey };
        const string RateKey = "itaxrate";
        const string ExchKey = "iexchrate";

        internal static bool GenHeadKey(string low)
        {
            return Array.IndexOf(HeadKeys, low) >= 0 || Array.IndexOf(GenHeadKeys, low) >= 0 || GenDefines.HeadKey(low);
        }

        // 登录前校验：表头收 HeadKeys、GenHeadKeys、cdefine1–16；表体收 source_line_id、quantity 及可选单价税率覆盖、cwhcode、cbmemo、cdefine22–37。
        public static void CheckGenerate(Dictionary<string, object> head, object[] lines)
        {
            CheckGenerate(null, head, GenSources.Of(null, 0, lines), true);
        }

        // 退货单 / 到货拒收单生单校验（不收单价覆盖）。
        internal static void CheckPlainGenerate(Dictionary<string, object> head, object[] lines)
        {
            CheckGenerate(null, head, GenSources.Of(null, 0, lines), false);
        }

        // 参照采购订单生成到货单：单张与多张来源（item.GenSources）逐张校验。
        internal static void CheckGenerate(WorkItem item, Dictionary<string, object> head, object[] lines)
        {
            CheckGenerate(item, head, GenSources.Of(item, 0, lines), true);
        }

        static void CheckGenerate(WorkItem item, Dictionary<string, object> head, GenSource[] sources, bool priced)
        {
            CheckHeadKeys(head, priced);
            if (priced)
            {
                PuGenHead.Check(head, RateKey, ExchKey);
            }
            CheckDate(MfgReq.Text(head, "ddate"));
            HashSet<int> seen = new HashSet<int>();
            GenSources.Each(item, sources, delegate(GenSource one) { CheckLines(one.Lines, seen, priced); });
        }

        static void CheckLines(object[] lines, HashSet<int> seen, bool priced)
        {
            if (lines == null || lines.Length < 1 || lines.Length > LineCap.MaxLines)
            {
                throw BridgeException.BadField("lines", LineCap.BodyRange(1));
            }
            for (int i = 0; i < lines.Length; i++)
            {
                try
                {
                    Dictionary<string, object> line = priced ? PuInvReq.GenLineOf(lines[i], true) : PuInvReq.LineOf(lines[i]);
                    if (!seen.Add(MfgReq.LineId(line)))
                    {
                        throw BridgeException.BadField("lines.source_line_id", "来源明细重复");
                    }
                    MfgReq.LineQty(line);
                }
                catch (BridgeException ex)
                {
                    throw FieldPath.Index(ex, "lines", i);
                }
            }
        }

        static void CheckDate(string date)
        {
            DateTime day;
            if (date.Length > 0 && !DateTime.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out day))
            {
                throw BridgeException.BadField("head.ddate", "单据日期必须是 yyyy-MM-dd");
            }
        }

        static void CheckHeadKeys(Dictionary<string, object> head, bool priced)
        {
            if (head == null)
            {
                return;
            }
            foreach (KeyValuePair<string, object> kv in head)
            {
                string low = kv.Key == null ? "" : kv.Key.ToLowerInvariant();
                if (priced ? !GenHeadKey(low) : Array.IndexOf(HeadKeys, low) < 0)
                {
                    throw BridgeException.BadField(FieldPath.Join("head", kv.Key), "不能设置字段 " + kv.Key)
                        .WithHint(FieldPath.WritableHint);
                }
                if (!Plain(kv.Value))
                {
                    throw BridgeException.BadField(FieldPath.Join("head", kv.Key), "字段 " + kv.Key + " 的值只能是字符串、数字或布尔");
                }
            }
        }

        static bool Plain(object value)
        {
            if (value is string || value is bool || value is int || value is long)
            {
                return true;
            }
            return value is decimal || value is double;
        }

        public static ApiResult Generate(WorkContext ctx, VoucherKind kind, int poId,
            Dictionary<string, object> head, object[] lines)
        {
            CheckGenerate(ctx.Item, head, lines);
            ArrJob job = new ArrJob();
            job.Ctx = ctx;
            job.Kind = kind;
            job.Head = head;
            job.Sources = GenSources.Of(ctx.Item, poId, lines);
            job.Lines = new List<ArrLine>();
            GenSources.Each(ctx.Item, job.Sources, delegate(GenSource one) { AddOrder(ctx.Conn, job, one); });
            // 到货单审批流已发布：生成的单据要走审批，暂不支持。
            PurchaseCo.RefuseFlow(ctx.Conn, kind, new Dictionary<string, object>());
            job.Wh = MfgReq.Text(head, "cwhcode");
            job.Memo = PuGenHead.Pick(head, "cmemo", CoRows.Col(job.Po, "cMemo"));
            job.Dept = Or(MfgReq.Text(head, "cdepcode"), CoRows.Col(job.Po, "cDepCode"));
            job.Date = Or(MfgReq.Text(head, "ddate"), ctx.Item.Date == null ? "" : ctx.Item.Date.Trim());
            return Save(job);
        }

        // 一张来源订单：须与第一张同供应商、币种、汇率、业务类型（PuGenSame）；表头照第一张抄。
        static void AddOrder(object conn, ArrJob job, GenSource one)
        {
            Dictionary<string, object> po = LoadPo(conn, one.Id);
            if (job.Po == null)
            {
                job.Po = po;
                job.ExchRate = PuGenHead.Exch(job.Head, ExchKey,
                    job.Ctx.HomeCurrencyOr(CoRows.Col(po, "cexch_name")) == job.Ctx.HomeCurrency, Rate(CoRows.Col(po, "nflat")));
            }
            PuGenSame.Of(job.Po).Require(PuGenSame.Of(po), PuGenSame.FirstSource);
            LoadLines(conn, job, po, one);
        }

        static Dictionary<string, object> LoadPo(object conn, int poId)
        {
            Dictionary<string, object> po = Rows.One(conn, PoSql, new object[] { poId });
            if (po == null)
            {
                throw new BridgeException(404, "not_found", "单据不存在");
            }
            if (CoRows.Col(po, "cVerifier").Length == 0)
            {
                throw new BridgeException(409, "state_mismatch", "单据未审核");
            }
            if (CoRows.Col(po, "cCloser").Length > 0)
            {
                throw new BridgeException(409, "state_mismatch", "单据已关闭");
            }
            if (CoRows.Col(po, "cBusType") != "普通采购")
            {
                throw new BridgeException(409, "state_mismatch", "只支持普通采购的订单");
            }
            return po;
        }

        static void LoadLines(object conn, ArrJob job, Dictionary<string, object> po, GenSource one)
        {
            CurrencyCalc fx = CurrencyCalc.Of(conn, CoRows.Col(po, "cexch_name"), job.ExchRate);
            string headRate = CoRows.Col(po, "iTaxRate");
            object[] lines = one.Lines;
            for (int i = 0; i < lines.Length; i++)
            {
                Dictionary<string, object> raw = PuGenHead.WithRate(PuInvReq.GenLineOf(lines[i], true), MfgReq.Text(job.Head, RateKey));
                ArrLine line = new ArrLine();
                line.Raw = raw;
                line.Po = po;
                line.PoLine = MfgReq.LineId(raw);
                line.Qty = MfgReq.LineQty(raw);
                line.Src = Rows.One(conn, LineSql, new object[] { line.PoLine, one.Id });
                if (line.Src == null)
                {
                    throw BridgeException.BadField(FieldPath.Item("lines", i) + ".source_line_id", "明细行不存在");
                }
                if (CoRows.Col(line.Src, "cbCloser").Length > 0)
                {
                    throw new BridgeException(409, "state_mismatch", "单据已关闭");
                }
                line.PoQty = PuInv.Num(CoRows.Col(line.Src, "Qty"));
                line.Arrived = PuInv.Num(CoRows.Col(line.Src, "Arrived"));
                Units(line);
                Dictionary<string, object> priced = PuPriceOverride.Apply(line.Src, raw, fx, false);
                if (!PuPriceOverride.HasEffectivePrice(priced, ""))
                {
                    throw new BridgeException(409, "state_mismatch", "订单行没有单价");
                }
                line.Amt = StockGen.PoAmounts(priced, line.Qty, fx, headRate);
                job.Lines.Add(line);
            }
        }

        // 辅计量：固定换算（iGroupType=1）取订单行 cUnitID，换算率取 ComputationUnit.iChangRate，没有时用订单 iQuantity / iNum；
        // 无换算（0）不写辅计量。浮动换算（2）和带自由项的订单行不支持。
        static void Units(ArrLine line)
        {
            Dictionary<string, object> src = line.Src;
            string group = CoRows.Col(src, "GroupType");
            if (group == "2" || CoRows.Col(src, "HasFree") == "1")
            {
                throw new BridgeException(409, "state_mismatch", "暂不支持浮动换算率/自由项的到货生单");
            }
            line.Unit = "";
            line.Rate = 0m;
            string unit = CoRows.Col(src, "cUnitID");
            if (group != "1" || unit.Length == 0)
            {
                return;
            }
            decimal rate = PuInv.Num(CoRows.Col(src, "ChangRate"));
            decimal poNum = PuInv.Num(CoRows.Col(src, "PoNum"));
            if (rate <= 0m && poNum > 0m)
            {
                rate = line.PoQty / poNum;
            }
            if (rate > 0m)
            {
                line.Unit = unit;
                line.Rate = rate;
            }
        }

        static ApiResult Save(ArrJob job)
        {
            WorkContext ctx = job.Ctx;
            object info = null;
            object co = null;
            object[] doms = new object[2];
            try
            {
                ctx.PuInitType = PuGenHead.Pick(job.Head, "cptcode", CoRows.Col(job.Po, "cPTCode"));
                PuInv.Open(ctx, 2, "0", out info, out co);
                doms[0] = Rows.NewDom();
                doms[1] = Rows.NewDom();
                PuInv.ReadBlank(co, doms, ctx.Item);
                StampHead(job, doms[0]);
                job.Code = Allocate(co, doms, ctx.Item);
                FillBody(job, doms[1]);
                int id = SaveTran(job, co, doms);
                return AfterSaved(job, id);
            }
            finally
            {
                ComUtil.Final(doms[1]);
                ComUtil.Final(doms[0]);
                ComUtil.Final(co);
                ComUtil.Final(info);
            }
        }

        // VoucherSave2(h, b, 2, curId) 引用 {3}。保存前加锁重读累计数作基准（超订单上限交给 U8 校验并透传原文）；
        // 保存后核对 iArrQTY / fPoArrQuantity / iArrMoney。
        static int SaveTran(ArrJob job, object co, object[] doms)
        {
            WorkContext ctx = job.Ctx;
            bool open = false;
            try
            {
                CoTrans.Begin(ctx.Conn);
                open = true;
                ctx.Item.TranBefore = CoTrans.Count(ctx.Conn);
                ReadArrived(ctx.Conn, job);
                object[] args = new object[] { doms[0], doms[1], (short)2, "" };
                object ret = ComUtil.CallRef(co, "VoucherSave2", args, new int[] { 3 });
                ctx.Item.TranAfter = CoTrans.Count(ctx.Conn);
                string msg = Values.Text(ret).Trim();
                CoRows.Note(ctx.Item, "VoucherSave2 " + (msg.Length == 0 ? "ok" : msg));
                if (msg.Length > 0)
                {
                    throw new BridgeException(409, "u8_rejected", msg);
                }
                StockCall.AfterCheck(ctx, delegate(object conn) { RequireArrived(conn, job); }, "到货单 " + job.Code);
                int id = CoRows.AsId(args[3]);
                DocMark.Created(ctx.Conn, "arrival", id, IdByCodeSql, new object[] { job.Code });
                CoTrans.CommitSeen(ctx.Conn);
                open = false;
                return id;
            }
            catch (Exception)
            {
                CoRows.CatchTran(ctx.Conn, ctx.Item, open);
                throw;
            }
        }

        static void ReadArrived(object conn, ArrJob job)
        {
            PuSrcLock locks = new PuSrcLock();
            for (int i = 0; i < job.Lines.Count; i++)
            {
                locks.Add(PuSrcLock.Order, job.Lines[i].PoLine);
            }
            locks.Take(conn);
            for (int i = 0; i < job.Lines.Count; i++)
            {
                ArrLine line = job.Lines[i];
                Dictionary<string, object> wb = Rows.One(conn, ArrWbSql, new object[] { line.PoLine });
                line.Arrived = PuInv.Num(CoRows.Col(wb, "iArrQTY"));
                line.PoArrQty = PuInv.Num(CoRows.Col(wb, "fPoArrQuantity"));
                line.ArrMoney = PuInv.Num(CoRows.Col(wb, "iArrMoney"));
            }
        }

        static void RequireArrived(object conn, ArrJob job)
        {
            for (int i = 0; i < job.Lines.Count; i++)
            {
                ArrLine line = job.Lines[i];
                Dictionary<string, object> wb = Rows.One(conn, ArrWbSql, new object[] { line.PoLine });
                decimal nowArr = PuInv.Num(CoRows.Col(wb, "iArrQTY"));
                decimal nowPoArr = PuInv.Num(CoRows.Col(wb, "fPoArrQuantity"));
                decimal nowMoney = PuInv.Num(CoRows.Col(wb, "iArrMoney"));
                decimal addMoney = PuInv.Num(line.Amt["iorisum"]);
                if (!StockUnits.QtySame(nowArr - line.Arrived, line.Qty)
                    || !StockUnits.QtySame(nowPoArr - line.PoArrQty, line.Qty)
                    || !StockUnits.QtySame(nowMoney - line.ArrMoney, addMoney))
                {
                    throw new BridgeException(409, "u8_rejected", "U8 没有按预期回写采购订单累计到货数量或金额");
                }
            }
        }

        // 已提交。新主键先认 curId，读不到再按单号在新连接上找；都失败是 504。
        static ApiResult AfterSaved(ArrJob job, int id)
        {
            WorkContext ctx = job.Ctx;
            try
            {
                if (id <= 0)
                {
                    id = IdByCode(ctx, job.Code);
                }
                if (id > 0)
                {
                    return GenSources.WithIds(ctx.Item,
                        EditMsg.Saved(ctx, job.Kind, id, Kinds.Find("purchase_order"), job.Sources[0].Id));
                }
            }
            catch (Exception ex)
            {
                CoRows.Note(ctx.Item, "Saved " + ex.Message);
            }
            string text = "已保存但未能确定单据标识，单号 " + job.Code;
            if (id > 0)
            {
                text = text + "，标识 " + id.ToString(CultureInfo.InvariantCulture);
            }
            throw new BridgeException(504, "outcome_unknown", text);
        }

        static int IdByCode(WorkContext ctx, string code)
        {
            object conn = null;
            try
            {
                conn = ctx.OpenFresh();
                return CoRows.AsId(Rows.Scalar(conn, IdByCodeSql, new object[] { code }));
            }
            finally
            {
                AdoXml.Close(conn);
            }
        }

        static decimal Rate(string text)
        {
            decimal rate = PuInv.Num(text);
            return rate <= 0m ? 1m : rate;
        }

        static string Or(string value, string fallback)
        {
            return value != null && value.Length > 0 ? value : fallback ?? "";
        }

        sealed class ArrJob
        {
            public WorkContext Ctx;
            public VoucherKind Kind;
            public bool Red;
            public GenSource[] Sources;
            public string Code;
            public string Wh;
            public string Memo;
            public string Dept;
            public string Date;
            public decimal ExchRate;
            public Dictionary<string, object> Head;
            public Dictionary<string, object> Po;
            public List<ArrLine> Lines;
        }

        sealed class ArrLine
        {
            public int PoLine;
            public Dictionary<string, object> Po;
            public decimal Qty;
            public decimal PoQty;
            public decimal Arrived;
            public decimal PoArrQty;
            public decimal ArrMoney;
            public string Unit;
            public decimal Rate;
            public Dictionary<string, object> Raw;
            public Dictionary<string, object> Src;
            public Dictionary<string, string> Amt;
        }
    }
}
