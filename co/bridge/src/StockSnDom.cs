using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 序列号组件的 DOM：Load(cn, 单据类型, 序列号, 序列号表头, err, 表头, 表体, bAddew=true) 按表体每行数量给出 editprop=A 的空行
    // （只给序列号管理的存货，ivouchsid = 表体主键，仓库、货位、批次等已带好），桥只填 cinvsn；请求没给序列号的行删掉它的空行。
    // U8 新加的 z:row 不带命名空间，按 XPath 选不到：取 xml 重新 loadXML 后再改。
    internal static class StockSnDom
    {
        public static object Build(StockSnJob job, object conn)
        {
            object loaded = Load(job, conn);
            object dom = null;
            try
            {
                dom = Reparse(loaded);
                Fill(dom, job.Targets);
                object keep = dom;
                dom = null;
                return keep;
            }
            finally
            {
                ComUtil.Final(dom);
                ComUtil.Final(loaded);
            }
        }

        static object Load(StockSnJob job, object conn)
        {
            object dom = Rows.NewDom();
            object top = Rows.NewDom();
            object[] args = new object[] { conn, job.Spec.StType, dom, top, "", job.Head, job.Body, true };
            try
            {
                object ret = ComUtil.CallRef(job.Sn, "Load", args, new int[] { 0, 1, 2, 3, 4, 5, 6, 7 });
                string err = Values.Text(args[4]).Trim();
                if (!Values.Flag(ret) || err.Length > 0)
                {
                    StockCall.AddDetail(job.Ctx, "SN Load " + err);
                    throw new BridgeException(409, "u8_rejected", err.Length > 0 ? err : "U8 序列号组件读取失败");
                }
                object keep = args[2] ?? dom;
                if (!object.ReferenceEquals(keep, dom))
                {
                    ComUtil.Final(dom);
                }
                dom = null;
                args[2] = null;
                return keep;
            }
            finally
            {
                StockCall.SeenConn(job.Ctx, conn, args, 0);
                StockSnSave.Release(args, 3, top);
                StockSnSave.Release(args, 5, job.Head);
                StockSnSave.Release(args, 6, job.Body);
                ComUtil.Final(top);
                ComUtil.Final(dom);
            }
        }

        static object Reparse(object loaded)
        {
            string xml = Values.Text(ComUtil.Get(loaded, "xml"));
            object dom = Rows.NewDom();
            if (!Values.Flag(ComUtil.Call(dom, "loadXML", new object[] { xml })))
            {
                ComUtil.Final(dom);
                throw new BridgeException(500, "internal", "序列号 DOM 解析失败");
            }
            Rows.UseXPath(dom);
            return dom;
        }

        // 按表体主键分组 U8 给的空行；请求的个数与空行数不符（存货不是序列号管理、数量不符）就不保存。没带序列号的行删掉空行。
        // 行节点是 COM 对象，用完（含出错）逐个释放。
        static void Fill(object dom, List<StockSnTarget> targets)
        {
            List<object> all = DomRows.RowsOf(dom);
            try
            {
                Dictionary<int, List<object>> byLine = Group(all);
                List<string> schema = DomRows.Schema(dom);
                foreach (StockSnTarget target in targets)
                {
                    FillLine(dom, schema, byLine, target);
                    byLine.Remove(target.Line);
                }
                foreach (List<object> rest in byLine.Values)
                {
                    rest.ForEach(DomRows.RemoveRow);
                }
            }
            finally
            {
                for (int k = 0; k < all.Count; k++)
                {
                    ComUtil.ReleaseOne(all[k]);
                }
            }
        }

        static Dictionary<int, List<object>> Group(List<object> all)
        {
            Dictionary<int, List<object>> byLine = new Dictionary<int, List<object>>();
            for (int k = 0; k < all.Count; k++)
            {
                int line = CoRows.AsId(DomRows.Get(all[k], "ivouchsid"));
                List<object> list;
                if (!byLine.TryGetValue(line, out list))
                {
                    list = new List<object>();
                    byLine[line] = list;
                }
                list.Add(all[k]);
            }
            return byLine;
        }

        static void FillLine(object dom, List<string> schema, Dictionary<int, List<object>> byLine, StockSnTarget target)
        {
            List<object> rows;
            int count = byLine.TryGetValue(target.Line, out rows) ? rows.Count : 0;
            int want = target.Serials.Length;
            if (target.Kept ? count < want : count != want)
            {
                throw new BridgeException(409, "state_mismatch", "U8 要求该行的序列号个数为 "
                    + count.ToString(CultureInfo.InvariantCulture) + "，与请求不符，序列号没有保存").WithField(target.At);
            }
            for (int k = 0; k < want; k++)
            {
                DomRows.Set(dom, rows[k], "cinvsn", target.Serials[k], schema);
                Restore(dom, rows[k], target.Cells == null ? null : target.Cells[k], schema);
            }
            for (int k = want; k < count; k++)
            {
                DomRows.RemoveRow(rows[k]);
            }
        }

        // 修改时原有序列号的备注、自定义项、货位。
        static void Restore(object dom, object row, Dictionary<string, string> cells, List<string> schema)
        {
            if (cells == null)
            {
                return;
            }
            foreach (KeyValuePair<string, string> kv in cells)
            {
                DomRows.Set(dom, row, kv.Key, kv.Value, schema);
            }
        }
    }
}
