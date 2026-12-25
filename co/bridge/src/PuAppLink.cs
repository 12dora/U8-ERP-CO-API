using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 请购单行按销售订单行做需求跟踪：sotype=1，sodid 是 SO_SODetails.iSOsID 的文本，订单号 csocode、行号 irowno 取自该订单行。
    // U8 保存请购单时不回写销售订单，订单行存在且订单已审核由这里核对：保存前按操作员的销售订单读取权限解析，
    // 保存事务内加锁重查（Recheck）。
    // 组件按行 DOM 上的 irequiretrackstyle 放行 sotype=1（实测），U8 客户端选存货时带出；取值同视图 pu_AppBody：
    // 存货勾选订单跟踪时为需求跟踪方式（未设为 2，按订单行），否则 0。不是按订单行跟踪的存货由 U8 拒绝。
    internal static class PuAppLink
    {
        const string ByOrderLine = "1";
        const string None = "0";
        static readonly string[] Keys = new string[] { "sotype", "sodid", "csocode", "irowno" };
        const string LineSql = "select convert(varchar(20), m.ID) as id, m.cSOCode as code, m.cVerifier as verifier,"
            + " convert(varchar(20), d.iRowNo) as rowno"
            + " from SO_SODetails d inner join SO_SOMain m on m.ID=d.ID where d.iSOsID=?";
        const string StyleSql = "select convert(varchar(10), case when isnull(i.bTrackSaleBill,0)<>0"
            + " then isnull(nullif(s.iRequireTrackStyle,0),2) else 0 end)"
            + " from Inventory i left join Inventory_Sub s on s.cInvSubCode=i.cInvCode where i.cInvCode=?";

        // 写完行字段后调用：带订单行跟踪的行（新给的或原有的）补上存货的需求跟踪方式。
        internal static void PaintStyle(object conn, object dom, object row, List<string> schema)
        {
            if (DomRows.Get(row, "sotype").Trim() != ByOrderLine)
            {
                return;
            }
            string style = Rows.Scalar(conn, StyleSql, new object[] { DomRows.Get(row, "cinvcode").Trim() });
            DomRows.Set(dom, row, "irequiretrackstyle", style ?? None, schema);
        }

        // 登录前的字段校验。sodid 空串表示去掉跟踪。
        internal static void Check(Dictionary<string, string> line)
        {
            bool typed = line.ContainsKey("sotype");
            if (!line.ContainsKey("sodid"))
            {
                if (typed)
                {
                    throw BridgeException.BadField("lines.sodid", "sotype 必须和 sodid 一起给");
                }
                return;
            }
            string id = PuAppFields.Get(line, "sodid").Trim();
            string want = id.Length == 0 ? None : ByOrderLine;
            if (typed && PuAppFields.Get(line, "sotype").Trim() != want)
            {
                throw BridgeException.BadField("lines.sotype", "只支持按销售订单行跟踪（sotype=1；去掉跟踪时为 0）");
            }
            if (id.Length > 0 && CoRows.AsId(id) <= 0)
            {
                throw BridgeException.BadField("lines.sodid", "sodid 必须是销售订单行标识");
            }
        }

        // 新增行。
        internal static void Resolve(WorkContext ctx, List<Dictionary<string, string>> lines)
        {
            for (int i = 0; i < lines.Count; i++)
            {
                At(ctx, lines[i], i);
            }
        }

        // 修改的行操作。
        internal static void Resolve(WorkContext ctx, List<PuOp> ops)
        {
            Resolve(ctx, FieldsOf(ops));
        }

        // 保存事务内、保存之前：先锁住全部订单行（SoSrcLock，顺序与请求里各行的顺序无关），再按请求的行顺序重读核对：
        // 订单行仍存在、订单仍已审核、订单号和行号与解析时一致；锁持有到事务结束。
        internal static void Recheck(object conn, List<Dictionary<string, string>> lines)
        {
            LockOf(lines, delegate(int id) { return CoRows.AsId(CoRows.Col(RowOf(conn, id), "id")); }).Take(conn);
            for (int i = 0; i < lines.Count; i++)
            {
                string id = IdOf(lines[i]);
                if (id.Length == 0)
                {
                    continue;
                }
                try
                {
                    Unchanged(lines[i], RowOf(conn, CoRows.AsId(id)));
                }
                catch (BridgeException ex)
                {
                    throw FieldPath.Index(ex, "lines", i);
                }
            }
        }

        // 要锁的订单和订单行；orderOf 由订单行主键查订单主键，行已不存在时为 0。
        internal static SrcLock LockOf(List<Dictionary<string, string>> lines, Func<int, int> orderOf)
        {
            HashSet<int> ids = new HashSet<int>();
            for (int i = 0; i < lines.Count; i++)
            {
                ids.Add(CoRows.AsId(IdOf(lines[i])));
            }
            ids.Remove(0);
            SrcLock held = new SoSrcLock().Add(SoSrcLock.Line, ids);
            foreach (int id in ids)
            {
                held.Add(SoSrcLock.Order, orderOf(id));
            }
            return held;
        }

        static Dictionary<string, object> RowOf(object conn, int line)
        {
            return Rows.One(conn, LineSql, new object[] { line });
        }

        internal static void Recheck(object conn, List<PuOp> ops)
        {
            Recheck(conn, FieldsOf(ops));
        }

        // line 是解析过的行字段，row 是订单行现值。
        internal static void Unchanged(Dictionary<string, string> line, Dictionary<string, object> row)
        {
            Dictionary<string, string> now = new Dictionary<string, string>(line, StringComparer.OrdinalIgnoreCase);
            Stamp(now, row);
            if (now["csocode"] != line["csocode"] || now["irowno"] != line["irowno"])
            {
                throw new BridgeException(409, "state_mismatch", "销售订单行已变更");
            }
        }

        static List<Dictionary<string, string>> FieldsOf(List<PuOp> ops)
        {
            return ops.ConvertAll(delegate(PuOp op) { return op.Fields; });
        }

        static string IdOf(Dictionary<string, string> line)
        {
            return line == null || !line.ContainsKey("sodid") ? "" : PuAppFields.Get(line, "sodid").Trim();
        }

        static void At(WorkContext ctx, Dictionary<string, string> line, int index)
        {
            if (line == null || !line.ContainsKey("sodid"))
            {
                return;
            }
            try
            {
                string id = IdOf(line);
                Stamp(line, id.Length == 0 ? null : Readable(ctx, CoRows.AsId(id)));
            }
            catch (BridgeException ex)
            {
                throw FieldPath.Index(ex, "lines", index);
            }
        }

        // 订单行及所属订单；操作员读不了该销售订单时 403，不给出订单的任何信息。
        static Dictionary<string, object> Readable(WorkContext ctx, int line)
        {
            Dictionary<string, object> row = RowOf(ctx.Conn, line);
            if (row != null)
            {
                PermRead.Require(ctx, Kinds.Find("sale_order"), CoRows.AsId(CoRows.Col(row, "id")));
            }
            return row;
        }

        // 把跟踪字段补齐到调用方字段上；row 是订单行（code、verifier、rowno），sodid 为空时不用。
        internal static void Stamp(Dictionary<string, string> line, Dictionary<string, object> row)
        {
            string id = PuAppFields.Get(line, "sodid").Trim();
            if (id.Length == 0)
            {
                Set(line, None, "", "", "");
                return;
            }
            if (row == null)
            {
                throw BridgeException.BadField("lines.sodid", "销售订单行不存在");
            }
            if (CoRows.Col(row, "verifier").Length == 0)
            {
                throw new BridgeException(409, "state_mismatch", "销售订单未审核");
            }
            Set(line, ByOrderLine, CoRows.AsId(id).ToString(CultureInfo.InvariantCulture), CoRows.Col(row, "code"),
                CoRows.Col(row, "rowno"));
        }

        static void Set(Dictionary<string, string> line, string type, string id, string code, string rowNo)
        {
            string[] values = new string[] { type, id, code, rowNo };
            for (int i = 0; i < Keys.Length; i++)
            {
                line[Keys[i]] = values[i];
            }
        }

        // 要从行上清掉的跟踪字段（空值）。
        internal static Dictionary<string, string> Cleared(Dictionary<string, string> line)
        {
            Dictionary<string, string> put = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < Keys.Length; i++)
            {
                if (line.ContainsKey(Keys[i]) && line[Keys[i]].Length == 0)
                {
                    put[Keys[i]] = "";
                }
            }
            return put;
        }
    }
}
