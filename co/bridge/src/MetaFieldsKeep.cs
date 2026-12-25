using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // meta/fields 的单据字段按本账套筛：只列这次写得成的字段。两种筛法分开：
    // - 模板筛（HeadTpl / LinesTpl）：写入路径把请求字段放进 U8 单据模板 DOM、模板里没有就 400（「未知字段」/「不能设置字段」）
    //   的那一侧：销售订单新增 / 修改的表头和表体（SoFields.Put）、销售类无来源新增的表头和表体（SoDom.FreeMap）、
    //   销售类生单的表头（SaleGen.ApplyFields head=true）；销售报价单新增 / 修改的表头和表体（SaleQuoteFields.Put，卡片 16）、
    //   销售订单参照报价单生单的表头和表体（SaleGen.ApplyFields、PinQuoLine，卡片 17）。其余生单表体不查模板，不做模板筛。
    //   选不到模板行（Rows 为空）时不做模板筛。
    // - 核对字段筛（HeadPin / LinePin，SalePins 的单据类型）：核对字段的列须在账套里存在（SalePins.Check 保存前按
    //   INFORMATION_SCHEMA 查，没有就 400），按列目录筛，与模板无关（不看 Rows 是否为空）。发货单参照订单生单的表头和表体
    //   （DispatchList / DispatchLists_extradefine）、销售发票生单（参照发货单、退货单、红冲）的表头和表体（SaleBillVouch / SaleBillVouchs_extradefine）也在这里筛。
    // 留下的字段：核对字段列存在（只走组件计算的 C 字段另须在模板里，MarkDom；纯标注的 A 字段模板没有时由桥在 Save 之后补写）；
    // 其余字段在模板里，或是桥自己处理的请求键（ApiKeys），或该侧不做模板筛。其余操作照旧全列。
    // 模板行取自 voucheritems，写入时的 DOM 是 U8 组件给的行集，两者个别字段可能不同（例如视图里有、该 VT 没有的列），
    // 这里按模板算，宁可少列。
    internal sealed class KeepScope
    {
        public bool HeadTpl;
        public bool LinesTpl;
        // SalePins 的单据类型（Order / Dispatch / Invoice）；null = 该侧没有核对字段。
        public string HeadPin;
        public string LinePin;
        public string[] ApiKeys = new string[0];
    }

    internal static class MetaFieldsKeep
    {
        const string ColSql = "SELECT LOWER(TABLE_NAME) AS t, LOWER(COLUMN_NAME) AS c FROM INFORMATION_SCHEMA.COLUMNS"
            + " WHERE TABLE_SCHEMA='dbo' AND TABLE_NAME IN ({0})";
        const int MaxCols = 20000;
        // 无来源销售发票的 cvouchtype、red 不进 DOM（FreeMap 跳过，桥按它们另写表头）。生单表头：cwhcode 只是发货行仓库的缺省值
        // （skipWh），invoiced 只决定退货单 bneedbill，都不写进 DOM。生单的 cvouchtype 照常经 ApplyFields 写进表头，
        // 须在模板里（标准模板都有），不算请求键。
        static readonly string[] FreeApiKeys = new string[] { "cvouchtype", "red" };
        static readonly string[] GenApiKeys = new string[] { "cwhcode", "invoiced" };
        static readonly string[] GenTargets = new string[] { "dispatch", "sale_return", "sale_invoice", "sale_order" };

        // 纯查表：该操作要不要筛、各侧怎么筛；null = 不筛。
        internal static KeepScope Of(MetaFieldsAsk ask)
        {
            VoucherKind kind = ask.Kind;
            if (kind == null || kind.Family != "sa")
            {
                return null;
            }
            if (ask.Op == "generate")
            {
                return Generate(ask);
            }
            KeepScope s = new KeepScope();
            s.HeadTpl = true;
            s.LinesTpl = true;
            if (SaleQuoteRead.Is(kind))
            {
                return s;
            }
            if (kind.Name == SalePins.Order)
            {
                s.HeadPin = SalePins.Order;
                s.LinePin = SalePins.Order;
                return s;
            }
            if (ask.Op == "create" && SrcLessReq.Handles(kind))
            {
                s.ApiKeys = FreeApiKeys;
                return s;
            }
            return null;
        }

        // 生单：表头做模板筛；核对字段只有发货单参照订单和销售发票（参照发货单、参照退货单、红冲）带（表头、表体，SaleGen.Build、SalePinsInv）。
        static KeepScope Generate(MetaFieldsAsk ask)
        {
            if (Array.IndexOf(GenTargets, ask.Kind.Name) < 0)
            {
                return null;
            }
            KeepScope s = new KeepScope();
            s.HeadTpl = true;
            string source = ask.Source == null ? "" : ask.Source.Name;
            // 销售订单参照报价单：表头、表体都须在卡片 17 模板里，没有桥另外处理的请求键。
            if (ask.Kind.Name == SalePins.Order)
            {
                s.LinesTpl = SaleQuoteRead.KindName == source;
                return s;
            }
            s.ApiKeys = GenApiKeys;
            if (ask.Kind.Name == SalePins.Dispatch && source == SalePins.Order)
            {
                s.HeadPin = SalePins.Dispatch;
                s.LinePin = SalePins.Dispatch;
            }
            if (ask.Kind.Name == SalePins.Invoice && (source == SalePins.Dispatch || source == SaleReturn.KindName || source == SaleGen.BlueSourceName))
            {
                s.HeadPin = SalePins.Invoice;
                s.LinePin = SalePins.Invoice;
            }
            return s;
        }

        internal static string[] Filter(object conn, KeepScope scope, VoucherKind kind, string[] names,
            Dictionary<string, TplRow> rows, bool body)
        {
            if (scope == null)
            {
                return names;
            }
            bool tpl = TplOn(scope, body, rows);
            string pinKind = body ? scope.LinePin : scope.HeadPin;
            if (!tpl && pinKind == null)
            {
                return names;
            }
            HashSet<string> cols = Columns(conn, pinKind, names, body);
            List<string> keep = new List<string>();
            for (int i = 0; i < names.Length; i++)
            {
                // 不做模板筛时当作都在模板里：只剩核对字段的列目录起作用。
                bool inTpl = !tpl || rows.ContainsKey(MetaFieldsDoc.TplName(kind.Name, names[i], body));
                if (Keep(pinKind, scope.ApiKeys, names[i], body, inTpl, cols))
                {
                    keep.Add(names[i]);
                }
            }
            return keep.ToArray();
        }

        // 该侧做不做模板筛：操作要求，且选到了模板行。
        static bool TplOn(KeepScope scope, bool body, Dictionary<string, TplRow> rows)
        {
            return (body ? scope.LinesTpl : scope.HeadTpl) && rows.Count > 0;
        }

        // 纯判断（selftest 用）：pinKind 是这一侧的 SalePins 类型（可为 null），cols 是账套里核对字段所在表的列（"表.列"，小写）。
        internal static bool Keep(string pinKind, string[] apiKeys, string name, bool body, bool inTpl, HashSet<string> cols)
        {
            string low = name.ToLowerInvariant();
            string[] pin = pinKind == null ? null : SalePins.Find(pinKind, !body, low);
            if (pin != null)
            {
                if (!cols.Contains(pin[3].ToLowerInvariant() + "." + pin[4].ToLowerInvariant()))
                {
                    return false;
                }
                return pin[5] != "C" || inTpl;
            }
            return inTpl || Array.IndexOf(apiKeys, low) >= 0;
        }

        // 只查 names 里核对字段涉及的表；没有核对字段时不连库。
        static HashSet<string> Columns(object conn, string pinKind, string[] names, bool body)
        {
            HashSet<string> cols = new HashSet<string>(StringComparer.Ordinal);
            List<object> tables = new List<object>();
            for (int i = 0; pinKind != null && i < names.Length; i++)
            {
                string[] pin = SalePins.Find(pinKind, !body, names[i].ToLowerInvariant());
                if (pin != null && !tables.Contains(pin[3]))
                {
                    tables.Add(pin[3]);
                }
            }
            if (tables.Count == 0)
            {
                return cols;
            }
            string marks = "?" + new string(',', tables.Count - 1).Replace(",", ",?");
            string sql = string.Format(CultureInfo.InvariantCulture, ColSql, marks);
            List<Dictionary<string, object>> raw = Rows.Query(conn, sql, tables.ToArray(), MaxCols);
            for (int i = 0; i < raw.Count; i++)
            {
                cols.Add(CoRows.Col(raw[i], "t") + "." + CoRows.Col(raw[i], "c"));
            }
            return cols;
        }
    }
}
