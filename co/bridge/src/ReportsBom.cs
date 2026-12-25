using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace U8Co
{
    // 一次展开的请求。Requirement 为 true 时按用料需求计算（material_check）：计入子件损耗和母件损耗（固定用量不随母件数量变、
    // 不计母件损耗），副产品不计，有下级清单的虚拟件直接换成它的子件、不占层数。
    internal sealed class ExplodeAsk
    {
        public string Parent;
        public string AsOf;
        public int Levels = 1;
        public int Limit = 1000;
        // 根母件数量。
        public decimal RootQty = 1m;
        public bool Requirement;
    }

    internal sealed class ExplodeNode
    {
        public string Comp;
        // 累计数量；用量算不出时为 null。
        public decimal? Qty;
        public string Path;
        public string Unit;
        // 子件已计入本次结果。
        public bool Expanded;
        public Dictionary<string, object> Item;
        // 上一级节点（含换成子件的虚拟件）；根母件为 null。
        public ExplodeNode Up;
    }

    // 一次展开的过程和结果。Children 是按母件编码缓存的子件行，Boms 是有生效清单的母件（子件可能都已失效）；同一 as_of 的多次展开可以共用。
    internal sealed class ExplodeWalk
    {
        public WorkContext Ctx;
        public ExplodeAsk Ask;
        public Dictionary<string, List<Dictionary<string, object>>> Children =
            new Dictionary<string, List<Dictionary<string, object>>>(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Boms = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public List<ExplodeNode> Nodes = new List<ExplodeNode>();
        // 按用料需求展开时经过的虚拟件节点数，和结果行一样受 limit 限制。
        public int Phantoms;
        public bool Truncated;
    }

    // 物料清单展开：bom_bom（版本）+ bom_parent（母件）+ bom_opcomponent（子件），存货编码在 bas_part.InvCode。
    // 只取主 BOM（BomType=1）、已审核（Status=3）、as_of 落在版本生效区间内的版本；同一存货编码有多个物料
    // （自由项不同）时先取不带自由项的物料，再取版本号最大的，最后按 PartId、BomId 定序，结果确定。
    // 编码比较不分大小写（与账套库的排序规则一致）。
    // 多层在桥里逐层展开：每一层只查一次还没查过的母件（每个存货编码只查一次），路径在内存里展开，
    // 行数到 limit 就停并标 truncated，不会因为共用半成品在数据库里指数膨胀。上级里已有的子件不再展开（防环）。
    internal static class ReportsBom
    {
        const int Batch = 100;
        const int MaxChildRows = 50000;
        // 供应类型 4：虚拟件。
        const int Phantom = 4;
        const string BaseFirst = "CASE WHEN COALESCE(NULLIF(bp.Free1,N''), NULLIF(bp.Free2,N''), NULLIF(bp.Free3,N''),"
            + " NULLIF(bp.Free4,N''), NULLIF(bp.Free5,N''), NULLIF(bp.Free6,N''), NULLIF(bp.Free7,N''),"
            + " NULLIF(bp.Free8,N''), NULLIF(bp.Free9,N''), NULLIF(bp.Free10,N'')) IS NULL THEN 0 ELSE 1 END,"
            + " b.Version DESC, bp.PartId, b.BomId DESC";
        const string Live = " FROM bom_bom b JOIN bom_parent p ON p.BomId=b.BomId JOIN bas_part bp ON bp.PartId=p.ParentId"
            + " WHERE b.Status=3 AND b.BomType=1"
            + " AND CONVERT(date, ?, 23) BETWEEN CONVERT(date, b.VersionEffDate) AND CONVERT(date, b.VersionEndDate)";

        // 参数：as_of, parent。
        const string RootSql = "SELECT TOP 1 b.BomId, b.Version" + Live + " AND bp.InvCode=? ORDER BY " + BaseFirst;

        // 有生效清单而没有生效子件的母件返回一行，comp_inv 为空。{IN} 按母件个数生成占位符。参数：as_of, 母件编码…, as_of。
        const string ChildSql = "SELECT z.parent_inv, cp.InvCode comp_inv, i.cInvName inv_name, i.cInvStd inv_std,"
            + " c.SortSeq sort_seq, c.BaseQtyN qty_n, c.BaseQtyD qty_d, c.FVFlag fv_flag, c.CompScrap comp_scrap,"
            + " c.ByproductFlag byproduct_flag, o.WIPType wip_type, z.parent_scrap, u.cComUnitName unit"
            + " FROM (SELECT b.BomId, bp.InvCode parent_inv, p.ParentScrap parent_scrap, ROW_NUMBER() OVER (PARTITION BY bp.InvCode ORDER BY "
            + BaseFirst + ") rn" + Live + " AND bp.InvCode IN ({IN})) z"
            + " LEFT JOIN (bom_opcomponent c JOIN bas_part cp ON cp.PartId=c.ComponentId) ON c.BomId=z.BomId AND ISNULL(c.RecursiveFlag,0)=0"
            + " AND CONVERT(date, ?, 23) BETWEEN CONVERT(date, c.EffBegDate) AND CONVERT(date, c.EffEndDate)"
            + " LEFT JOIN Inventory i ON i.cInvCode=cp.InvCode"
            + " LEFT JOIN bom_opcomponentopt o ON o.OptionsId=c.OptionsId"
            + " LEFT JOIN ComputationUnit u ON u.cComunitCode=i.cComUnitCode"
            + " WHERE z.rn=1"
            + " ORDER BY z.parent_inv, c.SortSeq, cp.InvCode";

        // 指定日期生效的主 BOM（BomId、Version）；没有时为 null。
        internal static Dictionary<string, object> Root(WorkContext ctx, string asOf, string parent)
        {
            return Rows.One(ctx.Conn, RootSql, new object[] { asOf, parent });
        }

        public static ApiResult Expand(WorkContext ctx, ReportArgs a)
        {
            Dictionary<string, object> root = Root(ctx, a.AsOf, a.Parent);
            if (root == null)
            {
                throw new BridgeException(404, "not_found", "该物料在指定日期没有已审核的物料清单");
            }
            // 数据权限：母件存货不放行 403；子件不放行的不列、也不往下展开。
            PermHook.Code(ctx, PermObj.Inventory, a.Parent);
            ExplodeWalk w = new ExplodeWalk();
            w.Ctx = ctx;
            w.Ask = new ExplodeAsk();
            w.Ask.Parent = a.Parent;
            w.Ask.AsOf = a.AsOf;
            w.Ask.Levels = a.Levels;
            w.Ask.Limit = a.Limit;
            Run(w);
            List<object> items = new List<object>();
            for (int i = 0; i < w.Nodes.Count; i++)
            {
                items.Add(w.Nodes[i].Item);
            }
            Dictionary<string, object> body = Reports.Body();
            body["parent"] = a.Parent;
            body["as_of"] = a.AsOf;
            body["levels"] = a.Levels;
            body["bom_id"] = GlSql.Int(root, "BomId");
            body["version"] = GlSql.Int(root, "Version");
            body["items"] = items;
            body["truncated"] = w.Truncated;
            return ApiResult.Ok(body);
        }

        // 逐层展开 w.Ask.Parent，结果追加到 w.Nodes。
        internal static void Run(ExplodeWalk w)
        {
            ExplodeNode start = new ExplodeNode();
            start.Comp = w.Ask.Parent;
            start.Qty = w.Ask.RootQty;
            start.Path = "/" + w.Ask.Parent + "/";
            List<ExplodeNode> frontier = new List<ExplodeNode>();
            frontier.Add(start);
            for (int level = 1; level <= w.Ask.Levels && frontier.Count > 0 && !w.Truncated; level++)
            {
                frontier = Step(w, frontier, level);
            }
        }

        // 一层：先展开本层母件，再一批批展开换成子件的虚拟件（不占层数），按批补查清单、不递归；返回下一层的母件。
        static List<ExplodeNode> Step(ExplodeWalk w, List<ExplodeNode> frontier, int level)
        {
            List<ExplodeNode> next = new List<ExplodeNode>();
            List<ExplodeNode> wave = frontier;
            while (wave.Count > 0 && !w.Truncated)
            {
                if (!Load(w, wave))
                {
                    w.Truncated = true;
                    break;
                }
                List<ExplodeNode> phantoms = new List<ExplodeNode>();
                for (int i = 0; i < wave.Count && !w.Truncated; i++)
                {
                    Emit(w, wave[i], level, next, phantoms);
                }
                wave = Through(w, phantoms, next);
            }
            if (w.Truncated)
            {
                next.Clear();
            }
            next.Sort(Compare);
            return next;
        }

        // 把 parent 的子件计入第 level 层；按用料需求计算时虚拟件先收进 phantoms。
        static void Emit(ExplodeWalk w, ExplodeNode parent, int level, List<ExplodeNode> next, List<ExplodeNode> phantoms)
        {
            List<Dictionary<string, object>> kids;
            if (!w.Children.TryGetValue(parent.Comp, out kids))
            {
                return;
            }
            for (int k = 0; k < kids.Count && !w.Truncated; k++)
            {
                string comp = GlSql.Col(kids[k], "comp_inv");
                if (Skip(w, parent, kids[k], comp))
                {
                    continue;
                }
                ExplodeNode node = Child(w.Ask, parent, kids[k], comp, level);
                if (!w.Ask.Requirement || GlSql.Int(kids[k], "wip_type") != Phantom)
                {
                    Add(w, node, next);
                }
                else if (++w.Phantoms > w.Ask.Limit)
                {
                    w.Truncated = true;
                }
                else
                {
                    phantoms.Add(node);
                }
            }
        }

        // 虚拟件：有生效清单的（不论子件最后计不计入，例如只有副产品、子件都已失效）返回给调用方换成子件，没有的按普通子件计。
        static List<ExplodeNode> Through(ExplodeWalk w, List<ExplodeNode> phantoms, List<ExplodeNode> next)
        {
            List<ExplodeNode> wave = new List<ExplodeNode>();
            if (w.Truncated)
            {
                return wave;
            }
            if (!Load(w, phantoms))
            {
                w.Truncated = true;
                return wave;
            }
            for (int i = 0; i < phantoms.Count && !w.Truncated; i++)
            {
                if (w.Boms.Contains(phantoms[i].Comp))
                {
                    wave.Add(phantoms[i]);
                }
                else
                {
                    Add(w, phantoms[i], next);
                }
            }
            return wave;
        }

        static void Add(ExplodeWalk w, ExplodeNode node, List<ExplodeNode> next)
        {
            if (w.Nodes.Count >= w.Ask.Limit)
            {
                w.Truncated = true;
                return;
            }
            w.Nodes.Add(node);
            next.Add(node);
            for (ExplodeNode up = node.Up; up != null && !up.Expanded; up = up.Up)
            {
                up.Expanded = true;
            }
        }

        static bool Skip(ExplodeWalk w, ExplodeNode parent, Dictionary<string, object> row, string comp)
        {
            return Cycle(parent, comp)
                || (w.Ask.Requirement && GlSql.Bit(row, "byproduct_flag"))
                || !PermHook.Allows(w.Ctx, PermObj.Inventory, comp);
        }

        // 按整个编码比上级链，不在 path 文本里找：编码本身可以含 "/"。
        static bool Cycle(ExplodeNode node, string comp)
        {
            for (ExplodeNode up = node; up != null; up = up.Up)
            {
                if (string.Equals(up.Comp, comp, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        static int Compare(ExplodeNode x, ExplodeNode y)
        {
            int c = string.CompareOrdinal(x.Comp, y.Comp);
            return c != 0 ? c : string.CompareOrdinal(x.Path, y.Path);
        }

        static ExplodeNode Child(ExplodeAsk ask, ExplodeNode parent, Dictionary<string, object> row, string comp, int level)
        {
            decimal? n = Dec(row, "qty_n");
            decimal? d = Dec(row, "qty_d");
            ExplodeNode node = new ExplodeNode();
            node.Comp = comp;
            node.Up = parent;
            node.Qty = ask.Requirement ? Required(parent.Qty, row) : Mul(parent.Qty, n, d);
            // 用料需求不输出路径，长的虚拟件链上不逐级累积文本。
            node.Path = ask.Requirement ? "" : parent.Path + comp + "/";
            node.Unit = Reports.Text(row, "unit");
            Dictionary<string, object> item = new Dictionary<string, object>();
            item["level"] = level;
            item["parent"] = parent.Comp;
            item["component"] = comp;
            item["name"] = Reports.Text(row, "inv_name");
            item["spec"] = Reports.Text(row, "inv_std");
            item["sort"] = GlSql.Int(row, "sort_seq");
            item["qty_n"] = Round(n);
            item["qty_d"] = Round(d);
            item["qty"] = Round(node.Qty);
            item["path"] = node.Path;
            node.Item = item;
            return node;
        }

        // 损耗系数（同 U8 展开）：子件损耗 (1 + compScrap/100)，applyParent 时再除以 (1 − parentScrap/100)；母件损耗率不小于 100 时为 null。
        static decimal? ScrapFactor(decimal compScrap, decimal parentScrap, bool applyParent)
        {
            decimal f = 1m + compScrap / 100m;
            if (!applyParent)
            {
                return f;
            }
            if (parentScrap >= 100m)
            {
                return null;
            }
            return f / (1m - parentScrap / 100m);
        }

        // 子件行对 parent 数量的用料：变动用量 = 母件数量 × 用量 × 子件损耗 ÷ (1 − 母件损耗)；固定用量只计用量和子件损耗。
        static decimal? Required(decimal? parent, Dictionary<string, object> row)
        {
            bool variety = GlSql.Col(row, "fv_flag").Length == 0 || GlSql.Bit(row, "fv_flag");
            decimal? factor = ScrapFactor(Dec(row, "comp_scrap") ?? 0m, Dec(row, "parent_scrap") ?? 0m, variety);
            decimal? unit = Mul(variety ? parent : 1m, Dec(row, "qty_n"), Dec(row, "qty_d"));
            return Mul(unit, factor, 1m);
        }

        // 累计用量在内存里按 decimal 全精度相乘，只在输出时保留 6 位。分母为 0 或溢出时为 null。
        static decimal? Mul(decimal? qty, decimal? n, decimal? d)
        {
            if (!qty.HasValue || !n.HasValue || !d.HasValue || d.Value == 0m)
            {
                return null;
            }
            try
            {
                return qty.Value * (n.Value / d.Value);
            }
            catch (OverflowException)
            {
                return null;
            }
        }

        static object Round(decimal? value)
        {
            if (!value.HasValue)
            {
                return null;
            }
            return decimal.Round(value.Value, 6, MidpointRounding.AwayFromZero);
        }

        static decimal? Dec(Dictionary<string, object> row, string name)
        {
            decimal value;
            if (!decimal.TryParse(GlSql.Col(row, name), NumberStyles.Float, CultureInfo.InvariantCulture, out value))
            {
                return null;
            }
            return value;
        }

        // 分批查还没查过的母件（每批 100 个编码）。单批子件行数到上限时返回 false，调用方标 truncated。
        static bool Load(ExplodeWalk w, List<ExplodeNode> frontier)
        {
            List<string> todo = new List<string>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < frontier.Count; i++)
            {
                string code = frontier[i].Comp;
                if (!w.Children.ContainsKey(code) && seen.Add(code))
                {
                    todo.Add(code);
                }
            }
            for (int start = 0; start < todo.Count; start += Batch)
            {
                int count = Math.Min(Batch, todo.Count - start);
                if (!LoadBatch(w, todo.GetRange(start, count)))
                {
                    return false;
                }
            }
            return true;
        }

        static bool LoadBatch(ExplodeWalk w, List<string> codes)
        {
            List<object> args = new List<object>();
            args.Add(w.Ask.AsOf);
            StringBuilder marks = new StringBuilder();
            for (int i = 0; i < codes.Count; i++)
            {
                marks.Append(i == 0 ? "?" : ", ?");
                args.Add(codes[i]);
                w.Children[codes[i]] = new List<Dictionary<string, object>>();
            }
            args.Add(w.Ask.AsOf);
            string sql = ChildSql.Replace("{IN}", marks.ToString());
            List<Dictionary<string, object>> rows = Rows.Query(w.Ctx.Conn, sql, args.ToArray(), MaxChildRows);
            if (rows.Count >= MaxChildRows)
            {
                return false;
            }
            for (int i = 0; i < rows.Count; i++)
            {
                string parent = GlSql.Col(rows[i], "parent_inv");
                List<Dictionary<string, object>> kids;
                w.Boms.Add(parent);
                if (GlSql.Col(rows[i], "comp_inv").Length > 0 && w.Children.TryGetValue(parent, out kids))
                {
                    kids.Add(rows[i]);
                }
            }
            return true;
        }
    }
}
