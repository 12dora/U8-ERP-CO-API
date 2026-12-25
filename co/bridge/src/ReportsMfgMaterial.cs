using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    internal sealed class PlanItem
    {
        public string Inv;
        public decimal Qty;
    }

    // 用料检查 material_check 的参数。AsOf、DateTo 空串表示取登录日期。
    internal sealed class MaterialArgs
    {
        public List<PlanItem> Items = new List<PlanItem>();
        public int Levels = 1;
        public string AsOf = "";
        public string DateTo = "";
        public string[] StockWh = new string[0];
    }

    // 一个子件的需求合计。
    internal sealed class MaterialNeed
    {
        public string Code;
        public string Name;
        public string Spec;
        public string Unit;
        public int Level;
        public bool Expanded;
        public decimal Required;
    }

    // 用料检查 reports/material_check：按主 BOM（ReportsBom，含损耗）展开一组拟生产的产品和数量，按子件合计后与库存展望口径的
    // 现存量、在途、已有占用比较。多层展开是毛需求：有下级清单的子件自身的库存不冲减其下级的需求。
    internal static class ReportsMfgMaterial
    {
        internal const string Name = "material_check";
        internal const int MaxItems = 50;
        const int MaxNodes = 5000;

        internal static MaterialArgs Parse(Dictionary<string, object> body)
        {
            MaterialArgs a = new MaterialArgs();
            a.Items = ParseItems(GlReq.Field(body, "items"));
            a.Levels = ReportsMfgParse.Int(body, "levels", 1, 1, 10);
            a.AsOf = GlReq.OptDate(GlReq.Field(body, "as_of"), "as_of");
            a.DateTo = GlReq.OptDate(GlReq.Field(body, "date_to"), "date_to");
            a.StockWh = ReportsMfgParse.Codes(body, "stock_wh");
            return a;
        }

        static List<PlanItem> ParseItems(object raw)
        {
            IList list = raw as ArrayList;
            if (list == null)
            {
                list = raw as object[];
            }
            if (list == null || list.Count < 1 || list.Count > MaxItems)
            {
                throw GlReq.Bad("items 必须是 1 到 " + MaxItems.ToString(CultureInfo.InvariantCulture) + " 项的数组", "items");
            }
            List<PlanItem> items = new List<PlanItem>();
            for (int i = 0; i < list.Count; i++)
            {
                items.Add(ParseItem(list[i], FieldPath.Item("items", i)));
            }
            return items;
        }

        static PlanItem ParseItem(object raw, string at)
        {
            Dictionary<string, object> row = raw as Dictionary<string, object>;
            if (row == null || row.Count != 2 || !row.ContainsKey("inv") || !row.ContainsKey("qty"))
            {
                throw GlReq.Bad("items 的每一项是 {inv, qty}", at);
            }
            PlanItem item = new PlanItem();
            item.Inv = ReportsMfgParse.One(row, "inv");
            if (item.Inv == null)
            {
                throw GlReq.Bad("items 的每一项都要有 inv", at);
            }
            item.Qty = BomReq.Qty(row["qty"], FieldPath.Join(at, "qty"));
            return item;
        }

        internal static ApiResult Run(WorkContext ctx, ReportArgs ignored)
        {
            MaterialArgs a = Parse(ctx.Item.Body);
            ReportsStockSupply.RequireView(ctx);
            string asOf = ReportsStockSql.DateOr(ctx, a.AsOf);
            string to = ReportsStockSql.DateOr(ctx, a.DateTo);
            SortedDictionary<string, MaterialNeed> needs = new SortedDictionary<string, MaterialNeed>(StringComparer.OrdinalIgnoreCase);
            List<object> noBom = new List<object>();
            bool truncated = Explode(ctx, a, asOf, needs, noBom);
            Dictionary<string, Supply> stock = new Dictionary<string, Supply>(StringComparer.OrdinalIgnoreCase);
            ReportsStockSupply.Load(ctx, new List<string>(needs.Keys), a.StockWh, to, stock);
            List<object> items = new List<object>();
            foreach (MaterialNeed need in needs.Values)
            {
                items.Add(Item(need, stock[need.Code], to));
            }
            Dictionary<string, object> body = Reports.Body();
            body["as_of"] = asOf;
            body["date_to"] = to;
            body["levels"] = a.Levels;
            body["items"] = items;
            body["no_bom"] = noBom;
            body["truncated"] = truncated;
            return ApiResult.Ok(body);
        }

        // 逐个产品展开并按子件合计；返回是否有展开被截断。
        static bool Explode(WorkContext ctx, MaterialArgs a, string asOf, IDictionary<string, MaterialNeed> needs,
            List<object> noBom)
        {
            ExplodeWalk shared = new ExplodeWalk();
            bool truncated = false;
            foreach (PlanItem item in a.Items)
            {
                PermHook.Code(ctx, PermObj.Inventory, item.Inv);
                if (ReportsBom.Root(ctx, asOf, item.Inv) == null)
                {
                    if (!noBom.Contains(item.Inv))
                    {
                        noBom.Add(item.Inv);
                    }
                    continue;
                }
                ExplodeWalk w = new ExplodeWalk();
                w.Ctx = ctx;
                w.Children = shared.Children;
                w.Boms = shared.Boms;
                w.Ask = Ask(item, asOf, a.Levels);
                ReportsBom.Run(w);
                truncated = truncated || w.Truncated;
                Sum(needs, w.Nodes);
            }
            return truncated;
        }

        internal static ExplodeAsk Ask(PlanItem item, string asOf, int levels)
        {
            ExplodeAsk ask = new ExplodeAsk();
            ask.Parent = item.Inv;
            ask.AsOf = asOf;
            ask.Levels = levels;
            ask.Limit = MaxNodes;
            ask.RootQty = item.Qty;
            ask.Requirement = true;
            return ask;
        }

        internal static void Sum(IDictionary<string, MaterialNeed> needs, List<ExplodeNode> nodes)
        {
            foreach (ExplodeNode node in nodes)
            {
                if (!node.Qty.HasValue)
                {
                    throw new BridgeException(409, "state_mismatch", "子件 " + node.Comp
                        + " 的物料清单用量无法计算（用量分母为 0 或母件损耗率不小于 100）");
                }
                int level = (int)node.Item["level"];
                MaterialNeed need;
                if (!needs.TryGetValue(node.Comp, out need))
                {
                    need = new MaterialNeed();
                    need.Code = node.Comp;
                    need.Name = node.Item["name"] as string;
                    need.Spec = node.Item["spec"] as string;
                    need.Unit = node.Unit;
                    need.Level = level;
                    needs.Add(node.Comp, need);
                }
                need.Level = Math.Min(need.Level, level);
                need.Expanded = need.Expanded || node.Expanded;
                need.Required += node.Qty.Value;
            }
        }

        // 缺料 = 需求超出可用量（现存量 + 在途 − 已有占用，负数按 0）的部分。没有库存数据权限时库存各项为 null。
        internal static Dictionary<string, object> Item(MaterialNeed need, Supply s, string to)
        {
            Dictionary<string, object> item = new Dictionary<string, object>();
            decimal required = decimal.Round(need.Required, 6, MidpointRounding.AwayFromZero);
            item["comp_code"] = need.Code;
            item["comp_name"] = need.Name;
            item["comp_std"] = need.Spec;
            item["unit"] = need.Unit;
            item["level"] = need.Level;
            item["expanded"] = need.Expanded;
            item["required"] = required;
            item["on_hand"] = null;
            item["on_the_way"] = null;
            item["demand"] = null;
            item["available"] = null;
            item["shortage"] = null;
            if (s == null)
            {
                return item;
            }
            decimal onTheWay = s.InBy(to);
            decimal demand = s.OtherOutBy(to) + s.MoOutBy(to);
            decimal available = s.OnHand + onTheWay - demand;
            item["on_hand"] = s.OnHand;
            item["on_the_way"] = onTheWay;
            item["demand"] = demand;
            item["available"] = available;
            item["shortage"] = Math.Max(0m, required - Math.Max(0m, available));
            return item;
        }
    }
}
