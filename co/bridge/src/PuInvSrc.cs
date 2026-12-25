using System;
using System.Collections.Generic;

namespace U8Co
{
    // 采购发票生单的来源装载：一张或多张来源单据（GenSources）合成一张发票。
    // 多张须同供应商、业务类型、币种、汇率；部门、业务员、采购类型、税率可以不同，表头取第一张蓝字来源（没有蓝字取第一张）。
    // 符号：来源全是蓝字入库单 → 蓝字发票；全是红字入库单（数量送正数）→ 红字发票；蓝字发票里并入红字入库单时，
    // 红字来源的数量送负数，表头仍是蓝字（bNegative=0）。
    internal static partial class PuInv
    {
        static void LoadSources(InvJob job, GenSource[] sources, bool multi)
        {
            Dictionary<string, object>[] heads = new Dictionary<string, object>[sources.Length];
            for (int i = 0; i < sources.Length; i++)
            {
                heads[i] = LoadHead(job, sources[i], multi ? GenSources.IdField(i) : "id");
                RequireSame(heads[0], heads[i], GenSources.IdField(i), PuGenSame.FirstSource);
            }
            int first = SetSign(job, sources, heads, multi);
            job.Rd = heads[first];
            job.RdId = sources[0].Id;
            CurrencyCalc fx = Fx(job);
            for (int i = 0; i < sources.Length; i++)
            {
                for (int k = 0; k < sources[i].Lines.Length; k++)
                {
                    try
                    {
                        job.Lines.Add(LoadLine(job, heads[i], sources[i], k, fx));
                    }
                    catch (BridgeException ex)
                    {
                        throw LineError(ex, multi ? i : -1, k);
                    }
                }
            }
        }

        // 行错误的 field：单张 lines.<k>.x，多张 sources.<i>.lines.<k>.x；没有 field 的 409 指到该行。
        static BridgeException LineError(BridgeException ex, int source, int line)
        {
            if (ex.Status != 400)
            {
                return string.IsNullOrEmpty(ex.Field) && source >= 0 ? ex.WithField(GenSources.LineField(source, line)) : ex;
            }
            FieldPath.Index(ex, "lines", line);
            return source >= 0 ? FieldPath.Under(ex, FieldPath.Item(GenSources.Field, source)) : ex;
        }

        // 单据汇率（请求优先）和折算口径；job.Rd 已定。
        static CurrencyCalc Fx(InvJob job)
        {
            string currency = job.Ctx.HomeCurrencyOr(CoRows.Col(job.Rd, "cExch_Name"));
            job.ExchRate = PuGenHead.Exch(job.Head, PuInvReq.ExchKey, currency == job.Ctx.HomeCurrency,
                Rate(CoRows.Col(job.Rd, "ExchRate")));
            return CurrencyCalc.Of(job.Ctx.Conn, currency, job.ExchRate);
        }

        static Dictionary<string, object> LoadHead(InvJob job, GenSource source, string field)
        {
            try
            {
                return FromPo(job) ? LoadPo(job.Ctx.Conn, source.Id) : LoadRd(job.Ctx.Conn, source.Id);
            }
            catch (BridgeException ex)
            {
                throw ex.WithField(field);
            }
        }

        static bool FromPo(InvJob job)
        {
            return job.Source != null && job.Source.Name == PuInvReq.PoSource;
        }

        // 合开一张发票的条件（PuGenSame），field 是出错的来源；against 是比较基准。
        internal static void RequireSame(Dictionary<string, object> first, Dictionary<string, object> next, string field, string against)
        {
            try
            {
                Same(first).Require(Same(next), against);
            }
            catch (BridgeException ex)
            {
                throw ex.WithField(field);
            }
        }

        static PuGenSame Same(Dictionary<string, object> head)
        {
            return PuGenSame.Of(CoRows.Col(head, "cVenCode"), CoRows.Col(head, "cExch_Name"), CoRows.Col(head, "ExchRate"),
                CoRows.Col(head, "cBusType"));
        }

