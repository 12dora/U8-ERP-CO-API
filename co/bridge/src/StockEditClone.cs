using System;
using System.Collections.Generic;

namespace U8Co
{
    // 修改库存单据时新增一行：克隆已装入的表体行。
    internal static partial class StockEdit
    {
        // 实测只有克隆已装入的表体行才能新增。新行只留表头外键、行号和 editprop。
        static object AppendClone(object dom, object seed)
        {
            object parent = null;
            object copy = null;
            try
            {
                parent = ComUtil.Get(seed, "parentNode");
                if (parent == null || parent is DBNull)
                {
                    throw new BridgeException(500, "internal", "模板没有行");
                }
                copy = ComUtil.Call(seed, "cloneNode", new object[] { true });
                if (copy == null || copy is DBNull)
                {
                    throw new BridgeException(500, "internal", "模板没有行");
                }
                ComUtil.Call(parent, "appendChild", new object[] { copy });
            }
            finally
            {
                ComUtil.Final(copy);
                ComUtil.ReleaseOne(parent);
            }
            return LastRow(dom);
        }

        static object LastRow(object dom)
        {
            List<object> rows = DomRows.RowsOf(dom);
            try
            {
                if (rows.Count == 0)
                {
                    throw new BridgeException(500, "internal", "模板没有行");
                }
                object keep = rows[rows.Count - 1];
                rows[rows.Count - 1] = null;
                return keep;
            }
            finally
            {
                Release(rows);
            }
        }
    }
}
