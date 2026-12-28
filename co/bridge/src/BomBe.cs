using System;
using System.Collections;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.Reflection;

namespace U8Co
{
    // U8 物料清单业务对象 UFSoft.U8.BO.BE.BomEntity（与 U8 客户端物料清单卡片相同），包在 BomU8 装载或新建的数据集上。
    // 字段只通过业务对象的属性写：值没变时 U8 不做任何事，变了当场检查并连带重算（辅计量、供应类型等）。
    // 行的写入顺序同 U8 客户端：物料、行号、工序、日期、用量、标志、选项、替代料、定位符。
    internal sealed class BomBe
    {
        internal const string Be = "UFSoft.U8.BO.BE";
        // 改表头和行期间现有子件的临时起止日期，同 U8 API 的 BomBase._PrepareBakCmpDate。
        static readonly DateTime ParkBeg = new DateTime(2099, 12, 1);
        static readonly DateTime ParkEnd = new DateTime(2099, 12, 31);
        readonly object _bom;

        BomBe(object bom)
        {
            _bom = bom;
        }

        public static BomBe Open(DataSet ds)
        {
            Type t = MoU8Refl.Need(MoU8Refl.Asm(Be), Be + ".BomEntity");
            ConstructorInfo make = t.GetConstructor(new Type[] { ds.GetType() });
            if (make == null)
            {
                throw MoU8Refl.Missing("BomEntity(" + ds.GetType().Name + ")");
            }
            return new BomBe(MoU8Refl.Unwrap(delegate { return make.Invoke(new object[] { ds }); }));
        }

        // 新增的审核信息（缺省状态是已审核时 U8 写审核人），参数同 U8 API 的 SetBillAuditValue。
        public object[] AuditArgs(Type status)
        {
            int state = Convert.ToInt32(MoOrderBe.Get(_bom, "BomState"), CultureInfo.InvariantCulture);
            return new object[] { Enum.ToObject(status, state), MoOrderBe.Get(_bom, "BillAudit"), MoOrderBe.Get(_bom, "CommonItem") };
        }

        // 新增物料清单的表头：类型、版本号与生效日期（标准）或替代标识（替代）、母件物料。
        // 标准 BOM 的版本和生效日期须在 SetPartId 之前设置，否则 U8 会按缺省日期和自动递增版本号校验。
        public void NewHead(BomAsk ask)
        {
            Put(_bom, "BomType", ask.Type);
            if (ask.Type == BomAsk.Alternate)
            {
                object info = MoOrderBe.Get(_bom, "SubstituteInfo");
                Put(info, "IdentCode", ask.Ident);
                Put(info, "IdentDesc", ask.IdentDesc);
            }
            else
            {
                object info = MoOrderBe.Get(_bom, "VersionInfo");
                Put(info, "Version", ask.Version);
                Put(info, "VersionDesc", ask.VersionDesc);
                Day(info, "VersionEffDate", ask.EffDate);
            }
            MoOrderBe.Call(MoOrderBe.Get(_bom, "Bom"), "SetPartId", new object[] { ask.InvCode, ask.Free });
        }

        // 表头可改的项和全部行。ask.Rows 是目标状态：修改时删掉目标里没有的行号、先挪开现有行日期再改表头，最后逐行写。
        // U8 赋值时当场检查子件生效日期不早于版本生效日期、起止日期不倒置，所以修改时先把现有行的日期挪开。
        public void Fill(BomAsk ask, bool update)
        {
            object body = MoOrderBe.Get(_bom, "Bom");
            object rows = MoOrderBe.Get(body, "Components");
            if (update)
            {
                RemoveUnless(rows, delegate(object item)
                {
                    return ask.Rows.Exists(delegate(BomRow r) { return r.Seq == Seq(item); });
                });
                foreach (object item in All(rows))
                {
                    Park(item, ask.Rows.Find(delegate(BomRow r) { return r.Seq == Seq(item); }));
                }
                Head(ask);
            }
            Put(body, "ParentScrap", ask.ParentScrap);
            for (int i = 0; i < ask.Rows.Count; i++)
            {
                BomRow row = ask.Rows[i];
                Line(FindOrNew(rows, delegate(object item) { return Seq(item) == row.Seq; }), row);
            }
        }

        void Head(BomAsk ask)
        {
            if (ask.Type == BomAsk.Alternate)
            {
                Put(MoOrderBe.Get(_bom, "SubstituteInfo"), "IdentDesc", ask.IdentDesc);
                return;
            }
            object info = MoOrderBe.Get(_bom, "VersionInfo");
            Put(info, "VersionDesc", ask.VersionDesc);
            Day(info, "VersionEffDate", ask.EffDate);
        }

        // 目标没有生效日期的行不挪：Dates 对它只读不写。
        static void Park(object item, BomRow row)
        {
            if (row.EffBeg.Length > 0)
            {
                Put(item, "EffEndDate", ParkEnd);
                Put(item, "EffBegDate", ParkBeg);
            }
        }

        // 保存前的收尾，同 U8 客户端：结构检查，Pack 写制单人或修改人。
        public void Pack()
        {
            object inner = MoOrderBe.Get(_bom, "InstanceBom");
            MoOrderBe.Call(inner, "CheckStructureIntegrity", new object[0]);
            MoOrderBe.Call(inner, "Pack", new object[0]);
        }

