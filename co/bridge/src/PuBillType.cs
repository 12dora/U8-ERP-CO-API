using System;
using System.Collections.Generic;

namespace U8Co
{
    // 采购发票类型（PurBillVouch.cPBVBillType，往来明细的 cVouchType 同值）的唯一属主：01 专用发票、02 普通发票、03 运费发票。
    // 组件的单据键（Init 的 sBillType）、卡片和模板、名称都从这里取。
    internal static class PuBillType
    {
        internal const string Special = "01";
        internal const string Plain = "02";
        internal const string Freight = "03";

        // 三种发票的 SQL IN 列表，内容同 All。
        internal const string SqlIn = "N'01',N'02',N'03'";

        static readonly string[] All = new string[] { Special, Plain, Freight };

        internal static string[] List()
        {
            return (string[])All.Clone();
        }

        // 应付一侧按单据处理的类型：三种采购发票和应付单 P0。
        internal static string[] WithApBill()
        {
            return new string[] { Special, Plain, Freight, "P0" };
        }

        internal static bool Is(string type)
        {
            return Array.IndexOf(All, type) >= 0;
        }

        internal static string Title(string type)
        {
            return type == Freight ? "运费发票" : (type == Plain ? "采购普通发票" : "采购专用发票");
        }

        // VoucherCO_PU.Init 的单据键：专用 purbill（卡片 25），普通 ppurbill（2501），运费 ypurbill（2502）。
        internal static string Key(string type)
        {
            switch (type == null ? "" : type.Trim())
            {
                case Special:
                    return "purbill";
                case Plain:
                    return "ppurbill";
                case Freight:
                    return "ypurbill";
            }
            throw new BridgeException(409, "state_mismatch", "只支持采购专用发票、普通发票和运费发票");
        }

        // 表头 iVTid：专用、运费取各自卡片的缺省模板，普通固定 8165。
        internal static string Template(object conn, string type)
        {
            if (type == Plain)
            {
                return "8165";
            }
            return type == Freight ? MetaFieldsVt.CardDefault(conn, "2502", "8167") : MetaFieldsVt.Stamp(conn, "purchase_invoice");
        }

        // 采购结算只收专用、普通发票：运费发票行没有对应的入库行，U8 在手工结算里把它分摊到其他行或单独做费用结算。
        internal static bool Settles(string type)
        {
            return type == Special || type == Plain;
        }
    }
}
