using System;
using System.Collections;
using System.Collections.Generic;

namespace U8Co
{
    // 一条货位记录：货位、主计量数量，件数可省。
    internal sealed class StockPosRec
    {
        public string Pos;
        public decimal Qty;
        public decimal? Num;
        // 请求里带了的批号、自由项（小写列名），只用来和明细行核对：U8 的货位记录取明细行的值。
        public Dictionary<string, string> Same = new Dictionary<string, string>(StringComparer.Ordinal);
    }

    // 与请求明细行一一对应；没带 positions 的行为 null。
    internal sealed class StockPosPlan
    {
        public StockPosRec[][] Lines;
        // 各行 positions 的字段路径：lines.<i>.positions，多张来源时 sources.<i>.lines.<j>.positions。
        public string[] Paths;

        public StockPosRec[] At(int index)
        {
            return index < 0 || index >= Lines.Length ? null : Lines[index];
        }
    }

    // 库存单据明细行上的 positions（一行分到多个货位）：vouchers/create、update、generate 的行都收，键与 vouchers/load
    // 返回的 positions 相同（StockPosRead）。登录前取走并检查形状，存进 WorkItem.Positions；数量合计对明细行、货位档案在
    // StockPosLines 里查。数组由 NestedFields 放行，只登记这六类单据。
    internal static class StockPosReq
    {
        const string PosKey = "cposcode";
        const string QtyKey = "iquantity";
        const string NumKey = "inum";
        const string LinePos = "cposition";
        const int PosMax = 20;
        const decimal QtyMax = 1000000000000m;
        internal const int Max = 200;
        // 收发记录单据：与能取消货位的类型相同。
        internal static readonly string[] KindNames = StockPosClear.KindNames;

        // 没有任何一行带 positions 时返回 null，请求原样。
        public static StockPosPlan Take(WorkItem item)
        {
            object[] rows = GenSources.AllLines(item);
            StockPosPlan plan = new StockPosPlan();
            plan.Lines = new StockPosRec[rows.Length][];
            plan.Paths = new string[rows.Length];
            bool any = false;
            for (int i = 0; i < rows.Length; i++)
            {
                Dictionary<string, object> row = rows[i] as Dictionary<string, object>;
                string key = row == null ? null : KeyOf(row, StockPosRead.Key);
                if (key == null)
                {
                    continue;
                }
                object raw = row[key];
                row.Remove(key);
                string at = FieldPath.Join(GenSources.RowPath(item, i), StockPosRead.Key);
                plan.Paths[i] = at;
                plan.Lines[i] = One(row, raw, at);
                RefuseSerials(item, i, plan.Lines[i], at);
                any = true;
            }
            return any ? plan : null;
        }

        // 序列号自己记货位，一行多个货位时分不清哪个在哪里。新增、生单只有一个货位时用 cposition。
        static void RefuseSerials(WorkItem item, int index, StockPosRec[] recs, string at)
        {
            string[] serials = item.Serials == null ? null : item.Serials.Lines[index];
            bool edit = item.Path == StockSnReq.UpdatePath;
            if (serials != null && serials.Length > 0 && !(edit && recs.Length == 1))
            {
                throw BridgeException.BadField(at, edit ? "填 serials 的行只能给一个货位" : "填 serials 的行不能填 positions");
            }
        }

        // 新增、生单的行把第一个货位放进 cposition，供现有的必填和档案检查使用；写入前由 StockPosLines 从表体取走。
        // 修改已有行（op=update）不放，否则会按改单个货位处理。
        static StockPosRec[] One(Dictionary<string, object> row, object raw, string at)
        {
            if (KeyOf(row, LinePos) != null)
            {
                throw BridgeException.BadField(at, "positions 与 cposition 只能给一个");
            }
            StockPosRec[] recs = Parse(raw, at);
            decimal line;
            string qty = MfgReq.Text(row, "iquantity");
            if ((qty.Length > 0 || (qty = MfgReq.Text(row, "quantity")).Length > 0) && StockUnits.Dec(qty, out line))
            {
                RequireSum(recs, line, at);
            }
            if (MfgReq.Text(row, "op") != "update")
            {
                row[LinePos] = recs[0].Pos;
            }
            return recs;
        }

        internal static StockPosRec[] Parse(object raw, string at)
        {
            IList items = raw as IList;
            if (items == null || items.Count == 0 || items.Count > Max)
            {
                throw BridgeException.BadField(at, "positions 必须是 1 到 " + Max + " 项的数组");
            }
            StockPosRec[] recs = new StockPosRec[items.Count];
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < items.Count; i++)
            {
                string here = at + "." + i;
                Dictionary<string, object> item = items[i] as Dictionary<string, object>;
                if (item == null)
                {
                    throw BridgeException.BadField(here, "positions 的每一项必须是对象");
                }
                recs[i] = Rec(item, here);
                if (!seen.Add(recs[i].Pos))
                {
                    throw BridgeException.BadField(FieldPath.Join(here, PosKey), "货位重复：" + recs[i].Pos);
                }
                if (Math.Sign(recs[i].Qty) != Math.Sign(recs[0].Qty) || recs[i].Num.HasValue != recs[0].Num.HasValue)
                {
                    throw BridgeException.BadField(here, "各货位的数量方向须一致，件数 inum 须全部填写或全部留空");
                }
            }
            return recs;
        }

