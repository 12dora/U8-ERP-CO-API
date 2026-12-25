using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 材料出库单参照领料申请单（vouchers/generate，type=material_out，source_type=material_app，id 是申请单 ID，
    // source_line_id 是申请单行 AutoID）：申请单须已审核、未关闭，行未关闭；数量不超过申请数量 − 累计出库数量，
    // 库存选项「允许超领料申请出库」（ST.bovermaterialapp）为 True 时不限。表头 cbuscode = 申请单号、csource = 领料申请单，
    // 行上 imaids = 申请单行 AutoID、corufts = 申请单表头 ufts（applydid / applycode 是补料申请的，不写），
    // U8 保存时回写申请单行的累计出库数量 fOutQuantity；申请单行来自生产订单时另写订单关联（同参照生产订单）。
    internal static partial class MfgGen
    {
        internal const string AppSourceTitle = "领料申请单";
        const string AppHeadSql = "select ID, cCode, cHandler, cCloser, cDepCode,"
            + " convert(varchar(5), isnull(iswfcontrolled,0)) as Wf from MaterialAppVouch where ID=?";
        // 行上的批号、辅计量、自由项随申请单带到材料出库单（同调拨单参照调拨申请单）。
        const string AppLineSql = "select convert(varchar(20), b.AutoID) as AutoID, b.cInvCode as InvCode,"
            + " convert(varchar(40), b.iQuantity) as Qty, convert(varchar(40), isnull(b.fOutQuantity,0)) as OutQty,"
            + " b.cBCloser, convert(varchar(20), isnull(b.iMPoIds,0)) as AllocateId, b.cmocode as MoCode,"
            + " convert(varchar(20), b.imoseq) as MoSeq, b.iopseq as OpSeq, b.invcode as ProdCode,"
            + " convert(varchar(40), a.Qty) as AllocQty, convert(varchar(20), d.MoId) as MoId, convert(varchar(40), d.Qty) as MoQty,"
            + " convert(varchar(10), d.Status) as MoStatus, b.cBatch as cbatch, b.cAssUnit as cassunit,"
            + " convert(varchar(40), b.iinvexchrate) as iinvexchrate,"
            + " b.cFree1 as cfree1, b.cFree2 as cfree2, b.cFree3 as cfree3, b.cFree4 as cfree4, b.cFree5 as cfree5,"
            + " b.cFree6 as cfree6, b.cFree7 as cfree7, b.cFree8 as cfree8, b.cFree9 as cfree9, b.cFree10 as cfree10"
            + " from MaterialAppVouchs b left join mom_moallocate a on a.AllocateId=b.iMPoIds"
            + " left join mom_orderdetail d on d.MoDId=a.MoDId where b.AutoID=? and b.ID=?";
        static readonly string[] AppFrees = new string[] { "cfree1", "cfree2", "cfree3", "cfree4", "cfree5",
            "cfree6", "cfree7", "cfree8", "cfree9", "cfree10" };
        const string OverSql = "select top 1 ltrim(rtrim(isnull(cValue,N''))) from AccInformation"
            + " where cSysID=N'st' and cName=N'bovermaterialapp'";

        public static ApiResult OutFromApp(WorkContext ctx, int appId, Dictionary<string, object> head, object[] lines)
        {
            VoucherKind kind = NeedKind("material_out");
            MfgReq.CheckGenerate(kind, head, lines);
            MfgJob job = NewJob(ctx, kind, head, MaterialApp.KindName, appId);
            job.App = LoadApp(ctx.Conn, appId);
            job.App["AppUfts"] = StockCall.Ufts(ctx.Conn, NeedKind(MaterialApp.KindName), appId).Trim();
            bool over = Values.Flag(Rows.Scalar(ctx.Conn, OverSql, new object[0]));
            for (int i = 0; i < lines.Length; i++)
            {
                job.Lines.Add(AppLine(ctx.Conn, appId, lines[i], over));
            }
            job.Src = OutAppSrc(job);
            job.RdCode = MfgReq.NeedRd(head, false);
            job.DeptCode = Or(MfgReq.Text(head, "cdepcode"), CoRows.Col(job.App, "cDepCode"));
            CheckArchives(ctx.Conn, job, false);
            AppGuard guard = new AppGuard(job, appId, over);
            job.Before = guard.Before;
            job.After = guard.After;
            return Insert(job);
        }

        static Dictionary<string, object> LoadApp(object conn, int appId)
        {
            Dictionary<string, object> app = Rows.One(conn, AppHeadSql, new object[] { appId });
            if (app == null)
            {
                throw new BridgeException(404, "not_found", "单据不存在");
            }
            if (CoRows.Col(app, "cHandler").Length == 0)
            {
                throw new BridgeException(409, "state_mismatch", "领料申请单未审核");
            }
            if (CoRows.Col(app, "cCloser").Length > 0)
            {
                throw new BridgeException(409, "state_mismatch", "领料申请单已关闭");
            }
            if (CoRows.Col(app, "Wf") == "1")
            {
                throw new BridgeException(409, "workflow_enabled", "来源单据受审批流控制，本期不支持");
            }
            return app;
        }

        static MfgLine AppLine(object conn, int appId, object raw, bool over)
        {
            Dictionary<string, object> line = MfgReq.LineOf(raw, true, StockLotDates.StatedKey);
            int id = MfgReq.LineId(line);
            decimal qty = MfgReq.LineQty(line);
            Dictionary<string, object> src = Rows.One(conn, AppLineSql, new object[] { id, appId });
            if (src == null)
            {
                throw new BridgeException(400, "bad_request", "明细行不存在");
            }
            RequireAppLeft(src, qty, over);
            // 申请单行来自生产订单子件时，订单行须仍是审核状态（关闭的订单行生成后也删不掉，见 MfgGen.Delete）。
            if (CoRows.AsId(CoRows.Col(src, "AllocateId")) > 0)
            {
                RequireReleased(CoRows.Col(src, "MoStatus"));
            }
            return NewLine(line, id, qty, src);
        }

        // 行未关闭；不允许超领时本次数量不超过申请数量 − 累计出库数量。生单前与事务里（AppGuard）各查一次。
        static void RequireAppLeft(Dictionary<string, object> row, decimal qty, bool over)
        {
            if (CoRows.Col(row, "cBCloser").Length > 0)
            {
                throw new BridgeException(409, "state_mismatch", "领料申请单行已关闭");
            }
            if (!over && StockUnits.QtyOver(qty, Num(row, "Qty") - Num(row, "OutQty")))
            {
                throw new BridgeException(409, "state_mismatch", "超过可生单数量");
            }
        }

        // 表头的生产订单信息（cmpocode / cpspcode / imquantity / iproorderid）只在所有行来自同一生产订单行时写。
        static Dictionary<string, object> OutAppSrc(MfgJob job)
        {
            Dictionary<string, object> src = new Dictionary<string, object>();
            string key = null;
            for (int i = 0; i < job.Lines.Count; i++)
            {
                Dictionary<string, object> row = job.Lines[i].Src;
                string own = CoRows.AsId(CoRows.Col(row, "AllocateId")) > 0
                    ? CoRows.Col(row, "MoCode") + "|" + CoRows.Col(row, "MoSeq") : "";
                if (i > 0 && own != key)
                {
                    return src;
                }
                key = own;
            }
            if (key == null || key.Length == 0)
            {
                return src;
            }
            Dictionary<string, object> first = job.Lines[0].Src;
            src["MoCode"] = CoRows.Col(first, "MoCode");
            src["ProdCode"] = CoRows.Col(first, "ProdCode");
            src["MoQty"] = CoRows.Col(first, "MoQty");
            src["MoId"] = CoRows.Col(first, "MoId");
            return src;
        }

        // StampHead 之后：来源改成领料申请单，没有生产订单信息的列去掉（不写空串）。
        static void OutAppHead(MfgJob job, object dom)
        {
            List<object> rows = DomRows.RowsOf(dom);
            try
            {
                List<string> schema = DomRows.Schema(dom);
                Put(dom, rows[0], schema, "csource", AppSourceTitle);
                Put(dom, rows[0], schema, "cbuscode", CoRows.Col(job.App, "cCode"));
                string[] mo = new string[] { "cmpocode", "cpspcode", "imquantity", "iproorderid" };
                for (int i = 0; i < mo.Length; i++)
                {
                    if (DomRows.Get(rows[0], mo[i]).Trim().Length == 0)
                    {
                        StockDom.SetCell(dom, rows[0], mo[i], null, schema);
                    }
                }
            }
            finally
            {
                for (int i = 0; i < rows.Count; i++)
                {
                    ComUtil.ReleaseOne(rows[i]);
                }
            }
        }

        static void OutAppBody(MfgJob job, object dom)
        {
            List<string> schema = DomRows.Schema(dom);
            for (int i = 0; i < job.Lines.Count; i++)
            {
                object row = DomRows.AddRow(dom);
                try
                {
                    MfgLine line = job.Lines[i];
                    string autoId = line.Id.ToString(CultureInfo.InvariantCulture);
                    Put(dom, row, schema, "editprop", "A");
                    Put(dom, row, schema, "autoid", "");
                    Put(dom, row, schema, "iquantity", line.Qty.ToString("0.######", CultureInfo.InvariantCulture));
                    Put(dom, row, schema, "bcosting", "1");
                    Put(dom, row, schema, "irowno", (i + 1).ToString(CultureInfo.InvariantCulture));
                    Put(dom, row, schema, "cinvcode", CoRows.Col(line.Src, "InvCode"));
                    Put(dom, row, schema, "imaids", autoId);
                    // U8 用 corufts 核对申请单表头的 ufts（不写报「记录已经被其他人员删除或更新」）。
                    Put(dom, row, schema, "corufts", CoRows.Col(job.App, "AppUfts"));
                    Copy(dom, row, schema, "cbatch", Or(line.Batch, CoRows.Col(line.Src, "cbatch")));
                    Copy(dom, row, schema, "dmadedate", line.Made);
                    Copy(dom, row, schema, "dvdate", line.Valid);
                    AppInherit(line, dom, row, schema);
                    Copy(dom, row, schema, "cposition", line.Pos);
                    Copy(dom, row, schema, "cbmemo", line.Memo);
                    AppMoLink(line, dom, row, schema);
                    ApplyQty(job.Ctx.Conn, dom, row, schema);
                }
                finally
                {
                    ComUtil.ReleaseOne(row);
                }
            }
        }

        // 申请单行的自由项（非空才写）、辅计量单位及换算率（有辅计量单位才写）；件数随后由 ApplyQty 按这里的单位补。
        static void AppInherit(MfgLine line, object dom, object row, List<string> schema)
        {
            for (int i = 0; i < AppFrees.Length; i++)
            {
                Copy(dom, row, schema, AppFrees[i], CoRows.Col(line.Src, AppFrees[i]));
            }
            string unit = CoRows.Col(line.Src, "cassunit");
            if (unit.Length > 0)
            {
                Put(dom, row, schema, "cassunit", unit);
                Copy(dom, row, schema, "iinvexchrate", CoRows.Col(line.Src, "iinvexchrate"));
            }
        }

        // 申请单行来自生产订单子件时，订单关联同 OutLine（impoids / ipesodid = AllocateId）。
        static void AppMoLink(MfgLine line, object dom, object row, List<string> schema)
        {
            string alloc = CoRows.Col(line.Src, "AllocateId");
            if (CoRows.AsId(alloc) <= 0)
            {
                return;
            }
            string moCode = CoRows.Col(line.Src, "MoCode");
            Put(dom, row, schema, "inquantity", CoRows.Col(line.Src, "AllocQty"));
            Put(dom, row, schema, "impoids", alloc);
            Put(dom, row, schema, "cmocode", moCode);
            Put(dom, row, schema, "imoseq", CoRows.Col(line.Src, "MoSeq"));
            Put(dom, row, schema, "iopseq", CoRows.Col(line.Src, "OpSeq"));
            Put(dom, row, schema, "invcode", CoRows.Col(line.Src, "ProdCode"));
            Put(dom, row, schema, "ipesodid", alloc);
            Put(dom, row, schema, "ipesotype", "7");
            Put(dom, row, schema, "cpesocode", moCode);
            Put(dom, row, schema, "ipesoseq", CoRows.Col(line.Src, "MoSeq"));
        }
    }
}
