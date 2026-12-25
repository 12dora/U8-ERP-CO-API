using System.Collections.Generic;
using System.Text;

namespace U8Co
{
    // 物料清单列表的 filter.bom_type：1 标准 BOM，2 替代 BOM。没给按 1，列表和搜索都只列标准 BOM。
    internal static class ListBomType
    {
        public const string Key = BomReq.TypeKey;

        static bool Has(ListKind kind)
        {
            return kind[ListKind.Name] == BomRoutes.KindName;
        }

        public static object Parse(ListKind kind, Dictionary<string, object> filter)
        {
            if (!Has(kind))
            {
                throw new BridgeException(400, "bad_request", "该单据类型不支持筛选字段 " + Key);
            }
            return BomReq.Int(filter[Key], Key, BomAsk.Standard, BomAsk.Alternate);
        }

        public static void Append(StringBuilder sb, ListKind kind, Dictionary<string, object> filters)
        {
            if (!Has(kind))
            {
                return;
            }
            object type;
            // 值已校验为整数 1 或 2。
            sb.Append(" AND h.BomType = ").Append(BomReq.Num(filters.TryGetValue(Key, out type) ? (int)type : BomAsk.Standard));
        }
    }

    // ListKinds 的物料清单行（标准 BOM 和替代 BOM，BomType 1 / 2；列哪一类见 ListBomType）。列顺序同 ListKinds.cs 的说明。
    // 表头没有单号：code 是母件存货编码（APPLY 里经 bom_parent → bas_part 取），筛选 code 即按母件编码；
    // 单据日期是版本生效日期（替代 BOM 没有，为空）；已审核 Status=3，已关闭（停用）Status=4。子件有 rowversion，变更按表头、子件较大的算。
    internal static partial class ListKinds
    {
        const string BomApply = " OUTER APPLY (SELECT (SELECT TOP 1 bp.InvCode FROM bom_parent p JOIN bas_part bp"
            + " ON bp.PartId = p.ParentId WHERE p.BomId = h.BomId) AS inv,"
            + " (SELECT MAX(d.Ufts) FROM bom_opcomponent d WHERE d.BomId = h.BomId) AS bu) b";
        const string BomExtra = "h.Version AS version, h.VersionDesc AS version_desc, h.VersionEndDate AS end_date, "
            + "h.Status AS status, h.IsWFControlled AS wf, h.CreateTime AS created_at, h.ModifyTime AS modified_at, "
            + "h.BomType AS bom_type, h.IdentCode AS ident_code, h.IdentDesc AS ident_desc";

        static string[][] BomRows()
        {
            return new string[][]
            {
                new string[] { "bom", "bom_bom", "BomId", "b.inv", "h.VersionEffDate",
                    null, null, null, null, null, "h.CreateUser",
                    "h.RelsUser", "h.RelsDate", "h.CloseUser", "CASE WHEN h.Status = 4 THEN 1 ELSE 0 END",
                    "CASE WHEN h.Status = 3 THEN 1 ELSE 0 END", null,
                    "Ufts", "bom_opcomponent", "BomId", "Ufts", "h.BomType IN (1, 2)", BomExtra, BomApply }
            };
        }
    }
}
