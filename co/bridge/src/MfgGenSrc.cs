using System.Collections.Generic;

namespace U8Co
{
    // 来源校验（一张或多张来源同一条路径，LoadAll）：生产订单须已审核（Status=3）未关闭；子件须属于该订单且为领料方式；
    // 产品检验单须已审核、来自生产订单；合并检验的检验单按来源逐行（MfgGenMerge）；数量上限见 MfgGenGuard 的超量规则。
    // 行上可带货位 cposition，生单前按仓库的货位管理核对（CheckPositions）。
    internal static partial class MfgGen
    {
        const string MoSql = "select MoCode from mom_order where MoId=?";
        const string AllocSql = "select convert(varchar(20), a.AllocateId) as AllocateId,"
            + " convert(varchar(20), a.MoDId) as MoDId, a.InvCode, convert(varchar(40), a.Qty) as Qty, a.OpSeq,"
            + " convert(varchar(10), isnull(a.WIPType,0)) as WIPType, convert(varchar(5), isnull(a.ByproductFlag,0)) as Byproduct,"
            + " convert(varchar(20), d.SortSeq) as MoSeq, d.InvCode as ProdCode, convert(varchar(40), d.Qty) as MoQty,"
            + " convert(varchar(20), o.MoId) as MoId, o.MoCode, d.MDeptCode, convert(varchar(10), d.Status) as Status"
            + " from mom_moallocate a join mom_orderdetail d on d.MoDId=a.MoDId join mom_order o on o.MoId=d.MoId"
            + " where a.AllocateId=? and d.MoId=?";
        const string CheckSql = "select c.CCHECKCODE, c.CVERIFIER, c.CSOURCE, convert(varchar(20), c.SOURCEAUTOID) as MoDId,"
            + " c.CINVCODE, convert(varchar(40), isnull(c.FREGQUANTITY,0)) as RegQty,"
            + " convert(varchar(40), isnull(c.FCONQUANTIY,0)) as ConQty, convert(varchar(40), isnull(c.FsumQuantity,0)) as SumQty,"
            + " convert(varchar(5), isnull(c.BPROINFLAG,0)) as InDone, convert(varchar(5), isnull(c.BMERGECHECKFLAG,0)) as Merged,"
            + " c.CCHECKPERSONCODE, convert(varchar(10), c.DDATE, 23) as CheckDate"
            + " from QMCHECKVOUCHER c where c.ID=? and c.CVOUCHTYPE='QM04'";
        const string DetailSql = "select convert(varchar(20), o.MoId) as MoId, o.MoCode, convert(varchar(20), d.SortSeq) as MoSeq,"
            + " d.InvCode as ProdCode, d.MDeptCode, convert(varchar(10), d.Status) as Status"
            + " from mom_orderdetail d join mom_order o on o.MoId=d.MoId where d.MoDId=?";
        const string SubSql = "select convert(varchar(40), s.MoallocateSubId) as SubId, p.InvCode, convert(varchar(40), isnull(s.Factor,0)) as Factor"
            + " from mom_moallocatesub s join bas_part p on p.PartId=s.PartId join mom_moallocate a on a.AllocateId=s.AllocateId"
            + " where s.AllocateId=? and p.InvCode=? and a.StartDemDate>=s.EffBegDate and a.StartDemDate<=s.EffEndDate";
        const string WhSql = "select cWhCode from Warehouse where cWhCode=?";
        const string RdSql = "select convert(varchar(5), isnull(bRdFlag,0)) as flag, convert(varchar(5), isnull(bRdEnd,0)) as leaf"
            + " from Rd_Style where cRdCode=?";
        const string DeptSql = "select cDepCode from Department where cDepCode=?";

        delegate void LoadSource(MfgJob job, GenSource source);

        // 逐张来源装载，出错的 field 带上来源和行的位置（单张是 lines.<j>，多张是 sources.<i>.lines.<j>）。
        static void LoadAll(MfgJob job, LoadSource load)
        {
            for (int i = 0; i < job.Sources.Length; i++)
            {
                int from = job.Lines.Count;
                string at = job.Multi ? FieldPath.Item(GenSources.Field, i) + "." : "";
                try
                {
                    load(job, job.Sources[i]);
                }
                catch (BridgeException ex)
                {
                    throw job.Multi ? FieldPath.Under(ex, FieldPath.Item(GenSources.Field, i)) : ex;
                }
                for (int j = from; j < job.Lines.Count; j++)
                {
                    job.Lines[j].SourceId = job.Sources[i].Id;
                    job.Lines[j].At = at + FieldPath.Item("lines", j - from);
                }
            }
            job.Src = HeadSrc(job.Lines, job.Source.Name == RejSrc.Product.Source);
        }

