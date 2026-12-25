using System.Collections.Generic;
using System.Text;

namespace U8Co
{
    // 生产订单修改前后要比较的子件列（mom_moallocate），唯一的名单；数量类（Qty、AuxQty、UpperMoQty）另比。
    // U8 保存时没动的子件一列都不变；改了行数量的子件只有数量、件数变，改了开工 / 完工日期的只有需求日期变（Dates）。
    // 条码 cSubSysBarCode 不比：U8 每次保存都按单号、行号重新生成，没有条码的订单会补上。
    // 空值读成 NullMark，这样 NULL 与空串也能比出来。
    internal static class MoUpdateCols
    {
        // 列名、类型：n 数值（含标志、整数），按数值比；d 日期，按 style 121 转成文本比；空串为文本，按原文比。
        static readonly string[][] Cols = new string[][]
        {
            new string[] { "ComponentId", "n" }, new string[] { "OpComponentId", "n" }, new string[] { "VirOpComponentIds", "" },
            new string[] { "OpSeq", "" }, new string[] { "WIPType", "n" },
            new string[] { "FVFlag", "n" }, new string[] { "CompScrap", "n" }, new string[] { "ParentScrap", "n" },
            new string[] { "BaseQtyN", "n" }, new string[] { "BaseQtyD", "n" }, new string[] { "AuxBaseQtyN", "n" },
            new string[] { "AuxUnitCode", "" }, new string[] { "ChangeRate", "n" }, new string[] { "WhCode", "" },
            new string[] { "LotNo", "" }, new string[] { "ByproductFlag", "n" }, new string[] { "QcFlag", "n" },
            new string[] { "Offset", "n" }, new string[] { "CostWIPRel", "n" }, new string[] { "Remark", "" },
            new string[] { "ProductType", "n" }, new string[] { "SoType", "n" }, new string[] { "SoDId", "" },
            new string[] { "SoCode", "" }, new string[] { "SoSeq", "n" }, new string[] { "DemandCode", "" },
            new string[] { "FactoryCode", "" }, new string[] { "StartDemDate", "d" }, new string[] { "EndDemDate", "d" },
            new string[] { "Free1", "" }, new string[] { "Free2", "" }, new string[] { "Free3", "" }, new string[] { "Free4", "" },
            new string[] { "Free5", "" }, new string[] { "Free6", "" }, new string[] { "Free7", "" }, new string[] { "Free8", "" },
            new string[] { "Free9", "" }, new string[] { "Free10", "" },
            // 累计量、标志、成本项。
            new string[] { "TransQty", "n" }, new string[] { "TransAppQty", "n" }, new string[] { "RequisitionQty", "n" },
            new string[] { "RequisitionIssQty", "n" }, new string[] { "RequisitionFlag", "n" }, new string[] { "PickingQty", "n" },
            new string[] { "PickingAuxQty", "n" }, new string[] { "ReplenishQty", "n" }, new string[] { "ReplenishApplyQty", "n" },
            new string[] { "DeclaredQty", "n" }, new string[] { "OrgQty", "n" }, new string[] { "OrgAuxQty", "n" },
            new string[] { "CostItemCode", "" }, new string[] { "CostItemName", "" }, new string[] { "QmFlag", "n" },
            new string[] { "InvAlloeFlag", "n" }, new string[] { "MoallocateSubId", "" }
        };
        public const string NullMark = "<null>";
        const string Prefix = "k_";

        // 拼进 MoUpdateSql 的子件 select 列表：每列 convert 成文本，别名 k_<列名>。
        public static string SelectList()
        {
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < Cols.Length; i++)
            {
                string col = Cols[i][0];
                sb.Append(Cols[i][1] == "d"
                    ? ", isnull(convert(varchar(23), a." + col + ", 121), '" + NullMark + "') as " + Prefix + col
                    : ", isnull(convert(nvarchar(4000), a." + col + "), N'" + NullMark + "') as " + Prefix + col);
            }
            return sb.ToString();
        }

        public static Dictionary<string, string> Read(Dictionary<string, object> row)
        {
            Dictionary<string, string> keep = new Dictionary<string, string>();
            for (int i = 0; i < Cols.Length; i++)
            {
                keep[Cols[i][0]] = CoRows.Col(row, Prefix + Cols[i][0]);
            }
            return keep;
        }

        // 不相同的列名（数值列按十进制比，去掉尾零差异，其余按原文比）。dates：需求日期是否也要相同。
        public static List<string> Changed(Dictionary<string, string> before, Dictionary<string, string> after, bool dates)
        {
            List<string> bad = new List<string>();
            for (int i = 0; i < Cols.Length; i++)
            {
                string col = Cols[i][0];
                string a;
                string b;
                before.TryGetValue(col, out a);
                after.TryGetValue(col, out b);
                bool skip = !dates && Cols[i][1] == "d";
                if (!skip && !Same(a ?? "", b ?? "", Cols[i][1] == "n"))
                {
                    bad.Add(col);
                }
            }
            return bad;
        }

        static bool Same(string a, string b, bool number)
        {
            if (a == b)
            {
                return true;
            }
            decimal x;
            decimal y;
            return number && decimal.TryParse(a, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out x)
                && decimal.TryParse(b, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out y)
                && x == y;
        }
    }
}