        static StockPosRec Rec(Dictionary<string, object> item, string at)
        {
            FieldPath.RequireDistinct(item, at);
            StockPosRec rec = new StockPosRec();
            foreach (KeyValuePair<string, object> kv in item)
            {
                Put(rec, kv.Key, kv.Value, FieldPath.Join(at, kv.Key));
            }
            if (string.IsNullOrEmpty(rec.Pos) || rec.Pos.Length > PosMax)
            {
                throw BridgeException.BadField(FieldPath.Join(at, PosKey), "货位 cposcode 必须是 1 到 " + PosMax + " 个字符的字符串");
            }
            if (rec.Qty == 0m)
            {
                throw BridgeException.BadField(FieldPath.Join(at, QtyKey), "货位数量 iquantity 必填且不能为 0");
            }
            return rec;
        }

        static void Put(StockPosRec rec, string key, object value, string at)
        {
            string low = key.ToLowerInvariant();
            if (low == PosKey)
            {
                rec.Pos = (value as string ?? "").Trim();
            }
            else if (low == QtyKey)
            {
                rec.Qty = Number(value, at);
            }
            else if (low == NumKey)
            {
                rec.Num = Number(value, at);
            }
            else if (Array.IndexOf(StockPosRead.LineColumns, low) >= 0 && (value == null || value is string))
            {
                rec.Same[low] = (value as string ?? "").Trim();
            }
            else
            {
                throw BridgeException.BadField(at, "positions 不能设置字段 " + key);
            }
        }

        static decimal Number(object value, string at)
        {
            decimal number;
            if (value is bool || !StockUnits.Dec(Values.Text(value), out number) || StockUnits.Round6(number) != number
                || Math.Abs(number) > QtyMax)
            {
                throw BridgeException.BadField(at, "必须是数字，绝对值不超过 1000000000000，最多 6 位小数");
            }
            return number;
        }

        // 合计等于明细行数量。生单、红字退库的请求数量是正数而明细行是负数，所以按绝对值比；同一请求里两者方向须一致。
        internal static void RequireSum(StockPosRec[] recs, decimal line, string at)
        {
            decimal sum = 0m;
            for (int i = 0; i < recs.Length; i++)
            {
                sum += recs[i].Qty;
            }
            if (!StockUnits.QtySame(Math.Abs(sum), Math.Abs(line)))
            {
                throw BridgeException.BadField(at, "各货位数量合计 " + StockUnits.Price(Math.Abs(sum)) + " 与明细行数量 "
                    + StockUnits.Price(Math.Abs(line)) + " 不一致");
            }
        }

        // 货位记录的批号、自由项取自明细行（cell 按小写列名读），请求里带了就必须一致。
        internal static void RequireSame(StockPosRec[] recs, Func<string, string> cell, string at)
        {
            for (int i = 0; i < recs.Length; i++)
            {
                foreach (KeyValuePair<string, string> kv in recs[i].Same)
                {
                    if (!string.Equals(kv.Value, cell(kv.Key), StringComparison.OrdinalIgnoreCase))
                    {
                        throw BridgeException.BadField(FieldPath.Join(FieldPath.Item(at, i), kv.Key), "货位记录的批号、自由项须与明细行一致");
                    }
                }
            }
        }

        // meta：明细行名单另加 positions。新增、生单限收货位 cposition 的；修改（update）六类单据都收。
        internal static Dictionary<string, object> Meta(string kind, Dictionary<string, object> spec, bool update)
        {
            Dictionary<string, object> lines = spec == null || !spec.ContainsKey("lines") ? null : spec["lines"] as Dictionary<string, object>;
            string[] exact = lines == null ? null : lines["exact"] as string[];
            if (exact != null && Array.IndexOf(KindNames, kind) >= 0 && (update || Array.IndexOf(exact, LinePos) >= 0))
            {
                List<string> all = new List<string>(exact);
                all.Add(StockPosRead.Key);
                lines["exact"] = all.ToArray();
            }
            return spec;
        }

        static string KeyOf(Dictionary<string, object> row, string name)
        {
            foreach (string key in row.Keys)
            {
                if (string.Equals(key, name, StringComparison.OrdinalIgnoreCase))
                {
                    return key;
                }
            }
            return null;
        }
    }
}
