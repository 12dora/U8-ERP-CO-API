using System;
using System.Collections.Generic;

namespace U8Co
{
    // 采购、库存单据的 vouchers/load：用 SQL 读 U8 组件自己读的那组视图，存成同样的 ADO 持久化 DOM，响应仍由 CoRows.Pack /
    // StockMsg.Loaded 生成。只用 ctx.Conn，不打开组件、不取单据锁，进读线程池（RouteClass 按 Has 判断）。
    // 哪些类型走视图、各读哪个视图只在这里：库存单据的视图名归 StockDom.ViewName，计算列归 StockDomLoad；采购单据见下表。
    internal static class ViewRead
    {
        // {类型, 表头视图, 表体视图, 单据主键列, 表体排序列}。组件返回的 DOM 在视图列后多一列 editprop。
        static readonly string[][] Purchase = new string[][]
        {
            new string[] { "purchase_order", "zpurpoheader", "zpurpotail", "poid", "id" },
            new string[] { "arrival", "pu_ArrHead", "pu_arrbody", "id", "autoid" },
            new string[] { "purchase_return", "pu_ArrHead", "pu_arrbody", "id", "autoid" },
            new string[] { PuRet.RejectKind, "pu_ArrHead", "pu_arrbody", "id", "autoid" },
            new string[] { PuAppRoutes.KindName, "pu_AppHead", "pu_AppBody", "id", "autoid" },
            new string[] { PuPriceReq.KindName, "v_pu_pricejustmain", "v_pu_pricejustdetail", "id", "autoid" }
        };

        // 该类型的 vouchers/load 是否读视图。货位调整单另有自己的读取（PositionAdjust.Load）。
        internal static bool Has(string type)
        {
            if (Find(type) != null)
            {
                return true;
            }
            VoucherKind kind = Kinds.Find(type);
            return kind != null && kind.Family == "st" && StockDom.ViewName(kind.StType, true) != null
                && kind.Name != PositionAdjust.KindName;
        }

        static string[] Find(string type)
        {
            for (int i = 0; i < Purchase.Length; i++)
            {
                if (Purchase[i][0] == type)
                {
                    return Purchase[i];
                }
            }
            return null;
        }

        internal static string HeadSql(string type)
        {
            string[] row = Find(type);
            return Select(row[1], row[3]);
        }

        internal static string BodySql(string type)
        {
            string[] row = Find(type);
            return Select(row[2], row[3]) + " order by " + row[4];
        }

        static string Select(string view, string key)
        {
            return "set no_browsetable off; select *, '' as editprop from " + view + " where " + key + "=?";
        }

        // doms[0]、doms[1] 换成表头、表体 DOM（同组件 GetVoucherDataById 的两个出参）。表头视图无行时按 headExists 区分缺失与不可读。
        internal static void Load(object conn, VoucherKind kind, int id, object[] doms, Func<bool> headExists)
        {
            try
            {
                doms[0] = Read(conn, HeadSql(kind.Name), id, true);
            }
            catch (BridgeException ex)
            {
                throw Reasons.ClassifyEmptyLoad(ex, headExists);
            }
            doms[1] = Read(conn, BodySql(kind.Name), id, false);
        }

        static object Read(object conn, string sql, int id, bool requireRow)
        {
            AdoXml.QueryArg[] args = new AdoXml.QueryArg[] { AdoXml.QueryArg.Int("id", id) };
            return AdoXml.LoadDom(conn, sql, args, AdoXml.AdLockReadOnly, requireRow);
        }
    }
}
