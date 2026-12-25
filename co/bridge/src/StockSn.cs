using System;
using System.Collections.Generic;

namespace U8Co
{
    // 库存单据的序列号（ST_SNDetail_*）：按单据类型短码登记明细表、序列号组件用的单据类型和取单据 DOM 的视图。
    // 读取（StockSnRead）走 SQL；写入（StockSnSave，修改时由 StockSnEdit 先清后写）走 U8 序列号组件 UFSTSNCO.clsUFSTSNCO.Save，不直接写表。
    internal sealed class StockSnSpec
    {
        public string StType;
        // 序列号明细表，iVouchID = 表头主键，iVouchsID = 表体主键。
        public string Detail;
        // 交给序列号组件的表头、表体 DOM 的视图（U8 自己的 V_ST_SN* 视图）。
        public string HeadView;
        public string BodyView;
        // 表体表与外键、主键。
        public string BodyTable;
        public string BodyFk;
        public string BodyKey;
        // 表体上来源行主键的列，与行号、存货一起对应新增的行（StockNewRows，多货位也用）；没有来源的类型为空数组。
        public string[] Sources;
        // 调拨单：明细表是 cOutWhCode / cInWhCode、cOutPosition / cINPosition。
        public bool Transfer;
    }

    internal static class StockSn
    {
        // 请求明细行上的字段名。
        public const string Key = "serials";
        public const int MaxLength = 60;

        static readonly StockSnSpec[] Specs = new StockSnSpec[]
        {
            Spec("01", "ST_SNDetail_PUIN", "V_ST_SNRdrecord01", "V_ST_SNRdrecords01", "rdrecords01", "iPOsID", "iArrsId", "iCheckIdBaks",
                "imergecheckautoid", "iRejectIds"),
            Spec("08", "ST_SNDetail_OtherIN", "V_ST_SNRdrecord08", "V_ST_SNRdrecords08", "rdrecords08"),
            Spec("09", "ST_SNDetail_OtherOut", "V_ST_SNRdrecord09", "V_ST_SNRdrecords09", "rdrecords09"),
            Spec("10", "ST_SNDetail_PROIN", "V_ST_SNRdrecord10", "V_ST_SNRdrecords10", "rdrecords10", "iMPoIds", "iCheckIdBaks",
                "imergecheckautoid", "iRejectIds"),
            Spec("11", "ST_SNDetail_MaOut", "V_ST_SNRdrecord11", "V_ST_SNRdreCords_MA", "rdrecords11", "iMPoIds", "iMaIDs"),
            Spec("32", "ST_SNDetail_SaleOut", "V_ST_SNRdrecord32", "V_ST_SNRdrecords32", "rdrecords32", "iDLsID"),
            TransferSpec()
        };

        static StockSnSpec Spec(string st, string detail, string headView, string bodyView, string bodyTable,
            params string[] sources)
        {
            StockSnSpec spec = new StockSnSpec();
            spec.StType = st;
            spec.Detail = detail;
            spec.HeadView = headView;
            spec.BodyView = bodyView;
            spec.BodyTable = bodyTable;
            spec.BodyFk = "ID";
            spec.BodyKey = "AutoID";
            spec.Sources = sources;
            return spec;
        }

        static StockSnSpec TransferSpec()
        {
            StockSnSpec spec = Spec("12", "ST_SNDetail_Tran", "V_ST_SNTransVouch", "V_ST_SNTransVouchs", "TransVouchs", "iTRIds");
            spec.BodyKey = "autoID";
            spec.Transfer = true;
            return spec;
        }

        // 不是这七类返回 null。
        public static StockSnSpec Find(VoucherKind kind)
        {
            if (kind == null || kind.StType == null)
            {
                return null;
            }
            for (int i = 0; i < Specs.Length; i++)
            {
                if (Specs[i].StType == kind.StType)
                {
                    return Specs[i];
                }
            }
            return null;
        }

        // 明细行上 serials 的实际键名（不分大小写），没带返回 null。
        public static string KeyOf(Dictionary<string, object> line)
        {
            if (line == null)
            {
                return null;
            }
            foreach (string key in line.Keys)
            {
                if (string.Equals(key, Key, StringComparison.OrdinalIgnoreCase))
                {
                    return key;
                }
            }
            return null;
        }
    }
}
