using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // vouchers/update type=sale_out 的两个可选键（StockEditSrcJoint）：
    //   dispatch：{ id, ddate?, lines?: [{ line_id, iquantity }], reason? }，同一事务里变更来源发货单（已审核，同 vouchers/change）的
    //   表头日期和行数量（ddate、lines 至少给一个）；
    //   reverify：true 时已审核的出库单在同一事务里先弃审、改完再审核（未审核的出库单照常修改，不审核）；
    //   unverify：true 时已审核的出库单在同一事务里先弃审、改完不再审核，留给仓库重新审核（与 reverify 互斥）。
    // 登录前（Requests.FillUpdate）和运行时各解析一次；别的类型带这两个键 400。
    internal static class SaleOutJointReq
    {
        internal const string DispatchKey = "dispatch";
        internal const string ReverifyKey = "reverify";
        internal const string UnverifyKey = "unverify";
        internal const string DateKey = "ddate";
        const string Prefix = DispatchKey + ".";
        static readonly string[] DispatchKeys = new string[] { "id", "lines", DateKey, VoucherChange.ReasonKey };

        internal static SaleOutJoint Parse(Dictionary<string, object> body, VoucherKind kind)
        {
            object rawDisp = Requests.Field(body, DispatchKey);
            object rawFlag = Requests.Field(body, ReverifyKey);
            object rawOff = Requests.Field(body, UnverifyKey);
            SaleOutJoint joint = new SaleOutJoint();
            if (rawDisp == null && rawFlag == null && rawOff == null)
            {
                return joint;
            }
            RequireSaleOut(kind, rawDisp != null ? DispatchKey : (rawFlag != null ? ReverifyKey : UnverifyKey));
            joint.Reverify = Flag(rawFlag, ReverifyKey);
            joint.Unverify = Flag(rawOff, UnverifyKey);
            if (joint.Reverify && joint.Unverify)
            {
                throw ArcReq.Bad("reverify 与 unverify 不能同时为 true", UnverifyKey);
            }
            if (rawDisp != null)
            {
                ReadDispatch(rawDisp, joint);
            }
            return joint;
        }

        static void RequireSaleOut(VoucherKind kind, string key)
        {
            if (kind == null || kind.Name != "sale_out")
            {
                throw ArcReq.Bad("只有销售出库单的修改收 " + key, key);
            }
        }

        // 省略或 null 为 false；别的类型 400。
        static bool Flag(object raw, string key)
        {
            if (raw != null && !(raw is bool))
            {
                throw ArcReq.Bad(key + " 必须是布尔", key);
            }
            return raw != null && (bool)raw;
        }

        static void ReadDispatch(object raw, SaleOutJoint joint)
        {
            Dictionary<string, object> map = raw as Dictionary<string, object>;
            if (map == null)
            {
                throw ArcReq.Bad("dispatch 必须是 JSON 对象", DispatchKey);
            }
            foreach (string key in map.Keys)
            {
                if (Array.IndexOf(DispatchKeys, key) < 0)
                {
                    throw ArcReq.Bad("dispatch 不收字段 " + key, Prefix + key);
                }
            }
            joint.DispatchId = IdOf(Requests.Field(map, "id"));
            if (joint.DispatchId <= 0)
            {
                throw ArcReq.Bad("dispatch.id 必须是正整数", Prefix + "id");
            }
            object rawLines = Requests.Field(map, "lines");
            joint.DispatchDate = DateOf(Requests.Field(map, DateKey));
            if (rawLines == null && joint.DispatchDate == null)
            {
                throw ArcReq.Bad("dispatch 至少要给 ddate 或 lines", Prefix + "lines");
            }
            joint.DispatchLines = rawLines == null ? new object[0] : LinesOf(rawLines);
            object reason = Requests.Field(map, VoucherChange.ReasonKey);
            if (reason != null)
            {
                Dictionary<string, object> wrap = new Dictionary<string, object>();
                wrap[VoucherChange.ReasonKey] = reason;
                joint.Reason = VoucherChange.ReasonOf(wrap, Kinds.Find("dispatch"));
            }
        }

        // dispatch.ddate：yyyy-MM-dd 文本；省略或 null 不改日期，别的写法 400。
        static string DateOf(object raw)
        {
            if (raw == null)
            {
                return null;
            }
            string text = raw as string;
            DateTime day;
            if (text == null || !DateTime.TryParseExact(text.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day))
            {
                throw ArcReq.Bad("dispatch.ddate 必须是 yyyy-MM-dd", Prefix + DateKey);
            }
            return day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        // 1–LineCap.MaxLines 行，每行只收 line_id（正整数、不重复）和 iquantity（大于 0 的数）。
        static object[] LinesOf(object raw)
        {
            IList list = raw as IList;
            if (list == null || list.Count < 1 || list.Count > LineCap.MaxLines)
            {
                throw ArcReq.Bad("dispatch.lines 必须是 1 到 " + LineCap.Num() + " 行", Prefix + "lines");
            }
            object[] lines = new object[list.Count];
            HashSet<int> seen = new HashSet<int>();
            for (int i = 0; i < list.Count; i++)
            {
                string at = Prefix + FieldPath.Item("lines", i);
                Dictionary<string, object> row = list[i] as Dictionary<string, object>;
                if (row == null)
                {
                    throw ArcReq.Bad("dispatch.lines 的每一行必须是对象", at);
                }
                lines[i] = LineOf(row, at, seen);
            }
            return lines;
        }

        static Dictionary<string, object> LineOf(Dictionary<string, object> row, string at, HashSet<int> seen)
        {
            foreach (string key in row.Keys)
            {
                if (key != "line_id" && key != "iquantity")
                {
                    throw ArcReq.Bad("dispatch.lines 只收 line_id 和 iquantity", at + "." + key);
                }
            }
            int line = IdOf(Requests.Field(row, "line_id"));
            if (line <= 0 || !seen.Add(line))
            {
                throw ArcReq.Bad(line <= 0 ? "line_id 必须是正整数" : "明细行重复", at + ".line_id");
            }
            decimal qty;
            object rawQty = Requests.Field(row, "iquantity");
            if (rawQty is bool || !StockUnits.Dec(Convert.ToString(rawQty, CultureInfo.InvariantCulture), out qty) || qty <= 0m)
            {
                throw ArcReq.Bad("iquantity 必须是大于 0 的数", at + ".iquantity");
            }
            Dictionary<string, object> line2 = new Dictionary<string, object>();
            line2["line_id"] = line;
            line2["iquantity"] = qty;
            return line2;
        }

        static int IdOf(object raw)
        {
            if (raw is bool || raw is string)
            {
                return 0;
            }
            return CoRows.AsId(raw);
        }

        // 请求体 dispatch.lines 的行数（写入策略行数上限，WriteClass.LinesOf）；没有为 0。
        internal static int LineCount(Dictionary<string, object> body)
        {
            Dictionary<string, object> disp = Requests.Field(body, DispatchKey) as Dictionary<string, object>;
            ICollection lines = disp == null ? null : Requests.Field(disp, "lines") as ICollection;
            return lines == null ? 0 : lines.Count;
        }

        // 销售出库单修改一律锁出库单和 "new:sale_out"（改数量回写发货行累计出库，与参照发货单生成销售出库串行，同删除）；
        // 带 dispatch 时另锁发货单。别的类型返回 null，走通用的 "<kind>:<id>"。
        internal static string[] LockKeys(WorkItem item)
        {
            if (item == null || item.Type == null || item.Type.Name != "sale_out")
            {
                return null;
            }
            string own = "sale_out:" + item.Id.ToString(CultureInfo.InvariantCulture);
            Dictionary<string, object> disp = item.Body == null ? null : Requests.Field(item.Body, DispatchKey) as Dictionary<string, object>;
            int dlid = disp == null ? 0 : IdOf(Requests.Field(disp, "id"));
            if (dlid <= 0)
            {
                return new string[] { own, "new:sale_out" };
            }
            return new string[] { own, "dispatch:" + dlid.ToString(CultureInfo.InvariantCulture), "new:sale_out" };
        }
    }

    // 复合修改连带的写入（写入策略、只读例外、跨月检查都按「单独发这几条请求」判定，主请求和连带的每一条都要放行）。
    // 一张表：触发键、连带的单据类型、写入分类 op、路径、请求体 action（null 不带）。与 API write_implied.IMPLIED 同一份内容。
    // 带 dispatch：发货单变更（vouchers/change，type=dispatch，id=dispatch.id，带 dispatch.ddate 时另有 head {ddate}，跨月检查看新日期）；
    // reverify: true：出库单弃审与审核（vouchers/verify）。
    internal static class SaleOutJointImplied
    {
        internal const string Update = "/u8co/v1/vouchers/update";
        internal const string Verify = "/u8co/v1/vouchers/verify";

        internal static readonly string[][] Table = new string[][]
        {
            new string[] { SaleOutJointReq.DispatchKey, "dispatch", VoucherChange.Op, VoucherChange.Path, null },
            new string[] { SaleOutJointReq.ReverifyKey, "sale_out", "unverify", Verify, "unverify" },
            new string[] { SaleOutJointReq.ReverifyKey, "sale_out", "verify", Verify, "verify" },
            new string[] { SaleOutJointReq.UnverifyKey, "sale_out", "unverify", Verify, "unverify" },
        };

        // 主请求（vouchers/update type=sale_out）带了触发键时连带的写入；每项是分类结果和它单独发时的请求体
        // （acc、operator、type、id；带 action 的另有 action；出库单审核另带主请求的 head，跨月检查看新日期）。别的请求为空表。
        internal static List<KeyValuePair<WriteRequestInfo, Dictionary<string, object>>> Of(
            WriteRequestInfo info, Dictionary<string, object> body)
        {
            List<KeyValuePair<WriteRequestInfo, Dictionary<string, object>>> list =
                new List<KeyValuePair<WriteRequestInfo, Dictionary<string, object>>>();
            if (info == null || body == null || info.Path != Update || info.Type != "sale_out")
            {
                return list;
            }
            for (int i = 0; i < Table.Length; i++)
            {
                Dictionary<string, object> one = Implied(Table[i], body);
                if (one == null)
                {
                    continue;
                }
                WriteRequestInfo dup = new WriteRequestInfo();
                dup.Acc = info.Acc;
                dup.Operator = info.Operator;
                dup.DryRun = info.DryRun;
                dup.Type = Table[i][1];
                dup.Op = Table[i][2];
                dup.Path = Table[i][3];
                list.Add(new KeyValuePair<WriteRequestInfo, Dictionary<string, object>>(dup, one));
            }
            return list;
        }

        // 连带的发货单变更：dispatch.ddate 放进请求体 head（跨月检查看发货单新日期）。
        static void PutDate(Dictionary<string, object> one, Dictionary<string, object> disp)
        {
            object day = disp != null ? Requests.Field(disp, SaleOutJointReq.DateKey) : null;
            if (day != null)
            {
                Dictionary<string, object> head = new Dictionary<string, object>();
                head[SaleOutJointReq.DateKey] = day;
                one["head"] = head;
            }
        }

        static Dictionary<string, object> Implied(string[] row, Dictionary<string, object> body)
        {
            object raw = Requests.Field(body, row[0]);
            Dictionary<string, object> disp = raw as Dictionary<string, object>;
            bool on = row[0] == SaleOutJointReq.DispatchKey ? disp != null : (raw is bool && (bool)raw);
            if (!on)
            {
                return null;
            }
            Dictionary<string, object> one = new Dictionary<string, object>();
            string[] keep = new string[] { "acc", "operator", "user", "date", "year" };
            for (int i = 0; i < keep.Length; i++)
            {
                if (body.ContainsKey(keep[i]))
                {
                    one[keep[i]] = body[keep[i]];
                }
            }
            one["type"] = row[1];
            one["id"] = disp != null ? Requests.Field(disp, "id") : Requests.Field(body, "id");
            PutDate(one, disp);
            if (row[4] != null)
            {
                one["action"] = row[4];
                if (body.ContainsKey("head"))
                {
                    one["head"] = body["head"];
                }
            }
            return one;
        }
    }

    // 复合修改的参数。DispatchId 为 0：不改发货单。DispatchDate 为 null：不改发货单日期；DispatchLines 可为空表（只改日期）。
    internal sealed class SaleOutJoint
    {
        internal int DispatchId;
        internal string DispatchDate;
        internal object[] DispatchLines;
        internal string Reason;
        internal bool Reverify;
        // 已审核的出库单弃审后不再审核（与 Reverify 互斥）。
        internal bool Unverify;

        internal bool Active
        {
            get { return DispatchId > 0 || Reverify || Unverify; }
        }
    }
}
