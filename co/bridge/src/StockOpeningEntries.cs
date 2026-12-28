using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 一行期初结存：请求下标与按小写列名整理好的值（已含单据日期、补算的单价或金额）。
    internal sealed class OpeningEntry
    {
        public int Line;
        public string Wh;
        public string Inv;
        public decimal Qty;
        public decimal Cost;
        public decimal Price;
        public bool HasCost;
        public Dictionary<string, string> Fields = new Dictionary<string, string>(StringComparer.Ordinal);
    }

    // 库存期初结存（stock_opening，单据类型 34）的字段白名单、请求行规整与 kcinit 行值构造。纯函数，--selftest 覆盖。
    // 每行建成一张单据（一张一行）；表头字段合并进每行，行上的 cwhcode 覆盖表头。
    internal static class StockOpeningEntries
    {
        const decimal QtyMax = 1000000000000m;

        // 表头允许的列名（不含 ddate，ddate 允许送但不用，单据日期由桥固定）。
        static readonly HashSet<string> HeadCols = new HashSet<string>(StringComparer.Ordinal)
        {
            "cwhcode", "crdcode", "cdepcode", "cpersoncode", "cmemo", "cvencode"
        };

        static readonly HashSet<string> LineCols = new HashSet<string>(StringComparer.Ordinal)
        {
            "cwhcode", "cinvcode", "iquantity", "inum", "iunitcost", "iprice", "cbatch", "cposition",
            "dmadedate", "dvdate", "imassdate", "cmassunit", "cassunit", "iinvexchrate", "citem_class", "citemcode"
        };

        // 字段名单（StockDom.Allowed、meta 也用它）：low 为小写列名。
        internal static bool Allowed(bool head, string low)
        {
            return Accept(head, low) || (head && low == "ddate");
        }

        static bool Accept(bool head, string low)
        {
            string key = low ?? "";
            if ((head ? HeadCols : LineCols).Contains(key))
            {
                return true;
            }
            if (head)
            {
                return StockDom.Span(key, "cdefine", 1, 16);
            }
            return StockDom.Span(key, "cfree", 1, 10) || StockDom.Span(key, "cdefine", 22, 37);
        }

        // 请求的表头、明细 → 每行一个 entry。字段不在名单、缺仓库 / 存货 / 数量、数字不合法都在这里 400。
        internal static List<OpeningEntry> Entries(Dictionary<string, object> head, object[] lines, string day)
        {
            Dictionary<string, string> common = new Dictionary<string, string>(StringComparer.Ordinal);
            Fill(common, head, true, "head");
            List<OpeningEntry> list = new List<OpeningEntry>();
            for (int i = 0; i < lines.Length; i++)
            {
                string at = FieldPath.Item("lines", i);
                OpeningEntry e = new OpeningEntry();
                e.Line = i;
                foreach (KeyValuePair<string, string> kv in common)
                {
                    e.Fields[kv.Key] = kv.Value;
                }
                Fill(e.Fields, lines[i] as Dictionary<string, object>, false, at);
                e.Fields["ddate"] = day;
                Settle(e, at);
                list.Add(e);
            }
            return list;
        }

        // 请求没给保质期和单位时取存货档案（规则归 StockDom.ShelfDefaults）。
        internal static void ShelfDefaults(OpeningEntry e, StockPurIn.InvInfo inv)
        {
            StockDom.ShelfDefaults(inv, delegate(string name, string value)
            {
                string low = name.ToLowerInvariant();
                if (value.Length > 0 && Accept(false, low) && !e.Fields.ContainsKey(low))
                {
                    e.Fields[low] = value;
                }
            });
        }

        // 构造单张期初结存单的 kcinit DOM 行值（表头与表体共用同一行结构）。skipProject 为真时项目四列留给 StockProject 写入。
        internal static Dictionary<string, string> RowValues(OpeningEntry e, List<string> schema, string maker,
            string vt, bool skipProject)
        {
            RequireSchema(schema);
            Dictionary<string, string> row = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            StampFixed(schema, row, maker, vt);
            foreach (KeyValuePair<string, string> kv in e.Fields)
            {
                if (skipProject && StockProject.IsKey(kv.Key))
                {
                    continue;
                }
                Put(schema, row, kv.Key, kv.Value);
            }
            StampFixed(schema, row, maker, vt);
            return row;
        }

        static void RequireSchema(List<string> schema)
        {
            if (Canonical(schema, "editprop") == null)
            {
                throw new BridgeException(500, "internal", "期初结存模板缺少 editprop");
            }
            if (Canonical(schema, "id_1") == null)
            {
                throw new BridgeException(500, "internal", "期初结存模板缺少 id_1");
            }
        }

        // U8 USERPDMO.OtherInPst.Insert 依赖的系统列（含 id_1）；cCode 与 dDate 由 U8 按 ID 与库存启用日补全，表头仍带固定日期。
        static void StampFixed(List<string> schema, Dictionary<string, string> row, string maker, string vt)
        {
            Put(schema, row, "editprop", "A");
            Put(schema, row, "id", "");
            Put(schema, row, "autoid", "");
            Put(schema, row, "id_1", "0");
            Put(schema, row, "ccode", "");
            Put(schema, row, "cvouchtype", StockOpening.StType);
            Put(schema, row, "csource", "库存");
            Put(schema, row, "brdflag", "1");
            Put(schema, row, "bisstqc", "1");
            Put(schema, row, "bpufirst", "0");
            Put(schema, row, "biafirst", "0");
            Put(schema, row, "cmaker", maker ?? "");
            Put(schema, row, "irowno", "1");
            Put(schema, row, "bcosting", StockOpening.CostingFlag(StockOpening.StType));
            if (!string.IsNullOrEmpty(vt))
            {
                Put(schema, row, "vt_id", vt);
            }
        }

        static void Put(List<string> schema, Dictionary<string, string> row, string key, string value)
        {
            string canon = Canonical(schema, key);
            if (canon != null)
            {
                row[canon] = value;
            }
        }

        static string Canonical(List<string> schema, string key)
        {
            if (schema == null || key == null)
            {
                return null;
            }
            for (int i = 0; i < schema.Count; i++)
            {
                if (string.Equals(schema[i], key, StringComparison.OrdinalIgnoreCase))
                {
                    return schema[i];
                }
            }
            return null;
        }

        static void Fill(Dictionary<string, string> fields, Dictionary<string, object> sent, bool head, string at)
        {
            if (sent == null)
            {
                return;
            }
            foreach (KeyValuePair<string, object> kv in sent)
            {
                string low = kv.Key == null ? "" : kv.Key.ToLowerInvariant();
                if (head && low == "ddate")
                {
                    continue;
                }
                if (!Accept(head, low))
                {
                    throw BridgeException.BadField(FieldPath.Join(at, kv.Key), "期初结存单不能设置字段 " + kv.Key)
                        .WithHint(FieldPath.WritableHint);
                }
                string text = StockOpeningValue.Text(low, kv.Value, FieldPath.Join(at, kv.Key));
                if (text != null)
                {
                    fields[low] = text;
                }
            }
        }

        // 必填：仓库、存货、数量（大于 0、不超过 1000000000000）；单价、金额只给一个时补另一个（同其他入库单的规则：
        // 金额 = round(数量 × 单价, 2)，单价 = round(金额 / 数量, 6)）。数字已由 StockOpeningValue 规整。
        static void Settle(OpeningEntry e, string at)
        {
            e.Wh = Need(e, "cwhcode", at, "缺少仓库 cwhcode");
            e.Inv = Need(e, "cinvcode", at, "缺少存货编码 cinvcode");
            Need(e, "iquantity", at, "缺少数量 iquantity");
            e.Qty = Number(e, "iquantity");
            if (e.Qty <= 0m || e.Qty > QtyMax)
            {
                throw BridgeException.BadField(FieldPath.Join(at, "iquantity"), "iquantity 必须大于 0 且不超过 1000000000000");
            }
            bool cost = e.Fields.ContainsKey("iunitcost");
            bool price = e.Fields.ContainsKey("iprice");
            if (cost && !price)
            {
                e.Fields["iprice"] = StockOpeningValue.Format(StockUnits.Round2(e.Qty * Number(e, "iunitcost")));
            }
            else if (price && !cost)
            {
                e.Fields["iunitcost"] = StockOpeningValue.Format(StockUnits.Round6(Number(e, "iprice") / e.Qty));
            }
            e.HasCost = cost || price;
            e.Cost = e.HasCost ? Number(e, "iunitcost") : 0m;
            e.Price = e.HasCost ? Number(e, "iprice") : 0m;
        }

        static string Need(OpeningEntry e, string key, string at, string text)
        {
            string value;
            if (!e.Fields.TryGetValue(key, out value) || value.Length == 0)
            {
                throw BridgeException.BadField(FieldPath.Join(at, key), text);
            }
            return value;
        }

        static decimal Number(OpeningEntry e, string key)
        {
            return decimal.Parse(e.Fields[key], NumberStyles.Float, CultureInfo.InvariantCulture);
        }
    }
}
