using System.Collections.Generic;

namespace U8Co
{
    // vouchers/load 读合并检验的检验单（QM03 / QM04，BMERGECHECKFLAG=1）时另附 merge_sources：每条合并明细一项，
    // source_line_id（QMMergeCheckDetail.AUTOID）是参照它生成产成品入库、不良品处理单时的 source_line_id。非合并检验不带这个键。
    // 参照合并检验生成不良品处理单的响应同样带它（Answer）。两处的字段权限都按 vouchers/load 遮蔽（MaskAliases）。
    // 只读 SQL，读线程池可用。
    internal static class QmMergeRead
    {
        internal const string Key = "merge_sources";
        // 不良数量同 U8 参照视图的口径（FDISQUANTITYS：样本合格破坏数按不良处理时计入）。
        const string Sql = "select convert(varchar(20), m.AUTOID) as AutoId, isnull(o.MoCode, isnull(m.SOURCECODE,'')) as SourceCode,"
            + " convert(varchar(20), isnull(d.SortSeq,0)) as MoSeq, convert(varchar(20), isnull(m.SOURCEAUTOID,0)) as SourceLine,"
            + " isnull(m.CINSPECTCODE,'') as InspectCode, convert(varchar(40), isnull(m.FREGQUANTITY,0)) as RegQty,"
            + " convert(varchar(40), isnull(m.FCONQUANTIY,0)) as ConQty, convert(varchar(40), isnull(m.FSUMQUANTITY,0)) as SumQty,"
            + " convert(varchar(40), isnull(v.FDISQUANTITYS,0)) as DisQty, convert(varchar(5), isnull(m.BREJFLAG,0)) as Rejected,"
            + " convert(varchar(5), case when m.CVOUCHTYPE='QM03' then isnull(m.BPUINFLAG,0) else isnull(m.BPROINFLAG,0) end) as InDone"
            + " from QMMergeCheckDetail m left join {0} v on v.AUTOID=m.AUTOID and v.ID=m.ID"
            + " left join mom_orderdetail d on m.CVOUCHTYPE='QM04' and d.MoDId=m.SOURCEAUTOID"
            + " left join mom_order o on o.MoId=d.MoId where m.ID=? order by m.AUTOID";

        // 检验单列 → 每项的键：列被字段权限拒绝时键置为 null（PermColumnMap）。
        internal static readonly string[][] MaskAliases = new string[][]
        {
            new string[] { "FREGQUANTITY", "qualified" }, new string[] { "FREGQUANTITY", "remaining" },
            new string[] { "FCONQUANTIY", "concession" }, new string[] { "FCONQUANTIY", "remaining" },
            new string[] { "FSUMQUANTITY", "stocked" }, new string[] { "FSUMQUANTITY", "remaining" },
            new string[] { "FDISQUANTITY", "unqualified" }, new string[] { "FDISQUANTITY", "reject_remaining" },
            new string[] { "CINSPECTCODE", "inspect_code" }, new string[] { "SOURCECODE", "mo_code" },
            new string[] { "CPROORDERCODE", "mo_code" }, new string[] { "SOURCECODE", "arrival_code" },
            new string[] { "SOURCEAUTOID", "mo_detail_id" }, new string[] { "SOURCEAUTOID", "arrival_line_id" },
            new string[] { "IPROORDERAUTOID", "mo_seq" }, new string[] { "BREJFLAG", "reject_remaining" },
            new string[] { "BPROINFLAG", "done" }, new string[] { "BPUINFLAG", "done" }
        };

        public static void Attach(object conn, VoucherKind kind, int id, Dictionary<string, object> head, Dictionary<string, object> body)
        {
            QmSpec spec = QmSpec.Of(kind);
            if (spec == null || spec.Inspect || !CoRows.FlagOf(head, "BMERGECHECKFLAG"))
            {
                return;
            }
            body[Key] = Sources(conn, spec.Incoming, id);
        }

        // 参照合并明细生成不良品处理单的响应：能读检验单的给全部明细（同 vouchers/load），否则只给所选的一条；
        // 字段权限按检验单的读取遮蔽。
        internal static void Answer(PermContext perm, QmRejJob job, List<object> all, Dictionary<string, object> body)
        {
            body[Key] = Visible(all, job.CanReadCheck, job.MergeId);
            PermRead.Mask(perm, job.Ctx == null ? null : job.Ctx.Item, Kinds.Find(job.Spec.CheckKind), body);
        }

        static List<object> Visible(List<object> all, bool canRead, int mergeId)
        {
            return canRead ? all : all.FindAll(delegate(object one)
            {
                return (int)((Dictionary<string, object>)one)["source_line_id"] == mergeId;
            });
        }

        internal static List<object> Sources(object conn, bool incoming, int id)
        {
            string sql = Sql.Replace("{0}", CoRows.Ident(QmMergeDom.ViewOf(incoming)));
            List<Dictionary<string, object>> rows = LineCap.QueryLines(conn, sql, new object[] { id });
            List<object> list = new List<object>();
            for (int i = 0; rows != null && i < rows.Count; i++)
            {
                list.Add(Source(rows[i], incoming));
            }
            return list;
        }

        internal static Dictionary<string, object> Source(Dictionary<string, object> row, bool incoming)
        {
            decimal reg = Dec(row, "RegQty");
            decimal con = Dec(row, "ConQty");
            decimal sum = Dec(row, "SumQty");
            decimal dis = Dec(row, "DisQty");
            decimal left = reg + con - sum;
            Dictionary<string, object> item = new Dictionary<string, object>();
            item["source_line_id"] = CoRows.AsId(CoRows.Col(row, "AutoId"));
            item[incoming ? "arrival_code" : "mo_code"] = CoRows.Col(row, "SourceCode");
            if (!incoming)
            {
                item["mo_seq"] = CoRows.AsId(CoRows.Col(row, "MoSeq"));
            }
            item[incoming ? "arrival_line_id" : "mo_detail_id"] = CoRows.AsId(CoRows.Col(row, "SourceLine"));
            item["inspect_code"] = CoRows.Col(row, "InspectCode");
            item["qualified"] = reg;
            item["concession"] = con;
            item["stocked"] = sum;
            item["remaining"] = left > 0m ? left : 0m;
            item["done"] = CoRows.Col(row, "InDone") == "1";
            item["unqualified"] = dis;
            // 还没有生成不良品处理单的不良数量（每条明细只能生成一张，生成后为 0）。
            item["reject_remaining"] = CoRows.Col(row, "Rejected") == "1" ? 0m : dis;
            return item;
        }

        static decimal Dec(Dictionary<string, object> row, string name)
        {
            return QmSql.Dec(CoRows.Col(row, name));
        }
    }
}
