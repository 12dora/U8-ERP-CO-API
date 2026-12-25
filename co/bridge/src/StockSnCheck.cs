using System;
using System.Collections.Generic;

namespace U8Co
{
    // 序列号的预检（StockSnSave.Precheck，取单号之前）：账套启用序列号管理（ST.bEnableSNManage），带 serials 的行存货是
    // 序列号管理（Inventory.bSerial），同一存货的序列号在整张请求里不重复。序列号本身的状态（入库重复、出库不在库）由 U8
    // 序列号组件保存时判断，拒绝原文 409 u8_rejected。
    internal static class StockSnCheck
    {
        const string OptSql = "select cValue from AccInformation where cSysID=N'ST' and cName=N'bEnableSNManage'";
        const string InvSql = "select convert(varchar(5), isnull(bSerial,0)) as s from Inventory where cInvCode=?";

        // invs：各行的存货编码，与 plan.Lines 一一对应。
        public static void Run(object conn, StockSnPlan plan, string[] invs)
        {
            RequireEnabled(conn);
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < invs.Length; i++)
            {
                if (plan.Lines[i] == null)
                {
                    continue;
                }
                RequireManaged(conn, invs[i], plan.Paths[i]);
                StockSnReq.Unique(seen, invs[i], plan.Lines[i], plan.Paths[i]);
            }
        }

        internal static void RequireEnabled(object conn)
        {
            if (!Enabled(conn))
            {
                throw new BridgeException(409, "state_mismatch", "账套未启用序列号管理（库存选项），不能填 serials");
            }
        }

        // 存货存在并且是序列号管理。at 是 serials 的字段路径。
        internal static void RequireManaged(object conn, string inv, string at)
        {
            string flag = Rows.Scalar(conn, InvSql, new object[] { inv });
            if (flag == null)
            {
                throw BridgeException.BadField(at, "存货不存在：" + inv);
            }
            if (flag.Trim() != "1")
            {
                throw BridgeException.BadField(at, "存货 " + inv + " 未启用序列号管理，不能填 serials");
            }
        }

        // AccInformation 的布尔选项存 True / False（也见过 1 / 0）。
        internal static bool On(string value)
        {
            string text = value == null ? "" : value.Trim();
            return string.Equals(text, "true", StringComparison.OrdinalIgnoreCase) || text == "1";
        }

        // 账套库存选项「启用序列号管理」，写入预检和序列号查询（ListSn*.cs）都从这里读。只看 cValue。
        internal static bool Enabled(object conn)
        {
            return On(Rows.Scalar(conn, OptSql, new object[0]));
        }
    }
}
