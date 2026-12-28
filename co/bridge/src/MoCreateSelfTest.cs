using System;
using System.Collections.Generic;
using System.Data;

namespace U8Co
{
    // --selftest 的生产订单部分：只测纯逻辑（U8 原文截堆栈、数量小数位、拿不到 MoId 时的严格比对），不连库、不建 COM。
    internal static class MoCreateSelfTest
    {
        public static void Run()
        {
            CheckCutStack();
            CheckQtyDigits();
            CheckStrict();
            CheckVerifyStatus();
            CheckStatusPlan();
            CheckStatusResult();
            CheckSfcRows();
        }

        static void CheckCutStack()
        {
            Expect("mo stack same line", "审核或关闭的生产订单不可删除!",
                MoApi.FirstLine("审核或关闭的生产订单不可删除!   在 UFSoft.U8.MO.BE.Order.Delete(String code)"));
            Expect("mo stack next line", "审核或关闭的生产订单不可删除!",
                MoApi.FirstLine("审核或关闭的生产订单不可删除!\r\n   在 UFSoft.U8.MO.BE.Order.Delete(String code)"));
            Expect("mo stack inner", "外层消息",
                MoApi.FirstLine("System.Exception: 外层消息 ---> 内层消息"));
            Expect("mo plain 在", "存货 A01 在 仓库 01 没有现存量",
                MoApi.FirstLine("存货 A01 在 仓库 01 没有现存量"));
            Expect("mo plain 在 ascii", "单据 在 U8 客户端已打开",
                MoApi.FirstLine("单据 在 U8 客户端已打开"));
            // U8 把原文连写两遍再接程序集名。
            Expect("mo doubled", "原因码 X 不存在", MoApi.FirstLine("原因码 X 不存在原因码 X 不存在UFSoft.U8.MO.BE"));
        }

        static void CheckQtyDigits()
        {
            MoLine line = Line(12.5m);
            MoCreateSql.CheckQty(line, 2);
            bool refused = false;
            try
            {
                MoCreateSql.CheckQty(Line(1.125m), 2);
            }
            catch (BridgeException ex)
            {
                refused = ex.Status == 400;
            }
            if (!refused)
            {
                throw new InvalidOperationException("mo qty digits");
            }
        }

        static void CheckStrict()
        {
            MoCreateAsk ask = new MoCreateAsk();
            ask.QtyDigits = 2;
            ask.Lines.Add(Line(12.5m));
            if (!MoCreateLost.Strict(Many(Row("1", "12.500000", "")), ask))
            {
                throw new InvalidOperationException("mo lost strict");
            }
            if (MoCreateLost.Strict(Many(Row("0", "12.500000", "")), ask))
            {
                throw new InvalidOperationException("mo lost stale");
            }
            if (MoCreateLost.Strict(Many(Row("1", "12.510000", "")), ask))
            {
                throw new InvalidOperationException("mo lost qty");
            }
            // 没送仓库时不比仓库（U8 可能按存货默认仓库补上）；送了就必须一致。
            if (!MoCreateLost.Strict(Many(Row("1", "12.500000", "13")), ask))
            {
                throw new InvalidOperationException("mo lost wh default");
            }
            MoCreateAsk withWh = new MoCreateAsk();
            withWh.QtyDigits = 2;
            MoLine wh = Line(12.5m);
            wh.Wh = "12";
            withWh.Lines.Add(wh);
            if (MoCreateLost.Strict(Many(Row("1", "12.500000", "13")), withWh))
            {
                throw new InvalidOperationException("mo lost wh");
            }
            if (MoCreateLost.Strict(Many(Row("1", "12.500000", ""), Row("1", "1", "")), ask))
            {
                throw new InvalidOperationException("mo lost count");
            }
        }

        // 审核、弃审后各行状态互换不算没变。
        static void CheckVerifyStatus()
        {
            List<Dictionary<string, object>> a = Many(Status("11", "3"), Status("12", "2"));
            if (!MoApi.SameStatus(a, Many(Status("11", "3"), Status("12", "2"))) || MoApi.SameStatus(a, Many(Status("11", "2"), Status("12", "3"))))
            {
                throw new InvalidOperationException("mo verify status");
            }
        }

        static void CheckStatusPlan()
        {
            DataSet ds = MockOrderDs();
            AddOrderLine(ds, 101, 1, 2, 1, "u1")["RoutingId"] = 10;
            AddOrderLine(ds, 102, 2, 4, 1, "u2");
            MoStatusPlan plan = MoStatusPlan.Build(ds, true);
            if (plan.MoId != 50 || plan.MoCode != "MO0050" || plan.TargetCount != 1
                || plan.AllMoDId.Count != 2 || !Equals(plan.AllMoDId[102], "u2"))
            {
                throw new InvalidOperationException("mo status plan verify");
            }
            DataSet unv = MockOrderDs();
            AddOrderLine(unv, 201, 1, 3, 1, "u3");
            AddOrderLine(unv, 202, 2, 2, 1, "u4");
            MoStatusPlan unplan = MoStatusPlan.Build(unv, false);
            if (unplan.TargetCount != 1 || Convert.ToInt32(unplan.Input.Tables[0].Rows[0]["MoDId"]) != 201)
            {
                throw new InvalidOperationException("mo status plan unverify");
            }
            CheckStatusPlanRejects();
        }

