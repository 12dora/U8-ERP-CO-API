using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 销售发票参照发货单生单的一张来源：发货单 DLID 和要开的发货行（同 vouchers/generate 的 lines 形状）。
    internal sealed class InvSource
    {
        public int Id;
        public object[] Lines;
    }

    // vouchers/generate type=sale_invoice 的多来源形状：sources = [{id: DLID, lines: [...]}, ...]，与单张的 id + lines 互斥。
    // 单张的 id + lines 是 n = 1 的同一条路径（SaleGen.Invoice / RedInvoice 把它包成一个来源）。
    // 用于参照发货单（source_type 省略或 dispatch，允许蓝字与已开票退货单混开，行数量按来源带符号）或参照退货单
    // （source_type=sale_return，生成红字发票，行数量为正数，由桥取负）。
    // 来源 1 到 200 张、DLID 不重复，各行合计 1 到 LineCap.MaxLines 行，行形状同 Json.GenerateLines。审计、幂等和失败时的单据 id 取第一张来源。
    // 每张来源按来源类型锁 "dispatch:<DLID>" 或 "sale_return:<DLID>"，另锁 "new:sale_invoice"（DocLocks.GenerateKeys）。
    internal static class SaleInvSources
    {
        internal const string Field = "sources";
        const string Path = "/u8co/v1/vouchers/generate";
        internal const int MaxSources = 200;

        internal static bool Asked(Dictionary<string, object> body, string path)
        {
            return path == Path && body != null && body.ContainsKey(Field);
        }

        // 登录前（Requests.ApplyId）：解析 sources，id 取第一张来源。
        // allowMixedReturnInvoices 关闭时沿用旧行为：仅参照发货单、仅正数数量；
        // 开启后 source_type=sale_return 要求正数数量，dispatch（含省略）允许负数量（退货行）。
        internal static void Apply(Dictionary<string, object> body, WorkItem item, AuditDraft draft)
        {
            bool allowMixed = SaleGen.AllowsMixedReturn(item);
            if (item.Type == null || item.Type.Name != "sale_invoice")
            {
                throw BridgeException.BadField(Field,
                    allowMixed ? "只有销售发票参照发货单或退货单可以给 sources" : "只有销售发票参照发货单可以给 sources");
            }
            if (body.ContainsKey("id") || body.ContainsKey("lines"))
            {
                throw BridgeException.BadField(Field, "sources 不能与 id、lines 同时给出");
            }
            bool allowNegative = allowMixed && !IsSaleReturn(body);
            item.GenSources = Parse(body[Field], item.Type, allowNegative);
            item.HasId = true;
            item.Id = item.GenSources[0].Id;
            if (draft != null)
            {
                draft.HasId = true;
                draft.Id = item.Id;
            }
        }

        static bool IsSaleReturn(Dictionary<string, object> body)
        {
            object raw;
            return body != null && body.TryGetValue("source_type", out raw)
                && string.Equals(raw as string, SaleReturn.KindName, StringComparison.Ordinal);
        }

        // 来源类型已按 Kinds.Sources 定下（Requests.FillGenerate）：开关关闭时沿用旧校验（只给 dispatch，否则 400）；
        // 开启后多来源可给参照发货单或退货单（红冲蓝字发票不收）。
        internal static void CheckSource(WorkItem item)
        {
            if (item.GenSources == null)
            {
                return;
            }
            bool allowMixed = SaleGen.AllowsMixedReturn(item);
            if (!allowMixed)
            {
                if (item.Source == null || item.Source.Name != "dispatch")
                {
                    throw BridgeException.BadField(Field, "sources 只用于参照发货单生成销售发票");
                }
                return;
            }
            if (item.Source == null || (item.Source.Name != "dispatch" && item.Source.Name != SaleReturn.KindName))
            {
                throw BridgeException.BadField(Field, "sources 只用于参照发货单或退货单生成销售发票");
            }
        }

        internal static bool HasNegativeLine(object[] lines)
        {
            if (lines == null)
            {
                return false;
            }
            for (int i = 0; i < lines.Length; i++)
            {
                Dictionary<string, object> row = lines[i] as Dictionary<string, object>;
                object raw;
                decimal qty;
                if (row != null && row.TryGetValue("quantity", out raw) && Json.TryQty(raw, out qty) && qty < 0m)
                {
                    return true;
                }
            }
            return false;
        }

        internal static bool HasNegativeLine(InvSource[] sources)
        {
            if (sources == null)
            {
                return false;
            }
            for (int i = 0; i < sources.Length; i++)
            {
                if (HasNegativeLine(sources[i].Lines))
                {
                    return true;
                }
            }
            return false;
        }

        // 纯解析（--selftest 用）：缺省允许蓝红混开的负数量（参照发货单）。
        internal static InvSource[] Parse(object raw, VoucherKind kind)
        {
            return Parse(raw, kind, true);
        }

        // 纯解析（--selftest 用）：allowNegative 为 false 时要求正数数量（参照退货单）。
        internal static InvSource[] Parse(object raw, VoucherKind kind, bool allowNegative)
        {
            IList list = raw as IList;
            if (list == null)
            {
                throw BridgeException.BadField(Field, "sources 必须是 JSON 数组");
            }
            if (list.Count < 1 || list.Count > MaxSources)
            {
                throw BridgeException.BadField(Field,
                    "sources 必须是 1 到 " + MaxSources.ToString(CultureInfo.InvariantCulture) + " 张来源单据");
            }
            InvSource[] sources = new InvSource[list.Count];
            HashSet<int> ids = new HashSet<int>();
            int total = 0;
            for (int i = 0; i < list.Count; i++)
            {
                sources[i] = One(list[i], kind, FieldPath.Item(Field, i), allowNegative);
                if (!ids.Add(sources[i].Id))
                {
                    throw BridgeException.BadField(FieldPath.Join(FieldPath.Item(Field, i), "id"), "来源发货单重复");
                }
                total += sources[i].Lines.Length;
            }
            if (total > LineCap.MaxLines)
            {
                throw BridgeException.BadField(Field, "各来源合计的明细必须是 1 到 " + LineCap.Num() + " 行");
            }
            return sources;
        }

        static InvSource One(object raw, VoucherKind kind, string at, bool allowNegative)
        {
            Dictionary<string, object> map = raw as Dictionary<string, object>;
            if (map == null)
            {
                throw BridgeException.BadField(at, "来源必须是对象");
            }
            foreach (string key in map.Keys)
            {
                if (key != "id" && key != "lines")
                {
                    throw BridgeException.BadField(FieldPath.Join(at, key), "含未知字段");
                }
            }
            InvSource source = new InvSource();
            source.Id = IdOf(map, at);
            try
            {
                source.Lines = Json.GenerateLines(map, kind, false, allowNegative);
            }
            catch (BridgeException ex)
            {
                // field 写成 sources.<i>.lines.<j>.x。
                throw FieldPath.Under(ex, at);
            }
            return source;
        }

        static int IdOf(Dictionary<string, object> map, string at)
        {
            string field = FieldPath.Join(at, "id");
            object value;
            if (!map.TryGetValue("id", out value))
            {
                throw BridgeException.BadField(field, "缺少来源发货单 id");
            }
            long number;
            if (value is int)
            {
                number = (int)value;
            }
            else if (value is long)
            {
                number = (long)value;
            }
            else
            {
                throw BridgeException.BadField(field, "来源发货单 id 必须是整数");
            }
            if (number < 1 || number > int.MaxValue)
            {
                throw BridgeException.BadField(field, "来源发货单 id 无效");
            }
            return (int)number;
        }

        // 每张来源按类型加锁：参照退货单锁 "sale_return:<DLID>"；参照发货单锁 "dispatch:<DLID>"，
        // 含负数量（退货来源）时同 VoucherHeadFix.LockKeys 同时锁 "dispatch:<DLID>" 与 "sale_return:<DLID>"；另锁 "new:<kind>"。
        internal static string[] LockKeys(WorkItem item, string kind)
        {
            bool isRedRoute = item.Source != null && item.Source.Name == SaleReturn.KindName;
            List<string> keys = new List<string>(item.GenSources.Length + 1);
            for (int i = 0; i < item.GenSources.Length; i++)
            {
                InvSource src = item.GenSources[i];
                if (isRedRoute)
                {
                    keys.Add(SaleReturn.KindName + ":" + src.Id.ToString(CultureInfo.InvariantCulture));
                }
                else if (HasNegativeLine(src.Lines))
                {
                    keys.AddRange(VoucherHeadFix.LockKeys(src.Id));
                }
                else
                {
                    keys.Add("dispatch:" + src.Id.ToString(CultureInfo.InvariantCulture));
                }
            }
            keys.Add("new:" + kind);
            return keys.ToArray();
        }

        // 单张的 id + lines 包成一个来源（n = 1）。
        internal static InvSource[] Of(WorkItem item, int sourceId, object[] lines)
        {
            if (item != null && item.GenSources != null)
            {
                return item.GenSources;
            }
            InvSource one = new InvSource();
            one.Id = sourceId;
            one.Lines = lines ?? new object[0];
            return new InvSource[] { one };
        }

        // 请求里的来源发货单 id（响应 source_ids），按请求顺序。
        internal static object[] Ids(InvSource[] sources)
        {
            object[] ids = new object[sources.Length];
            for (int i = 0; i < sources.Length; i++)
            {
                ids[i] = sources[i].Id;
            }
            return ids;
        }

        internal static int LineCount(InvSource[] sources)
        {
            int n = 0;
            for (int i = 0; i < sources.Length; i++)
            {
                n += sources[i].Lines == null ? 0 : sources[i].Lines.Length;
            }
            return n;
        }
    }
}