        // 表头的来源信息，同 U8 客户端参照多张来源生成的单据：订单主键（材料出库 iProOrderId）和部门取第一行；
        // 订单号在各行属于不同订单时为空，合并检验的检验单也为空，不良品处理单来源（codeOfFirst）取第一行的；
        // 产品在各行产品相同时写，订单数量在产品和订单数量都相同时写。
        internal static Dictionary<string, object> HeadSrc(List<MfgLine> lines, bool codeOfFirst)
        {
            Dictionary<string, object> first = lines[0].Src;
            Dictionary<string, object> head = new Dictionary<string, object>();
            head["MDeptCode"] = CoRows.Col(first, "MDeptCode");
            head["MoId"] = CoRows.Col(first, "MoId");
            if (codeOfFirst || (AllSame(lines, "MoId") && !lines.Exists(delegate(MfgLine line) { return line.Merged; })))
            {
                head["MoCode"] = CoRows.Col(first, "MoCode");
            }
            if (AllSame(lines, "ProdCode"))
            {
                head["ProdCode"] = CoRows.Col(first, "ProdCode");
                if (AllSame(lines, "MoQty"))
                {
                    head["MoQty"] = CoRows.Col(first, "MoQty");
                }
            }
            return head;
        }

        static bool AllSame(List<MfgLine> lines, string column)
        {
            string first = CoRows.Col(lines[0].Src, column);
            return lines.TrueForAll(delegate(MfgLine line) { return CoRows.Col(line.Src, column) == first; });
        }

        static void LoadMo(MfgJob job, GenSource source)
        {
            object conn = job.Ctx.Conn;
            NeedMo(conn, source.Id);
            for (int i = 0; i < source.Lines.Length; i++)
            {
                try
                {
                    job.Lines.Add(AllocLine(job, source.Id, source.Lines[i]));
                }
                catch (BridgeException ex)
                {
                    throw FieldPath.Index(ex, "lines", i);
                }
            }
        }

        static void NeedMo(object conn, int moId)
        {
            if (Rows.One(conn, MoSql, new object[] { moId }) == null)
            {
                throw new BridgeException(404, "not_found", "单据不存在");
            }
        }

        static MfgLine AllocLine(MfgJob job, int moId, object raw)
        {
            object conn = job.Ctx.Conn;
            Dictionary<string, object> line = MfgReq.LineOf(raw, true, true);
            int id = MfgReq.LineId(line);
            decimal qty = MfgReq.LineQty(line);
            Dictionary<string, object> src = Rows.One(conn, AllocSql, new object[] { id, moId });
            if (src == null)
            {
                throw new BridgeException(400, "bad_request", "明细行不存在");
            }
            RequireReleased(CoRows.Col(src, "Status"));
            if (CoRows.Col(src, "WIPType") != "3" || CoRows.Col(src, "Byproduct") == "1")
            {
                throw new BridgeException(409, "state_mismatch", "该子件不是领料方式，不能参照生成");
            }
            MfgLine item = NewLine(line, id, qty, src);
            TakeSub(job, item, MfgReq.Text(line, "cinvcode"));
            return item;
        }

