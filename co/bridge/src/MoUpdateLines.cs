using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 修改未审核生产订单时增删订单行：新增行的字段同新增生产订单（MoCreateReq.Line，不收 components），U8 按物料清单展开子件；
    // 删除行连同它的子件。闸门照 U8 生产订单卡片的删行检查：未审核、非集合、非在制品改制和质量处理生成、没有序列号；
    // 另查材料出库、产成品入库、报检和 MoUpdateRefs 名单里的引用。装载、保存、回读与改行字段是同一次（MoUpdate）。
    internal static class MoUpdateLines
    {
        const string DownSql = "select top 1 x.kind from (select N'产成品入库' as kind from rdrecords10 where iMPoIds=?"
            + " union all select N'报检' from mom_orderdetail where MoDId=? and isnull(DeclaredQty,0)<>0"
            + " union all select N'序列号' from mom_SNDetail where iVouchsID=?"
            + " union all select N'改制或质量处理来源' from mom_orderdetail where MoDId=? and (isnull(FmFlag,0)<>0 or isnull(SourceQCVouchType,0)=2)) x";
        public const string NotOpen = "已审核或关闭的订单行不能删除，请先弃审";
        public const string NoOpenLine = "生产订单没有未审核的行，不能新增行，请先弃审";
        public const string AllGone = "不能删除全部订单行，请删除生产订单";

        // 排行号、查行状态（纯逻辑）。
        internal static void Plan(MoPlan plan, MoUpdateAsk ask)
        {
            int seq = 0;
            bool open = false;
            int left = ask.Adds.Count;
            foreach (MoTarget t in plan.Lines)
            {
                bool fresh = t.Row.Status == "1" || t.Row.Status == "2";
                seq = Math.Max(seq, t.Row.SortSeq);
                open = open || fresh;
                left += t.Deleted ? 0 : 1;
                if (t.Deleted && !fresh)
                {
                    throw new BridgeException(409, "state_mismatch", NotOpen);
                }
            }
            if (left == 0)
            {
                throw new BridgeException(400, "bad_request", AllGone);
            }
            if (ask.Adds.Count > 0 && !open)
            {
                throw new BridgeException(409, "state_mismatch", NoOpenLine);
            }
            // 超过一次能读回的行数时，保存后回读必然失败，保存前就拒绝。
            LineCap.RequireMerged(left, plan.Lines.Count, LineCap.Max);
            foreach (MoLine line in ask.Adds)
            {
                line.Seq = ++seq;
                plan.Added.Add(line);
                plan.Changed = true;
            }
        }

        // 调用 U8 之前的库内检查；返回新增行的受控对象（存货、部门、仓库）。
        internal static List<Dictionary<string, object>> Check(object conn, MoPlan plan, MoSnap snap)
        {
            foreach (MoLine line in plan.Added)
            {
                MoCreateSql.CheckLine(conn, line, snap.QtyDigits);
            }
            foreach (MoTarget t in plan.Lines)
            {
                if (t.Deleted)
                {
                    Unused(conn, t.Row, snap.AllocsOf(t.Row.MoDId));
                }
            }
            return MoCreate.PermRows(plan.Added);
        }

        static void Unused(object conn, MoLineRow row, List<MoAllocRow> comps)
        {
            string hit = Rows.Scalar(conn, DownSql, new object[] { row.MoDId, row.MoDId, row.MoDId, row.MoDId });
            if (!string.IsNullOrEmpty(hit))
            {
                throw new BridgeException(409, "state_mismatch", "第 " + BomReq.Num(row.SortSeq) + " 行已有" + hit.Trim() + "，不能删除");
            }
            foreach (MoAllocRow comp in comps)
            {
                MoCompPlan.DeleteGate(comp);
                MoCompSql.Refs(conn, comp.AllocateId);
            }
        }

        // 删除行的子件过 U8 卡片删子件的检查（MoOrderU8.RequireNoIssue），在装载之前。
        internal static void StGates(MoOrderU8 bf, MoPlan plan)
        {
            foreach (MoTarget t in plan.Lines)
            {
                if (t.Deleted)
                {
                    plan.Allocs[t.Row.MoDId].ForEach(delegate(MoAllocTarget a) { bf.RequireNoIssue(a.Row.AllocateId); });
                }
            }
        }

        // 回读：删掉的行不在了；每个新增行按行号恰好找到一行，字段与请求相同；没有别的新行。
        internal static void Diff(MoPlan plan, MoSnap after, List<string> bad)
        {
            foreach (MoTarget t in plan.Lines)
            {
                if (t.Deleted && after.LineById(t.Row.MoDId) != null)
                {
                    bad.Add("第 " + BomReq.Num(t.Row.SortSeq) + " 行未删除");
                }
            }
            List<MoLineRow> fresh = after.Lines.FindAll(delegate(MoLineRow row)
            {
                return !plan.Lines.Exists(delegate(MoTarget t) { return t.Row.MoDId == row.MoDId; });
            });
            if (fresh.Count != plan.Added.Count)
            {
                bad.Add("新增 " + BomReq.Num(fresh.Count) + " 行，应为 " + BomReq.Num(plan.Added.Count) + " 行");
            }
            foreach (MoLine line in plan.Added)
            {
                MoLineRow row = fresh.Find(delegate(MoLineRow r) { return r.SortSeq == line.Seq; });
                if (row == null || !MoCreateLost.SameLine(row.Row, line, after.QtyDigits))
                {
                    bad.Add("新增的第 " + BomReq.Num(line.Seq) + " 行与请求不符");
                }
            }
        }
    }

    // 往业务对象里加一行，取值和赋值顺序同 U8 API 的生产订单接口（先存货和物料，后数量、日期，最后物料清单和自定义项）。
    internal static class MoOrderBeLine
    {
        // 请求字段 → 业务对象属性，直接赋值；来源订单要按类型、单号、行号的顺序。
        static readonly string[][] Direct = new string[][]
        {
            new string[] { "mrp_qty", "MrpQty" }, new string[] { "lead_time", "LeadTime" }, new string[] { "mo_lot", "MoLotCode" },
            new string[] { "wip_type", "WIPType" }, new string[] { "supply_wh_code", "SupplyWhCode" },
            new string[] { "reason_code", "ReasonCode" }, new string[] { "order_type", "OrderType" },
            new string[] { "order_code", "OrderCode" }, new string[] { "order_line", "OrderSeq" }
        };

        public static void Add(object order, MoLine line)
        {
            object rows = MoOrderBe.Get(order, "MOrderDetails");
            int count = 0;
            foreach (object one in (IEnumerable)rows)
            {
                count++;
            }
            // 集合按下标取第 Count 个就是新增一行。
            object row = MoOrderBe.Item(rows, count);
            MoOrderBe.Set(row, "SortSeq", line.Seq);
            MoOrderBe.Set(row, "MoClass", line.MoClass);
            Text(row, "FactoryCode", line.Cells.Text("factory_code"));
            Part(row, line);
            if (line.MoType.Length > 0)
            {
                MoOrderBe.Call(row, "SetMoTypeId", new object[] { line.MoType });
            }
            MoOrderBe.Set(row, "StartDate", Day(line.Start));
            MoOrderBe.Set(row, "DueDate", Day(line.Due));
            MoOrderBe.Set(MoOrderBe.Get(row, "QtyInfo"), "Qty", line.Qty);
            Aux(row, line.Cells);
            Text(row, "WhCode", line.Wh);
            Text(row, "MDeptCode", line.Dept);
            Text(row, "Remark", line.Remark);
            foreach (string[] pair in Direct)
            {
                if (line.Cells.Has(pair[0]))
                {
                    MoOrderBe.Set(row, pair[1], line.Cells.Get(pair[0]));
                }
            }
            Bom(row, line.Cells);
            Dictionary<string, string> texts = line.Cells.Texts();
            MoOrderBe.Defines(row, MoCreateFields.Changed(MoCreateFields.LineDefines, new Dictionary<string, string>(), texts), texts);
            if (line.Comps.Count > 0)
            {
                Comps(row, line.Comps);
            }
        }

        static void Comps(object row, List<MoCompLine> comps)
        {
            object list = MoOrderBe.Get(row, "MoAllocates");
            for (int i = 0; i < comps.Count; i++)
            {
                Comp(MoOrderBe.Item(list, i), comps[i]);
            }
        }

        // 赋值顺序与 MOrderAPI.__AddMoallocate 一致：先工厂与物料、自由项，再行号、用量、损耗、联副产品标志、
        // 供应类型、仓库批号、数量、需求日期、备注、产出品类型、辅计量，最后自定义项。
        static void Comp(object item, MoCompLine comp)
        {
            MoCells cells = comp.Cells;
            Text(item, "FactoryCode", cells.Text("factory_code"));
            string[] frees = ReadFrees(cells);
            MoOrderBe.Call(item, "SetPartId", new object[] { comp.InvCode, frees });
            WriteFrees(item, frees);
            MoOrderBe.Set(item, "SortSeq", comp.Seq);
            CompQty(item, comp, cells);
            CompExtra(item, cells);
            Dictionary<string, string> texts = cells.Texts();
            MoOrderBe.Defines(item, MoCreateFields.Changed(MoCreateFields.LineDefines, new Dictionary<string, string>(), texts), texts);
        }

        static void CompQty(object item, MoCompLine comp, MoCells cells)
        {
            object qty = MoOrderBe.Get(item, "MoAllocateQty");
            if (cells.Has("base_qty_n"))
            {
                MoOrderBe.Set(qty, "BaseQtyN", cells.Get("base_qty_n"));
            }
            if (cells.Has("base_qty_d"))
            {
                MoOrderBe.Set(qty, "BaseQtyD", cells.Get("base_qty_d"));
            }
            if (cells.Has("comp_scrap"))
            {
                MoOrderBe.Set(item, "CompScrap", cells.Get("comp_scrap"));
            }
            if (cells.Has("fv_flag"))
            {
                MoOrderBe.Set(item, "FVFlag", cells.Get("fv_flag"));
            }
            object ptype = cells.Get("product_type");
            if (ptype != null)
            {
                MoOrderBe.Set(item, "IsByproduct", (int)ptype > 1);
            }
            if (cells.Has("wip_type"))
            {
                MoOrderBe.Set(item, "WIPType", cells.Get("wip_type"));
            }
            Text(item, "WhCode", cells.Text("wh_code"));
            Text(item, "LotNo", cells.Text("lot_no"));
            if (comp.Qty > 0m)
            {
                MoOrderBe.Set(item, "Qty", comp.Qty);
            }
        }

        static void CompExtra(object item, MoCells cells)
        {
            if (cells.Has("start_dem_date"))
            {
                DateTime dem = Day(cells.Text("start_dem_date"));
                MoOrderBe.Set(item, "StartDemDate", dem);
                MoOrderBe.Set(item, "EndDemDate", dem);
            }
            Text(item, "Remark", cells.Text("remark"));
            if (cells.Has("product_type"))
            {
                MoOrderBe.Set(item, "ProductType", cells.Get("product_type"));
            }
            if (!cells.Has("aux_unit_code"))
            {
                return;
            }
            object qty = MoOrderBe.Get(item, "MoAllocateQty");
            MoOrderBe.Set(qty, "AuxUnitCode", cells.Text("aux_unit_code"));
            if (cells.Has("change_rate"))
            {
                MoOrderBe.Set(qty, "ChangeRate", cells.Get("change_rate"));
            }
            if (cells.Has("aux_qty"))
            {
                MoOrderBe.Set(item, "AuxQty", cells.Get("aux_qty"));
            }
        }

        static void Part(object row, MoLine line)
        {
            string[] frees = ReadFrees(line.Cells);
            MoOrderBe.Set(row, "InvCode", line.InvCode);
            MoOrderBe.Call(row, "SetPartId", new object[] { line.InvCode, frees });
            WriteFrees(row, frees);
        }

        static string[] ReadFrees(MoCells cells)
        {
            string[] frees = new string[10];
            for (int i = 0; i < frees.Length; i++)
            {
                frees[i] = cells.Text("free" + BomReq.Num(i + 1));
            }
            return frees;
        }

        static void WriteFrees(object owner, string[] frees)
        {
            object items = MoOrderBe.Get(owner, "FreeItems");
            for (int i = 0; i < frees.Length; i++)
            {
                if (frees[i].Length > 0)
                {
                    MoOrderBe.SetItem(items, i + 1, frees[i]);
                }
            }
        }

        static void Aux(object row, MoCells cells)
        {
            if (!cells.Has("aux_unit_code"))
            {
                return;
            }
            MoOrderBe.Set(row, "AuxUnitCode", cells.Text("aux_unit_code"));
            object qty = MoOrderBe.Get(row, "QtyInfo");
            if (cells.Has("change_rate"))
            {
                MoOrderBe.Set(qty, "ChangeRate", cells.Get("change_rate"));
            }
            if (cells.Has("aux_qty"))
            {
                MoOrderBe.Set(qty, "AuxQty", cells.Get("aux_qty"));
            }
        }

        static void Bom(object row, MoCells cells)
        {
            object pick = cells.Get("bom_version") ?? cells.Get("bom_ident");
            if (pick != null)
            {
                MoOrderBe.Set(row, "BomType", pick is int ? 1 : 2);
                MoOrderBe.Call(row, "SetBomId", new object[] { MoOrderBe.Get(row, "PartId"), pick });
            }
        }

        static void Text(object row, string name, string value)
        {
            if (!string.IsNullOrEmpty(value))
            {
                MoOrderBe.Set(row, name, value);
            }
        }

        static DateTime Day(string text)
        {
            return DateTime.ParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        }
    }
}
