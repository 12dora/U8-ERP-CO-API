using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 销售出库参照发货单（蓝字）或退货单（红字，StockGenSaleRed）。
    internal static partial class StockGen
    {

        // 蓝字（sign 1）要蓝字发货单，红字（sign −1，source_type=sale_return）要退货单（同表 bReturnFlag=1）。
        // 蓝字另查整单有没有剩余；红字的整单剩余按有效应出行判（PrepareOut），不在这里按合计判。
        static void RefuseDispatch(object conn, int id, int sign)
        {
            Dictionary<string, object> row = Rows.One(conn, DispSql, new object[] { id });
            if (row == null)
            {
                throw new BridgeException(404, "not_found", "单据不存在");
            }
            bool red = CoRows.FlagOf(row, "bReturnFlag");
            if (CoRows.Col(row, "cVouchType") != "05" || red != (sign < 0))
            {
                throw BridgeException.BadField("source_type", sign < 0 ? "来源须为退货单（红字发货单）"
                    : "仅支持蓝字发货单；参照退货单生成红字销售出库请用 source_type: sale_return");
            }
            if (CoRows.Col(row, "cVerifier").Length == 0)
            {
                throw new BridgeException(409, "state_mismatch", "单据未审核");
            }
            if (CoRows.Col(row, "cCloser").Length > 0)
            {
                throw new BridgeException(409, "state_mismatch", "单据已关闭");
            }
            if (sign < 0)
            {
                return;
            }
            decimal left;
            string remain = Rows.Scalar(conn, RemainSql, new object[] { id });
            if (!StockUnits.Dec(remain, out left) || left <= 0m)
            {
                throw new BridgeException(409, "state_mismatch", "没有可出库数量");
            }
        }

        static void RefuseHead(Dictionary<string, object> head)
        {
            if (head == null)
            {
                return;
            }
            foreach (KeyValuePair<string, object> kv in head)
            {
                throw BridgeException.BadField(FieldPath.Join("head", kv.Key), "不能设置字段 " + kv.Key);
            }
        }

        static int MaxOut(object conn, VoucherKind kind, int dlid)
        {
            string sql = "select max(" + kind.IdColumn + ") from " + kind.HeadTable + " where cDLCode=?";
            return ReadId(conn, sql, dlid.ToString(CultureInfo.InvariantCulture));
        }

        // MakeOutVouch 之后在当前事务连接上查比调用前 max(ID) 更大的新单；跨仓库时一张发货单会出多张出库单。
        static List<int> ListOut(object conn, VoucherKind kind, string key, int floor)
        {
            string sql = "select " + kind.IdColumn + " from " + kind.HeadTable
                + " where cDLCode=? and " + kind.IdColumn + ">? order by " + kind.IdColumn;
            List<Dictionary<string, object>> rows = Rows.Query(conn, sql, new object[] { key, floor }, 1000);
            List<int> ids = new List<int>();
            for (int i = 0; i < rows.Count; i++)
            {
                int id = FirstId(rows[i]);
                if (id > floor)
                {
                    ids.Add(id);
                }
            }
            return ids;
        }

        static int FirstId(Dictionary<string, object> row)
        {
            if (row == null)
            {
                return 0;
            }
            foreach (object value in row.Values)
            {
                return CoRows.AsId(value);
            }
            return 0;
        }

        static int[] CopyIds(List<int> ids)
        {
            int[] all = new int[ids.Count];
            for (int i = 0; i < ids.Count; i++)
            {
                all[i] = ids[i];
            }
            return all;
        }

    }
}
