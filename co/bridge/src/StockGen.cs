using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 采购入库参照采购订单行手工 Insert（行上可带货位 cposition，生单前 CheckGenPositions）；可参照多张订单（GenSources），
    // 表头照第一张抄，各行的 cpoid、缺省税率取自己的订单；销售出库参照发货单见 StockGenSalePart。
    internal static partial class StockGen
    {
        const string PoInSource = "采购订单";
        const string DispSql = "select cVouchType, bReturnFlag, cVerifier, cCloser from DispatchList where DLID=?";
        const string RemainSql = "select convert(varchar(40), sum(isnull(iQuantity,0)-isnull(fOutQuantity,0))) from DispatchLists where DLID=?";
        const string PoSql = "select cPOID, cVerifier, cCloser, cVenCode, cDepCode, cPersonCode, cPTCode, cBusType, cexch_name, nflat, iTaxRate from PO_Pomain where POID=?";
        const string LineSql = "select ID, cInvCode, iQuantity, iReceivedQTY, iUnitPrice, iTaxPrice, iPerTaxRate, bTaxCost, cbCloser from PO_Podetails where ID=? and POID=?";
        const string CheckSql = "select bPropertyCheck from Inventory where cInvCode=?";

        public static ApiResult PurchaseIn(WorkContext ctx, VoucherKind kind, int sourceId,
            Dictionary<string, object> head, object[] lines)
        {
            if (head == null)
            {
                head = new Dictionary<string, object>();
            }
            CheckKeys(head, true);
            if (Text(head, "cwhcode").Length == 0)
            {
                throw new BridgeException(400, "bad_request", "必须指定仓库");
            }
            GenSource[] sources = GenSources.Of(ctx.Item, sourceId, lines);
            OneWarehouse(ctx.Item, head, sources);
            Dictionary<string, object> po = null;
            List<InLine> want = new List<InLine>();
            GenSources.Each(ctx.Item, sources, delegate(GenSource one)
            {
                Dictionary<string, object> own = LoadPo(ctx.Conn, one.Id);
                if (po == null)
                {
                    po = own;
                }
                PuGenSame.Of(po).Require(PuGenSame.Of(own), PuGenSame.FirstSource);
                LoadLines(ctx, one, own, want);
            });
            List<string> codes = new List<string>();
            for (int i = 0; i < want.Count; i++)
            {
                codes.Add(want[i].Pos);
            }
            CheckGenPositions(ctx, Text(head, "cwhcode"), codes);
            return InsertIn(ctx, kind, sources, head, po, want);
        }

        static ApiResult InsertIn(WorkContext ctx, VoucherKind kind, GenSource[] sources,
            Dictionary<string, object> head, Dictionary<string, object> po, List<InLine> want)
        {
            object co = null;
            object domH = null;
            object domB = null;
            object pos = null;
            object msg = null;
            try
            {
                domH = Blank(ctx.Conn, true);
                domB = Blank(ctx.Conn, false);
                object row = DomRows.AddRow(domH);
                try
                {
                    StampHead(domH, row, head, po, ctx);
                }
                finally
                {
                    ComUtil.ReleaseOne(row);
                }
                FillBody(ctx.Conn, domB, po, want);
                StockProject.Stamp(ctx, domB, GenSources.AllLines(ctx.Item));
                pos = Rows.NewDom();
                msg = Rows.NewDom();
                co = StockCall.OpenCo(ctx);
                string code = StockCall.NewCode(ctx, co, kind, HeadMap(domH));
                SetHeadCode(domH, code);
                int[] refs;
                object[] args = StockCall.InsertArgs(kind, StockCall.Forms(domH, domB, pos, ctx.Conn, msg), out refs);
                GenSources.Touched(Kinds.Find("purchase_order"), sources);
                StockAt at = StockCall.AtFor("Insert", args, refs, null);
                StockEditSrc.GuardNew(ctx, at, PoInSource, PoLinks(want));
                StockCall.RunAt(ctx, co, StockPosLines.WrapNew(ctx, co, kind, at));
                int newId = Confirmed(ctx, kind, code, args[6]);
                return GenSources.WithIds(ctx.Item,
                    AfterSaved(ctx, kind, newId, code, Kinds.Find("purchase_order"), sources[0].Id));
            }
            finally
            {
                ComUtil.Final(msg);
                ComUtil.Final(pos);
                ComUtil.Final(domB);
                ComUtil.Final(domH);
                ComUtil.Final(co);
            }
        }

        static void SetHeadCode(object domH, string code)
        {
            List<object> heads = DomRows.RowsOf(domH);
            try
            {
                if (heads.Count == 0)
                {
                    throw new BridgeException(500, "internal", "表头模板没有行");
                }
                StockDom.SetCell(domH, heads[0], "cCode", code);
            }
            finally
            {
                for (int i = 0; i < heads.Count; i++)
                {
                    ComUtil.ReleaseOne(heads[i]);
                }
            }
        }

        static List<SrcNewLine> PoLinks(List<InLine> want)
        {
            List<SrcNewLine> links = new List<SrcNewLine>();
            for (int i = 0; i < want.Count; i++)
            {
                links.Add(new SrcNewLine(want[i].Qty).To("iPOsID", want[i].LineId));
            }
            return links;
        }

        static int Confirmed(WorkContext ctx, VoucherKind kind, string code, object raw)
        {
            try
            {
                int id = StockCall.NewId(ctx, raw);
                if (id > 0 && Exists(ctx, kind, id))
                {
                    return id;
                }
                id = IdByCode(ctx, kind, code);
                if (id > 0)
                {
                    return id;
                }
            }
            catch (BridgeException)
            {
                throw;
            }
            catch (Exception ex)
            {
                CoRows.Note(ctx.Item, "Confirmed " + ex.Message);
                throw new BridgeException(504, "outcome_unknown", Unknown(code));
            }
            throw new BridgeException(504, "outcome_unknown", Unknown(code));
        }

        static bool Exists(WorkContext ctx, VoucherKind kind, int id)
        {
            string sql = "select " + kind.IdColumn + " from " + kind.HeadTable + " where " + kind.IdColumn + "=?";
            return ReadFresh(ctx, sql, id) > 0;
        }

        static int IdByCode(WorkContext ctx, VoucherKind kind, string code)
        {
            string no = code == null ? "" : code.Trim();
            if (no.Length == 0)
            {
                return 0;
            }
            string sql = "select " + kind.IdColumn + " from " + kind.HeadTable + " where " + kind.CodeColumn + "=?";
            return ReadFresh(ctx, sql, no);
        }

        static int ReadFresh(WorkContext ctx, string sql, object arg)
        {
            object conn = null;
            try
            {
                conn = ctx.OpenFresh();
                return ReadId(conn, sql, arg);
            }
            finally
            {
                AdoXml.Close(conn);
            }
        }

        static int ReadId(object conn, string sql, object arg)
        {
            Dictionary<string, object> row = Rows.One(conn, sql, new object[] { arg });
            if (row == null)
            {
                return 0;
            }
            foreach (object value in row.Values)
            {
                return CoRows.AsId(value);
            }
            return 0;
        }

        static object Blank(object conn, bool head)
        {
            string view = StockDom.ViewName("01", head);
            string alias = head ? "m" : "d";
            string sql = "select '' as editprop, " + alias + ".* from " + view + " " + alias + " with(nolock) where 1=2";
            return DomRows.Blank(conn, sql);
        }

        static Dictionary<string, object> HeadMap(object dom)
        {
            List<Dictionary<string, object>> rows = Rows.FromDom(dom, 1);
            if (rows == null || rows.Count == 0)
            {
                throw new BridgeException(500, "internal", "表头模板没有行");
            }
            return rows[0];
        }

        static ApiResult AfterSaved(WorkContext ctx, VoucherKind kind, int id, string code, VoucherKind source, int sourceId)
        {
            try
            {
                return EditMsg.Saved(ctx, kind, id, source, sourceId);
            }
            catch (Exception ex)
            {
                BridgeException bridge = ex as BridgeException;
                if (bridge != null && bridge.Code == "outcome_unknown")
                {
                    throw;
                }
                CoRows.Note(ctx.Item, "Saved " + ex.Message);
                throw new BridgeException(504, "outcome_unknown", Unknown(id, code));
            }
        }
    }
}