        static void CheckStatusPlanRejects()
        {
            DataSet rem = MockOrderDs();
            AddOrderLine(rem, 1, 1, 2, 3, "u");
            ExpectBridge("mo status rem", 409, "u8_rejected", delegate { MoStatusPlan.Build(rem, true); });
            DataSet wf = MockOrderDs();
            AddOrderLine(wf, 1, 1, 2, 1, "u")["IsWFControlled"] = (byte)1;
            ExpectBridge("mo status wf", 409, "workflow_enabled", delegate { MoStatusPlan.Build(wf, true); });
            DataSet fm = MockOrderDs();
            AddOrderLine(fm, 1, 1, 2, 1, "u")["FmFlag"] = true;
            ExpectBridge("mo status fm", 409, "u8_rejected", delegate { MoStatusPlan.Build(fm, true); });
            DataSet rf = MockOrderDs();
            AddOrderLine(rf, 1, 1, 3, 1, "u")["ReformFlag"] = true;
            ExpectBridge("mo status reform", 409, "u8_rejected", delegate { MoStatusPlan.Build(rf, false); });
        }

        static void CheckStatusResult()
        {
            DataSet ds = MockOrderDs();
            AddOrderLine(ds, 101, 1, 2, 1, "u1")["RoutingId"] = 10;
            DataRow r2 = AddOrderLine(ds, 102, 2, 2, 1, "u2");
            r2["CollectiveFlag"] = (byte)1;
            r2["RoutingId"] = 20;
            MoStatusPlan plan = MoStatusPlan.Build(ds, true);
            List<int> ok = MoStatusPlan.CheckResult(ResultDs(new object[][] { new object[] { 101, false, 0 }, new object[] { 102, false, 0 } }), plan, true, null);
            if (ok.Count != 2 || ok[0] != 101 || ok[1] != 102)
            {
                throw new InvalidOperationException("mo status result ok");
            }
            ExpectBridge("mo status result err", 409, "u8_rejected", delegate
            {
                MoStatusPlan.CheckResult(ResultDs(new object[][] { new object[] { 101, false, 0 }, new object[] { 102, true, 1 } }), plan, true, null);
            });
            ExpectBridge("mo status result cost", 409, "u8_rejected", delegate
            {
                MoStatusPlan.CheckResult(ResultDs(new object[][] { new object[] { 101, true, 101 } }), plan, false, null);
            });
            ExpectBridge("mo status result null", 409, "u8_rejected", delegate
            {
                MoStatusPlan.CheckResult(null, plan, true, null);
            });
            CheckStatusResultStrict(plan);
        }

        static void CheckStatusResultStrict(MoStatusPlan plan)
        {
            ExpectBridge("mo status result dup", 409, "u8_rejected", delegate
            {
                MoStatusPlan.CheckResult(ResultDs(new object[][] { new object[] { 101, false, 0 }, new object[] { 101, false, 0 } }), plan, true, null);
            });
            ExpectBridge("mo status result missing target", 409, "u8_rejected", delegate
            {
                MoStatusPlan.CheckResult(ResultDs(new object[][] { new object[] { 101, false, 0 } }), plan, true, null);
            });
            ExpectBridge("mo status result extra target", 409, "u8_rejected", delegate
            {
                MoStatusPlan.CheckResult(ResultDs(new object[][] { new object[] { 101, false, 0 }, new object[] { 102, false, 0 }, new object[] { 999, false, 0 } }), plan, true, null);
            });
            ExpectBridge("mo status result null flag", 409, "u8_rejected", delegate
            {
                MoStatusPlan.CheckResult(ResultDs(new object[][] { new object[] { 101, DBNull.Value, 0 }, new object[] { 102, false, 0 } }), plan, true, null);
            });
            DataSet noFlag = new DataSet();
            DataTable dt = noFlag.Tables.Add("t");
            dt.Columns.Add("MoDId", typeof(int));
            dt.Rows.Add(101);
            dt.Rows.Add(102);
            ExpectBridge("mo status result missing col", 409, "u8_rejected", delegate
            {
                MoStatusPlan.CheckResult(noFlag, plan, true, null);
            });
        }

