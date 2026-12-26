using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 字段白名单、单元格文本和视图名。
    internal static partial class StockDom
    {

        static bool Allowed(VoucherKind kind, bool head, string name)
        {
            string low = name == null ? "" : name.ToLowerInvariant();
            // 调拨单，以及形态转换单、调拨申请单、盘点单（StockMiscDom.cs）。
            bool? special = SpecialField(kind, head, low);
            if (special.HasValue)
            {
                return special.Value;
            }
            if (PurType(kind))
            {
                return PurField(head, low);
            }
            // 期初结存单（34）：EAI storeqc 有标签的字段（StockOpeningEai），meta 也按它算。
            if (StockOpening.Handles(kind))
            {
                return StockOpeningEai.Allowed(head, low);
            }
            if (kind == null || !OtherType(kind))
            {
                return false;
            }
            if (head)
            {
                return OtherHeadField(kind.StType, low);
            }
            return BodyField(low) || OtherBodyField(kind.StType, low);
        }

        static bool OtherHeadField(string st, string low)
        {
            if (st == "32")
            {
                return SaleOutHeadField(low);
            }
            if (st == "11")
            {
                return MatOutHeadField(low);
            }
            return HeadField(low);
        }

        static readonly HashSet<string> TransferHeadNames = new HashSet<string>(StringComparer.Ordinal)
        {
            "cowhcode", "ciwhcode", "cordcode", "cirdcode", "codepcode", "cidepcode",
            "dtvdate", "cmemo", "cpersoncode"
        };

        static readonly HashSet<string> TransferBodyNames = new HashSet<string>(StringComparer.Ordinal)
        {
            "cinvcode", "itvquantity", "cassunit", "cbatch", "cbmemo"
        };

        // 调拨单行的调出、调入货位与保质期列（失效日期在这张表上叫 ddisdate）；参照调拨申请单生成时也收，不给时取申请单行的。
        static readonly HashSet<string> TransferLotNames = new HashSet<string>(StringComparer.Ordinal)
        {
            "coutposcode", "cinposcode", "dmadedate", "ddisdate", "imassdate", "cmassunit",
            "iexpiratdatecalcu", "cexpirationdate", "dexpirationdate"
        };

        internal static bool TransferLotField(string low)
        {
            return TransferLotNames.Contains(low);
        }

        static readonly HashSet<string> HeadNames = new HashSet<string>(StringComparer.Ordinal)
        {
            "cwhcode", "crdcode", "cdepcode", "cpersoncode", "ddate", "cmemo",
            "cvencode", "ccuscode"
        };

        // 无来源销售出库单（StockSaleOut）：表头必须有客户、部门；没有供应商、项目。表体同其他出库。
        static readonly HashSet<string> SaleOutHeadNames = new HashSet<string>(StringComparer.Ordinal)
        {
            "cwhcode", "crdcode", "cdepcode", "cpersoncode", "ddate", "cmemo", "ccuscode", "cstcode"
        };

        // 无来源材料出库单修改（11，StockEditSrcMat）：没有供应商、客户、销售类型。
        static readonly HashSet<string> MatOutHeadNames = new HashSet<string>(StringComparer.Ordinal)
        {
            "cwhcode", "crdcode", "cdepcode", "cpersoncode", "ddate", "cmemo"
        };

        static readonly HashSet<string> BodyNames = new HashSet<string>(StringComparer.Ordinal)
        {
            "cinvcode", "iquantity", "inum", "iunitcost", "iprice", "cbatch", "cposition", "cbmemo",
            "dmadedate", "dvdate", "imassdate", "cmassunit", "cassunit", "iinvexchrate"
        };

        // 其他入库、其他出库另有的表体列：U8 单据模板可录入且组件会保存的列；客户存货编码 ccusinvcode 只在出库上。
        static readonly HashSet<string> OtherBodyNames = new HashSet<string>(StringComparer.Ordinal)
        {
            "inquantity", "innum", "cvmivencode", "cinvouchcode", "cciqbookcode"
        };

        static IEnumerable<string> OtherMetaNames()
        {
            List<string> all = new List<string>(OtherBodyNames);
            all.Add("ccusinvcode");
            for (int n = 1; n <= 10; n++)
            {
                all.Add("cbatchproperty" + n.ToString(CultureInfo.InvariantCulture));
            }
            return all;
        }

        static bool OtherBodyField(string st, string low)
        {
            if (st != "08" && st != "09")
            {
                return false;
            }
            return OtherBodyNames.Contains(low) || Span(low, "cbatchproperty", 1, 10) || (st == "09" && low == "ccusinvcode");
        }

        static bool TransferHeadField(string low)
        {
            if (TransferHeadNames.Contains(low))
            {
                return true;
            }
            return Span(low, "cdefine", 1, 16);
        }

        static bool TransferBodyField(string low)
        {
            if (TransferBodyNames.Contains(low) || TransferLotField(low))
            {
                return true;
            }
            if (Span(low, "cfree", 1, 10))
            {
                return true;
            }
            return Span(low, "cdefine", 22, 37);
        }

        static bool HeadField(string low)
        {
            if (HeadNames.Contains(low))
            {
                return true;
            }
            return Span(low, "cdefine", 1, 16);
        }

        static bool SaleOutHeadField(string low)
        {
            if (SaleOutHeadNames.Contains(low))
            {
                return true;
            }
            return Span(low, "cdefine", 1, 16);
        }

        static bool MatOutHeadField(string low)
        {
            if (MatOutHeadNames.Contains(low))
            {
                return true;
            }
            return Span(low, "cdefine", 1, 16);
        }

        static bool BodyField(string low)
        {
            if (BodyNames.Contains(low) || StockProject.IsKey(low))
            {
                return true;
            }
            if (Span(low, "cfree", 1, 10))
            {
                return true;
            }
            return Span(low, "cdefine", 22, 37);
        }

        internal static bool Span(string low, string prefix, int from, int to)
        {
            if (!low.StartsWith(prefix, StringComparison.Ordinal))
            {
                return false;
            }
            string tail = low.Substring(prefix.Length);
            int n;
            if (tail.Length == 0 || !int.TryParse(tail, NumberStyles.None, CultureInfo.InvariantCulture, out n))
            {
                return false;
            }
            if (n < from || n > to)
            {
                return false;
            }
            return tail == n.ToString(CultureInfo.InvariantCulture);
        }

        internal static string Cell(string key, object value, string at)
        {
            if (EmptyCell(value) || BlankCode(key, value))
            {
                return null;
            }
            string text = CellText(value);
            if (text == null)
            {
                throw BridgeException.BadField(FieldPath.Join(at, key), "字段 " + key + " 只能是字符串、数字或布尔");
            }
            return text;
        }

        // 空的存货或辅计量当作没传。
        static bool BlankCode(string key, object value)
        {
            string low = key == null ? "" : key.ToLowerInvariant();
            if (low != "cinvcode" && low != "cassunit")
            {
                return false;
            }
            string text = value as string;
            if (text == null)
            {
                return false;
            }
            return text.Trim().Length == 0;
        }

        static bool EmptyCell(object value)
        {
            return value == null || value is DBNull;
        }

        static string CellText(object value)
        {
            if (value is string)
            {
                return (string)value;
            }
            if (value is bool)
            {
                return ((bool)value) ? "1" : "0";
            }
            if (!IsNumber(value))
            {
                return null;
            }
            return Convert.ToString(value, CultureInfo.InvariantCulture);
        }

        static bool IsWhole(object value)
        {
            return value is byte || value is short || value is int || value is long;
        }

        static bool IsReal(object value)
        {
            return value is decimal || value is double || value is float;
        }

        static bool IsNumber(object value)
        {
            return IsWhole(value) || IsReal(value);
        }

        static readonly Dictionary<string, string> HeadViews = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "01", "zpurrkdhead" },
            { "08", "KCOtherInH" },
            { "09", "KCOtherOutH" },
            { "10", "RecordInQ" },
            { "11", "RecordOutQ" },
            { "32", "kcsaleouth" },
            { "12", "transm" },
            { "15", "AssemM" },
            // 组装单、拆卸单的视图（同 AssemM 按 cVouchType 13 / 14 过滤）。
            { "13", "groupvouchm" },
            { "14", "sepvouchm" },
            { "62", "transrequestm" },
            { MaterialApp.StType, "materialappm" },
            { "18", "checkm" },
            // 不合格品记录单、处理单：视图内按 cVouchType 45 / 46 过滤表头。
            { StockScrap.RecordSt, "KCScrapHead" },
            { StockScrap.DisposalSt, "KCScrapdealHead" },
            { StockLimit.St, "MatchVouchM" },
            // 货位调整单（视图内连仓库、存货和两个货位档案）。
            { "19", "AdjustPM" },
            { "34", "KCQCHead" }
        };

        static readonly Dictionary<string, string> BodyViews = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "01", "zpurrkdtail" },
            { "08", "KCOtherInB" },
            { "09", "KCOtherOutB" },
            { "10", "RecordInSQ" },
            { "11", "RecordOutSQ" },
            { "32", "kcsaleoutb" },
            { "12", "TransD" },
            { "15", "AssemD" },
            { "13", "groupvouchd" },
            { "14", "sepvouchd" },
            { "62", "transrequestd" },
            { MaterialApp.StType, "materialappd" },
            { "18", "checkd" },
            { StockScrap.RecordSt, "KCScrapBody" },
            { StockScrap.DisposalSt, "KCScrapdealBody" },
            { StockLimit.St, "MatchVouchD" },
            { "19", "AdjustPD" },
            { "34", "KCQCBody" }
        };

        public static string ViewName(string st, bool head)
        {
            if (st == null)
            {
                return null;
            }
            string name;
            Dictionary<string, string> map = head ? HeadViews : BodyViews;
            if (map.TryGetValue(st, out name))
            {
                return name;
            }
            return null;
        }

    }
}
