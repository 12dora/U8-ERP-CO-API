using System;
using System.Collections;
using System.Collections.Generic;

namespace U8Co
{
    // 材料出库单参照限额领料单（vouchers/generate，type=material_out，source_type=limit_issue）的登录前校验。
    // 不收表头：仓库、收发类别、部门、自定义项都由 U8 从限额领料单带入。表体只收 source_line_id、quantity（负数是红字退料）、cbatch；
    // split_by 是仓库之外的分单字段。
    internal static class LimitIssueReq
    {
        internal const string SplitField = "split_by";
        // 不按仓库分单时，不同仓库的行会进同一张材料出库单，U8 不报错，所以总是带上。
        const string Warehouse = "cwhcode";
        static readonly string[] SplitNames = new string[] { Warehouse, "cinvcode", "cdepcode", "cprocedurename", "cmanager" };

        internal static bool Is(VoucherKind target, string source)
        {
            return target != null && target.Name == "material_out" && source == StockLimit.KindName;
        }

        // 来源定下之后、各类型的专用校验之前：只有材料出库单参照限额领料单收 split_by。
        internal static void RefuseSplit(WorkItem item, VoucherKind target, string source)
        {
            if (!Is(target, source) && item.Body != null && item.Body.ContainsKey(SplitField))
            {
                throw BridgeException.BadField(SplitField, "只有材料出库单参照限额领料单可以给 " + SplitField);
            }
        }

        // 返回 true 表示来源是限额领料单、已校验。
        internal static bool Check(WorkItem item, VoucherKind target, string source)
        {
            if (!Is(target, source))
            {
                return false;
            }
            foreach (string key in (item.Head ?? new Dictionary<string, object>()).Keys)
            {
                throw BridgeException.BadField(FieldPath.Join("head", key), "参照限额领料单生成材料出库单不收表头字段")
                    .WithHint("表头由 U8 从限额领料单带入，请先修改限额领料单");
            }
            if (item.Serials != null || item.Positions != null)
            {
                throw BridgeException.BadField("lines", "参照限额领料单生成时不收序列号和货位，请生成后修改材料出库单");
            }
            Parse(item.Lines);
            SplitBy(item);
            return true;
        }

        // 分单字段：请求给的，加上仓库。
        internal static string[] SplitBy(WorkItem item)
        {
            List<string> fields = new List<string>();
            fields.Add(Warehouse);
            object raw = Requests.Field(item.Body, SplitField);
            if (raw == null && (item.Body == null || !item.Body.ContainsKey(SplitField)))
            {
                return fields.ToArray();
            }
            IList list = raw is string ? null : raw as IList;
            if (list == null || list.Count < 1 || list.Count > SplitNames.Length)
            {
                throw BadSplit();
            }
            HashSet<string> seen = new HashSet<string>();
            foreach (object one in list)
            {
                string name = SplitName(one, seen);
                if (name != Warehouse)
                {
                    fields.Add(name);
                }
            }
            return fields.ToArray();
        }

        static string SplitName(object raw, HashSet<string> seen)
        {
            string name = (raw as string ?? "").Trim().ToLowerInvariant();
            if (Array.IndexOf(SplitNames, name) < 0 || !seen.Add(name))
            {
                throw BadSplit();
            }
            return name;
        }

        static BridgeException BadSplit()
        {
            return BridgeException.BadField(SplitField, "split_by 必须是不重复的分单字段数组：" + string.Join("、", SplitNames));
        }

        // 数量的形状（非 0、范围、六位小数）和行主键不重复。正数领料、负数退料，同一轮可以都有。
        internal static List<LimitAsk> Parse(object[] lines)
        {
            if (lines == null || lines.Length < 1 || lines.Length > LineCap.MaxLines)
            {
                throw BridgeException.BadField("lines", LineCap.BodyRange(1));
            }
            List<LimitAsk> asks = new List<LimitAsk>();
            HashSet<int> seen = new HashSet<int>();
            for (int i = 0; i < lines.Length; i++)
            {
                LimitAsk ask;
                try
                {
                    ask = Line(lines[i]);
                    if (!seen.Add(ask.Id))
                    {
                        throw BridgeException.BadField("lines.source_line_id", "来源明细重复");
                    }
                }
                catch (BridgeException ex)
                {
                    throw FieldPath.Index(ex, "lines", i);
                }
                ask.At = FieldPath.Item("lines", i);
                asks.Add(ask);
            }
            return asks;
        }

        internal static bool LineKey(string low)
        {
            return low == "source_line_id" || low == "quantity" || low == "cbatch";
        }

        static LimitAsk Line(object raw)
        {
            Dictionary<string, object> line = MfgReq.LineOf(raw);
            foreach (string key in line.Keys)
            {
                if (!LineKey(key.ToLowerInvariant()))
                {
                    throw BridgeException.BadField(FieldPath.Join("lines", key), "不能设置字段 " + key);
                }
            }
            LimitAsk ask = new LimitAsk();
            ask.Id = MfgReq.LineId(line);
            ask.Qty = MfgReq.SignedQty(line);
            ask.Batch = MfgReq.Text(line, "cbatch");
            return ask;
        }
    }

    // 一行本次领料：限额领料单行 AutoID、数量（负数是退料）、批号（空表示用限额领料单行上的）。
    internal sealed class LimitAsk
    {
        public int Id;
        public decimal Qty;
        public string Batch;
        public string At;
    }
}
