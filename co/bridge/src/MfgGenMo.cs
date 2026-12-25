using System.Collections.Generic;

namespace U8Co
{
    // 产成品入库参照生产订单（source_type=production_order，id 是 MoId，source_line_id 是 MoDId）：
    // 与产品检验单来源同一个 VoucherCO.Insert("10")，csource=生产订单，表体 iMPoIds=MoDId，不写 iCheckIdBaks / cCheckCode。
    // 订单行须已审核未关闭（Status=3）。可入库数量 = Qty − isnull(QualifiedInQty,0)（测试账套 2246 行里 2237 行
    // QualifiedInQty 等于 rdrecords10 按 iMPoIds 的合计，其余是跨年度单据）。库存选项 ST.bOverMPIn（允许超生产订单入库）
    // 关闭时超过剩余 409「超过可生单数量」（MfgGenGuard 的超量规则）。
    // 需要检验：库存选项 ST.bQuality（质检）打开且订单行 QcFlag=1 时 409，请参照产品检验单入库。
    // U8 组件本身不拦需要检验的订单行（实测可以保存），这一条是桥的有意控制：直接入库会绕过检验，也不回写检验单。红字同样按检验单退回。
    // 表头只写 cmpocode，同检验单来源。
    internal static partial class MfgGen
    {
        const string MoSourceTitle = "生产订单";
        const string MoLineSql = "select convert(varchar(20), d.MoDId) as MoDId, convert(varchar(20), o.MoId) as MoId, o.MoCode,"
            + " convert(varchar(20), d.SortSeq) as MoSeq, d.InvCode as ProdCode, convert(varchar(40), d.Qty) as MoQty,"
            + " convert(varchar(40), isnull(d.QualifiedInQty,0)) as InQty, d.MDeptCode, convert(varchar(10), d.Status) as Status,"
            + " convert(varchar(5), isnull(d.QcFlag,0)) as QcFlag"
            + " from mom_orderdetail d join mom_order o on o.MoId=d.MoId where d.MoDId=? and d.MoId=?";

        // 一行一个订单行（MoDId），来源列就是订单行（MoId、MoCode、SortSeq、产品、数量、部门）。
        static void LoadMoLines(MfgJob job, GenSource source)
        {
            NeedMo(job.Ctx.Conn, source.Id);
            for (int i = 0; i < source.Lines.Length; i++)
            {
                try
                {
                    job.Lines.Add(LoadMoLine(job, source.Id, source.Lines[i]));
                }
                catch (BridgeException ex)
                {
                    throw FieldPath.Index(ex, "lines", i);
                }
            }
        }

        static MfgLine LoadMoLine(MfgJob job, int moId, object raw)
        {
            object conn = job.Ctx.Conn;
            Dictionary<string, object> line = MfgReq.LineOf(raw, true);
            int id = MfgReq.LineId(line);
            decimal qty = MfgReq.LineQty(line);
            Dictionary<string, object> src = Rows.One(conn, MoLineSql, new object[] { id, moId });
            if (src == null)
            {
                throw new BridgeException(400, "bad_request", "明细行不存在");
            }
            RequireReleased(CoRows.Col(src, "Status"));
            RefuseInspect(conn, src);
            RequireLeft(job.Capped, qty, Num(src, "MoQty") - Num(src, "InQty"));
            return NewLine(line, id, qty, src);
        }

        static void RefuseInspect(object conn, Dictionary<string, object> src)
        {
            if (CoRows.Col(src, "QcFlag") == "1" && SrcLess.IsOn(conn, "ST", "bQuality", false))
            {
                throw new BridgeException(409, "state_mismatch",
                    "生产订单行需要检验（QcFlag=1，库存选项 ST.bQuality），请参照产品检验单入库");
            }
        }

        // 产成品行参照生产订单：impoids 是订单行 MoDId；应入库数量写订单数量。辅计量取存货的库存辅计量（来源没有这一列）。
        static void MoLine(MfgJob job, MfgLine line, object dom, object row, List<string> schema)
        {
            Put(dom, row, schema, "cinvcode", CoRows.Col(line.Src, "ProdCode"));
            Put(dom, row, schema, "inquantity", Signed(job, CoRows.Col(line.Src, "MoQty")));
            Put(dom, row, schema, "impoids", CoRows.Col(line.Src, "MoDId"));
        }

        // MfgGen.Delete 的来源核对：材料出库收生产订单、无来源（库存）、领料申请单，产成品入库收产品检验单、产品不良品处理单、生产订单、无来源（库存）。
        static void RequireDelSource(VoucherKind kind, string have, string source)
        {
            bool ok = kind.Name == "product_in"
                ? IsRejectSource(have) || have == MoSourceTitle || have == FreeSourceTitle
                : have == AppSourceTitle || have == FreeSourceTitle;
            if (!ok && have != source)
            {
                throw new BridgeException(409, "state_mismatch", "只能删除来源为" + source + "的单据");
            }
        }

        // 参照领料申请单的材料出库（MaterialAppOut）另核对申请单行的累计出库数量；其余按每行的来源核对（MfgGenGuard）。
        static void GuardDel(StockAt at, VoucherKind kind, int id, string source)
        {
            if (source == AppSourceTitle)
            {
                GuardAppUndo(at, id);
                return;
            }
            GuardUndo(at, kind, id, source);
        }
    }
}
