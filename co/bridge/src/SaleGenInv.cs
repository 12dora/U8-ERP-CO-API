using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    internal static partial class SaleGen
    {
        static object LoadRef(object conn, string sql, int id, string missing)
        {
            try
            {
                return AdoXml.LoadDom(conn, sql, id);
            }
            catch (BridgeException ex)
            {
                if (ex.Status == 404)
                {
                    throw new BridgeException(409, "state_mismatch", missing);
                }
                throw;
            }
        }

        static int FindId(WorkContext ctx, string sql, string column, string code)
        {
            string no = code == null ? "" : code.Trim();
            if (no.Length == 0)
            {
                return 0;
            }
            object conn = null;
            try
            {
                conn = ctx.OpenFresh();
                List<Dictionary<string, object>> rows = Rows.Query(conn, sql, new object[] { no }, 1);
                if (rows == null || rows.Count != 1)
                {
                    return 0;
                }
                return CoRows.AsId(CoRows.Col(rows[0], column));
            }
            catch (Exception ex)
            {
                CoRows.Note(ctx.Item, "FindId " + ex.Message);
                return 0;
            }
            finally
            {
                AdoXml.Close(conn);
            }
        }

        static void DropAll(object dom)
        {
            for (int guard = 0; guard < 300; guard++)
            {
                List<object> rows = DomRows.RowsOf(dom);
                if (rows.Count == 0)
                {
                    return;
                }
                DomRows.RemoveRow(rows[rows.Count - 1]);
            }
            throw new BridgeException(500, "internal", "模板行数不符");
        }

        static void DropExtra(object dom)
        {
            for (int guard = 0; guard < 300; guard++)
            {
                List<object> rows = DomRows.RowsOf(dom);
                if (rows.Count <= 1)
                {
                    return;
                }
                DomRows.RemoveRow(rows[rows.Count - 1]);
            }
            throw new BridgeException(500, "internal", "模板行数不符");
        }

        static object OneRow(object dom)
        {
            List<object> rows = DomRows.RowsOf(dom);
            if (rows.Count == 0)
            {
                return DomRows.AddRow(dom);
            }
            return rows[0];
        }

        static object At(object body, int index)
        {
            List<object> rows = DomRows.RowsOf(body);
            if (index < 0 || index >= rows.Count)
            {
                throw new BridgeException(500, "internal", "模板行数不符");
            }
            return rows[index];
        }

        static string User(WorkContext ctx)
        {
            string user = ctx.Session.OperatorName ?? "";
            if (user.Length == 0)
            {
                user = ctx.Item.Operator ?? "";
            }
            return user;
        }

        static string LoginDate(WorkContext ctx)
        {
            string date = ctx.Item.Date == null ? "" : ctx.Item.Date.Trim();
            if (date.Length > 0)
            {
                return date;
            }
            return DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        static decimal QtyOf(object value)
        {
            decimal qty;
            if (!TryDec(Text(value), out qty) || qty <= 0m)
            {
                throw new BridgeException(400, "bad_request", "数量必须大于 0");
            }
            return qty;
        }

        static string QtyText(decimal qty)
        {
            return qty.ToString("0.######", CultureInfo.InvariantCulture);
        }

        static decimal Dec(string text)
        {
            decimal value;
            if (!TryDec(text, out value))
            {
                return 0m;
            }
            return value;
        }

        static bool TryDec(string text, out decimal value)
        {
            value = 0m;
            if (text == null || text.Trim().Length == 0)
            {
                return false;
            }
            return decimal.TryParse(text.Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out value);
        }

        static string Text(object value)
        {
            if (value == null || value is DBNull)
            {
                return "";
            }
            string text = value as string;
            if (text != null)
            {
                return text;
            }
            IFormattable fmt = value as IFormattable;
            if (fmt == null)
            {
                return "";
            }
            return fmt.ToString(null, CultureInfo.InvariantCulture);
        }

        static string Cell(object value)
        {
            if (value == null || value is DBNull)
            {
                return null;
            }
            string text = value as string;
            if (text != null)
            {
                return text;
            }
            if (value is bool)
            {
                return (bool)value ? "1" : "0";
            }
            IFormattable fmt = value as IFormattable;
            if (fmt == null)
            {
                throw new BridgeException(400, "bad_request", "字段值类型不正确");
            }
            return fmt.ToString(null, CultureInfo.InvariantCulture);
        }

        static string TextOf(Dictionary<string, object> map, string name)
        {
            return Text(RawKey(map, name)).Trim();
        }

        static object RawKey(Dictionary<string, object> map, string name)
        {
            if (map == null)
            {
                return null;
            }
            foreach (KeyValuePair<string, object> pair in map)
            {
                if (Same(pair.Key, name) && pair.Value != null && !(pair.Value is DBNull))
                {
                    return pair.Value;
                }
            }
            return null;
        }

        static bool Same(string key, string name)
        {
            return string.Equals(key, name, StringComparison.OrdinalIgnoreCase);
        }

        static string Unknown(string code)
        {
            string no = code == null ? "" : code.Trim();
            if (no.Length == 0)
            {
                return "已保存但未能确定单据标识";
            }
            return "已保存但未能确定单据标识，单号 " + no;
        }

        // CommitSeen 之后回读失败不能再报成普通错误，调用方会重试而生成第二张单。
        // echo.IdSql 为空时 id、code 是保存时认定的新单（SavedVoucher：Save 给的主键、本类型、库里的单号），不按单号回查。
        static ApiResult AfterSave(WorkContext ctx, VoucherKind kind, int id, string code, SaveEcho echo)
        {
            try
            {
                int found = string.IsNullOrEmpty(echo.IdSql) ? 0 : FindId(ctx, echo.IdSql, echo.IdColumn, code);
                if (found > 0)
                {
                    id = found;
                }
                if (id <= 0)
                {
                    throw new BridgeException(504, "outcome_unknown", Unknown(code));
                }
                return EditMsg.Saved(ctx, kind, id, Kinds.Find(echo.SourceName), echo.SourceId);
            }
            catch (Exception ex)
            {
                BridgeException bridge = ex as BridgeException;
                if (bridge != null && bridge.Code == "outcome_unknown")
                {
                    throw;
                }
                CoRows.Note(ctx.Item, "Saved " + ex.Message);
                throw new BridgeException(504, "outcome_unknown", Unknown(code));
            }
        }

        // 表头照第一张蓝字来源发货单的参照视图抄（多张来源已核过同一客户、币种、汇率、税率、业务类型，SaleGenInvPlan）；
        // 表体每行照它自己的发货行参照视图抄，cdlcode / cbdlcode 写该行所属发货单的单号。
        static ApiResult BuildInvoice(WorkContext ctx, VoucherKind kind, InvSource[] sources, Dictionary<string, object> head,
            InvHead want, ShipLine[] plan)
        {
            object srcHead = null;
            object sys = null;
            object co = null;
            object[] doms = new object[2];
            int sourceId = sources[0].Id;
            int headId = want.HeadSourceId > 0 ? want.HeadSourceId : sourceId;
            try
            {
                // 表头扩展自定义项 chdefineN、表体扩展自定义项 cbdefineN：保存前按列目录校验，保存后同一事务补写并回读（SalePins）。
                SalePins pins = SalePins.ForInvoice(ctx.Conn, LoginDate(ctx), head, PinLines(plan));
                want.Pins = pins;
                srcHead = LoadRef(ctx.Conn, InvRefHead, headId, "参照视图没有该发货单");
                SaSession.OpenSa(ctx.Conn, ctx.Session.Login, want.Vt, out sys, out co);
                SoDom.Templates(co, ctx.Conn, want.Card, ctx.Item, doms);
                FillInvHead(ctx, sys, doms, srcHead, head, want);
                FillInvLines(ctx, co, doms, want, plan);
                CheckDomNetSum(plan);
                SaleOutLink.PinHead(doms[0], OneRow(doms[0]), pins.Outs);
                MixedSaveHooks(ctx.Item, plan, out pins.BeforeSave, out pins.AfterSave);
                string code;
                int id = SoSave.SaveInvoice(ctx, co, doms, pins, out code);
                ApiResult result = AfterSave(ctx, kind, id, code, Echo("dispatch", sourceId));
                return WithSources(ctx.Item, result, sources);
            }
            finally
            {
                ComUtil.Final(srcHead);
                SaSession.Release(sys, co, doms);
            }
        }

        static void FillInvHead(WorkContext ctx, object sys, object[] doms, object srcHead, Dictionary<string, object> head, InvHead want)
        {
            DropExtra(doms[0]);
            object row = OneRow(doms[0]);
            List<object> srcRows = DomRows.RowsOf(srcHead);
            if (srcRows.Count < 1)
            {
                throw new BridgeException(409, "state_mismatch", "参照视图没有该发货单");
            }
            string soCode = want.SoCode;
            if (soCode.Length == 0)
            {
                soCode = DomRows.Get(srcRows[0], "csocode").Trim();
            }
            string dlCode = want.DlCode;
            if (dlCode.Length == 0)
            {
                dlCode = DomRows.Get(srcRows[0], "cdlcode").Trim();
            }
            DomRows.CopyInto(doms[0], row, srcRows[0],
                SaleParityProfile.SkipCsvFor(ctx, SaleParityProfile.RouteInvoiceFromDispatch, true, InvHeadSkip));
            ApplyFields(doms[0], row, head, true, false, want.Pins);
            string invDate = TextOf(head, "ddate");
            if (invDate.Length == 0)
            {
                invDate = LoginDate(ctx);
                DomRows.Set(doms[0], row, "ddate", invDate);
            }
            SaleCredit.ApplyInvoice(ctx, doms[0], row, invDate, want.Credit);
            SaleBank.Fill(ctx.Conn, doms[0], row);
            SoSave.Stamp(ctx, sys, doms[0], want.Card);
            want.DlCode = dlCode;
            want.SoCode = soCode;
            PinInvHead(doms[0], want.Vouch, want.DlCode, want.SoCode);
        }

        // Stamp 会释放表头行。身份字段在这之后再写，sbvid 必须是空字符串而不是缺属性。
        // 实测：界面参照发货单开的发票 SaleBillVouch.iDisp=1；来源视图没有 idisp，不写就是缺省 0，U8 把它当先开票，
        // 之后修改报「先开票不可以参照发货单」。所以表头 idisp 写 1，表体 cbdlcode 写发货单号（FillInvLine）。
        static void PinInvHead(object dom, string vouch, string dlCode, string soCode)
        {
            object row = OneRow(dom);
            DomRows.Set(dom, row, "sbvid", "");
            DomRows.Set(dom, row, "cvouchtype", vouch);
            DomRows.Set(dom, row, "idisp", "1");
            if (dlCode.Length > 0)
            {
                DomRows.Set(dom, row, "cdlcode", dlCode);
            }
            if (soCode.Length > 0)
            {
                DomRows.Set(dom, row, "csocode", soCode);
            }
            DomRows.Set(dom, row, "csource", "销售");
            DomRows.Set(dom, row, "breturnflag", "0");
            DomRows.Set(dom, row, "editprop", "A");
        }

        static void FillInvLines(WorkContext ctx, object co, object[] doms, InvHead want, ShipLine[] plan)
        {
            DropAll(doms[1]);
            for (int i = 0; i < plan.Length; i++)
            {
                FillInvLine(ctx, co, doms, want, plan[i], i);
            }
        }

        static void FillInvLine(WorkContext ctx, object co, object[] doms, InvHead want, ShipLine line, int index)
        {
            object src = null;
            try
            {
                src = LoadRef(ctx.Conn, InvRefBody, line.LineId, "参照视图没有该发货单行");
                List<object> srcRows = DomRows.RowsOf(src);
                if (srcRows.Count < 1)
                {
                    throw new BridgeException(409, "state_mismatch", "参照视图没有该发货单行");
                }
                object dst = DomRows.AddRow(doms[1]);
                int at = DomRows.RowsOf(doms[1]).Count - 1;
                DomRows.CopyInto(doms[1], dst, srcRows[0],
                    SaleParityProfile.SkipCsvFor(ctx, SaleParityProfile.RouteInvoiceFromDispatch, false, InvBodySkip));
                Scale(doms[1], dst, line.Qty);
                SaleTaxFlag.Keep(ctx, doms[1], dst);
                string msg = SaleCalc.Check(co, doms[0], doms[1], dst, "iquantity", false);
                if (msg.Length > 0)
                {
                    CoRows.Note(ctx.Item, "BodyCheck " + msg);
                }
                ApplySum(ctx, co, doms, dst, line);
                object row = At(doms[1], at);
                line.FinalSum = Dec(DomRows.Get(row, "isum"));
                // cbdefineN 在扩展表里，不进 DOM，保存后由桥写（SalePins）；isum 已由 ApplySum 交 U8 计算，不再覆盖。
                ApplyFields(doms[1], row, InvLineDom(line.Fields), false);
                DomRows.Set(doms[1], row, "idlsid", line.LineId.ToString(CultureInfo.InvariantCulture));
                string dlCode = line.DlCode != null && line.DlCode.Length > 0 ? line.DlCode : want.DlCode;
                if (dlCode.Length > 0)
                {
                    DomRows.Set(doms[1], row, "cdlcode", dlCode);
                    DomRows.Set(doms[1], row, "cbdlcode", dlCode);
                }
                DomRows.Set(doms[1], row, "irowno", (index + 1).ToString(CultureInfo.InvariantCulture));
                DomRows.Set(doms[1], row, "editprop", "A");
                LinkOut(ctx, doms[1], row, want, line);
            }
            finally
            {
                ComUtil.Final(src);
            }
        }

        // 发货 / 退货行已有同方向销售出库行时关联（SaleOutLink）；没有或剩余不够时显式清空 isaleoutid / cbsaleout（不留 U8 从退货单抄来的原蓝字出库行）。
        static void LinkOut(WorkContext ctx, object dom, object row, InvHead want, ShipLine line)
        {
            OutLink link = SaleOutLink.Find(ctx.Conn, line.LineId, line.Qty);
            SaleOutLink.ApplyLine(dom, row, link);
            // 没关联的行也占位（null），表头 csaleout 只认第一行的出库单。
            want.Pins.Outs.Add(link);
        }

        static InvHead Want(Dictionary<string, object> head)
        {
            InvHead want = new InvHead();
            want.DlCode = "";
            want.SoCode = "";
            string text = TextOf(head, "cvouchtype");
            if (text.Length == 0 || SameQty(text, 26m))
            {
                want.Vt = 0;
                want.Card = "07";
                want.Vouch = "26";
                return want;
            }
            if (SameQty(text, 27m))
            {
                want.Vt = 2;
                want.Card = "13";
                want.Vouch = "27";
                return want;
            }
            throw new BridgeException(400, "bad_request", "该发票类型不支持");
        }

        static bool SameQty(string text, decimal expect)
        {
            decimal n;
            return TryDec(text, out n) && n == expect;
        }

        sealed class InvHead
        {
            public int Vt;
            public string Card;
            public string Vouch;
            // 复制表头参照视图（Sales_FHD_T）的来源发货单 DLID：蓝红混开时取第一张蓝字来源，与 sources 顺序无关。
            public int HeadSourceId;
            public string DlCode;
            public string SoCode;
            // 各来源发货单与立账有关的列（按请求顺序），SaleCredit 据此定发票的立账字段。
            public List<CreditSource> Credit = new List<CreditSource>();
            // 蓝字发票的核对字段（表头 chdefineN、表体 cbdefineN 与价税合计）。
            public SalePins Pins;
        }

        sealed class ShipLine
        {
            public int LineId;
            public int SoLine;
            public bool IsReturn;
            public decimal Qty;
            public string OrderRow;
            public Dictionary<string, object> Fields;
            // 销售发票：该行所属的来源发货单 / 退货单（SaleGenInvPlan）。
            public int DlId;
            public string DlCode;
            // 蓝字发票：请求的价税合计 isum（原币含税，2 位小数，红字行为负）；0 为没给（SaleGenInvBlue）。
            public decimal Sum;
            // 计划阶段推算的价税合计（用于整单净额检查）和 U8 BodyCheck 后的实际 DOM isum（用于保存后回写核对）。
            public decimal EstSum;
            public decimal FinalSum;
        }

    }
}
