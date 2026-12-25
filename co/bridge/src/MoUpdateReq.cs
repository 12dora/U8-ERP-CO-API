using System;
using System.Collections.Generic;

namespace U8Co
{
    // 生产订单修改（vouchers/update，type=production_order，id=MoId）的登录前校验。字段名不分大小写。
    // 表头收 remark（作为本次没单独给备注的各行的备注，U8 的订单表头没有备注）和自定义项 define1–define16。
    // 明细 op：update、delete 按 line_id（MoDId）定位；add 是新增一行，字段同新增生产订单（见 MoUpdateLines）。
    // 行上可改 qty、start_date、due_date、remark、mo_type、dept_code、wh_code、自定义项 define22–define37；
    // inv_code 只能送当前值（不能换存货）。备注、类别、部门、仓库、自定义项送空串表示清空，能不能清空由 U8 判断。
    // 行上可带 allocations（子件的替代料，MoUpdateSubsReq）；只带 allocations 的行也算修改。
    // 行上可带 components（子件增删改，MoCompReq，见 MoComp）；带了就不能混改其他内容。
    internal static class MoUpdateReq
    {
        static readonly string[] HeadKeys = HeadList();
        static readonly string[] FieldKeys = new string[]
        {
            "qty", "start_date", "due_date", "remark", "mo_type", "dept_code", "wh_code", "inv_code"
        };
        static string[] HeadList()
        {
            List<string> all = new List<string>(new string[] { "remark" });
            all.AddRange(MoCreateFields.Names(MoCreateFields.Head));
            return all.ToArray();
        }

        // 表头、改行（op=update）可写字段（不含 op、line_id）。
        internal static string[] HeadNames()
        {
            return (string[])HeadKeys.Clone();
        }

        // meta 用：改行和新增行（op=add）可写字段的并集。
        internal static string[] MetaLineNames()
        {
            List<string> all = new List<string>(LineNames());
            foreach (string name in MoCreateReq.LineNames())
            {
                if (!all.Contains(name))
                {
                    all.Add(name);
                }
            }
            return all.ToArray();
        }

        internal static string[] LineNames()
        {
            List<string> all = new List<string>(FieldKeys);
            all.AddRange(MoCreateFields.Names(MoCreateFields.LineDefines));
            all.Add(MoUpdateSubsReq.Key);
            all.Add(MoCompReq.Key);
            return all.ToArray();
        }

        public static MoUpdateAsk Parse(Dictionary<string, object> head, object[] lines)
        {
            MoUpdateAsk ask = new MoUpdateAsk();
            Head(ask, head);
            int count = lines == null ? 0 : lines.Length;
            if (count > MoCreateReq.LinesMax)
            {
                throw BridgeException.BadField("lines", "lines 不能超过 50 行");
            }
            HashSet<int> seen = new HashSet<int>();
            for (int i = 0; i < count; i++)
            {
                MoEdit edit;
                try
                {
                    if (IsAdd(lines[i]))
                    {
                        ask.Adds.Add(Added(lines[i], ask.HeadRemark));
                        continue;
                    }
                    edit = Line(lines[i]);
                }
                catch (BridgeException ex)
                {
                    throw FieldPath.Index(ex, "lines", i);
                }
                if (!seen.Add(edit.LineId))
                {
                    throw BridgeException.BadField(FieldPath.Item("lines", i) + ".line_id", "line_id 重复");
                }
                ask.Edits.Add(edit);
            }
            if (!ask.HasHead && ask.Edits.Count + ask.Adds.Count == 0)
            {
                throw new BridgeException(400, "bad_request", "没有要修改的内容");
            }
            MoCompReq.CheckMix(ask);
            return ask;
        }

        static void Head(MoUpdateAsk ask, Dictionary<string, object> head)
        {
            try
            {
                MoCreateReq.Only(head, HeadKeys);
                if (MfgReq.Raw(head, "remark") != null)
                {
                    ask.HeadRemark = MoCreateReq.Str(head, "remark", 255, false);
                }
                ask.HeadDefines = MoCreateFields.Read(head, MoCreateFields.Head, true).Texts();
            }
            catch (BridgeException ex)
            {
                throw FieldPath.Under(ex, "head");
            }
        }

        static bool IsAdd(object raw)
        {
            Dictionary<string, object> row = raw as Dictionary<string, object>;
            return row != null && MfgReq.Raw(row, "op") as string == "add";
        }

        // 新增行：U8 按物料清单展开子件；要改子件在保存后另提交 components。
        static MoLine Added(object raw, string headRemark)
        {
            Dictionary<string, object> row = new Dictionary<string, object>();
            foreach (KeyValuePair<string, object> kv in (Dictionary<string, object>)raw)
            {
                if (!"op".Equals(kv.Key, StringComparison.OrdinalIgnoreCase))
                {
                    row[kv.Key] = kv.Value;
                }
            }
            if (MfgReq.Raw(row, MoCompReq.Key) != null)
            {
                throw BridgeException.BadField(MoCompReq.Key, "新增订单行不收 components，请保存后再修改子件");
            }
            return MoCreateReq.Line(row, 0, headRemark ?? "");
        }

