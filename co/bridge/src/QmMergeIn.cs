using System.Collections.Generic;

namespace U8Co
{
    // 合并检验（BMERGECHECKFLAG=1）的检验单入库时取一条合并来源（QMMergeCheckDetail 一行）：来料检验单 → 采购入库、
    // 产品检验单 → 产成品入库共用。source_line_id 是来源 AUTOID，写进入库行 imergecheckautoid；
    // 可入库数量 = FREGQUANTITY + FCONQUANTIY − FSUMQUANTITY；来源的入库完毕标记为 1 视为已入库完毕。
    internal static class QmMergeIn
    {
        // 入库完毕标记：采购入库 BPUINFLAG，产成品入库 BPROINFLAG。
        internal const string PurchaseDone = "BPUINFLAG";
        internal const string ProductDone = "BPROINFLAG";
        const string Hint = "合并检验的检验单 source_line_id 是合并来源 AUTOID，见 vouchers/load 的 merge_sources";

        // doneColumn 只取上面两个常量。
        internal static string Sql(string doneColumn)
        {
            string sql = "select convert(varchar(20), m.AUTOID) as MergeId, convert(varchar(20), m.SOURCEAUTOID) as SourceLine,"
                + " convert(varchar(40), isnull(m.FREGQUANTITY,0)) as RegQty, convert(varchar(40), isnull(m.FCONQUANTIY,0)) as ConQty,"
                + " convert(varchar(40), isnull(m.FSUMQUANTITY,0)) as SumQty, convert(varchar(5), isnull(m." + doneColumn + ",0)) as InDone";
            return sql + FreeColumns("m") + " from QMMergeCheckDetail m where m.AUTOID=? and m.ID=?";
        }

        // 自由项 1 到 10，逗号开头，列别名 cfree1 … cfree10。空值取空串：读行时丢弃 NULL 列，
        // 合并来源叠到检验单表头上会留下表头的值。
        internal static string FreeColumns(string alias)
        {
            string sql = "";
            for (int i = 1; i <= 10; i++)
            {
                sql = sql + ", isnull(" + alias + ".CFREE" + i + ", '') as cfree" + i;
            }
            return sql;
        }

        // red：红字退回不看入库完毕标记。
        internal static Dictionary<string, object> Load(object conn, int mergeId, int checkId, string doneColumn, bool red)
        {
            Dictionary<string, object> row = Rows.One(conn, Sql(doneColumn), new object[] { mergeId, checkId });
            if (row == null)
            {
                throw BridgeException.BadField("lines.source_line_id", "明细行不存在").WithHint(Hint);
            }
            if (!red && CoRows.Col(row, "InDone") == "1")
            {
                throw new BridgeException(409, "state_mismatch", "该合并来源已入库完毕");
            }
            return row;
        }

        internal static void Overlay(Dictionary<string, object> into, Dictionary<string, object> from)
        {
            foreach (KeyValuePair<string, object> kv in from)
            {
                into[kv.Key] = kv.Value;
            }
        }
    }
}
