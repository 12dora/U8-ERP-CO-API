using System;
using System.Collections.Generic;
using System.Data;

namespace U8Co
{
    // 修改订单时子件的批号、自由项、辅计量（MoCreateFields.CompEdit，值在 MoCompEdit.Cells）：算目标值、写数据集、回读核对。
    // 自由项变了，子件对应的物料（bas_part）也变：由 U8 业务对象的 SetPartId 取物料（MoOrderBe.Parts），桥不自己建物料。
    // 辅计量：固定换算率取计量单位档案的换算率；浮动换算率取给的 change_rate，没给时按 qty / aux_qty，再没有就用原换算率。
    // 给了 aux_qty 没给 qty 时，数量 = 件数 × 换算率；没给 aux_qty 时，件数 = 数量 / 换算率。辅计量用量 = 用量分子 / 换算率。
    internal static class MoCompExtra
    {
        const string UnitSql = "select convert(varchar(40), isnull(u.iChangRate,0)) as rate, convert(varchar(10), g.iGroupType) as kind"
            + " from ComputationUnit u join ComputationGroup g on g.cGroupCode=u.cGroupCode"
            + " join Inventory i on i.cGroupCode=u.cGroupCode where u.cComunitCode=? and i.cInvCode=?";
        // 计量单位组类型 iGroupType：2 浮动换算率。
        const string Floating = "2";
        const int RateDigits = 6;

        // 计划阶段：自由项叠到原值上。已领料的子件也可以改（U8 不限制）。
        internal static void Plan(MoCompOp op)
        {
            for (int i = 0; i < op.Frees.Length; i++)
            {
                string key = "free" + BomReq.Num(i + 1);
                string old = op.Before == null ? "" : op.Before.Get("Free" + BomReq.Num(i + 1));
                op.Frees[i] = op.Edit.Cells.Has(key) ? op.Edit.Cells.Text(key) : old;
                op.FreeChanged = op.FreeChanged || op.Frees[i] != old;
            }
        }

        // 调用 U8 之前的库内检查（请求连接）：自由项已启用；计量单位存在并属于子件存货的计量单位组。
        internal static void Check(object conn, MoCompOp op, MoSnap snap)
        {
            MoCells cells = op.Edit.Cells;
            if (op.FreeChanged)
            {
                MoLine line = new MoLine();
                line.Seq = op.Line.SortSeq;
                MoCreateSql.CheckFrees(conn, line, op.InvCode, cells);
            }
            if (!GivesAux(cells))
            {
                return;
            }
            string unit = cells.Has("aux_unit_code") ? cells.Text("aux_unit_code") : op.Before == null ? "" : op.Before.AuxUnit;
            if (cells.Has("aux_unit_code") && unit.Length == 0)
            {
                op.AuxSet = true;
                op.AuxQty = -1m;
                return;
            }
            if (unit.Length == 0)
            {
                throw BridgeException.BadField("aux_unit_code", "子件没有辅计量单位，须同时给 aux_unit_code");
            }
            Dictionary<string, object> row = Rows.One(conn, UnitSql, new object[] { unit, op.InvCode });
            if (row == null)
            {
                throw BridgeException.BadField("aux_unit_code", "计量单位不存在，或不属于子件存货的计量单位组：" + unit);
            }
            Aux(op, unit, CoRows.Col(row, "kind") == Floating, MoUpdateSql.Dec(CoRows.Col(row, "rate")), snap);
        }

        static bool GivesAux(MoCells cells)
        {
            return cells.Has("aux_unit_code") || cells.Has("change_rate") || cells.Has("aux_qty");
        }

        internal static void Aux(MoCompOp op, string unit, bool floating, decimal unitRate, MoSnap snap)
        {
            object aux = op.Edit.Cells.Get("aux_qty");
            decimal rate = Rate(op, unit, floating, unitRate);
            op.AuxSet = true;
            op.AuxUnit = unit;
            op.Rate = rate;
            if (aux == null)
            {
                op.AuxQty = Math.Round(op.Qty / rate, snap.AuxDigits, MidpointRounding.AwayFromZero);
            }
            else
            {
                op.AuxQty = MoCompPlan.Digits((decimal)aux, snap.AuxDigits, "aux_qty");
                Quantity(op, rate, floating && !op.Edit.Cells.Has("change_rate"), snap.QtyDigits);
            }
            op.AuxBaseN = Math.Round(op.BaseN / rate, RateDigits, MidpointRounding.AwayFromZero);
        }

