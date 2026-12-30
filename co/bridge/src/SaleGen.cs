using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 发货单 ← 销售订单，销售发票 ← 发货单。参照视图是 U8 客户端生单用的。
    // 退货单 ← 销售订单（SaleReturnSo.cs）共用发货单的构造：卡片 03 模板、负数量、表头 breturnflag=1，保存走 SaveReturn。
    internal static partial class SaleGen
    {
        const string HeadSql = "select cSOCode, cVerifier, cCloser from SO_SOMain where ID=?";
        const string BodySql = "select iSOsID, cInvCode, iQuantity, iFHQuantity, cSCloser, iRowNo from SO_SODetails where ID=?";
        const string RefHead = "select * from sale_RefSOVouch_T where id=?";
        const string RefBody = "select * from sale_RefSOVouch_B where isosid=?";
        internal const string HeadSkip = SaStamp.Cols + ",id,dlid,cdlcode,ufts,cmaker,cverifier,dverifydate,ivtid,cvouchtype,ddate,"
            + "editprop,cmemo,ccloser,iswfcontrolled,iverifystate,corufts,csocode,cchanger,iprintcount,csysbarcode";
        internal const string BodySkip = "autoid,dlid,idlsid,id,editprop,ufts,corufts,cbsysbarcode,ifhquantity,ifhnum,"
            + "ifhmoney,ikpquantity,ikpnum,ikpmoney,foutquantity,cscloser";
        // 白名单里的编号族记号：表头扩展自定义项 chdefineN、表体扩展自定义项 cbdefineN（N = 1–99，不带前导零）。
        // 请求字段先转小写再比，不会与记号字面相等。
        const string HeadExtra = "chdefineN";
        const string LineExtra = "cbdefineN";
        // 发货单表头的 caddcode、cdefine1–16 和 chdefineN 是核对字段，保存后回读（SalePins）。
        const string HeadKeys = "ddate,cmemo,cwhcode,cdepcode,cpersoncode,cshipaddress,caddcode," + HeadExtra;
        // 表体扩展自定义项 cbdefineN（DispatchLists_extradefine）不进 DOM，SalePins 保存后补写并回读；另收销售单位 cunitid 和单价 / 税率 / 折扣覆盖（BodyCheck 重算）。
        const string LineKeys = "cwhcode,cbatch,dmadedate,dvdate,cunitid,cmemo," + SaleEditMore.PriceCsv + "," + LineExtra;
        const string InvHeadKeys = "cvouchtype,ddate,cmemo";
        const string InvLineKeys = "cmemo";
        // 参照退货单的红字发票表体另收表体扩展自定义项 cbdefineN（SaleBillVouchs_extradefine），不收 isum。
        const string InvRedLineKeys = InvLineKeys + "," + LineExtra;
        // 蓝字发票参照发货单另收价税合计 isum（SaleGenInvBlue）和表体扩展自定义项 cbdefineN（SaleBillVouchs_extradefine）。
        const string InvBlueLineKeys = "cmemo,isum," + LineExtra;
        const string DispHeadSql = "select cDLCode, cSOCode, cVerifier, cVouchType, bReturnFlag, cCloser, bFirst "
            + "from DispatchList where DLID=?";
        // 可开票余量（唯一属主见 SaleGenInvRed.cs 的 InvoiceRemain）：蓝字 = iQuantity - iSettleQuantity - fretqtywkp；红字 = iQuantity - iSettleQuantity（负数）。
        const string DispLineSql = "select iDLsID, iSOsID, iQuantity, isnull(iSum,0) as iSum, cSCloser, "
            + "isnull(iSettleQuantity,0) as iSettleQuantity, isnull(fretqtywkp,0) as fretqtywkp from DispatchLists where DLID=?";
        const string InvRefHead = "select * from Sales_FHD_T where dlid=?";
        const string InvRefBody = "select * from Sales_FHD_W where idlsid=?";
        internal const string InvHeadSkip = SaStamp.Cols + ",sbvid,csbvcode,dlid,cdlcode,ufts,cmaker,cverifier,cchecker,dverifydate,ivtid,"
            + "cvouchtype,ddate,editprop,cmemo,ccloser,iswfcontrolled,iverifystate,corufts,csocode,bfirst,cinvalider";
        internal const string InvBodySkip = "autoid,sbvid,dlid,editprop,ufts,corufts,cbsysbarcode,isettlequantity,isettlenum,"
            + "foutquantity,foutnum,fsalecost,fsaleprice,ikpquantity,ikpnum,ikpmoney,cbdlcode";
        static readonly string[] Amounts = new string[] {
            "imoney", "itax", "isum", "inatmoney", "inattax", "inatsum", "idiscount", "inatdiscount"
        };

        public static ApiResult Dispatch(WorkContext ctx, VoucherKind kind, int sourceId, Dictionary<string, object> head, object[] lines)
        {
            if (kind == null || kind.Name != "dispatch")
            {
                throw new BridgeException(400, "bad_request", "该单据类型不支持生单");
            }
            if (head == null)
            {
                head = new Dictionary<string, object>();
            }
            // 单张的 id + lines 是一个来源；sources 是多张（GenSources），走同一条路径。
            GenSource[] sources = GenSources.Of(ctx.Item, sourceId, lines);
            int total = GenSources.LineCount(sources);
            if (total < 1 || total > LineCap.MaxLines)
            {
                throw BridgeException.BadField("lines", LineCap.Between(1));
            }
            CheckKeys(head, true, HeadKeys, false);
            SaleCredit.CheckHeadDate(TextOf(head, "ddate"));
            string soCode;
            ShipLine[] plan = PlanOrders(ctx, sources, out soCode);
            HeadFill fill = HeadFillOf(null, null, head, soCode, null);
            fill.Before = LockOrders(ctx.Item, sources, plan);
            return GenSources.WithIds(ctx.Item, Build(ctx, kind, sources[0].Id, plan, fill));
        }

        public static ApiResult Invoice(WorkContext ctx, VoucherKind kind, int sourceId, Dictionary<string, object> head, object[] lines)
        {
            if (kind == null || kind.Name != "sale_invoice")
            {
                throw new BridgeException(400, "bad_request", "该单据类型不支持生单");
            }
            if (head == null)
            {
                head = new Dictionary<string, object>();
            }
            // 单张的 id + lines 是一个来源；sources 是多张（GenSources），走同一条路径。
            GenSource[] sources = GenSources.Of(ctx.Item, sourceId, lines);
            int total = GenSources.LineCount(sources);
            if (total < 1 || total > LineCap.MaxLines)
            {
                throw BridgeException.BadField("lines", LineCap.Between(1));
            }
            CheckKeys(head, true, InvBlueHeadKeys, false);
            SaleCredit.CheckHeadDate(TextOf(head, "ddate"));
            InvHead want = Want(head);
            bool multi = ctx.Item != null && ctx.Item.GenSources != null;
            ShipLine[] plan = PlanInvoices(ctx.Conn, ctx.Item, sources, want, multi);
            object rate = RawKey(head, SaleInvRate.Key);
            if (rate != null)
            {
                want.Rate = SaleInvRate.Of(rate, want.Currency, ctx.HomeCurrency);
                CurrencyCalc.RequireMultiply(ctx.Conn, want.Currency);
            }
            return BuildInvoice(ctx, kind, sources, head, want, plan);
        }

        // fill 带请求表头、订单号；fill.Red 非空时是退货单参照销售订单（卡片按 kind.SaCard 取 03，VT 按 kind.SaVt 取 10）。
        static ApiResult Build(WorkContext ctx, VoucherKind kind, int sourceId, ShipLine[] plan, HeadFill fill)
        {
            RetJob red = fill.Red;
            object srcHead = null;
            object sys = null;
            object co = null;
            object[] doms = new object[2];
            try
            {
                // 核对字段：收货地址须属于订单客户，列存在、类型长度按列目录；保存后回读（SalePins）。
                fill.Pins = red != null ? null : SalePins.ForDispatch(ctx.Conn, LoginDate(ctx), sourceId, fill.Head, SoPinLines(ctx.Item, plan),
                    MultiSource(ctx.Item));
                if (fill.Pins != null)
                {
                    fill.Pins.BeforeSave = fill.Before;
                }
                srcHead = LoadRef(ctx.Conn, RefHead, sourceId, "参照视图没有该销售订单");
                SaSession.OpenSa(ctx.Conn, ctx.Session.Login, SaSession.SaVt(kind), out sys, out co);
                string card = kind.SaCard == null || kind.SaCard.Length == 0 ? "01" : kind.SaCard;
                SoDom.Templates(co, ctx.Conn, card, ctx.Item, doms);
                fill.Sys = sys;
                fill.SrcHead = srcHead;
                fill.Card = card;
                fill.SoCode = FillHead(ctx, doms, fill);
                FillLines(ctx, co, doms, fill, plan);
                string code;
                int id = red != null ? SaveReturn(red, co, doms, out code)
                    : SoSave.SaveDispatch(ctx, co, doms, fill.Pins, out code);
                return AfterSave(ctx, kind, id, code, Echo("sale_order", sourceId));
            }
            finally
            {
                ComUtil.Final(srcHead);
                SaSession.Release(sys, co, doms);
            }
        }

        static string FillHead(WorkContext ctx, object[] doms, HeadFill fill)
        {
            DropExtra(doms[0]);
            object row = OneRow(doms[0]);
            List<object> srcRows = DomRows.RowsOf(fill.SrcHead);
            if (srcRows.Count < 1)
            {
                throw new BridgeException(409, "state_mismatch", "参照视图没有该销售订单");
            }
            string code = fill.SoCode;
            if (code.Length == 0)
            {
                code = DomRows.Get(srcRows[0], "csocode").Trim();
            }
            DomRows.CopyInto(doms[0], row, srcRows[0], fill.Red != null ? HeadSkip
                : SaleParityProfile.SkipCsvFor(ctx, SaleParityProfile.RouteDispatchFromOrder, true, HeadSkip));
            MarkGenPins(doms, fill.Pins);
            // 表头仓库只作表体缺省，不写进发货单表头。
            ApplyFields(doms[0], row, fill.Head, true, true, fill.Pins);
            string dispDate = TextOf(fill.Head, "ddate");
            if (dispDate.Length == 0)
            {
                dispDate = LoginDate(ctx);
                DomRows.Set(doms[0], row, "ddate", dispDate);
            }
            // 发货单与退货单的立账字段按订单的收付款协议定（退货单以自己的单据日期起算）。
            SaleCredit.ApplyDispatch(ctx, doms[0], row, dispDate);
            DomRows.Set(doms[0], row, "cvouchtype", "05");
            if (code.Length > 0)
            {
                DomRows.Set(doms[0], row, "csocode", code);
            }
            DomRows.Set(doms[0], row, "breturnflag", fill.Red == null ? "0" : "1");
            if (fill.Red != null)
            {
                DomRows.Set(doms[0], row, "bneedbill", fill.Red.Invoiced ? "1" : "0");
            }
            DomRows.Set(doms[0], row, "editprop", "A");
            DomRows.Set(doms[0], row, "cMaker", User(ctx));
            SoSave.Stamp(ctx, fill.Sys, doms[0], fill.Card);
            return code;
        }

        static void MarkGenPins(object[] doms, SalePins pins)
        {
            if (pins == null || pins.Items.Count == 0)
            {
                return;
            }
            List<string> schema = null;
            List<string> bodySchema = null;
            pins.MarkDom(
                delegate(string name) { return InSchema(schema ?? (schema = DomRows.Schema(doms[0])), name); },
                delegate(string name) { return InSchema(bodySchema ?? (bodySchema = DomRows.Schema(doms[1])), name); });
        }

        // 退货单（head.Red 非空）的行数量与金额取负，不挂原发货行。
        static void FillLines(WorkContext ctx, object co, object[] doms, HeadFill head, ShipLine[] plan)
        {
            DropAll(doms[1]);
            LineFill fill = LineFillOf(co, head.Head, head.SoCode);
            fill.Sign = head.Red == null ? 1m : -1m;
            for (int i = 0; i < plan.Length; i++)
            {
                try
                {
                    FillLine(ctx, doms, fill, plan[i], i);
                }
                catch (BridgeException ex)
                {
                    // 请求用 sources 时 field 补上 sources.<i>.lines.<j>；单张来源的错误原样抛出。
                    if (MultiSource(ctx.Item))
                    {
                        GenSources.AtRow(ctx.Item, ex, i);
                    }
                    throw;
                }
            }
        }

        static void FillLine(WorkContext ctx, object[] doms, LineFill fill, ShipLine line, int index)
        {
            object src = null;
            try
            {
                src = LoadRef(ctx.Conn, RefBody, line.LineId, "参照视图没有该销售订单行");
                List<object> srcRows = DomRows.RowsOf(src);
                if (srcRows.Count < 1)
                {
                    throw new BridgeException(409, "state_mismatch", "参照视图没有该销售订单行");
                }
                string orderNo = DomRows.Get(srcRows[0], "irowno").Trim();
                if (orderNo.Length == 0)
                {
                    orderNo = line.OrderRow;
                }
                string code = string.IsNullOrEmpty(line.SoCode) ? fill.SoCode : line.SoCode;
                if (code.Length == 0)
                {
                    code = DomRows.Get(srcRows[0], "csocode").Trim();
                }
                object dst = DomRows.AddRow(doms[1]);
                int at = DomRows.RowsOf(doms[1]).Count - 1;
                DomRows.CopyInto(doms[1], dst, srcRows[0], fill.Sign < 0m ? BodySkip
                    : SaleParityProfile.SkipCsvFor(ctx, SaleParityProfile.RouteDispatchFromOrder, false, BodySkip));
                string unitPath = !string.IsNullOrEmpty(line.UnitPath) ? line.UnitPath
                    : (MultiSource(ctx.Item) ? "lines.cunitid" : FieldPath.Join(FieldPath.Item("lines", index), "cunitid"));
                SoUnits.ApplyRowUnit(ctx.Conn, doms[1], dst, TextOf(line.Fields, "cunitid"), unitPath, null);
                ScaleSigned(doms[1], dst, fill.Sign, line.Qty);
                SaleTaxFlag.Keep(ctx, doms[1], dst);
                // 请求用 sources 时 U8 拒绝重算就 409，不带着按比例缩放的金额去保存；单张的 id + lines 照旧只记审计。
                string msg = SaleCalc.Check(fill.Co, doms[0], doms[1], dst, "iquantity", MultiSource(ctx.Item));
                if (msg.Length > 0)
                {
                    CoRows.Note(ctx.Item, "BodyCheck " + msg);
                }
                object row = At(doms[1], at);
                Dictionary<string, object> rest = SaleEditMore.ApplyGenPrices(fill.Co, doms, row, line.Fields, fill.Sign < 0m);
                row = At(doms[1], at);
                ApplyFields(doms[1], row, SalePins.DomOnly(SalePins.Dispatch, rest), false);
                string wh = Warehouse(line.Fields, fill.Head, row);
                if (wh.Length == 0)
                {
                    throw BridgeException.BadField("lines.cwhcode", "必须指定仓库");
                }
                DomRows.Set(doms[1], row, "cwhcode", wh);
                StockLotDates.Shipment(ctx.Conn, doms[1], row, wh, line.Fields);
                DomRows.Set(doms[1], row, "isosid", line.LineId.ToString(CultureInfo.InvariantCulture));
                MarkOrder(doms[1], row, code, orderNo);
                DomRows.Set(doms[1], row, "irowno", (index + 1).ToString(CultureInfo.InvariantCulture));
                DomRows.Set(doms[1], row, "editprop", "A");
            }
            finally
            {
                ComUtil.Final(src);
            }
        }

        static void MarkOrder(object dom, object row, string code, string orderNo)
        {
            if (code.Length > 0)
            {
                DomRows.Set(dom, row, "csocode", code);
                DomRows.Set(dom, row, "cordercode", code);
            }
            if (orderNo.Length > 0)
            {
                DomRows.Set(dom, row, "iorderrowno", orderNo);
            }
        }

        // 霰弹豁免：发货单和退货单参照销售订单、销售发票参照发货单，照 U8 按本次数量 / 换算率重算件数；退货单参照发货单（ScaleNega）和改单（ScaleTo）按原行件数同比例。
        static void Scale(object dom, object row, decimal qty)
        {
            decimal source = Dec(DomRows.Get(row, "iquantity"));
            DomRows.Set(dom, row, "iquantity", QtyText(qty));
            if (source != 0m)
            {
                decimal ratio = qty / source;
                for (int i = 0; i < Amounts.Length; i++)
                {
                    decimal amount;
                    if (!TryDec(DomRows.Get(row, Amounts[i]), out amount))
                    {
                        continue;
                    }
                    decimal scaled = Math.Round(amount * ratio, 2, MidpointRounding.AwayFromZero);
                    DomRows.Set(dom, row, Amounts[i], scaled.ToString("0.00", CultureInfo.InvariantCulture));
                }
            }
            decimal rate;
            if (TryDec(DomRows.Get(row, "iinvexchrate"), out rate) && rate > 0m)
            {
                DomRows.Set(dom, row, "inum", SoUnits.Pieces(qty, rate));
            }
        }

        // 来源订单已审核、未关闭；返回订单号。sql 是 HeadSql 或加锁的 HeadLockSql。
        static string OpenOrder(object conn, string sql, int sourceId)
        {
            Dictionary<string, object> order = Rows.One(conn, sql, new object[] { sourceId });
            if (order == null)
            {
                throw new BridgeException(404, "not_found", "单据不存在");
            }
            if (CoRows.Col(order, "cVerifier").Length == 0)
            {
                throw new BridgeException(409, "state_mismatch", "单据未审核");
            }
            if (CoRows.Col(order, "cCloser").Length > 0)
            {
                throw new BridgeException(409, "state_mismatch", "单据已关闭");
            }
            return CoRows.Col(order, "cSOCode");
        }

        static ShipLine ReadLine(object raw, Dictionary<int, Dictionary<string, object>> body, Dictionary<int, bool> seen)
        {
            Dictionary<string, object> map = raw as Dictionary<string, object>;
            if (map == null)
            {
                throw BridgeException.BadField("lines", "表体行必须是对象");
            }
            CheckKeys(map, false, LineKeys, true);
            int lineId = CoRows.AsId(RawKey(map, "source_line_id"));
            Dictionary<string, object> src;
            if (lineId <= 0 || !body.TryGetValue(lineId, out src))
            {
                throw BridgeException.BadField("lines.source_line_id", "明细行不存在");
            }
            if (seen.ContainsKey(lineId))
            {
                throw BridgeException.BadField("lines.source_line_id", "明细行重复");
            }
            seen[lineId] = true;
            RefuseClosedLine(src);
            decimal qty = QtyOf(RawKey(map, "quantity"));
            RefuseOverLeft(src, qty);
            ShipLine line = new ShipLine();
            line.LineId = lineId;
            line.Inv = CoRows.Col(src, "cInvCode");
            line.Qty = qty;
            line.OrderRow = CoRows.Col(src, "iRowNo");
            line.Fields = map;
            return line;
        }

        static Dictionary<int, Dictionary<string, object>> IndexLines(object conn, int sourceId)
        {
            return IndexBy(conn, BodySql, sourceId, "iSOsID");
        }

        static Dictionary<int, Dictionary<string, object>> IndexBy(object conn, string sql, int sourceId, string column)
        {
            Dictionary<int, Dictionary<string, object>> body = new Dictionary<int, Dictionary<string, object>>();
            List<Dictionary<string, object>> rows = LineCap.QueryLines(conn, sql, new object[] { sourceId });
            for (int i = 0; i < rows.Count; i++)
            {
                int lineId = CoRows.AsId(CoRows.Col(rows[i], column));
                if (lineId > 0 && !body.ContainsKey(lineId))
                {
                    body[lineId] = rows[i];
                }
            }
            return body;
        }

        static decimal Remain(Dictionary<string, object> row, string used)
        {
            decimal left = Dec(CoRows.Col(row, "iQuantity")) - Dec(CoRows.Col(row, used));
            if (left < 0m)
            {
                return 0m;
            }
            return left;
        }

        static void CheckKeys(Dictionary<string, object> map, bool head, string listed, bool free)
        {
            foreach (KeyValuePair<string, object> pair in map)
            {
                if (!head && Meta(pair.Key))
                {
                    continue;
                }
                if (!Allowed(pair.Key, head, listed, free))
                {
                    throw BridgeException.BadField(FieldPath.Join(FieldPath.Side(head), pair.Key), "不能设置字段 " + pair.Key)
                        .WithHint(FieldPath.WritableHint);
                }
            }
        }

        static void ApplyFields(object dom, object row, Dictionary<string, object> fields, bool head)
        {
            ApplyFields(dom, row, fields, head, false, null);
        }

        // skipWh：发货单表头的 cwhcode 只是行仓库的缺省值。表头字段必须在行集 schema 里，否则不能写上去；
        // 核对字段（pins 非空）中的扩展自定义项和 schema 里没有的列除外，Save 之后由桥写。
        static void ApplyFields(object dom, object row, Dictionary<string, object> fields, bool head, bool skipWh, SalePins pins)
        {
            if (fields == null)
            {
                return;
            }
            List<string> schema = null;
            if (head)
            {
                schema = DomRows.Schema(dom);
            }
            foreach (KeyValuePair<string, object> pair in fields)
            {
                if (SkipField(pair.Key, head, skipWh))
                {
                    continue;
                }
                bool inSchema = !head || InSchema(schema, pair.Key);
                if (OffPin(pins, pair.Key, head, inSchema))
                {
                    continue;
                }
                if (!inSchema)
                {
                    throw BridgeException.BadField(FieldPath.Join("head", pair.Key), "不能设置字段 " + pair.Key);
                }
                string text = Cell(pair.Value);
                if (text == null)
                {
                    continue;
                }
                DomRows.Set(dom, row, pair.Key, text);
            }
        }

        static bool OffPin(SalePins pins, string key, bool head, bool inSchema)
        {
            return head && pins != null && SalePins.OffDom(pins.Kind, key.ToLowerInvariant(), true, inSchema);
        }

        static bool SkipField(string key, bool head, bool skipWh)
        {
            if (!head && (Meta(key) || StockLotDates.StatedKey(key)))
            {
                return true;
            }
            return head && skipWh && Same(key, "cwhcode");
        }

        static bool InSchema(List<string> schema, string key)
        {
            if (schema == null || key == null)
            {
                return false;
            }
            for (int i = 0; i < schema.Count; i++)
            {
                if (string.Equals(schema[i], key, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        static bool Allowed(string key, bool head, string listed, bool free)
        {
            string lower = key == null ? "" : key.ToLowerInvariant();
            if (head)
            {
                return Listed(lower, listed) || Span(lower, "cdefine", 1, 16) || Family(lower, listed, HeadExtra, "chdefine");
            }
            if (Listed(lower, listed) || (free && Span(lower, "cfree", 1, 10)) || Family(lower, listed, LineExtra, "cbdefine"))
            {
                return true;
            }
            return Span(lower, "cdefine", 22, 37);
        }

        // 白名单带编号族记号 mark 时，收 prefix + 1–99。
        static bool Family(string lower, string listed, string mark, string prefix)
        {
            return Listed(mark, listed) && SalePins.DefineNo(lower, prefix, 99) > 0;
        }

        // 红冲蓝字销售发票表体的白名单（同蓝字：收 isum、扩展自定义项）。
        internal static bool RedInvoiceLine(string key)
        {
            return Allowed(key, false, InvBlueLineKeys, false);
        }

        static bool Listed(string key, string csv)
        {
            return ("," + csv + ",").IndexOf("," + key + ",", StringComparison.Ordinal) >= 0;
        }

        static bool Span(string key, string prefix, int from, int to)
        {
            // 列名的序号不带前导零（cdefine01 不是列）。
            if (key.Length <= prefix.Length || !key.StartsWith(prefix, StringComparison.Ordinal) || key[prefix.Length] == '0')
            {
                return false;
            }
            int n;
            if (!int.TryParse(key.Substring(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out n))
            {
                return false;
            }
            return n >= from && n <= to;
        }

        static bool Meta(string key)
        {
            return Same(key, "source_line_id") || Same(key, "quantity");
        }

        static string Warehouse(Dictionary<string, object> line, Dictionary<string, object> head, object row)
        {
            string wh = TextOf(line, "cwhcode");
            if (wh.Length == 0)
            {
                wh = TextOf(head, "cwhcode");
            }
            if (wh.Length == 0)
            {
                wh = DomRows.Get(row, "cwhcode").Trim();
            }
            return wh;
        }
    }
}