        static MoEdit Line(object raw)
        {
            Dictionary<string, object> row = raw as Dictionary<string, object>;
            if (row == null)
            {
                throw new BridgeException(400, "bad_request", "lines 的每一行必须是对象");
            }
            string op = MfgReq.Raw(row, "op") as string;
            if (op == "delete")
            {
                MoCreateReq.Only(row, new string[] { "op", "line_id" });
                MoEdit gone = new MoEdit();
                gone.LineId = LineId(MfgReq.Raw(row, "line_id"));
                gone.Deleted = true;
                return gone;
            }
            if (op != "update")
            {
                throw BridgeException.BadField("op", "op 只能是 add、update 或 delete");
            }
            if (MfgReq.Raw(row, MoCompReq.Key) != null)
            {
                return MoCompReq.Line(row, LineId(MfgReq.Raw(row, "line_id")));
            }
            CheckKeys(row);
            MoEdit edit = new MoEdit();
            edit.LineId = LineId(MfgReq.Raw(row, "line_id"));
            Fields(row, edit);
            object allocs = MfgReq.Raw(row, MoUpdateSubsReq.Key);
            if (allocs != null)
            {
                edit.Allocs = MoUpdateSubsReq.Parse(allocs);
            }
            return edit;
        }

        static void CheckKeys(Dictionary<string, object> row)
        {
            List<string> allowed = new List<string>(LineNames());
            allowed.Add("op");
            allowed.Add("line_id");
            MoCreateReq.Only(row, allowed.ToArray());
            // 只数值不为 null 的字段：{"qty": null} 不算改动。
            int fields = 0;
            foreach (KeyValuePair<string, object> kv in row)
            {
                string low = (kv.Key ?? "").ToLowerInvariant();
                if (kv.Value != null && low != "op" && low != "line_id")
                {
                    fields++;
                }
            }
            if (fields == 0)
            {
                throw new BridgeException(400, "bad_request", "修改行至少要改一个字段");
            }
        }

        static void Fields(Dictionary<string, object> row, MoEdit edit)
        {
            if (MfgReq.Raw(row, "qty") != null)
            {
                edit.HasQty = true;
                edit.Qty = MoCreateReq.Qty(MfgReq.Raw(row, "qty"));
            }
            edit.Start = MfgReq.Raw(row, "start_date") == null ? null : MoCreateReq.Date(row, "start_date");
            edit.Due = MfgReq.Raw(row, "due_date") == null ? null : MoCreateReq.Date(row, "due_date");
            edit.Remark = Text(row, "remark", 255);
            edit.MoType = Text(row, "mo_type", 20);
            edit.Dept = Text(row, "dept_code", 12);
            edit.Wh = Text(row, "wh_code", 10);
            if (MfgReq.Raw(row, "inv_code") != null)
            {
                edit.InvCode = MoCreateReq.Str(row, "inv_code", 60, true);
            }
            edit.Defines = MoCreateFields.Read(row, MoCreateFields.LineDefines, true).Texts();
        }

        // null 表示这次没给；空串表示清空。
        static string Text(Dictionary<string, object> row, string key, int max)
        {
            return MfgReq.Raw(row, key) == null ? null : MoCreateReq.Str(row, key, max, false);
        }

        // line_id 是严格整数 1 到 2147483647（Json 解析出的 int / long，不收布尔、字符串、浮点）。
        static int LineId(object value)
        {
            long n;
            if (value is int)
            {
                n = (int)value;
            }
            else if (value is long)
            {
                n = (long)value;
            }
            else
            {
                throw BridgeException.BadField("line_id", "line_id 无效");
            }
            if (n < 1 || n > int.MaxValue)
            {
                throw BridgeException.BadField("line_id", "line_id 无效");
            }
            return (int)n;
        }
    }

    internal sealed class MoUpdateAsk
    {
        // 表头 remark：null 表示没给。
        public string HeadRemark;
        // 表头给了的自定义项（字段名 → 文本，空串表示清空）。
        public Dictionary<string, string> HeadDefines = new Dictionary<string, string>(StringComparer.Ordinal);
        public List<MoEdit> Edits = new List<MoEdit>();
        // 新增的行（行号由 MoUpdateLines.Plan 排）。
        public List<MoLine> Adds = new List<MoLine>();

        public bool HasHead
        {
            get { return HeadRemark != null || HeadDefines.Count > 0; }
        }

        // 调用方给的替代料：快照子件的 AllocateId → 目标替代料（MoUpdateSubsReq.Resolve 登录后填）。
        public Dictionary<int, List<MoSubRow>> Subs = new Dictionary<int, List<MoSubRow>>();

        // 有行带了 components（子件增删改，走 MoComp）。
        public bool HasComps
        {
            get
            {
                for (int i = 0; i < Edits.Count; i++)
                {
                    if (Edits[i].Comps != null)
                    {
                        return true;
                    }
                }
                return false;
            }
        }

        // 有行带了 allocations（替代料）。
        public bool HasAllocs
        {
            get
            {
                for (int i = 0; i < Edits.Count; i++)
                {
                    if (Edits[i].Allocs != null)
                    {
                        return true;
                    }
                }
                return false;
            }
        }
    }

    internal sealed class MoEdit
    {
        public int LineId;
        public bool Deleted;
        public bool HasQty;
        public decimal Qty;
        // 下面几项 null 表示这次没给。
        public string Start;
        public string Due;
        public string Remark;
        public string MoType;
        public string Dept;
        public string Wh;
        public string InvCode;
        public Dictionary<string, string> Defines = new Dictionary<string, string>(StringComparer.Ordinal);
        // 子件的替代料；null 表示这次没给（全部子件保留现有替代料）。
        public List<MoAllocEdit> Allocs;
        // 子件增删改；null 表示这次没给（MoCompReq）。
        public List<MoCompEdit> Comps;
    }
}
