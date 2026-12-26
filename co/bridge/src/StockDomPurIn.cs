using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 采购入库单（01）无来源：空模板 zpurrkdhead / zpurrkdtail，cSource=库存，业务类型普通采购，本币。
    // CO 的 Insert / Update 不算价税（u8-notes §4），桥按采购公式补原币、本币各列；新增汇率固定 1，修改用单据表头的币种和汇率。
    internal static partial class StockDom
    {
        const string PurBusType = "普通采购";
        const string PurFxSql = "select cExch_Name, convert(varchar(40), convert(decimal(28,10), iExchRate)) as rate from RdRecord01 where ID=?";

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

        sealed class PurRun
        {
            public VoucherKind Kind;
            public CurrencyCalc Fx;
            public bool Red;
        }

        // 红字退库的表体：保质期日期不由请求必填，按结存带（StockLotDates）。
        internal static object RedPurBody(object conn, VoucherKind kind, object[] lines)
        {
            return PurBody(conn, kind, lines, true);
        }

        static object PurBody(object conn, VoucherKind kind, object[] lines, bool red)
        {
            RequireLines(lines);
            List<string> names;
            object dom = SchemaDom(conn, TemplateSql(ViewName("01", false), "d"), out names);
            try
            {
                RequireEdit(names);
                PurRun run = new PurRun();
                run.Kind = kind;
                run.Fx = PurFx(conn);
                run.Red = red;
                for (int i = 0; i < lines.Length; i++)
                {
                    Dictionary<string, string> row = PurRow(names, i + 1);
                    PurLine(conn, names, row, lines[i], run);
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

        // 新增的单据固定本币、汇率 1，只取账套的单价位数。
        static CurrencyCalc PurFx(object conn)
        {
            return CurrencyCalc.Of(conn, null, 1m);
        }

        // 修改：行所属入库单表头的币种和汇率（修改不改这两项）；没有汇率按 1。
        static CurrencyCalc PurFxOf(object conn, object row)
        {
            Dictionary<string, object> head = Rows.One(conn, PurFxSql, new object[] { DomRows.IntOf(row, "ID") });
            if (head == null)
            {
                throw new BridgeException(409, "state_mismatch", "单据已被修改，请重新读取");
            }
            decimal rate;
            bool given = StockUnits.Dec(CoRows.Col(head, "rate"), out rate) && rate > 0m;
            return CurrencyCalc.Of(conn, CoRows.Col(head, "cExch_Name"), given ? rate : 1m);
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

        static void PurLine(object conn, List<string> names, Dictionary<string, string> row, object raw, PurRun run)
        {
            Dictionary<string, object> line = raw as Dictionary<string, object>;
            if (line == null)
            {
                throw new BridgeException(400, "bad_request", "表体行不是对象");
            }
            StockPurIn.InvInfo inv = StockPurIn.CheckLine(conn, line, run.Red);
            Overlay(names, row, line, run.Kind, "lines");
            Put(names, row, "editprop", "A");
            PurDefaults(names, row, inv, run.Red);
            Dictionary<string, string> amt = PurAmounts(delegate(string name) { return CellOf(row, name); }, line, false, run.Fx);
            if (amt != null)
            {
                foreach (KeyValuePair<string, string> kv in amt)
                {
                    Put(names, row, kv.Key, kv.Value);
                }
            }
            StockUnits.Apply(conn, names, row, "iQuantity", "iNum", false);
        }

        static void PurDefaults(List<string> names, Dictionary<string, string> row, StockPurIn.InvInfo inv, bool red)
        {
            if (inv == null)
            {
                return;
            }
            PutMissing(names, row, "itaxrate", inv.TaxRate);
            if (!red)
            {
                ShelfDefaults(inv, delegate(string name, string value) { PutMissing(names, row, name, value); });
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
            ShelfDefaults(dom, row, inv, schema);
            Dictionary<string, string> amt = PurAmounts(delegate(string name) { return DomRows.Get(row, name); }, fields, true,
                PurFxOf(conn, row));
            if (amt == null)
            {
                return;
            }
            foreach (KeyValuePair<string, string> kv in amt)
            {
                SetCell(dom, row, kv.Key, kv.Value, schema);
            }
        }

        // 入库方向：保质期存货的保质期和单位缺省取存货档案。
        internal static void PurShelfDefaults(object conn, object dom, object row, List<string> schema)
        {
            ShelfDefaults(dom, row, StockPurIn.InvOf(conn, DomRows.Get(row, "cInvCode")), schema);
        }

        static void ShelfDefaults(object dom, object row, StockPurIn.InvInfo inv, List<string> schema)
        {
            ShelfDefaults(inv, delegate(string name, string value) { PurDomMissing(dom, row, name, value, schema); });
        }

        // 保质期和单位缺省取存货档案的唯一写法（DOM 行、待建单据行、期初导入标签共用）：fill 只补行上还没有的值。
        internal static void ShelfDefaults(StockPurIn.InvInfo inv, Action<string, string> fill)
        {
            if (inv != null && inv.Quality)
            {
                fill("iMassDate", inv.MassDate);
                fill("cMassUnit", inv.MassUnit);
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
        static PurPrice PurPriceOf(Func<string, string> get, Dictionary<string, object> sent, bool keep, CurrencyCalc fx)
        {
            PurPrice p = new PurPrice();
            if (!StockUnits.Dec(get("iQuantity"), out p.Qty) || p.Qty == 0m)
            {
                return null;
            }
            bool hasRate = StockUnits.Dec(get("iTaxRate"), out p.RatePct);
            p.RatePct = StockUnits.TaxRate(p.RatePct);
            p.Mode = PurModeOf(sent);
            if (p.Mode == 0 && keep)
            {
                p.Mode = PurKeptMode(get, fx);
                p.HomeUnit = get("iUnitCost");
            }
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

        static int PurModeOf(Dictionary<string, object> sent)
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
            return 0;
        }

        // 沿用行上的口径：含税取原币含税单价；无税取无税单价，汇率不是 1 且行上有原币单价时以原币为准，避免本币单价往返折算。
        static int PurKeptMode(Func<string, string> get, CurrencyCalc fx)
        {
            if (Values.Flag(get("bTaxCost")))
            {
                return 1;
            }
            decimal own;
            return fx.Rate != 1m && StockUnits.Dec(get("iOriCost"), out own) ? 4 : 2;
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

        // 一行的税率、单价和金额（原币、本币），键是表体列名；没有数量或单价时 null。get 读行上现值，sent 是本次请求的字段，
        // keep 为修改已有行。数量为负（红字）时金额为负、单价为正。
        internal static Dictionary<string, string> PurAmounts(Func<string, string> get, Dictionary<string, object> sent, bool keep,
            CurrencyCalc fx)
        {
            PurPrice p = PurPriceOf(get, sent, keep, fx);
            if (p == null)
            {
                return null;
            }
            decimal r = p.RatePct / 100m;
            if (p.Mode == 3)
            {
                // 给的是本币无税金额：红字也填正数。本币照给定值，原币折算。
                decimal net = p.Qty < 0m ? -Math.Abs(p.Value) : p.Value;
                return PurCells(p, fx, PurOfMoney(fx, fx.ToForeign(net), p.Qty, r), PurOfMoney(fx, net, p.Qty, r));
            }
            decimal price = p.Mode == 2 && fx.Rate != 1m ? fx.Price(fx.ToForeign(p.Value)) : p.Value;
            PriceLine line = fx.FromPrice(p.Qty, price, p.Mode == 1, r);
            PriceLine home = fx.HomeOf(line);
            home.Unit = p.Mode == 2 ? p.Value : PurHomeUnit(p, fx, line.Unit);
            return PurCells(p, fx, line, home);
        }

        // 本次没给单价时，行上本币单价折成原币仍是这个原币单价就照留（原币单价按小数位舍入过，反算会有差）；其余按汇率折算。
        static decimal PurHomeUnit(PurPrice p, CurrencyCalc fx, decimal foreign)
        {
            decimal now;
            bool kept = StockUnits.Dec(p.HomeUnit, out now) && fx.Price(fx.ToForeign(now)) == fx.Price(foreign);
            return kept ? now : fx.ToHome(foreign);
        }

        // 只给金额时按金额反算单价，金额照给定值；其余按采购公式（CurrencyCalc.FromPrice）。
        static PriceLine PurOfMoney(CurrencyCalc fx, decimal net, decimal qty, decimal r)
        {
            PriceLine line = new PriceLine();
            line.Unit = fx.Price(net / qty);
            line.Net = CurrencyCalc.Money(net);
            line.Sum = line.Net + CurrencyCalc.Money(line.Net * r);
            line.TaxPrice = fx.Price(line.Unit * (1m + r));
            return line;
        }

        static Dictionary<string, string> PurCells(PurPrice p, CurrencyCalc fx, PriceLine line, PriceLine home)
        {
            Dictionary<string, string> amt = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            amt["iTaxRate"] = p.RatePct.ToString("0.####", CultureInfo.InvariantCulture);
            amt["bTaxCost"] = p.HasKeepTax ? (p.KeepTax ? "1" : "0") : (p.Mode == 1 ? "1" : "0");
            amt["iOriTaxCost"] = fx.PriceText(line.TaxPrice);
            amt["iOriCost"] = fx.PriceText(line.Unit);
            amt["iOriMoney"] = StockUnits.Money(line.Net);
            amt["iOriTaxPrice"] = StockUnits.Money(line.Tax);
            amt["ioriSum"] = StockUnits.Money(line.Sum);
            amt["iUnitCost"] = fx.PriceText(home.Unit);
            amt["iPrice"] = StockUnits.Money(home.Net);
            amt["iTaxPrice"] = StockUnits.Money(home.Tax);
            amt["iSum"] = StockUnits.Money(home.Sum);
            return amt;
        }

        sealed class PurPrice
        {
            public decimal Qty;
            public decimal RatePct;
            public decimal Value;
            // 1 含税单价，2 无税单价，3 无税金额，4 原币无税单价。
            public int Mode;
            // 沿用行上单价口径时行上现有的本币单价；本次给了单价为 null。
            public string HomeUnit;
            public bool HasKeepTax;
            public bool KeepTax;
        }
    }
}
