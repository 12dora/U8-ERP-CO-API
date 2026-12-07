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
        public static object Build(StockSnJob job, object sn, object conn, object head, object body, List<int> lineIds)
        {
            object loaded = Load(job.Ctx, sn, conn, job.Spec, head, body);
            object dom = null;
            try
            {
                dom = Reparse(loaded);
                Fill(dom, lineIds, job.Plan);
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

        static object Load(WorkContext ctx, object sn, object conn, StockSnSpec spec, object head, object body)
        {
            object dom = Rows.NewDom();
            object top = Rows.NewDom();
            object[] args = new object[] { conn, spec.StType, dom, top, "", head, body, true };
            try
            {
                object ret = ComUtil.CallRef(sn, "Load", args, new int[] { 0, 1, 2, 3, 4, 5, 6, 7 });
                string err = Values.Text(args[4]).Trim();
                if (!Values.Flag(ret) || err.Length > 0)
                {
                    StockCall.AddDetail(ctx, "SN Load " + err);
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
                StockCall.SeenConn(ctx, conn, args, 0);
                StockSnSave.Release(args, 3, top);
                StockSnSave.Release(args, 5, head);
                StockSnSave.Release(args, 6, body);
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

        // 按表体主键分组 U8 给的空行；请求的个数与空行数不符（存货不是序列号管理、数量不符）就不保存。
        // 行节点是 COM 对象，用完（含出错）逐个释放。
        static void Fill(object dom, List<int> lineIds, StockSnPlan plan)
        {
            List<object> all = DomRows.RowsOf(dom);
            try
            {
                Dictionary<int, List<object>> byLine = Group(all);
                List<string> schema = DomRows.Schema(dom);
                for (int i = 0; i < lineIds.Count; i++)
                {
                    List<object> rows;
                    if (!byLine.TryGetValue(lineIds[i], out rows))
                    {
                        rows = new List<object>();
                    }
                    FillLine(dom, schema, rows, plan.Lines[i], i);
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

        static void FillLine(object dom, List<string> schema, List<object> rows, string[] serials, int index)
        {
            if (serials == null)
            {
                for (int k = 0; k < rows.Count; k++)
                {
                    DomRows.RemoveRow(rows[k]);
                }
                return;
            }
            if (rows.Count != serials.Length)
            {
                throw new BridgeException(409, "state_mismatch", "第 " + (index + 1).ToString(CultureInfo.InvariantCulture)
                    + " 行：U8 要求的序列号个数为 " + rows.Count.ToString(CultureInfo.InvariantCulture) + "，序列号没有保存");
            }
            for (int k = 0; k < rows.Count; k++)
            {
                DomRows.Set(dom, rows[k], "cinvsn", serials[k], schema);
            }
        }
    }
}
