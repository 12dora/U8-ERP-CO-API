using System;
using System.Collections;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.Reflection;

namespace U8Co
{
    // U8 生产订单业务对象 UFSoft.U8.MO.BE.MOrder（U8 客户端和 U8 API 都用它改订单），包在 MoOrderU8 装载的数据集上。
    // 行字段只通过业务对象的属性写：U8 当场检查（数量不少于合格入库量、日期先后、部门、仓库、类别），并连带改件数、净需求数量、
    // 子件需求日期（工作日历 + 偏置期）。子件数量不在这里变，保存时 U8 按新旧行数量的比例重算。
    internal sealed class MoOrderBe
    {
        internal const string Be = "UFSoft.U8.MO.BE";
        readonly object _order;

        MoOrderBe(object order)
        {
            _order = order;
        }

        public static MoOrderBe Open(DataSet ds)
        {
            Type t = MoU8Refl.Need(MoU8Refl.Asm(Be), Be + ".MOrder");
            ConstructorInfo make = t.GetConstructor(new Type[] { ds.GetType() });
            if (make == null)
            {
                throw MoU8Refl.Missing("MOrder(" + ds.GetType().Name + ")");
            }
            return new MoOrderBe(MoU8Refl.Unwrap(delegate { return make.Invoke(new object[] { ds }); }));
        }

        // 把计划里有改动的表头自定义项和行写进业务对象。
        public void Apply(MoPlan plan)
        {
            if (plan.HeadChanges.Count > 0)
            {
                Defines(_order, plan.HeadChanges, plan.HeadDefines);
            }
            Dictionary<int, object> lines = Lines();
            for (int i = 0; i < plan.Lines.Count; i++)
            {
                MoTarget t = plan.Lines[i];
                if (!t.Touched)
                {
                    continue;
                }
                object line;
                if (!lines.TryGetValue(t.Row.MoDId, out line))
                {
                    throw new BridgeException(409, "u8_rejected", "U8 装载的生产订单里没有第 "
                        + t.Row.SortSeq.ToString(CultureInfo.InvariantCulture) + " 行，未保存");
                }
                if (t.Deleted)
                {
                    Call(line, "Delete", new object[0]);
                }
                else
                {
                    Line(line, t);
                }
            }
            plan.Added.ForEach(delegate(MoLine line) { MoOrderBeLine.Add(_order, line); });
        }

        // 子件自由项变了：SetPartId 按存货 + 自由项取物料（改 ComponentId，去掉与原清单子件的对应），记下 PartId 供回读核对。
        // SetPartId 会按换算率重算件数，所以最后再写一次辅计量。
        public void Parts(MoCompRun run)
        {
            Dictionary<int, object> lines = Lines();
            foreach (MoCompOp op in run.Ops)
            {
                if (!op.FreeChanged)
                {
                    continue;
                }
                object comp = Comp(lines[op.Line.MoDId], Convert.ToInt32(op.Data["AllocateId"], CultureInfo.InvariantCulture));
                Call(comp, "SetPartId", new object[] { op.InvCode, op.Frees });
                op.PartId = Convert.ToInt32(Get(comp, "ComponentId"), CultureInfo.InvariantCulture);
                MoCompExtra.Write(op.Data, op);
            }
        }

        static object Comp(object line, int allocateId)
        {
            foreach (object comp in (IEnumerable)Get(line, "MoAllocates"))
            {
                if (Convert.ToInt32(Get(comp, "AllocateId"), CultureInfo.InvariantCulture) == allocateId)
                {
                    return comp;
                }
            }
            throw new BridgeException(409, "u8_rejected", "U8 装载的生产订单里没有子件 " + MoCompPlan.Num(allocateId) + "，未保存");
        }

        // 保存前的收尾，同 U8 客户端：结构检查，Pack 写表头修改人、修改时间和次数。
        public void Pack()
        {
            Call(_order, "CheckStructureIntegrity", new object[0]);
            Call(_order, "Pack", new object[0]);
        }

        // 整单删除（标记表头为 Deleted，级联明细与子件，同 U8 客户端卡片删除）。
        public void Delete()
        {
            Call(_order, "Delete", new object[0]);
        }

        // 新增表头（单号、自定义项）与全部订单行（含给定的子件）。
        public void FillCreate(string code, MoCreateAsk ask)
        {
            Set(_order, "MoCode", code);
            Dictionary<string, string> texts = ask.Cells.Texts();
            List<MoField> head = MoCreateFields.Changed(MoCreateFields.Head, new Dictionary<string, string>(), texts);
            if (head.Count > 0)
            {
                Defines(_order, head, texts);
            }
            ask.Lines.ForEach(delegate(MoLine line) { MoOrderBeLine.Add(_order, line); });
        }

        // 先取出全部行再改：行集合的顺序随数据变。
        Dictionary<int, object> Lines()
        {
            Dictionary<int, object> map = new Dictionary<int, object>();
            foreach (object line in (IEnumerable)Get(_order, "MOrderDetails"))
            {
                map[Convert.ToInt32(Get(line, "MoDId"), CultureInfo.InvariantCulture)] = line;
            }
            return map;
        }

