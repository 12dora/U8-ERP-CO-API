using System;

namespace U8Co
{
    // 限额领料单的分单：12 参 Verify，第 10 个参数是分单字段名的集合（VB Collection）。集合由 USERPVO 的 DispatchList
    // 自己给出（属性 VouchFormats），传空或别的集合报「需要对象生单时出错」。
    internal static partial class StockCall
    {
        // USERPVO.DispatchList（没有登记 ProgID，按 CLSID 建）。
        static readonly Guid DispatchListId = new Guid("1d64b446-5569-413f-ae5a-44f53354ea96");

        // fields 是分单字段（cwhcode、cinvcode、cdepcode、cprocedurename、cmanager），须含 cwhcode：
        // 不按仓库分时，不同仓库的行会进同一张材料出库单，U8 不报错。生成单的主键由 U8 写进第 12 个参数的字典。
        // 用完由调用方 ReleaseSlot(args[9]) 并释放 args[11]。
        public static object[] SplitArgs(VoucherKind kind, int id, StockForms forms, string ufts, string[] fields, out int[] refs)
        {
            object dict = ComUtil.Create("Scripting.Dictionary");
            if (dict == null)
            {
                throw new BridgeException(503, "com_unavailable", "Scripting 未注册");
            }
            refs = new int[] { 2, 3, 4, 5, 6, 7, 8, 9, 10, 11 };
            return new object[]
            {
                kind.StType, id, "", forms.Conn, ufts, forms.Msg, true, true, false, SplitFields(fields), "", dict
            };
        }

        static object SplitFields(string[] fields)
        {
            if (Array.IndexOf(fields, "cwhcode") < 0)
            {
                throw new BridgeException(500, "internal", "分单字段缺少仓库");
            }
            object list = ComUtil.CreateId(DispatchListId, "USERPVO 分单字段集合");
            try
            {
                object names = ComUtil.Get(list, "VouchFormats");
                foreach (string field in fields)
                {
                    ComUtil.Call(names, "Add", new object[] { field });
                }
                return names;
            }
            finally
            {
                ComUtil.Final(list);
            }
        }
    }
}