        static void CheckSfcRows()
        {
            DataSet ds = MockOrderDs();
            AddOrderLine(ds, 101, 1, 2, 1, "u1");
            AddOrderLine(ds, 102, 2, 2, 1, "u2")["RoutingId"] = 15;
            DataRow r3 = AddOrderLine(ds, 103, 3, 2, 2, "u3");
            r3["CollectiveFlag"] = (byte)1;
            r3["RoutingId"] = 16;
            MoStatusPlan plan = MoStatusPlan.Build(ds, true);
            DataTable sfc = MoStatusPlan.BuildSfc(plan, new List<int>(new int[] { 101, 102, 103 }));
            if (sfc.Rows.Count != 2 || Convert.ToInt32(sfc.Rows[0]["MoDId"]) != 102 || (string)sfc.Rows[0]["DPFlag"] != ""
                || Convert.ToInt32(sfc.Rows[1]["MoDId"]) != 103 || (string)sfc.Rows[1]["DPFlag"] != "*")
            {
                throw new InvalidOperationException("mo status sfc");
            }
        }

        static DataSet MockOrderDs()
        {
            DataSet ds = new DataSet();
            DataTable head = ds.Tables.Add(MoCompDs.Order);
            head.Columns.Add("MoId", typeof(int));
            head.Columns.Add("MoCode", typeof(string));
            head.Rows.Add(50, "MO0050");
            DataTable lines = ds.Tables.Add(MoCompDs.Lines);
            lines.Columns.Add("MoDId", typeof(int));
            lines.Columns.Add("MoId", typeof(int));
            lines.Columns.Add("SortSeq", typeof(int));
            lines.Columns.Add("Status", typeof(byte));
            lines.Columns.Add("MoClass", typeof(byte));
            lines.Columns.Add("IsWFControlled", typeof(byte));
            lines.Columns.Add("CollectiveFlag", typeof(byte));
            lines.Columns.Add("FmFlag", typeof(bool));
            lines.Columns.Add("ReformFlag", typeof(bool));
            lines.Columns.Add("RoutingId", typeof(int));
            lines.Columns.Add("Ufts3", typeof(string));
            return ds;
        }

        static DataRow AddOrderLine(DataSet ds, int moDId, int seq, byte status, byte moClass, string ufts)
        {
            return ds.Tables[MoCompDs.Lines].Rows.Add(moDId, 50, seq, status, moClass, (byte)0, (byte)0, false, false, 0, ufts);
        }

        static DataSet ResultDs(object[][] rows)
        {
            DataSet ds = new DataSet();
            DataTable dt = ds.Tables.Add("t");
            dt.Columns.Add("MoDId", typeof(int));
            dt.Columns.Add("Errflag", typeof(bool));
            dt.Columns.Add("ErrNo", typeof(int));
            for (int i = 0; i < rows.Length; i++)
            {
                dt.Rows.Add(rows[i][0], rows[i][1], rows[i][2]);
            }
            return ds;
        }

        static void ExpectBridge(string name, int status, string code, Action act)
        {
            try
            {
                act();
            }
            catch (BridgeException ex)
            {
                if (ex.Status == status && ex.Code == code)
                {
                    return;
                }
                throw new InvalidOperationException(name + ": " + ex.Status + " " + ex.Code);
            }
            throw new InvalidOperationException(name + ": no exception");
        }

        static Dictionary<string, object> Status(string id, string status)
        {
            Dictionary<string, object> row = new Dictionary<string, object>();
            row["MoDId"] = id;
            row["Status"] = status;
            return row;
        }

        static MoLine Line(decimal qty)
        {
            MoLine line = new MoLine();
            line.Seq = 1;
            line.InvCode = "P001";
            line.Qty = qty;
            line.Start = "2026-09-28";
            line.Due = "2026-10-05";
            line.MoType = "1";
            line.Dept = "D01";
            line.Wh = "";
            line.Remark = "备注";
            return line;
        }

        static Dictionary<string, object> Row(string fresh, string qty, string wh)
        {
            Dictionary<string, object> row = new Dictionary<string, object>();
            row["MoId"] = "1000000031";
            row["MoCode"] = "MO0001";
            row["fresh"] = fresh;
            row["SortSeq"] = "1";
            row["InvCode"] = "p001";
            row["Qty"] = qty;
            row["MoClass"] = "1";
            row["MDeptCode"] = "D01";
            row["MotypeCode"] = "1";
            row["WhCode"] = wh;
            row["Remark"] = "备注";
            row["StartDate"] = "2026-09-28";
            row["DueDate"] = "2026-10-05";
            return row;
        }

        static List<Dictionary<string, object>> Many(params Dictionary<string, object>[] rows)
        {
            return new List<Dictionary<string, object>>(rows);
        }

        static void Expect(string name, string want, string got)
        {
            if (want != got)
            {
                throw new InvalidOperationException(name + ": " + got);
            }
        }
    }
}