        static void Line(object line, MoTarget t)
        {
            MoLineRow old = t.Row;
            if (t.MoType != old.MoType)
            {
                Call(line, "SetMoTypeId", new object[] { t.MoType.Length == 0 ? null : t.MoType });
            }
            Dates(line, t);
            if (t.QtyChanged)
            {
                Set(Get(line, "QtyInfo"), "Qty", t.Qty);
            }
            Text(line, "WhCode", t.Wh, old.Wh);
            Text(line, "MDeptCode", t.Dept, old.Dept);
            Text(line, "Remark", t.Remark, old.Remark);
            Defines(line, t.DefineChanges, t.Defines);
        }

        // 自定义项（表头、行同一个方法）；空串写 NULL。
        internal static void Defines(object owner, List<MoField> changes, Dictionary<string, string> values)
        {
            object defines = Get(owner, "UserDefinedItem");
            foreach (MoField f in changes)
            {
                int n = int.Parse(f.Key.Substring("define".Length), CultureInfo.InvariantCulture);
                Call(defines, "SetDefineProperty", new object[] { n, f.Typed(values[f.Key]) });
            }
        }

        // U8 每次赋值都查「完工不早于开工」：开工改到原完工之后时先改完工。
        static void Dates(object line, MoTarget t)
        {
            bool dueFirst = string.CompareOrdinal(t.Start, t.Row.Due) > 0;
            if (dueFirst)
            {
                Day(line, "DueDate", t.Due, t.Row.Due);
            }
            Day(line, "StartDate", t.Start, t.Row.Start);
            if (!dueFirst)
            {
                Day(line, "DueDate", t.Due, t.Row.Due);
            }
        }

        static void Day(object line, string name, string now, string old)
        {
            if (now != old)
            {
                Set(line, name, DateTime.ParseExact(now, "yyyy-MM-dd", CultureInfo.InvariantCulture));
            }
        }

        // 空串表示清空（写 NULL）。
        static void Text(object line, string name, string now, string old)
        {
            if (now == old)
            {
                return;
            }
            if (now.Length == 0)
            {
                Call(line, "SetPropertyNull", new object[] { new string[] { name } });
                return;
            }
            Set(line, name, now);
        }

        // 以下反射读写 BomBe 也用。
        internal static object Get(object target, string name)
        {
            PropertyInfo p = Prop(target, name);
            return MoU8Refl.Unwrap(delegate { return p.GetValue(target, null); });
        }

        // 枚举属性收整数。
        internal static void Set(object target, string name, object value)
        {
            PropertyInfo p = Prop(target, name);
            value = p.PropertyType.IsEnum ? Enum.ToObject(p.PropertyType, value) : value;
            MoU8Refl.Unwrap(delegate { p.SetValue(target, value, null); return null; });
        }

        internal static object Item(object rows, int index)
        {
            PropertyInfo p = Indexer(rows);
            return MoU8Refl.Unwrap(delegate { return p.GetValue(rows, new object[] { index }); });
        }

        internal static void SetItem(object rows, int index, object value)
        {
            PropertyInfo p = Indexer(rows);
            MoU8Refl.Unwrap(delegate { p.SetValue(rows, value, new object[] { index }); return null; });
        }

        static PropertyInfo Indexer(object rows)
        {
            for (Type t = rows.GetType(); t != null; t = t.BaseType)
            {
                PropertyInfo p = t.GetProperty("Item", BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly, null,
                    null, new Type[] { typeof(int) }, null);
                if (p != null)
                {
                    return p;
                }
            }
            throw MoU8Refl.Missing(rows.GetType().Name + "[int]");
        }

        // 子类重新声明的同名属性取最靠近子类的一个。
        internal static PropertyInfo Prop(object target, string name)
        {
            const BindingFlags own = BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly;
            for (Type t = target.GetType(); t != null; t = t.BaseType)
            {
                PropertyInfo p = t.GetProperty(name, own);
                if (p != null)
                {
                    return p;
                }
            }
            throw MoU8Refl.Missing(target.GetType().Name + "." + name);
        }

        internal static object Call(object target, string name, object[] args)
        {
            MethodInfo m = Find(target.GetType(), name, args);
            return MoU8Refl.Unwrap(delegate { return m.Invoke(target, args); });
        }

        // 按名字和参数个数找；有重载时取实参类型对得上的。
        static MethodInfo Find(Type type, string name, object[] args)
        {
            foreach (MethodInfo m in type.GetMethods(BindingFlags.Public | BindingFlags.Instance))
            {
                ParameterInfo[] p = m.GetParameters();
                bool ok = m.Name == name && p.Length == args.Length;
                for (int i = 0; ok && i < p.Length; i++)
                {
                    ok = args[i] == null ? !p[i].ParameterType.IsValueType : p[i].ParameterType.IsInstanceOfType(args[i]);
                }
                if (ok)
                {
                    return m;
                }
            }
            throw MoU8Refl.Missing(type.Name + "." + name);
        }
    }
}