        static decimal Rate(MoCompOp op, string unit, bool floating, decimal unitRate)
        {
            object given = op.Edit.Cells.Get("change_rate");
            if (given != null && !floating && (decimal)given != unitRate)
            {
                throw BridgeException.BadField("change_rate", "固定换算率的计量单位不能另给 change_rate");
            }
            decimal rate = floating ? Float(op, unit, unitRate) : unitRate;
            if (rate <= 0m)
            {
                throw BridgeException.BadField("change_rate", "计量单位没有换算率，须给 change_rate，或同时给 qty 和 aux_qty");
            }
            return rate;
        }

        static decimal Float(MoCompOp op, string unit, decimal unitRate)
        {
            object given = op.Edit.Cells.Get("change_rate");
            object aux = op.Edit.Cells.Get("aux_qty");
            if (given != null)
            {
                return (decimal)given;
            }
            if (aux != null && op.Edit.HasQty)
            {
                return Math.Round(op.Qty / (decimal)aux, RateDigits, MidpointRounding.AwayFromZero);
            }
            bool kept = op.Before != null && op.Before.ChangeRate > 0m && MoAllocRow.Norm(op.Before.AuxUnit) == MoAllocRow.Norm(unit);
            return kept ? op.Before.ChangeRate : unitRate;
        }

        // 给了件数：数量没给就按换算率算；都给了要相等（换算率由两者推出的除外）。
        static void Quantity(MoCompOp op, decimal rate, bool derived, int digits)
        {
            decimal qty = Math.Round(op.AuxQty * rate, digits, MidpointRounding.AwayFromZero);
            if (!op.Edit.HasQty)
            {
                if (!MoCreateReq.InRange(qty))
                {
                    throw BridgeException.BadField("aux_qty", "aux_qty × 换算率得到的数量必须大于 0 且不超过 1000000000000");
                }
                op.Qty = qty;
                op.QtySet = true;
                MoCompPlan.IssuedGate(op);
            }
            else if (!derived && qty != op.Qty)
            {
                throw BridgeException.BadField("aux_qty", "qty 与 aux_qty × 换算率不相等");
            }
        }

        // 写数据集：批号、自由项只写给了的；辅计量四列一起写。
        internal static void Write(DataRow row, MoCompOp op)
        {
            foreach (KeyValuePair<MoField, object> cell in op.Edit.Cells.Items)
            {
                if (cell.Key.IsFree || cell.Key.Key == "lot_no")
                {
                    MoCompRow.Set(row, cell.Key.Column, cell.Value);
                }
            }
            if (!op.AuxSet)
            {
                return;
            }
            bool none = op.AuxUnit.Length == 0;
            MoCompRow.Set(row, "AuxUnitCode", op.AuxUnit);
            MoCompRow.Set(row, "ChangeRate", none ? null : (object)op.Rate);
            MoCompRow.Set(row, "AuxBaseQtyN", none ? null : (object)op.AuxBaseN);
            MoCompRow.Set(row, "AuxQty", none ? null : (object)op.AuxQty);
        }

        // 回读核对：返回与请求不符的项。
        internal static List<string> Diff(MoCompOp op, MoAllocRow b)
        {
            List<string> bad = new List<string>();
            if (op.Edit.Cells.Has("lot_no") && b.Get("LotNo") != op.Edit.Cells.Text("lot_no"))
            {
                bad.Add("批号");
            }
            for (int i = 0; i < op.Frees.Length; i++)
            {
                if ((op.Frees[i] ?? "") != b.Get("Free" + BomReq.Num(i + 1)))
                {
                    bad.Add("自由项 free" + BomReq.Num(i + 1));
                }
            }
            if (op.PartId > 0 && b.Get("ComponentId") != BomReq.Num(op.PartId))
            {
                bad.Add("物料");
            }
            if (op.AuxSet && !SameAux(op, b))
            {
                bad.Add("辅计量");
            }
            return bad;
        }

        static bool SameAux(MoCompOp op, MoAllocRow b)
        {
            return MoAllocRow.Norm(op.AuxUnit) == MoAllocRow.Norm(b.AuxUnit) && op.Rate == b.ChangeRate && op.AuxBaseN == b.AuxBaseN;
        }
    }
}
