using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 采购入库参照采购订单行。
    internal static partial class StockGen
    {

        static void StampHead(object dom, object row, Dictionary<string, object> head,
            Dictionary<string, object> po, WorkContext ctx)
        {
            string date = Text(head, "ddate");
            if (date.Length == 0)
            {
                date = ctx.Item.Date == null ? "" : ctx.Item.Date.Trim();
            }
            string maker = ctx.Session.OperatorName == null ? "" : ctx.Session.OperatorName.Trim();
            List<string> schema = DomRows.Schema(dom);
            Put(dom, row, schema, "editprop", "A");
            Put(dom, row, schema, "cwhcode", Text(head, "cwhcode"));
            Put(dom, row, schema, "crdcode", StockPurIn.GenRd(ctx.Conn, head, CoRows.Col(po, "cPTCode")));
            Copy(dom, row, schema, "cdepcode", Or(Text(head, "cdepcode"), CoRows.Col(po, "cDepCode")));
            Copy(dom, row, schema, "cpersoncode", Or(Text(head, "cpersoncode"), CoRows.Col(po, "cPersonCode")));
            Copy(dom, row, schema, "cvencode", CoRows.Col(po, "cVenCode"));
            Copy(dom, row, schema, "cptcode", CoRows.Col(po, "cPTCode"));
            Copy(dom, row, schema, "cbustype", CoRows.Col(po, "cBusType"));
            Copy(dom, row, schema, "cexch_name", CoRows.Col(po, "cexch_name"));
            Copy(dom, row, schema, "iexchrate", Or(CoRows.Col(po, "nflat"), "1"));
            Copy(dom, row, schema, "itaxrate", CoRows.Col(po, "iTaxRate"));
            Put(dom, row, schema, "csource", PoInSource);
            Put(dom, row, schema, "cordercode", CoRows.Col(po, "cPOID"));
            Put(dom, row, schema, "vt_id", MetaFieldsVt.Stamp(ctx.Conn, "purchase_in"));
            Put(dom, row, schema, "brdflag", "1");
            Put(dom, row, schema, "cvouchtype", "01");
            Put(dom, row, schema, "ddate", date);
            Put(dom, row, schema, "cmaker", maker);
            Copy(dom, row, schema, "cmemo", Text(head, "cmemo"));
            CopyDefines(dom, row, head, schema);
        }

        static void FillBody(object conn, object dom, Dictionary<string, object> po, List<InLine> want)
        {
            CurrencyCalc fx = FxOf(conn, po);
            List<string> schema = DomRows.Schema(dom);
            for (int i = 0; i < want.Count; i++)
            {
                object row = DomRows.AddRow(dom);
                try
                {
                    LineStamp stamp = LineOf(conn, dom, row, want[i]);
                    stamp.Fx = fx;
                    stamp.RowNo = i + 1;
                    stamp.Schema = schema;
                    StampLine(stamp);
                }
                finally
                {
                    ComUtil.ReleaseOne(row);
                }
            }
        }

        static void StampLine(LineStamp stamp)
        {
            object conn = stamp.Conn;
            object dom = stamp.Dom;
            object row = stamp.Row;
            InLine line = stamp.Line;
            string poid = stamp.PoId;
            string headRate = stamp.HeadRate;
            CurrencyCalc fx = stamp.Fx;
            int rowNo = stamp.RowNo;
            Dictionary<string, object> priced = PuPriceOverride.Apply(line.Src, line.Raw, fx, true);
            Dictionary<string, string> amt = Amounts(priced, line.Qty, fx, headRate);
            List<string> schema = stamp.Schema;
            Put(dom, row, schema, "editprop", "A");
            Put(dom, row, schema, "cinvcode", CoRows.Col(line.Src, "cInvCode"));
            Put(dom, row, schema, "iquantity", line.Qty.ToString("0.######", CultureInfo.InvariantCulture));
            Put(dom, row, schema, "iposid", line.LineId.ToString(CultureInfo.InvariantCulture));
            Put(dom, row, schema, "cpoid", poid);
            Put(dom, row, schema, "irowno", rowNo.ToString(CultureInfo.InvariantCulture));
            Put(dom, row, schema, "itaxrate", amt["itaxrate"]);
            Put(dom, row, schema, "btaxcost", amt["btaxcost"]);
            Put(dom, row, schema, "ioritaxcost", amt["ioritaxcost"]);
            Put(dom, row, schema, "ioricost", amt["ioricost"]);
            Put(dom, row, schema, "iorimoney", amt["iorimoney"]);
            Put(dom, row, schema, "ioritaxprice", amt["ioritaxprice"]);
            Put(dom, row, schema, "iorisum", amt["iorisum"]);
            Put(dom, row, schema, "iunitcost", amt["iunitcost"]);
            Put(dom, row, schema, "iprice", amt["iprice"]);
            Put(dom, row, schema, "itaxprice", amt["itaxprice"]);
            Put(dom, row, schema, "isum", amt["isum"]);
            Copy(dom, row, schema, "cbatch", line.Batch);
            Copy(dom, row, schema, "cposition", line.Pos);
            Copy(dom, row, schema, "cbmemo", line.Memo);
            StockUnits.ApplySource(conn, dom, row, line.Src, schema);
            StockLotDates.Received(conn, dom, row, schema, line.Raw);
        }

        // 用采购单价公式按本次数量重算，不把订单金额再乘一遍。StockEditSrcPurAdd 修改新增行复用。
        internal static Dictionary<string, string> Amounts(Dictionary<string, object> src, decimal qty, CurrencyCalc fx,
            string headRate)
        {
            bool tax = CoRows.FlagOf(src, "bTaxCost");
            string mode = CoRows.Col(src, "_priceMode");
            bool byTax = mode == "tax" ? true : (mode == "net" ? false : tax);
            decimal ratePct = Num(CoRows.Col(src, "iPerTaxRate"));
            if (CoRows.Col(src, "iPerTaxRate").Length == 0)
            {
                ratePct = Num(headRate);
            }
            ratePct = StockUnits.TaxRate(ratePct);
            decimal r = ratePct / 100m;
            if (r == -1m)
            {
                throw new BridgeException(400, "bad_request", "税率无效");
            }
            PriceLine line = fx.FromPrice(qty, Num(CoRows.Col(src, byTax ? "iTaxPrice" : "iUnitPrice")), byTax, r);
            PriceLine home = fx.HomeOf(line);
            string localUnit = CoRows.Col(src, "_localUnitCost");
            Dictionary<string, string> amt = new Dictionary<string, string>();
            amt["itaxrate"] = ratePct.ToString("0.####", CultureInfo.InvariantCulture);
            amt["btaxcost"] = tax ? "1" : "0";
            amt["ioritaxcost"] = fx.PriceText(line.TaxPrice);
            amt["ioricost"] = fx.PriceText(line.Unit);
            amt["iorimoney"] = StockUnits.Money(line.Net);
            amt["ioritaxprice"] = StockUnits.Money(line.Tax);
            amt["iorisum"] = StockUnits.Money(line.Sum);
            amt["iunitcost"] = localUnit.Length > 0 ? localUnit : fx.PriceText(fx.ToHome(line.Unit));
            amt["iprice"] = StockUnits.Money(home.Net);
            amt["itaxprice"] = StockUnits.Money(home.Tax);
            amt["isum"] = StockUnits.Money(home.Sum);
            return amt;
        }

        static Dictionary<string, object> LoadPo(object conn, int id)
        {
            Dictionary<string, object> po = Rows.One(conn, PoSql, new object[] { id });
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
            return po;
        }

        static void LoadLines(WorkContext ctx, GenSource source, Dictionary<string, object> po, List<InLine> list)
        {
            object[] lines = source.Lines;
            if (lines == null || lines.Length < 1 || lines.Length > LineCap.MaxLines)
            {
                throw BridgeException.BadField("lines", LineCap.BodyRange(1));
            }
            GenSources.EachLine(ctx.Item, lines, delegate(object raw)
            {
                InLine line = OneLine(ctx.Conn, source.Id, raw);
                line.Po = po;
                list.Add(line);
            });
        }

        static InLine OneLine(object conn, int poid, object raw)
        {
            Dictionary<string, object> line = raw as Dictionary<string, object>;
            if (line == null)
            {
                throw BridgeException.BadField("lines", "表体行不是对象");
            }
            CheckBlueKeys(line);
            PuPriceOverride.Check(line, true);
            int id = AsId(Raw(line, "source_line_id"));
            if (id <= 0)
            {
                throw BridgeException.BadField("lines.source_line_id", "明细行不存在");
            }
            decimal qty = QtyOf(Raw(line, "quantity"));
            Dictionary<string, object> src = Rows.One(conn, LineSql, new object[] { id, poid });
            if (src == null)
            {
                throw BridgeException.BadField("lines.source_line_id", "明细行不存在");
            }
            if (CoRows.Col(src, "cbCloser").Length > 0)
            {
                throw new BridgeException(409, "state_mismatch", "单据已关闭");
            }
            RefuseCheck(conn, CoRows.Col(src, "cInvCode"));
            InLine item = new InLine();
            item.LineId = id;
            item.Qty = qty;
            item.Batch = Text(line, "cbatch");
            item.Memo = Text(line, "cbmemo");
            item.Pos = Text(line, "cposition");
            item.Src = src;
            item.Raw = line;
            return item;
        }

        static void RefuseCheck(object conn, string inv)
        {
            if (inv.Length == 0)
            {
                return;
            }
            Dictionary<string, object> row = Rows.One(conn, CheckSql, new object[] { inv });
            if (row != null && CoRows.FlagOf(row, "bPropertyCheck"))
            {
                throw new BridgeException(409, "state_mismatch", "该存货需来料检验，不能直接入库");
            }
        }

        static void CopyDefines(object dom, object row, Dictionary<string, object> head, List<string> schema)
        {
            GenDefines.StampHead(dom, row, schema, head, null);
        }

        static void Copy(object dom, object row, List<string> schema, string name, string value)
        {
            if (value == null || value.Length == 0)
            {
                return;
            }
            Put(dom, row, schema, name, value);
        }

        static void Put(object dom, object row, List<string> schema, string name, string value)
        {
            StockDom.SetCell(dom, row, name, value, schema);
        }

        static void ApplyQty(object conn, object dom, object row, List<string> schema)
        {
            StockUnits.UnitJob job = new StockUnits.UnitJob();
            job.QtyName = "iQuantity";
            job.NumName = "iNum";
            job.Force = true;
            job.Schema = schema;
            StockUnits.ApplyDom(conn, dom, row, job);
        }

        static void CheckKeys(Dictionary<string, object> map, bool head)
        {
            CheckKeys(map, head, head ? new Predicate<string>(HeadKey) : LineKey);
        }

        // 参照采购订单、到货单的蓝字行另收批次日期（StockLotDates.Received）。
        static void CheckBlueKeys(Dictionary<string, object> line)
        {
            CheckKeys(line, false, BlueLineKey);
        }

        static void CheckKeys(Dictionary<string, object> map, bool head, Predicate<string> allowed)
        {
            foreach (KeyValuePair<string, object> kv in map)
            {
                string low = kv.Key == null ? "" : kv.Key.ToLowerInvariant();
                if (allowed(low))
                {
                    continue;
                }
                throw BridgeException.BadField(FieldPath.Join(FieldPath.Side(head), kv.Key), "不能设置字段 " + kv.Key);
            }
        }

        static bool HeadKey(string low)
        {
            if (low == "cwhcode" || low == "crdcode" || low == "ddate" || low == "cmemo"
                || low == "cdepcode" || low == "cpersoncode")
            {
                return true;
            }
            return GenDefines.HeadKey(low);
        }

        // 参照采购订单、到货单、采购退货单的采购入库行（StockGenArr / StockGenRed 共用）；另收单价与税率覆盖。
        static bool LineKey(string low)
        {
            return low == "source_line_id" || low == "quantity" || low == "cwhcode" || low == "cbatch" || low == "cbmemo"
                || low == "cposition" || StockProject.IsKey(low) || PuPriceOverride.IsKey(low, true);
        }

        static bool BlueLineKey(string low)
        {
            return LineKey(low) || StockLotDates.ReceivedKey(low);
        }

        static bool Span(string low, string prefix, int from, int to)
        {
            if (!low.StartsWith(prefix, StringComparison.Ordinal))
            {
                return false;
            }
            string tail = low.Substring(prefix.Length);
            int n;
            if (tail.Length == 0 || !int.TryParse(tail, NumberStyles.None, CultureInfo.InvariantCulture, out n))
            {
                return false;
            }
            if (n < from || n > to)
            {
                return false;
            }
            return tail == n.ToString(CultureInfo.InvariantCulture);
        }

        static decimal QtyOf(object value)
        {
            decimal qty;
            if (!StockUnits.Dec(Values.Text(value), out qty) || qty <= 0m)
            {
                throw BridgeException.BadField("lines.quantity", "数量必须大于 0");
            }
            StockUnits.RequireSix(qty, "lines.quantity", "quantity");
            return qty;
        }

        static decimal Rate(string text)
        {
            decimal rate = Num(text);
            if (rate <= 0m)
            {
                return 1m;
            }
            return rate;
        }

        // 来源表头（币种 cexch_name、汇率 nflat）的折算；汇率为空或不大于 0 按 1。
        static CurrencyCalc FxOf(object conn, Dictionary<string, object> head)
        {
            return CurrencyCalc.Of(conn, CoRows.Col(head, "cexch_name"), Rate(CoRows.Col(head, "nflat")));
        }

        static decimal Num(string text)
        {
            decimal value;
            if (!StockUnits.Dec(text, out value))
            {
                return 0m;
            }
            return value;
        }

        static int AsId(object value)
        {
            int id = CoRows.AsId(value);
            if (id > 0)
            {
                return id;
            }
            decimal num;
            if (StockUnits.Dec(Values.Text(value), out num) && num == decimal.Truncate(num) && num > 0m && num <= int.MaxValue)
            {
                return (int)num;
            }
            return 0;
        }

        static object Raw(Dictionary<string, object> map, string name)
        {
            foreach (KeyValuePair<string, object> kv in map)
            {
                if (string.Equals(kv.Key, name, StringComparison.OrdinalIgnoreCase))
                {
                    return kv.Value;
                }
            }
            return null;
        }

        static string Text(Dictionary<string, object> map, string name)
        {
            return Values.Text(Raw(map, name)).Trim();
        }

        static string Or(string value, string fallback)
        {
            if (value != null && value.Length > 0)
            {
                return value;
            }
            return fallback ?? "";
        }

        static string Unknown(int id, string code)
        {
            string msg = "已保存但未能确定单据标识";
            string no = code == null ? "" : code.Trim();
            if (no.Length > 0)
            {
                msg = msg + "，单号 " + no;
            }
            if (id > 0)
            {
                msg = msg + "，标识 " + id.ToString(CultureInfo.InvariantCulture);
            }
            return msg;
        }

        static LineStamp LineOf(object conn, object dom, object row, InLine line)
        {
            LineStamp stamp = new LineStamp();
            stamp.Conn = conn;
            stamp.Dom = dom;
            stamp.Row = row;
            stamp.Line = line;
            stamp.PoId = CoRows.Col(line.Po, "cPOID");
            stamp.HeadRate = CoRows.Col(line.Po, "iTaxRate");
            return stamp;
        }

        sealed class InLine
        {
            public int LineId;
            public decimal Qty;
            public string Batch;
            public string Memo;
            public string Pos;
            public Dictionary<string, object> Po;
            public Dictionary<string, object> Src;
            public Dictionary<string, object> Raw;
        }

        sealed class LineStamp
        {
            public object Conn;
            public object Dom;
            public object Row;
            public InLine Line;
            public string PoId;
            public string HeadRate;
            public CurrencyCalc Fx;
            public int RowNo;
            public List<string> Schema;
        }

    }
}
