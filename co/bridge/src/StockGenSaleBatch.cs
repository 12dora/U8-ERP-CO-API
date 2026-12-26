using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 销售出库生单的行：source_line_id、quantity，另可带仓库 cwhcode、批号 cbatch、货位 cposition。
    // 同一发货行可以列多次（拆行），每次的仓库 / 批号 / 货位组合不同，数量之和是该发货行的应出数量。
    // 这里只解析和核对请求（StockGenSaleBatchCheck 查存货、仓库和现存量），都在调用 U8 之前抛出。
    internal static partial class StockGen
    {
        const int BatchMax = 60;
        const int PosMax = 20;
        const int DateMax = 10;
        const int WhMax = 10;

        static readonly string[] OutLineKeys = new string[]
        {
            "source_line_id", "quantity", "cwhcode", "cbatch", "cposition", "dmadedate", "dvdate"
        };

        sealed class OutSpec
        {
            public int Line;
            // 请求里的行号（lines 下标），用于 field。
            public int At;
            public decimal Qty;
            // 出库仓库：请求没给或与发货行相同时是发货行的，Moved 为真时是另一个仓库。
            public string Wh = "";
            public bool Moved;
            public string Batch = "";
            public string Pos = "";
            // 请求指明的生产、失效日期（保质期存货的批号有多组日期时用）。
            public string Made = "";
            public string Valid = "";
            public bool Dated
            {
                get { return Made.Length > 0 || Valid.Length > 0; }
            }
            // 本行分到多个货位（positions）；这时 Pos 为空，单据改好之后写货位（StockGenSaleBins）。
            public StockPosRec[] Bins;
            // 请求行显式指定的扩展自定义项 cbdefine1–99（优先于来源发货行复制的值）。
            public Dictionary<string, object> Extra;
        }

        sealed class OutAsk
        {
            // 发货行 → 应出数量（同一行各次之和）。
            public Dictionary<int, decimal> Want = new Dictionary<int, decimal>();
            // 发货行 → 请求里的各次（请求顺序）。
            public Dictionary<int, List<OutSpec>> ByLine = new Dictionary<int, List<OutSpec>>();
            // 全部各次，按请求顺序。
            public List<OutSpec> All = new List<OutSpec>();
        }

        // 行要属于该发货单、未关闭、U8 允许参照，合计数量不超过可出数量（OutSrc.Limit）。
        static OutAsk ParseOut(Dictionary<int, OutSrc> open, object[] lines, StockPosPlan bins)
        {
            OutAsk ask = new OutAsk();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < lines.Length; i++)
            {
                OutSpec spec = OutSpecOf(lines[i]);
                spec.At = i;
                TakeBins(spec, bins);
                OutSrc src;
                if (!open.TryGetValue(spec.Line, out src))
                {
                    throw BridgeException.BadField(FieldPath.Item("lines", i) + ".source_line_id", "明细行不存在");
                }
                TakeWh(spec, src);
                if (!seen.Add(string.Join("\u0001", new string[] { spec.Line.ToString(CultureInfo.InvariantCulture), spec.Wh,
                    spec.Batch, spec.Pos, spec.Made, spec.Valid })))
                {
                    throw BridgeException.BadField(FieldPath.Item("lines", i) + ".source_line_id", "明细行重复");
                }
                RefuseSource(src);
                AddSpec(ask, spec);
                RefuseOver(ask.Want[spec.Line], src);
            }
            return ask;
        }

        static void TakeWh(OutSpec spec, OutSrc src)
        {
            spec.Moved = spec.Wh.Length > 0 && !string.Equals(spec.Wh, src.Wh, StringComparison.OrdinalIgnoreCase);
            if (!spec.Moved)
            {
                spec.Wh = src.Wh;
            }
        }

        // 整单、且按行新增时：每行出剩余数量。
        static OutAsk AskOf(Dictionary<int, decimal> want, Dictionary<int, OutSrc> open)
        {
            OutAsk ask = new OutAsk();
            foreach (KeyValuePair<int, decimal> kv in want)
            {
                OutSpec spec = new OutSpec();
                spec.At = ask.All.Count;
                spec.Line = kv.Key;
                spec.Qty = kv.Value;
                spec.Wh = open[kv.Key].Wh;
                AddSpec(ask, spec);
            }
            return ask;
        }

        static void AddSpec(OutAsk ask, OutSpec spec)
        {
            List<OutSpec> list;
            if (!ask.ByLine.TryGetValue(spec.Line, out list))
            {
                list = new List<OutSpec>();
                ask.ByLine[spec.Line] = list;
            }
            RefuseSameLot(list, spec);
            list.Add(spec);
            ask.All.Add(spec);
            decimal sum;
            ask.Want.TryGetValue(spec.Line, out sum);
            ask.Want[spec.Line] = sum + spec.Qty;
        }

        static OutSpec OutSpecOf(object raw)
        {
            Dictionary<string, object> line = raw as Dictionary<string, object>;
            if (line == null)
            {
                throw BridgeException.BadField("lines", "表体行不是对象");
            }
            Dictionary<string, object> extra = CollectOutExtras(line);
            OutSpec spec = new OutSpec();
            spec.Line = MfgReq.LineId(line);
            spec.Qty = MfgReq.LineQty(line);
            spec.Wh = OutText(line, "cwhcode", WhMax);
            spec.Batch = OutText(line, "cbatch", BatchMax);
            spec.Pos = OutText(line, "cposition", PosMax);
            spec.Made = OutText(line, "dmadedate", DateMax);
            spec.Valid = OutText(line, "dvdate", DateMax);
            spec.Extra = extra.Count > 0 ? extra : null;
            return spec;
        }

        static Dictionary<string, object> CollectOutExtras(Dictionary<string, object> line)
        {
            Dictionary<string, object> extra = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, object> kv in line)
            {
                string low = kv.Key == null ? "" : kv.Key.ToLowerInvariant();
                if (SalePins.LineEditExtra("sale_out", low))
                {
                    TakeOutExtra(extra, low, kv.Key, kv.Value);
                    continue;
                }
                if (Array.IndexOf(OutLineKeys, low) < 0)
                {
                    throw BridgeException.BadField(FieldPath.Join("lines", kv.Key), "不能设置字段 " + kv.Key);
                }
            }
            return extra;
        }

        static void TakeOutExtra(Dictionary<string, object> extra, string low, string key, object value)
        {
            if (extra.ContainsKey(low))
            {
                throw BridgeException.BadField(FieldPath.Join("lines", key), "字段重复 " + key);
            }
            if (value is bool)
            {
                throw BridgeException.BadField(FieldPath.Join("lines", key), "字段 " + key + " 只能是字符串或数字");
            }
            extra[low] = value;
        }

        // 出库仓库 cwhcode 给 null 算没给（解析明细行时先去掉）。
        internal static void DropNullWh(Dictionary<string, object> row)
        {
            foreach (string key in new List<string>(row.Keys))
            {
                if (row[key] == null && string.Equals(key, "cwhcode", StringComparison.OrdinalIgnoreCase))
                {
                    row.Remove(key);
                }
            }
        }

        // 仓库、批号、货位：字符串，去掉两侧空格；null 或空串算没给。
        static string OutText(Dictionary<string, object> line, string name, int max)
        {
            object value = MfgReq.Raw(line, name);
            if (value == null)
            {
                return "";
            }
            string text = value as string;
            if (text == null)
            {
                throw BridgeException.BadField("lines." + name, name + " 必须是字符串");
            }
            text = text.Trim();
            if (text.Length > max)
            {
                throw BridgeException.BadField("lines." + name,
                    name + " 最长 " + max.ToString(CultureInfo.InvariantCulture) + " 个字符");
            }
            return text;
        }
    }
}
