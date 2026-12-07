using System;
using System.Collections.Generic;

namespace U8Co
{
    // 序列号新增的预检（StockSnSave.Precheck，取单号之前、不在事务里，同其他库存单据的档案预检）：账套启用序列号管理（ST.bEnableSNManage），
    // 带 serials 的行存货是序列号管理（Inventory.bSerial）。序列号本身的状态（入库重复、出库不在库）由 U8 序列号组件
    // 保存时判断，拒绝原文 409 u8_rejected。
    internal static class StockSnCheck
    {
        const string OptSql = "select cValue from AccInformation where cSysID=N'ST' and cName=N'bEnableSNManage'";
        const string InvSql = "select convert(varchar(5), isnull(bSerial,0)) as s from Inventory where cInvCode=?";

        public static void Run(object conn, StockSnPlan plan, object[] lines)
        {
            if (!On(Rows.Scalar(conn, OptSql, new object[0])))
            {
                throw new BridgeException(409, "state_mismatch", "账套未启用序列号管理（库存选项），不能填 serials");
            }
            for (int i = 0; i < lines.Length; i++)
            {
                if (plan.Lines[i] == null)
                {
                    continue;
                }
                Dictionary<string, object> line = lines[i] as Dictionary<string, object>;
                string inv = MfgReq.Text(line, "cinvcode");
                string flag = Rows.Scalar(conn, InvSql, new object[] { inv });
                string at = FieldPath.Join(FieldPath.Item("lines", i), StockSn.Key);
                if (flag == null)
                {
                    throw BridgeException.BadField(at, "存货不存在：" + inv);
                }
                if (flag.Trim() != "1")
                {
                    throw BridgeException.BadField(at, "存货 " + inv + " 未启用序列号管理，不能填 serials");
                }
            }
        }

        // AccInformation 的布尔选项存 True / False（也见过 1 / 0）。
        internal static bool On(string value)
        {
            string text = value == null ? "" : value.Trim();
            return string.Equals(text, "true", StringComparison.OrdinalIgnoreCase) || text == "1";
        }
    }
}