        // 删除标记，同 U8 客户端：拒绝已审核清单并级联标记 ComponentOption。
        public void Delete()
        {
            MoOrderBe.Call(MoOrderBe.Get(_bom, "InstanceBom"), "Delete", new object[0]);
        }

        static int Seq(object item)
        {
            return Convert.ToInt32(MoOrderBe.Get(item, "SortSeq"), CultureInfo.InvariantCulture);
        }

        static void Line(object item, BomRow row)
        {
            MoOrderBe.Call(item, "SetPartId", new object[] { row.InvCode, row.Free });
            Put(item, "SortSeq", row.Seq);
            Put(item, "OpSeq", row.OpSeq);
            Dates(item, row.EffBeg, row.EffEnd);
            object qty = MoOrderBe.Get(item, "ComponentQty");
            Put(qty, "BaseQtyD", row.QtyD);
            Put(qty, "BaseQtyN", row.QtyN);
            Put(item, "FVFlag", row.FvFlag);
            Put(item, "CompScrap", row.Scrap);
            Put(item, "ByproductFlag", row.Byproduct);
            Put(item, "ProductType", row.ProductType);
            Option(MoOrderBe.Get(item, "ComponentOpt"), row);
            if (row.Remark.Length > 0)
            {
                Put(item, "Remark", row.Remark);
            }
            Subs(MoOrderBe.Get(item, "Substitutes"), row.Subs);
            Locs(MoOrderBe.Get(item, "ComponentLocs"), row.Locs);
        }

        static void Option(object opt, BomRow row)
        {
            Put(opt, "Offset", row.Offset);
            Put(opt, "WIPType", row.Wip);
            Put(opt, "AccuCostFlag", row.AccuCost);
            Put(opt, "CostWIPRel", row.CostWip);
            if (row.Wh.Length > 0)
            {
                Put(opt, "WhCode", row.Wh);
            }
            Put(opt, "OptionalFlag", row.Optional);
            Put(opt, "MutexRule", row.Mutex);
            Put(opt, "PlanFactor", row.PlanRate);
        }

        // 没给的日期读一次属性，由 U8 写上它的缺省值（替代 BOM 的子件从系统最小日期起生效）。
        static void Dates(object item, string beg, string end)
        {
            Day(item, "EffBegDate", beg);
            Day(item, "EffEndDate", end);
        }

        static void Day(object item, string name, string day)
        {
            if (day.Length == 0)
            {
                MoOrderBe.Get(item, name);
                return;
            }
            Put(item, name, DateTime.ParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture));
        }

        static void Subs(object subs, List<BomSub> want)
        {
            RemoveUnless(subs, delegate(object item) { return want.Exists(delegate(BomSub s) { return IsPart(item, s); }); });
            for (int i = 0; i < want.Count; i++)
            {
                BomSub sub = want[i];
                object item = FindOrNew(subs, delegate(object x) { return IsPart(x, sub); });
                MoOrderBe.Call(item, "SetPartId", new object[] { sub.InvCode, sub.Free });
                Put(item, "Sequence", sub.Seq);
                Put(item, "Factor", sub.Factor);
                Dates(item, sub.EffBeg, sub.EffEnd);
                Put(item, "ReplaceFlag", sub.Replace);
            }
        }

        static bool IsPart(object item, BomSub sub)
        {
            return Convert.ToInt32(MoOrderBe.Get(item, "PartId"), CultureInfo.InvariantCulture) == sub.PartId;
        }

        static void Locs(object locs, List<string> want)
        {
            RemoveUnless(locs, delegate(object item) { return want.Contains(Values.Text(MoOrderBe.Get(item, "Loc"))); });
            for (int i = 0; i < want.Count; i++)
            {
                string loc = want[i];
                object item = FindOrNew(locs, delegate(object x) { return Values.Text(MoOrderBe.Get(x, "Loc")) == loc; });
                Put(item, "Loc", loc);
            }
        }

        // 先取出全部再删：集合随删除变。
        static void RemoveUnless(object items, Predicate<object> keep)
        {
            foreach (object item in All(items))
            {
                if (!keep(item))
                {
                    MoOrderBe.Call(items, "Remove", new object[] { item });
                }
            }
        }

        // 对上的一项；没有时按下标取末尾之后的一项，U8 的集合就新建一项。
        static object FindOrNew(object items, Predicate<object> match)
        {
            List<object> all = All(items);
            return all.Find(match) ?? MoOrderBe.Call(items, "get_Item", new object[] { all.Count });
        }

        static List<object> All(object items)
        {
            List<object> all = new List<object>();
            foreach (object item in (IEnumerable)items)
            {
                if (item != null)
                {
                    all.Add(item);
                }
            }
            return all;
        }

        // 布尔属性收整数（枚举由 MoOrderBe.Set 转换）。
        static void Put(object target, string name, object value)
        {
            bool flag = MoOrderBe.Prop(target, name).PropertyType == typeof(bool);
            MoOrderBe.Set(target, name, flag ? (int)value == 1 : value);
        }
    }
}
