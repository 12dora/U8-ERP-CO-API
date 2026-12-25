using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的生产订单替代料部分（MoSubs、MoUpdateSubs、SubstituteRows、字段权限的替代料别名）：SQL 形状、对外字段、
    // 写回的取舍与核对、遮蔽。只测纯逻辑，不连库。由 MoUpdateSelfTest.Run 调用。
    internal static class MoSubsSelfTest
    {
        public static void Run()
        {
            CheckReadSql();
            CheckValues();
            CheckOutput();
            CheckDates();
            CheckMask();
            MoSubsReplaceSelfTest.Run();
            Expect("mo sub refs", !MoUpdateRefs.Lists("mom_moallocatesub", "AllocateId"));
        }

        static void CheckReadSql()
        {
            string read = MoSubs.ReadSql(2);
            Expect("mo sub read from", read.Contains("from mom_moallocatesub s left join bas_part p"));
            Expect("mo sub read tail", read.EndsWith("where s.AllocateId in (?,?) order by s.AllocateId, s.[Sequence], s.PartId",
                StringComparison.Ordinal));
            Expect("mo sub read date", read.Contains("convert(varchar(23), s.EffBegDate, 121)"));
            Expect("mo sub read float exact", read.Contains("convert(varchar(30), s.Define26, 3)"));
            Expect("mo sub read float shown", read.Contains("convert(varchar(40), s.Define26, 2), '<null>') as Define26_t"));
        }

        static void CheckValues()
        {
            Expect("mo sub value null", MoSubs.ValueOf("Factor", MoUpdateCols.NullMark) == null);
            Expect("mo sub value factor", (decimal)MoSubs.ValueOf("Factor", "1.500000") == 1.5m);
            Expect("mo sub value date", (DateTime)MoSubs.ValueOf("EffBegDate", "2026-01-01 00:00:00.000") == new DateTime(2026, 1, 1));
            Expect("mo sub value flag", (bool)MoSubs.ValueOf("ReplaceFlag", "1") && !(bool)MoSubs.ValueOf("ReplaceFlag", "0"));
            Expect("mo sub value float", (double)MoSubs.ValueOf("Define26", "1.5000000000000000e+000") == 1.5);
            Expect("mo sub value text kept", (string)MoSubs.ValueOf("Define22", " 文本A ") == " 文本A ");
        }

        static void CheckOutput()
        {
            MoSubRow sub = Sub(7, 1, 501, "1.000000", "文本A");
            sub.Cells["Define26"] = "3FF8000000000000";
            sub.Cells["Define26" + MoSubs.ShownSuffix] = "1.500000000000000e+000";
            Dictionary<string, object> item = MoSubs.Output(sub);
            Dictionary<string, object> defines = item["defines"] as Dictionary<string, object>;
            Expect("mo sub out seq", (int)item["sequence"] == 1 && (string)item["inv_code"] == "DEMO-001");
            Expect("mo sub out factor", (decimal)item["factor"] == 1m && !(bool)item["replace_flag"]);
            Expect("mo sub out eff", (string)item["eff_begin"] == "2026-01-01" && item["eff_end"] == null);
            Expect("mo sub out defines", defines != null && defines.Count == 2);
            Expect("mo sub out define text", (string)defines["define22"] == "文本A");
            Expect("mo sub out define float", (double)defines["define26"] == 1.5);
            Expect("mo sub out no defines", !MoSubs.Output(Sub(7, 1, 501, "2", MoUpdateCols.NullMark)).ContainsKey("defines"));
        }

        // 同一套日期规则（物料清单替代料共用）：生效 / 失效日期只到日；日期型自定义项零点只到日，否则到秒。
        static void CheckDates()
        {
            Expect("sub date 121", SubstituteRows.Date("2026-01-01 08:30:00.000") == "2026-01-01");
            Expect("sub date 23", SubstituteRows.Date("2026-01-01") == "2026-01-01");
            Expect("sub date null", SubstituteRows.Date(SubstituteRows.NullMark) == null && SubstituteRows.Date("") == null);
            Expect("sub datetime time", SubstituteRows.DateTimeText("2026-01-01 08:30:00.000") == "2026-01-01 08:30:00");
            Expect("sub datetime 120", SubstituteRows.DateTimeText("2026-01-01 00:00:00") == "2026-01-01");
            Expect("sub define int", (int)SubstituteRows.DefineValue("5", "i") == 5);
        }

        // 拒绝子件的 InvCode、Define22：子件与替代料的对应键都置空，系数照给，masked_fields 列出两边的键。
        static void CheckMask()
        {
            PermContext p = new PermContext();
            p.Acc = "998";
            p.Operator = "op1";
            HashSet<string> denied = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            denied.Add("InvCode");
            denied.Add("Define22");
            p.Columns["MO"] = denied;
            Dictionary<string, object> body = MaskBody();
            WorkItem item = new WorkItem();
            item.Path = "/u8co/v1/vouchers/load";
            item.Type = Kinds.Find("production_order");
            item.Body = new Dictionary<string, object>();
            PermMask.Mask(p, item.Path, PermColumnMap.Plan(item), body);
            Dictionary<string, object> alloc = (Dictionary<string, object>)((List<object>)body["allocations"])[0];
            Dictionary<string, object> sub = (Dictionary<string, object>)((List<object>)alloc[MoSubs.Key])[0];
            Dictionary<string, object> defines = (Dictionary<string, object>)sub["defines"];
            Expect("mo sub mask alloc", alloc["InvCode"] == null);
            Expect("mo sub mask inv", sub["inv_code"] == null && defines["define22"] == null);
            Expect("mo sub mask kept", (decimal)sub["factor"] == 1m);
            List<string> masked = body[PermMask.Key] as List<string>;
            Expect("mo sub mask list", masked != null && masked.Contains("inv_code") && masked.Contains("define22"));
        }

        static Dictionary<string, object> MaskBody()
        {
            Dictionary<string, object> sub = MoSubs.Output(Sub(7, 1, 501, "1.000000", "文本A"));
            Dictionary<string, object> alloc = new Dictionary<string, object>();
            alloc["InvCode"] = "DEMO-001";
            alloc[MoSubs.Key] = new List<object> { sub };
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["ok"] = true;
            body["allocations"] = new List<object> { alloc };
            return body;
        }

        internal static MoSubRow Sub(int allocateId, int seq, int partId, string factor, string define22)
        {
            MoSubRow sub = new MoSubRow();
            sub.AllocateId = allocateId;
            sub.Sequence = seq;
            sub.PartId = partId;
            sub.InvCode = "DEMO-001";
            sub.Cells["Factor"] = factor;
            sub.Cells["ReplaceFlag"] = "0";
            sub.Cells["EffBegDate"] = "2026-01-01 00:00:00.000";
            sub.Cells["Define22"] = define22;
            return sub;
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException(name);
            }
        }
    }
}
