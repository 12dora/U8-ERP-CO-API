using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 采购入库单（01）无来源：空模板 zpurrkdhead / zpurrkdtail，cSource=库存，业务类型普通采购，本币。
    // CO 的 Insert / Update 不算价税（u8-notes §4），桥按采购公式补原币、本币各列；汇率固定 1。
    internal static partial class StockDom
    {
        const string PurBusType = "普通采购";

        static readonly HashSet<string> PurHeadNames = new HashSet<string>(StringComparer.Ordinal)
        {
            "cwhcode", "crdcode", "cdepcode", "cpersoncode", "ddate", "cmemo", "cvencode", "cptcode"
        };

        static readonly HashSet<string> PurBodyNames = new HashSet<string>(StringComparer.Ordinal)
        {
            "cinvcode", "iquantity", "inum", "iunitcost", "iprice", "ioricost", "ioritaxcost", "itaxrate", "cbatch", "cposition", "cbmemo",
            "dmadedate", "dvdate", "imassdate", "cmassunit", "cassunit", "iinvexchrate"
        };

        internal static bool PurType(VoucherKind kind)
        {
            return kind != null && kind.StType == "01";
        }

        static bool PurField(bool head, string low)
        {
            if (head)
            {
                return PurHeadNames.Contains(low) || Span(low, "cdefine", 1, 16);
            }
            if (PurBodyNames.Contains(low) || StockProject.IsKey(low) || Span(low, "cfree", 1, 10))
            {
                return true;
            }
            return Span(low, "cdefine", 22, 37);
        }

        internal static IEnumerable<string> PurMetaNames()
        {
            List<string> all = new List<string>(PurHeadNames);
            all.AddRange(PurBodyNames);
            return all;
        }

        static object PurHead(WorkContext ctx, VoucherKind kind, Dictionary<string, object> fields, string maker, string billDate)
        {
            if (fields == null)
            {
                throw new BridgeException(400, "bad_request", "缺少表头");
            }
            object conn = ctx.Conn;
            StockPurIn.HeadInfo info = StockPurIn.CheckHead(ctx, fields);
            List<string> names;
            object dom = SchemaDom(conn, TemplateSql(HeadView(kind), "m"), out names);
            try
            {
                RequireEdit(names);
                Dictionary<string, string> row = RowMap();
                Overlay(names, row, fields, kind, "head");
                PurFixed(names, row, info, maker, MetaFieldsVt.Stamp(conn, kind));
                PutMissing(names, row, "crdcode", info.RdCode);
                PutMissing(names, row, "cptcode", info.PtCode);
                PutMissing(names, row, "ddate", billDate);
                // 表头税率只作缺省展示，取供应商税率；行税率另算。未覆盖：U8 是否要求表头税率。
                PutMissing(names, row, "itaxrate", info.TaxRate);
                StockCall.AppendRow(dom, row);
                object keep = dom;
                dom = null;
                return keep;
            }
            finally
            {
                ComUtil.Final(dom);
            }
        }

        static void PurFixed(List<string> names, Dictionary<string, string> row, StockPurIn.HeadInfo info, string maker,
            string vt)
        {
            Put(names, row, "editprop", "A");
            Put(names, row, "cvouchtype", "01");
            Put(names, row, "cbustype", PurBusType);
            Put(names, row, "csource", "库存");
            Put(names, row, "brdflag", "1");
            Put(names, row, "vt_id", vt);
            Put(names, row, "iverifystate", "0");
            Put(names, row, "iswfcontrolled", "0");
            Put(names, row, "bredvouch", "0");
            Put(names, row, "bpufirst", "0");
            Put(names, row, "biafirst", "0");
            Put(names, row, "cexch_name", info.Exch);
            Put(names, row, "iexchrate", "1");
            Put(names, row, "cmaker", maker ?? "");
            Put(names, row, "id", "");
            Put(names, row, "ccode", "");
        }

        static object PurBody(object conn, VoucherKind kind, object[] lines)
        {
            RequireLines(lines);
            List<string> names;
            object dom = SchemaDom(conn, TemplateSql(ViewName("01", false), "d"), out names);
            try
            {
                RequireEdit(names);
                CurrencyCalc fx = PurFx(conn);
                for (int i = 0; i < lines.Length; i++)
                {
                    Dictionary<string, string> row = PurRow(names, i + 1);
                    PurLine(conn, names, row, lines[i], kind, fx);
                    StockCall.AppendRow(dom, row);
                }
                object keep = dom;
                dom = null;
                return keep;
            }
            finally
            {
                ComUtil.Final(dom);
            }
        }

        // 本单固定本币、汇率 1，只取账套的单价位数。
        static CurrencyCalc PurFx(object conn)
        {
            return CurrencyCalc.Of(conn, null, 1m);
        }

        static Dictionary<string, string> PurRow(List<string> names, int rowNo)
        {
            Dictionary<string, string> row = RowMap();
            Put(names, row, "editprop", "A");
            Put(names, row, "autoid", "");
            Put(names, row, "bcosting", "1");
            Put(names, row, "irowno", rowNo.ToString(CultureInfo.InvariantCulture));
            return row;
        }

        static void PurLine(object conn, List<string> names, Dictionary<string, string> row, object raw, VoucherKind kind,
            CurrencyCalc fx)
        {
            Dictionary<string, object> line = raw as Dictionary<string, object>;
            if (line == null)
            {
                throw new BridgeException(400, "bad_request", "表体行不是对象");
            }
            StockPurIn.InvInfo inv = StockPurIn.CheckLine(conn, line);
            Overlay(names, row, line, kind, "lines");
            Put(names, row, "editprop", "A");
            PurDefaults(names, row, inv);
            PurPrice price = PurPriceOf(delegate(string name) { return CellOf(row, name); }, line, false);
            Dictionary<string, string> amt = PurAmounts(price, fx);
            if (amt != null)
            {
                foreach (KeyValuePair<string, string> kv in amt)
                {
                    Put(names, row, kv.Key, kv.Value);
                }
            }
            StockUnits.Apply(conn, names, row, "iQuantity", "iNum", false);
        }

        static void PurDefaults(List<string> names, Dictionary<string, string> row, StockPurIn.InvInfo inv)
        {
            if (inv == null)
            {
                return;
            }
            PutMissing(names, row, "itaxrate", inv.TaxRate);
            if (inv.Quality)
            {
                PutMissing(names, row, "imassdate", inv.MassDate);
                PutMissing(names, row, "cmassunit", inv.MassUnit);
            }
        }

        // 修改：行被改动或新增后按行上现值重算税价；税率、保质期缺省取存货档案。
        internal static void PurTouch(object conn, object dom, object row, Dictionary<string, object> fields,
            List<string> schema)
        {
            if (!PurRepriced(fields))
            {
                return;
            }
            StockPurIn.InvInfo inv = StockPurIn.InvOf(conn, DomRows.Get(row, "cInvCode"));
            if (inv != null && DomRows.Get(row, "iTaxRate").Trim().Length == 0 && inv.TaxRate.Length > 0)
            {
                SetCell(dom, row, "iTaxRate", inv.TaxRate, schema);
            }
            if (inv != null && inv.Quality)
            {
                PurDomMissing(dom, row, "iMassDate", inv.MassDate, schema);
                PurDomMissing(dom, row, "cMassUnit", inv.MassUnit, schema);
            }
            PurPrice price = PurPriceOf(delegate(string name) { return DomRows.Get(row, name); }, fields, true);
            if (price == null)
            {
                return;
            }
            foreach (KeyValuePair<string, string> kv in PurAmounts(price, PurFx(conn)))
            {
                SetCell(dom, row, kv.Key, kv.Value, schema);
            }
        }

        // 只改备注、自定义项等时不动已有税价；新增行必带数量，总会重算。键清单归 PuPriceOverride 单一属主。
        internal static bool PurRepriced(Dictionary<string, object> fields)
        {
            return StockPurIn.Sent(fields, "iquantity") || PuPriceOverride.AnySent(fields, true, true);
        }

        static void PurDomMissing(object dom, object row, string name, string value, List<string> schema)
        {
            if (value == null || value.Length == 0 || DomRows.Get(row, name).Trim().Length > 0)
            {
                return;
            }
            SetCell(dom, row, name, value, schema);
        }

        // 单价口径：本次送了含税单价用含税；送了无税单价用无税；只送了金额按金额反算；
        // 都没送时（修改改数量或税率）沿用行上的 btaxcost 口径。没有单价则不算。
        static PurPrice PurPriceOf(Func<string, string> get, Dictionary<string, object> sent, bool keep)
        {
            PurPrice p = new PurPrice();
            if (!StockUnits.Dec(get("iQuantity"), out p.Qty) || p.Qty == 0m)
            {
                return null;
            }
            bool hasRate = StockUnits.Dec(get("iTaxRate"), out p.RatePct);
            p.Mode = PurModeOf(get, sent, keep);
            if (keep)
            {
                p.HasKeepTax = true;
                p.KeepTax = Values.Flag(get("bTaxCost"));
            }
            if (!PurPriceValue(get, p))
            {
                return null;
            }
            if (!hasRate)
            {
                throw new BridgeException(400, "bad_request", "存货没有缺省税率，请填写 itaxrate");
            }
            return p;
        }

        static int PurModeOf(Func<string, string> get, Dictionary<string, object> sent, bool keep)
        {
            if (StockPurIn.Given(sent, "ioritaxcost"))
            {
                return 1;
            }
            if (StockPurIn.Given(sent, "ioricost"))
            {
                return 4;
            }
            if (StockPurIn.Given(sent, "iunitcost"))
            {
                return 2;
            }
            if (StockPurIn.Given(sent, "iprice"))
            {
                return 3;
            }
            return keep ? (Values.Flag(get("bTaxCost")) ? 1 : 2) : 0;
        }

        static bool PurPriceValue(Func<string, string> get, PurPrice p)
        {
            string key = p.Mode == 1 ? "iOriTaxCost"
                : p.Mode == 2 ? "iUnitCost"
                : p.Mode == 3 ? "iPrice"
                : p.Mode == 4 ? "iOriCost"
                : null;
            if (key == null)
            {
                return false;
            }
            decimal value;
            if (!StockUnits.Dec(get(key), out value))
            {
                return false;
            }
            p.Value = value;
            return true;
        }

        // 采购公式（u8-notes §4 采购）见 CurrencyCalc.FromPrice；只给金额时按金额反算单价，金额照给定值。本币 = 原币（汇率 1）。
        static Dictionary<string, string> PurAmounts(PurPrice p, CurrencyCalc fx)
        {
            if (p == null)
            {
                return null;
            }
            decimal r = p.RatePct / 100m;
            if (p.Mode != 3)
            {
                return PurCells(p, fx.FromPrice(p.Qty, p.Value, p.Mode == 1, r), fx);
            }
            PriceLine line = new PriceLine();
            line.Unit = fx.Price(p.Value / p.Qty);
            line.Net = CurrencyCalc.Money(p.Value);
            line.Sum = line.Net + CurrencyCalc.Money(line.Net * r);
            line.TaxPrice = fx.Price(line.Unit * (1m + r));
            return PurCells(p, line, fx);
        }

        static Dictionary<string, string> PurCells(PurPrice p, PriceLine line, CurrencyCalc fx)
        {
            Dictionary<string, string> amt = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            amt["iTaxRate"] = p.RatePct.ToString("0.####", CultureInfo.InvariantCulture);
            amt["bTaxCost"] = p.HasKeepTax ? (p.KeepTax ? "1" : "0") : (p.Mode == 1 ? "1" : "0");
            amt["iOriTaxCost"] = fx.PriceText(line.TaxPrice);
            amt["iOriCost"] = fx.PriceText(line.Unit);
            amt["iOriMoney"] = StockUnits.Money(line.Net);
            amt["iOriTaxPrice"] = StockUnits.Money(line.Tax);
            amt["ioriSum"] = StockUnits.Money(line.Sum);
            amt["iUnitCost"] = fx.PriceText(line.Unit);
            amt["iPrice"] = StockUnits.Money(line.Net);
            amt["iTaxPrice"] = StockUnits.Money(line.Tax);
            amt["iSum"] = StockUnits.Money(line.Sum);
            return amt;
        }

        sealed class PurPrice
        {
            public decimal Qty;
            public decimal RatePct;
            public decimal Value;
            // 1 含税单价，2 无税单价，3 无税金额，4 原币无税单价。
            public int Mode;
            public bool HasKeepTax;
            public bool KeepTax;
        }
    }
}
