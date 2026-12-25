using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 销售订单参照销售报价单（vouchers/generate，type=sale_order，source_type=sale_quote，id 是报价单 ID）。
    // 来源：已审核、未关闭的报价单；可订货数量 = 行数量 − 累计订货数量（fdhquantity）。不带 lines 时按各行可订货数量整单生成。
    // 销售 CO VT 12、卡片 17：表头照 U8 参照视图 sale_QuoToSOMain_T 抄，表体照 sale_QuoToSOMain_B 抄（视图带出 cQuoCode、
    // iQuoID = 报价单行 AutoID，U8 按它们回写报价单累计订货数量），数量写请求值后单行 BodyCheck 按原单价重算金额。
    // 取号、保存、认新单同销售订单新增（SoSave.SaveNew，在请求连接的事务里）。
    internal static partial class SaleGen
    {
        const string QuoHeadSql = "select cCode, cVerifier, cCloser from SA_QuoMain where ID=?";
        const string QuoLinesSql = "select AutoID, convert(varchar(40), isnull(iQuantity,0)) as q, "
            + "convert(varchar(40), isnull(fdhquantity,0)) as done from SA_QuoDetails where ID=? order by irowno, AutoID";
        const string QuoRefHead = "select * from sale_QuoToSOMain_T where id=?";
        const string QuoRefBody = "select * from sale_QuoToSOMain_B where autoid=?";
        internal const string QuoHeadKeys = "ddate,cmemo,cdepcode,cpersoncode,dpredatebt,dpremodatebt";
        internal const string QuoLineKeys = "dpredate,dpremodate,cmemo";
        const string QuoHeadSkip = SaStamp.Cols + ",selcol,iid,id,ccode,csocode,ufts,cmaker,cverifier,dverifydate,ivtid,ddate,"
            + "editprop,cmemo,ccloser,iswfcontrolled,iverifystate,ireturncount,iprintcount,csysbarcode,ccurrentauditor,"
            + "iflowid,cflowname,cmodifier,dmoddate,quote_status,cattachment,cauthid";
        const string QuoLineSkip = "selcol,autoid,id,isosid,editprop,ufts,cbsysbarcode,fdhquantity,fdhnum,irowno,"
            + "dpredate,dpremodate,cmemo";

        // meta 的 writable.generate.sale_quote（MetaGenerate），与 OrderFromQuote 的 CheckKeys 同一名单。
        internal static bool MetaQuote(string key, bool head)
        {
            return Allowed(key, head, head ? QuoHeadKeys : QuoLineKeys, false);
        }

        // 不带 lines 时整单生成（Requests.WholeGenerate）。
        internal static bool FromQuote(WorkItem item)
        {
            return item != null && item.Type != null && item.Type.Name == "sale_order" && SaleQuoteRead.Is(item.Source);
        }

        internal static ApiResult OrderFromQuote(WorkContext ctx, VoucherKind kind, int sourceId, Dictionary<string, object> head,
            object[] lines)
        {
            CheckKeys(head, true, QuoHeadKeys, false);
            for (int i = 0; lines != null && i < lines.Length; i++)
            {
                CheckKeys((Dictionary<string, object>)lines[i], false, QuoLineKeys, false);
            }
            List<QuoLine> plan = PlanQuote(ctx.Conn, sourceId, lines ?? new object[0]);
            object srcHead = null;
            object sys = null;
            object co = null;
            object[] doms = new object[2];
            try
            {
                srcHead = LoadRef(ctx.Conn, QuoRefHead, sourceId, "参照视图没有该销售报价单");
                SaSession.OpenSa(ctx.Conn, ctx.Session.Login, SaSession.SaVt(kind), out sys, out co);
                SoDom.Templates(co, ctx.Conn, "17", ctx.Item, doms);
                FillQuoHead(ctx, sys, doms, srcHead, head);
                DropAll(doms[1]);
                for (int i = 0; i < plan.Count; i++)
                {
                    FillQuoLine(ctx, co, doms, plan[i], head, i);
                }
                string code;
                int id = SoSave.SaveNew(ctx, co, doms, null, out code);
                return AfterSave(ctx, kind, id, code, Echo(SaleQuoteRead.KindName, sourceId));
            }
            finally
            {
                ComUtil.Final(srcHead);
                SaSession.Release(sys, co, doms);
            }
        }

        static List<QuoLine> PlanQuote(object conn, int sourceId, object[] lines)
        {
            Dictionary<string, object> src = Rows.One(conn, QuoHeadSql, new object[] { sourceId });
            if (src == null)
            {
                throw new BridgeException(404, "not_found", "销售报价单不存在");
            }
            if (CoRows.Col(src, "cVerifier").Length == 0)
            {
                throw new BridgeException(409, "state_mismatch", "销售报价单未审核");
            }
            if (CoRows.Col(src, "cCloser").Length > 0)
            {
                throw new BridgeException(409, "state_mismatch", "销售报价单已关闭");
            }
            Dictionary<int, decimal> room = new Dictionary<int, decimal>();
            List<int> order = new List<int>();
            List<Dictionary<string, object>> rows = LineCap.QueryLines(conn, QuoLinesSql, new object[] { sourceId });
            for (int i = 0; rows != null && i < rows.Count; i++)
            {
                int line = CoRows.AsId(CoRows.Col(rows[i], "AutoID"));
                room[line] = Dec(CoRows.Col(rows[i], "q")) - Dec(CoRows.Col(rows[i], "done"));
                order.Add(line);
            }
            return lines.Length == 0 ? WholeQuote(order, room) : PickQuote(lines, room);
        }

        static List<QuoLine> WholeQuote(List<int> order, Dictionary<int, decimal> room)
        {
            List<QuoLine> plan = new List<QuoLine>();
            for (int i = 0; i < order.Count; i++)
            {
                if (room[order[i]] > 0m)
                {
                    plan.Add(NewQuoLine(order[i], room[order[i]], null));
                }
            }
            if (plan.Count == 0)
            {
                throw new BridgeException(409, "state_mismatch", "销售报价单没有可订货的行");
            }
            // 同到货单整单入库（StockGenArr）：一张订单最多 LineCap.MaxLines 行，超过时不截断，请调用方用 lines 分次生成。
            if (plan.Count > LineCap.MaxLines)
            {
                throw new BridgeException(409, "state_mismatch", "销售报价单可订货的行超过 " + LineCap.Num() + " 行，请用 lines 分次生成");
            }
            return plan;
        }

        static List<QuoLine> PickQuote(object[] lines, Dictionary<int, decimal> room)
        {
            List<QuoLine> plan = new List<QuoLine>();
            for (int i = 0; i < lines.Length; i++)
            {
                Dictionary<string, object> map = (Dictionary<string, object>)lines[i];
                int line = CoRows.AsId(RawKey(map, "source_line_id"));
                decimal left;
                if (!room.TryGetValue(line, out left))
                {
                    throw BridgeException.BadField("lines." + i + ".source_line_id", "明细行不在该销售报价单中");
                }
                decimal qty = QtyOf(RawKey(map, "quantity"));
                if (StockUnits.QtyOver(qty, left))
                {
                    throw new BridgeException(409, "state_mismatch", "超过可订货数量（lines." + i + " 还可订 "
                        + QtyText(left < 0m ? 0m : left) + "）");
                }
                plan.Add(NewQuoLine(line, qty, map));
            }
            return plan;
        }

        static QuoLine NewQuoLine(int lineId, decimal qty, Dictionary<string, object> fields)
        {
            QuoLine line = new QuoLine();
            line.LineId = lineId;
            line.Qty = qty;
            line.Fields = fields ?? new Dictionary<string, object>();
            return line;
        }

        static void FillQuoHead(WorkContext ctx, object sys, object[] doms, object srcHead, Dictionary<string, object> head)
        {
            DropExtra(doms[0]);
            object row = OneRow(doms[0]);
            List<object> srcRows = DomRows.RowsOf(srcHead);
            if (srcRows.Count < 1)
            {
                throw new BridgeException(409, "state_mismatch", "参照视图没有该销售报价单");
            }
            DomRows.CopyInto(doms[0], row, srcRows[0], QuoHeadSkip);
            ApplyFields(doms[0], row, head, true);
            // 报价单参照视图没有开户银行：同 U8 客户端新增销售订单的缺省（未停用银行首行），只补空值。
            SaleBank.Fill(ctx.Conn, doms[0], row);
            if (TextOf(head, "ddate").Length == 0)
            {
                DomRows.Set(doms[0], row, "ddate", LoginDate(ctx));
            }
            DomRows.Set(doms[0], row, "editprop", "A");
            DomRows.Set(doms[0], row, "cMaker", User(ctx));
            SoSave.Stamp(ctx, sys, doms[0], "17");
        }

        static void FillQuoLine(WorkContext ctx, object co, object[] doms, QuoLine line, Dictionary<string, object> head, int index)
        {
            object src = null;
            object added = null;
            try
            {
                src = LoadRef(ctx.Conn, QuoRefBody, line.LineId, "参照视图没有该销售报价单行");
                List<object> srcRows = DomRows.RowsOf(src);
                if (srcRows.Count < 1)
                {
                    throw new BridgeException(409, "state_mismatch", "参照视图没有该销售报价单行");
                }
                added = DomRows.AddRow(doms[1]);
                object row = At(doms[1], index);
                DomRows.CopyInto(doms[1], row, srcRows[0], QuoLineSkip);
                List<string> schema = DomRows.Schema(doms[1]);
                decimal full = Dec(DomRows.Get(srcRows[0], "iquantity"));
                DomRows.Set(doms[1], row, "iquantity", QtyText(line.Qty), schema);
                ScaleNum(doms[1], row, full == 0m ? 1m : line.Qty / full, schema);
                SaleTaxFlag.Keep(ctx, doms[1], row, schema);
                SaleCalc.Recalc(co, doms[0], doms[1], row, new SalePrices());
                PinQuoLine(ctx, doms, row, line, head, index);
            }
            finally
            {
                ComUtil.ReleaseOne(added);
                ComUtil.Final(src);
            }
        }

        // 件数按数量同比例缩放（数量键的 BodyCheck 之前）；没有件数列或没有值时不动。
        static void ScaleNum(object body, object row, decimal ratio, List<string> schema)
        {
            string num = DomRows.Get(row, "inum").Trim();
            if (num.Length == 0 || !InSchema(schema, "inum"))
            {
                return;
            }
            decimal value = Math.Round(Dec(num) * ratio, 6, MidpointRounding.AwayFromZero);
            DomRows.Set(body, row, "inum", value.ToString("0.######", CultureInfo.InvariantCulture), schema);
        }

        // 行上的备注、自定义项（cdefine22–37）照写（布尔写 1 / 0，null 跳过），须在模板里。
        static void PinQuoLine(WorkContext ctx, object[] doms, object row, QuoLine line, Dictionary<string, object> head, int index)
        {
            PinQuoDates(ctx, doms[1], row, line.Fields, head);
            List<string> schema = DomRows.Schema(doms[1]);
            foreach (KeyValuePair<string, object> pair in line.Fields)
            {
                string low = pair.Key.ToLowerInvariant();
                string text = Meta(pair.Key) || low == "dpredate" || low == "dpremodate" ? null : Cell(pair.Value);
                if (text == null)
                {
                    continue;
                }
                if (!InSchema(schema, pair.Key))
                {
                    throw BridgeException.BadField("lines." + index + "." + pair.Key, "未知字段 " + pair.Key);
                }
                DomRows.Set(doms[1], row, pair.Key, text, schema);
            }
            DomRows.Set(doms[1], row, "irowno", (index + 1).ToString(CultureInfo.InvariantCulture));
            DomRows.Set(doms[1], row, "editprop", "A");
        }

        // 预发货：行上给的，否则表头 dpredatebt，否则单据日期。预完工：行上给的照写；没给时依次取行上预发货、
        // 表头 dpremodatebt、预发货（同 SoUnits.PreMo），且不晚于预发货（U8 要求预完工不晚于预发货）。
        static void PinQuoDates(WorkContext ctx, object body, object row, Dictionary<string, object> fields,
            Dictionary<string, object> head)
        {
            string date = TextOf(head, "ddate");
            if (date.Length == 0)
            {
                date = LoginDate(ctx);
            }
            string pre = First(TextOf(fields, "dpredate"), TextOf(head, "dpredatebt"), date);
            string mo = TextOf(fields, "dpremodate");
            if (mo.Length == 0)
            {
                mo = NotAfter(First(TextOf(fields, "dpredate"), TextOf(head, "dpremodatebt"), pre), pre);
            }
            DomRows.Set(body, row, "dpredate", pre);
            DomRows.Set(body, row, "dpremodate", mo);
        }

        // 两个日期都能解析且 date 晚于 limit 时取 limit。
        static string NotAfter(string date, string limit)
        {
            DateTime a;
            DateTime b;
            if (DateTime.TryParse(date, CultureInfo.InvariantCulture, DateTimeStyles.None, out a)
                && DateTime.TryParse(limit, CultureInfo.InvariantCulture, DateTimeStyles.None, out b) && a > b)
            {
                return limit;
            }
            return date;
        }

        static string First(string a, string b, string c)
        {
            if (a.Length > 0)
            {
                return a;
            }
            return b.Length > 0 ? b : c;
        }

        sealed class QuoLine
        {
            internal int LineId;
            internal decimal Qty;
            internal Dictionary<string, object> Fields;
        }
    }
}