        // 行上指定出库存货：与子件相同时照常；不同则必须是该子件的替代料（mom_moallocatesub），
        // 且子件的开始需用日期在替代的有效期内（同 U8 取替代料的条件）。退料不走替代：U8 替代出库时已给替代料建了自己的子件行。
        static void TakeSub(MfgJob job, MfgLine line, string inv)
        {
            if (inv.Length == 0 || string.Equals(inv, CoRows.Col(line.Src, "InvCode"), System.StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            if (job.Red)
            {
                throw BridgeException.BadField("lines.cinvcode", "红字材料出库不能指定替代料，请参照替代料自己的子件行退料");
            }
            Dictionary<string, object> sub = Rows.One(job.Ctx.Conn, SubSql, new object[] { line.Id, inv });
            if (sub == null)
            {
                throw BridgeException.BadField("lines.cinvcode", "存货 " + inv + " 不是该子件的有效替代料");
            }
            decimal factor = Num(sub, "Factor");
            if (factor <= 0m)
            {
                throw new BridgeException(409, "state_mismatch", "替代料 " + inv + " 的替代比例未设置");
            }
            line.Sub = CoRows.Col(sub, "SubId");
            line.Replaced = SubstitutedQty(line.Qty, factor);
            line.Src["InvCode"] = CoRows.Col(sub, "InvCode");
        }

        // 被替代的子件数量 = 出库数量 ÷ 替代比例，6 位小数向上取：U8 要求出库数量不超过「被替代数量 × 比例」。
        internal static decimal SubstitutedQty(decimal qty, decimal factor)
        {
            return decimal.Ceiling(qty / factor * 1000000m) / 1000000m;
        }

        static void LoadCheck(MfgJob job, GenSource source)
        {
            object conn = job.Ctx.Conn;
            Dictionary<string, object> check = Rows.One(conn, CheckSql, new object[] { source.Id });
            if (check == null)
            {
                throw new BridgeException(404, "not_found", "单据不存在");
            }
            RequireCheck(check, job.Red);
            if (CoRows.Col(check, "Merged") == "1")
            {
                LoadMerged(job, source, check);
                return;
            }
            if (source.Lines.Length != 1)
            {
                throw BridgeException.BadField("lines", "非合并检验的检验单只能有 1 行");
            }
            Dictionary<string, object> line = MfgReq.LineOf(source.Lines[0], true);
            int id = MfgReq.LineId(line);
            decimal qty = MfgReq.LineQty(line);
            if (id != source.Id)
            {
                throw new BridgeException(400, "bad_request", "明细行不存在");
            }
            Dictionary<string, object> detail = Rows.One(conn, DetailSql, new object[] { CoRows.AsId(CoRows.Col(check, "MoDId")) });
            if (detail == null)
            {
                throw new BridgeException(409, "state_mismatch", "检验单对应的生产订单不存在");
            }
            RequireReleased(CoRows.Col(detail, "Status"));
            RequireLeft(job.Capped, qty, Num(check, "RegQty") + Num(check, "ConQty") - Num(check, "SumQty"));
            Overlay(check, detail);
            job.Lines.Add(NewLine(line, id, qty, check));
        }

        // 红字（退回）不看入库完毕标记。
        static void RequireCheck(Dictionary<string, object> check, bool red)
        {
            if (CoRows.Col(check, "CVERIFIER").Length == 0)
            {
                throw new BridgeException(409, "state_mismatch", "单据未审核");
            }
            // 合并检验的表头 SOURCEAUTOID 只是其中一个来源（有的为 0），订单行按来源取（MfgGenMerge）。
            bool merged = CoRows.Col(check, "Merged") == "1";
            if (CoRows.Col(check, "CSOURCE") != "生产订单" || (!merged && CoRows.AsId(CoRows.Col(check, "MoDId")) <= 0))
            {
                throw new BridgeException(409, "state_mismatch", "检验单来源不是生产订单");
            }
            if (!red && CoRows.Col(check, "InDone") == "1")
            {
                throw new BridgeException(409, "state_mismatch", "检验单已入库完毕");
            }
        }

        // mom_orderdetail.Status：1 开立、2 锁定、3 审核、4 关闭。
        static void RequireReleased(string status)
        {
            if (status == "4")
            {
                throw new BridgeException(409, "state_mismatch", "生产订单已关闭");
            }
            if (status != "3")
            {
                throw new BridgeException(409, "state_mismatch", "生产订单未审核");
            }
        }

        static MfgLine NewLine(Dictionary<string, object> line, int id, decimal qty, Dictionary<string, object> src)
        {
            MfgLine item = new MfgLine();
            item.Id = id;
            item.Qty = qty;
            item.Batch = MfgReq.Text(line, "cbatch");
            item.Pos = MfgReq.Text(line, "cposition");
            item.Memo = MfgReq.Text(line, "cbmemo");
            item.Src = src;
            return item;
        }

        // 仓库、收发类别（末级且方向对）、部门先查一遍，免得 U8 报不明错误。
        static void CheckArchives(object conn, MfgJob job, bool inbound)
        {
            string wh = MfgReq.Text(job.Head, "cwhcode");
            if (Rows.One(conn, WhSql, new object[] { wh }) == null)
            {
                throw new BridgeException(400, "bad_request", "仓库不存在");
            }
            Dictionary<string, object> rd = Rows.One(conn, RdSql, new object[] { job.RdCode });
            bool flagOk = rd != null && CoRows.Col(rd, "flag") == (inbound ? "1" : "0");
            if (!flagOk || CoRows.Col(rd, "leaf") != "1")
            {
                throw new BridgeException(400, "bad_request", "收发类别无效");
            }
            if (job.DeptCode.Length > 0 && Rows.One(conn, DeptSql, new object[] { job.DeptCode }) == null)
            {
                throw new BridgeException(400, "bad_request", "部门不存在");
            }
        }

        // 货位：仓库启用货位管理时每行必须填该仓库的末级货位，未启用的不能填（规则和用语同无来源采购入库 StockPurInPos）。
        // 桥只写表体 cPosition，货位台账 InvPosition 由 U8 写（同无来源采购入库，货位 DOM 传空的；10 / 11 也在保存时写，已在测试账套核对）。
        static void CheckPositions(object conn, MfgJob job)
        {
            string wh = MfgReq.Text(job.Head, "cwhcode");
            bool pos = StockPurInPos.WhPos(conn, wh);
            for (int i = 0; i < job.Lines.Count; i++)
            {
                Dictionary<string, object> row = new Dictionary<string, object>();
                row["cposition"] = job.Lines[i].Pos ?? "";
                try
                {
                    StockPurInPos.CheckLine(conn, wh, pos, row, true);
                }
                catch (BridgeException ex)
                {
                    throw ex.WithField((job.Lines[i].At ?? FieldPath.Item("lines", i)) + ".cposition");
                }
            }
        }

        static decimal Num(Dictionary<string, object> row, string name)
        {
            decimal value;
            if (!StockUnits.Dec(CoRows.Col(row, name), out value))
            {
                return 0m;
            }
            return value;
        }
    }
}