        // 定发票符号，返回表头来源的下标。
        static int SetSign(InvJob job, GenSource[] sources, Dictionary<string, object>[] heads, bool multi)
        {
            if (FromPo(job))
            {
                job.Red = StockCo.RedHead(job.Head);
                return 0;
            }
            bool[] red = new bool[heads.Length];
            bool[] negative = new bool[heads.Length];
            for (int i = 0; i < heads.Length; i++)
            {
                red[i] = CoRows.FlagOf(heads[i], "Red");
                negative[i] = GenSources.HasNegativeLine(sources[i].Lines);
            }
            int wrong;
            int first = PickHead(red, negative, out wrong);
            if (wrong >= 0)
            {
                throw new BridgeException(409, "state_mismatch", red[wrong]
                    ? "红字入库单并入蓝字发票时数量须为负数；全部来源都是红字时数量填正数，生成红字发票"
                    : "蓝字入库单的数量不能为负数", multi ? GenSources.IdField(wrong) : "id");
            }
            job.Red = red[first];
            return first;
        }

        // 红蓝来源的组合：第一张蓝字是表头来源，此时红字来源须为负数量；没有蓝字时全部须为正数量（红字发票）。
        // wrong：不符的来源下标，没有为 −1。
        internal static int PickHead(bool[] red, bool[] negative, out int wrong)
        {
            int blue = Array.IndexOf(red, false);
            wrong = -1;
            for (int i = 0; i < red.Length && wrong < 0; i++)
            {
                if (negative[i] != (blue >= 0 && red[i]))
                {
                    wrong = i;
                }
            }
            return blue < 0 ? 0 : blue;
        }

        static InvLine LoadLine(InvJob job, Dictionary<string, object> head, GenSource source, int index, CurrencyCalc fx)
        {
            Dictionary<string, object> raw = PuGenHead.WithRate(PuInvReq.GenLineOf(source.Lines[index], false),
                PuInvReq.Text(job.Head, PuInvReq.RateKey));
            PuPriceOverride.RequirePlainTax(raw, job.BillType);
            InvLine line = new InvLine();
            line.Rd = head;
            line.Raw = raw;
            line.Qty = PuInvReq.LineQty(raw);
            int lineId = MfgReq.LineId(raw);
            if (FromPo(job))
            {
                line.Qty = job.Red ? -line.Qty : line.Qty;
                LoadPoLine(job, line, lineId, source.Id, fx);
                return line;
            }
            // 红字发票请求填正数；并入蓝字发票的红字来源已是负数。
            line.Qty = job.Red ? -line.Qty : line.Qty;
            if (CoRows.FlagOf(head, "Red") != (line.Qty < 0m))
            {
                throw BridgeException.BadField("lines.quantity", "蓝字发票里红字入库单的数量须全部为负数，蓝字入库单的数量须为正数");
            }
            line.RdsId = lineId;
            LoadRdLine(job, line, source.Id, fx, "");
            RequireLeft(line);
            return line;
        }

        // 入库行：数量方向、单价、结算核对后按发票类型算金额；headRate 是行上没有税率时的缺省。
        static void LoadRdLine(InvJob job, InvLine line, int rdId, CurrencyCalc fx, string headRate)
        {
            object conn = job.Ctx.Conn;
            line.Src = Rows.One(conn, RdLineSql, new object[] { line.RdsId, rdId });
            if (line.Src == null)
            {
                throw BridgeException.BadField("lines.source_line_id", "明细行不存在");
            }
            line.RdQty = Num(CoRows.Col(line.Src, "Qty"));
            line.Billed = Num(CoRows.Col(line.Src, "Billed"));
            Dictionary<string, object> priced = PuPriceOverride.Apply(line.Src, line.Raw, fx, false);
            bool hasOverride = PuPriceOverride.HasPrice(line.Raw, false);
            RequireLine(conn, line, priced, job.BillType, hasOverride);
            line.Amt = StockGen.PoAmounts(PriceSrc(priced, job.BillType), line.Qty, fx, headRate);
        }
    }
}
