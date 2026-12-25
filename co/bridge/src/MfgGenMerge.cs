using System.Collections.Generic;

namespace U8Co
{
    // 产成品入库参照合并检验的产品检验单（QM04，BMERGECHECKFLAG=1）。合并来源在 QMMergeCheckDetail，一个来源一行：
    // source_line_id 是来源 AUTOID（写进 rdrecords10.imergecheckautoid），iMPoIds / cmocode / imoseq 取该来源自己的
    // 生产订单行，icheckidbaks 仍是检验单 ID，表头不写 cmpocode（同 U8 客户端生成的单据）。可入库数量按来源算：
    // FREGQUANTITY + FCONQUANTIY − FSUMQUANTITY（超量规则见 MfgGenGuard）；来源 BPROINFLAG=1 视为已入库完毕。
    // U8 的 Insert("10") 回写来源 FSUMQUANTITY、表头 FsumQuantity、订单行 QualifiedInQty（按测试账套存量数据核对，
    // docs/u8-notes.md），提交前与删除时在同一事务里核对（MfgGenGuard），对不上回滚 409。
    internal static partial class MfgGen
    {
        const string MergeHint = "合并检验的检验单 source_line_id 是合并来源 AUTOID，见 vouchers/load 的 merge_sources";
        const string MergeSql = "select convert(varchar(20), m.AUTOID) as MergeId, convert(varchar(20), m.SOURCEAUTOID) as MoDId,"
            + " convert(varchar(40), isnull(m.FREGQUANTITY,0)) as RegQty, convert(varchar(40), isnull(m.FCONQUANTIY,0)) as ConQty,"
            + " convert(varchar(40), isnull(m.FSUMQUANTITY,0)) as SumQty, convert(varchar(5), isnull(m.BPROINFLAG,0)) as InDone"
            + " from QMMergeCheckDetail m where m.AUTOID=? and m.ID=?";

        static void LoadMerged(MfgJob job, GenSource source, Dictionary<string, object> check)
        {
            for (int i = 0; i < source.Lines.Length; i++)
            {
                try
                {
                    job.Lines.Add(MergeLine(job, source.Id, check, source.Lines[i]));
                }
                catch (BridgeException ex)
                {
                    throw FieldPath.Index(ex, "lines", i);
                }
            }
        }

        // 行来源 = 检验单表头（存货、检验单号、检验员、检验日期）叠上该来源的订单行和合并明细（MoDId、各数量）。
        static MfgLine MergeLine(MfgJob job, int checkId, Dictionary<string, object> check, object raw)
        {
            object conn = job.Ctx.Conn;
            Dictionary<string, object> line = MfgReq.LineOf(raw, true);
            int id = MfgReq.LineId(line);
            decimal qty = MfgReq.LineQty(line);
            Dictionary<string, object> src = Rows.One(conn, MergeSql, new object[] { id, checkId });
            if (src == null)
            {
                throw BridgeException.BadField("lines.source_line_id", "明细行不存在").WithHint(MergeHint);
            }
            if (!job.Red && CoRows.Col(src, "InDone") == "1")
            {
                throw new BridgeException(409, "state_mismatch", "该合并来源已入库完毕");
            }
            Dictionary<string, object> mo = Rows.One(conn, DetailSql, new object[] { CoRows.AsId(CoRows.Col(src, "MoDId")) });
            if (mo == null)
            {
                throw new BridgeException(409, "state_mismatch", "合并来源对应的生产订单不存在");
            }
            RequireReleased(CoRows.Col(mo, "Status"));
            if (CoRows.Col(mo, "ProdCode") != CoRows.Col(check, "CINVCODE"))
            {
                throw new BridgeException(409, "state_mismatch", "合并来源的生产订单存货与检验单不一致");
            }
            RequireLeft(job.Capped, qty, Num(src, "RegQty") + Num(src, "ConQty") - Num(src, "SumQty"));
            Dictionary<string, object> all = new Dictionary<string, object>(check);
            Overlay(all, mo);
            Overlay(all, src);
            MfgLine item = NewLine(line, id, qty, all);
            item.Merged = true;
            return item;
        }

        static void Overlay(Dictionary<string, object> into, Dictionary<string, object> from)
        {
            foreach (KeyValuePair<string, object> kv in from)
            {
                into[kv.Key] = kv.Value;
            }
        }
    }
}
