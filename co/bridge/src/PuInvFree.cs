using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 无来源采购发票（vouchers/create，SrcLess）：同参照入库单生单的 Init(4, …, PuBillType.Key)、空白 DOM 和 VoucherSave2，
    // 行不写 rdsid、iposid，U8 不回写累计数。表头 red=true 是红字（bNegative=1，请求数量为正、写负数）。只做普通采购。
    // 单价按请求（ioricost 或 ioritaxcost，必填其一），税率缺省取表头、再取存货档案；普通发票税率 0。
    internal static partial class PuInv
    {
        const string FreeVenSql = "select v.cVenCode, v.cVenDepart as cDepCode, v.cVenPerson as cPersonCode, v.cVenExch_name as cExch_Name"
            + " from Vendor v where v.cVenCode=?";
        const string FreeExchSql = "select cexch_code from foreigncurrency where cexch_name=?";
        const string FreeInvSql = "select i.cInvCode, '' as PoLine, convert(varchar(40), isnull(i.iTaxRate,0)) as iPerTaxRate,"
            + " convert(varchar(5), isnull(i.iGroupType,0)) as GroupType, i.cGroupCode, i.cComUnitCode, i.cPUComUnitCode as Unit,"
            + " convert(varchar(40), i.iTaxRate) as ArcRate, convert(varchar(40), isnull(c.iChangRate,0)) as InvRate, convert(varchar(5), isnull(i.bPurchase,0)) as Buy,"
            + " convert(varchar(5), isnull(i.bService,0)) as Service, convert(varchar(5), isnull(i.bInvBatch,0)) as InvBatch,"
            + " convert(varchar(5), isnull(i.bInvType,0)) as InvType"
            + " from Inventory i left join ComputationUnit c on c.cComunitCode=i.cPUComUnitCode where i.cInvCode=?";
        const string FreeShapeSql = "select convert(varchar(5), isnull(h.bNegative,0)) as Neg, convert(varchar(20), isnull(b.RdsId,0)) as RdsId,"
            + " convert(varchar(20), isnull(b.iPOsID,0)) as PoLine, convert(varchar(40),"
            + " case when h.cPBVBillType=N'03' and isnull(b.iPBVQuantity,0)=0 then isnull(b.iOriSum,0) else isnull(b.iPBVQuantity,0) end) as Qty"
            + " from PurBillVouch h inner join PurBillVouchs b on b.PBVID=h.PBVID where h.PBVID=?";

        internal static ApiResult CreateFree(WorkContext ctx, VoucherKind kind, Dictionary<string, object> head, object[] lines)
        {
            InvJob job = NewJob(ctx, kind, head);
            job.Red = StockCo.RedHead(head);
            job.Rd = FreeHead(ctx, head);
            CurrencyCalc fx = Fx(job);
            for (int i = 0; i < lines.Length; i++)
            {
                try
                {
                    job.Lines.Add(FreeLine(job, (Dictionary<string, object>)lines[i], fx));
                }
                catch (BridgeException ex)
                {
                    throw FieldPath.Index(ex, "lines", i);
                }
            }
            RequireNew(job);
            return Save(job);
        }

        // 按来源表头的列名拼一行：供应商及其分管部门、业务员，币种缺省取供应商档案。外币必须给汇率。
        static Dictionary<string, object> FreeHead(WorkContext ctx, Dictionary<string, object> head)
        {
            string ven = PuInvReq.Text(head, "cvencode");
            Dictionary<string, object> row = Rows.One(ctx.Conn, FreeVenSql, new object[] { ven });
            if (row == null)
            {
                throw BridgeException.BadField("head.cvencode", "供应商不存在：" + ven);
            }
            string currency = ctx.HomeCurrencyOr(Or(PuInvReq.Text(head, "cexch_name"), CoRows.Col(row, "cExch_Name")));
            string code = Rows.Scalar(ctx.Conn, FreeExchSql, new object[] { currency });
            if (code == null)
            {
                throw BridgeException.BadField("head.cexch_name", "币种不存在：" + currency);
            }
            if (currency != ctx.HomeCurrency && PuInvReq.Text(head, PuInvReq.ExchKey).Length == 0)
            {
                throw BridgeException.BadField("head." + PuInvReq.ExchKey, "外币 " + currency + " 必须填写汇率 " + PuInvReq.ExchKey);
            }
            row["cExch_Name"] = currency;
            row["cexch_code"] = code;
            row["ExchRate"] = "1";
            row["cBusType"] = "普通采购";
            return row;
        }

        static InvLine FreeLine(InvJob job, Dictionary<string, object> raw, CurrencyCalc fx)
        {
            string inv = PuInvReq.Text(raw, "cinvcode");
            Dictionary<string, object> src = Rows.One(job.Ctx.Conn, FreeInvSql, new object[] { inv });
            if (src == null)
            {
                throw BridgeException.BadField("lines.cinvcode", "存货不存在：" + inv);
            }
            if (!CoRows.FlagOf(src, "Buy") && !CoRows.FlagOf(src, "Service"))
            {
                throw new BridgeException(409, "state_mismatch", "存货 " + inv + " 不是外购或应税劳务属性");
            }
            if (!PuPriceOverride.HasPrice(raw, false) && !PuPriceOverride.Given(raw, SumKey))
            {
                throw BridgeException.BadField("lines.ioricost", "必须填写无税单价 ioricost 或含税单价 ioritaxcost");
            }
            InvLine line = new InvLine();
            line.Rd = job.Rd;
            line.Raw = PuGenHead.WithRate(raw, PuInvReq.Text(job.Head, PuInvReq.RateKey));
            PuPriceOverride.RequirePlainTax(line.Raw, job.BillType);
            line.Src = src;
            line.Qty = QtyOptional(job.BillType, raw) ? 0m : SrcLessReq.Qty(job.Kind, raw) * (job.Red ? -1 : 1);
            if (job.BillType == PuBillType.Freight)
            {
                return FeeLine(job, line, fx);
            }
            src["bTaxCost"] = PuPriceOverride.Given(raw, "ioritaxcost") ? "1" : "0";
            Dictionary<string, object> priced = PuPriceOverride.Apply(src, line.Raw, fx, false);
            line.Amt = StockGen.PoAmounts(PriceSrc(priced, job.BillType), line.Qty, fx);
            return line;
        }

        // 无来源发票提交前核对：行数、红字标志、数量方向（运费发票行没有数量时看价税合计），行上没有来源。
        static void RequireFree(object conn, InvJob job, int id)
        {
            List<Dictionary<string, object>> rows = LineCap.QueryLines(conn, FreeShapeSql, new object[] { id });
            if (rows == null || rows.Count != job.Lines.Count)
            {
                throw new BridgeException(409, "u8_rejected", "U8 保存的明细行数与请求不符");
            }
            for (int i = 0; i < rows.Count; i++)
            {
                RequireFreeRow(rows[i], job.Red);
            }
        }

        internal static void RequireFreeRow(Dictionary<string, object> row, bool red)
        {
            decimal qty = Num(CoRows.Col(row, "Qty"));
            if ((CoRows.Col(row, "Neg") == "1") != red || (red ? qty >= 0m : qty <= 0m))
            {
                throw new BridgeException(409, "u8_rejected", "U8 保存的红蓝字标志或数量方向与请求不符");
            }
            if (CoRows.AsId(CoRows.Col(row, "RdsId")) != 0 || CoRows.AsId(CoRows.Col(row, "PoLine")) != 0)
            {
                throw new BridgeException(409, "u8_rejected", "U8 给无来源明细行写了来源");
            }
        }
    }
}
