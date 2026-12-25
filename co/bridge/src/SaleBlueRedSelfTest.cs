using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的红冲蓝字销售发票部分（SaleGenBlueRed*）：来源登记与分派、发票类型对应 VT、剩余数量与行计划、
    // 保存后的红字行核对、SQL 占位符个数。不连库、不建 COM。
    internal static class SaleBlueRedSelfTest
    {
        public static void Run()
        {
            CheckWiring();
            CheckVt();
            CheckEditRoom();
            CheckRounding();
            CheckPlan();
            CheckRefusals();
            CheckMismatch();
            CheckShape();
            CheckSql();
        }

        // RedShape(n, r, blue, disp, back)：红字发票删除 / 复核的分类。
        static void CheckShape()
        {
            Expect("br shape blue", SaleGen.RedShape(2m, 0m, 2m, 0m, 0m) == SaleGen.RedFromBlue);
            Expect("br shape blue u8 return", SaleGen.RedShape(2m, 2m, 2m, 0m, 1m) == SaleGen.RedFromBlue);
            Expect("br shape blue disp1 back", SaleGen.RedShape(1m, 1m, 1m, 1m, 1m) == SaleGen.RedFromBlue);
            Expect("br shape blue disp0", SaleGen.RedShape(1m, 1m, 1m, 0m, 0m) == SaleGen.RedFromBlue);
            Expect("br shape return", SaleGen.RedShape(2m, 2m, 0m, 1m, 0m) == SaleGen.RedFromReturn);
            Expect("br shape return wins", SaleGen.RedShape(2m, 2m, 2m, 1m, 0m) == SaleGen.RedFromReturn);
            Expect("br shape first bill", SaleGen.RedShape(2m, 2m, 0m, 1m, 1m) < 0);
            Expect("br shape advance", SaleGen.RedShape(2m, 0m, 0m, 0m, 0m) == SaleGen.RedAdvance);
            Expect("br shape advance made", SaleGen.RedShape(2m, 2m, 0m, 0m, 1m) == SaleGen.RedAdvance);
            Expect("br shape advance foreign return", SaleGen.RedShape(2m, 2m, 0m, 0m, 0m) < 0);
            Expect("br shape no source", SaleGen.RedShape(2m, 0m, 0m, 1m, 0m) < 0);
            Expect("br shape partly linked", SaleGen.RedShape(2m, 0m, 1m, 0m, 0m) < 0);
            Expect("br shape partly linked made", SaleGen.RedShape(2m, 2m, 1m, 0m, 1m) < 0);
            Expect("br shape mixed", SaleGen.RedShape(2m, 1m, 1m, 1m, 0m) < 0);
            Expect("br shape partly linked return", SaleGen.RedShape(2m, 2m, 1m, 1m, 0m) < 0);
            Expect("br shape empty", SaleGen.RedShape(0m, 0m, 0m, 1m, 0m) < 0);
        }

        static void CheckWiring()
        {
            VoucherKind inv = Kinds.Find("sale_invoice");
            Expect("br source", inv != null && Array.IndexOf(inv.Sources, SaleGen.BlueSourceName) >= 0);
            Expect("br default source", inv.Sources[0] == "dispatch");
            WorkItem item = new WorkItem();
            item.Source = inv;
            Expect("br from blue", SaleGen.FromBlue(item) && !SaleGen.FromReturn(item));
            item.Source = Kinds.Find("dispatch");
            Expect("br not blue", !SaleGen.FromBlue(item) && !SaleGen.FromBlue(null));
            Expect("br meta", MetaGenerate.Of("sale_invoice", SaleGen.BlueSourceName) != null);
        }

        // 修改红冲发票：净增加按蓝字行合计，删行和减少不占剩余；剩余 11 为 3、12 为 0。
        static void CheckEditRoom()
        {
            List<SaleEditRow> rows = new List<SaleEditRow>();
            rows.Add(EditRow(11, -2m, -4m));
            rows.Add(EditRow(12, -3m, 0m));
            Dictionary<int, decimal> need = SaleEditMore.BlueDeltas(rows);
            Expect("br edit delta", need[11] == 2m && need[12] == -3m);
            Expect("br edit room", SaleGen.BlueOver(Rows3(), need).Length == 0);
            need[11] = 3.5m;
            Expect("br edit over", SaleGen.BlueOver(Rows3(), need).Length > 0);
            need[11] = 3.000001m;
            Expect("br edit over one step", SaleGen.BlueOver(Rows3(), need).Length > 0);
            need.Remove(11);
            need[12] = 0.000001m;
            Expect("br edit one step on full line", SaleGen.BlueOver(Rows3(), need).Length > 0);
            need.Clear();
            need[99] = 1m;
            Expect("br edit unknown line", SaleGen.BlueOver(Rows3(), need).Length > 0);
        }

        // 请求的数量先取 6 位小数再比较、累计：写进 DOM 的就是比较的数。
        static void CheckRounding()
        {
            SaleEditPlan plan = new SaleEditPlan();
            plan.Kind = Kinds.Find("sale_invoice");
            List<SaleEditRow> rows = new List<SaleEditRow>();
            rows.Add(EditRow(12, -0.5m, 0m));
            rows.Add(EditRow(12, -0.5m, 0m));
            rows[0].New = SaleEditMore.NewQty(plan, rows[0], 0.5000006m);
            rows[1].New = SaleEditMore.NewQty(plan, rows[1], "0.4999996");
            Expect("br round rows", rows[0].New == -0.500001m && rows[1].New == -0.5m);
            Dictionary<int, decimal> need = SaleEditMore.BlueDeltas(rows);
            Expect("br round delta", need[12] == 0.000001m && SaleGen.BlueOver(Rows3(), need).Length > 0);
            Expect("br round zero", Refused(delegate { SaleEditMore.NewQty(plan, rows[0], 0.0000004m); }, 400));
            Expect("br round plan", SaleGen.PlanBlueLines(Rows3(), new object[] { Line(11, 2.0000005m) })[0].Qty == 2.000001m
                && SaleGen.PlanBlueLines(Rows3(), new object[] { Line(11, "3.0000004") })[0].Qty == 3m);
            Expect("br round zero plan", Refused(delegate { SaleGen.PlanBlueLines(Rows3(), new object[] { Line(11, 0.0000004m) }); }, 400));
            CheckAddedMatch(plan);
        }

        // 新增行按来源行和数量认新行：0.1234565 存成 0.123457。
        static void CheckAddedMatch(SaleEditPlan plan)
        {
            SaleEditRow add = new SaleEditRow();
            add.Added = true;
            add.Src = 61;
            add.New = SaleEditMore.NewQty(plan, add, 0.1234565m);
            plan.Kind = Kinds.Find("dispatch");
            add.SoLine = 61;
            Dictionary<string, object> saved = new Dictionary<string, object>();
            saved["id"] = "9";
            saved["so"] = "61";
            saved["dl"] = "61";
            saved["orig"] = "61";
            saved["q"] = "0.123457";
            List<Dictionary<string, object>> now = new List<Dictionary<string, object>>();
            now.Add(saved);
            Expect("br round added", SaleEditMore.FindNewByPlan(plan, now, new HashSet<int>(), add) == 9);
        }

        static SaleEditRow EditRow(int blue, decimal old, decimal now)
        {
            SaleEditRow row = new SaleEditRow();
            row.BlueLine = blue;
            row.Old = old;
            row.New = now;
            return row;
        }

        static void CheckVt()
        {
            Expect("br vt 26", SaleGen.BlueVt("", "26") == 1 && SaleGen.BlueVt("26", "26") == 1);
            Expect("br vt 27", SaleGen.BlueVt("", "27") == 3 && SaleGen.BlueVt("27", " 27 ") == 3);
            Expect("br vt mismatch", Refused(delegate { SaleGen.BlueVt("27", "26"); }, 400));
            Expect("br vt other", Refused(delegate { SaleGen.BlueVt("", "28"); }, 400));
        }

        // 11：5 张已红冲 2；12：3 张已全部红冲；13：0 数量调价行。
        static List<Dictionary<string, object>> Rows3()
        {
            List<Dictionary<string, object>> rows = new List<Dictionary<string, object>>();
            rows.Add(Row("11", "5", "2"));
            rows.Add(Row("12", "3", "3"));
            rows.Add(Row("13", "0", "0"));
            return rows;
        }

        static void CheckPlan()
        {
            List<SaleGen.BlueLine> whole = SaleGen.PlanBlueLines(Rows3(), new object[0]);
            Expect("br whole", whole.Count == 1 && whole[0].LineId == 11 && whole[0].Qty == 3m && whole[0].SoLine == 71);
            Expect("br whole null", SaleGen.PlanBlueLines(Rows3(), null).Count == 1);
            List<SaleGen.BlueLine> part = SaleGen.PlanBlueLines(Rows3(), new object[] { Line(11, 2) });
            Expect("br part", part.Count == 1 && part[0].LineId == 11 && part[0].Qty == 2m && part[0].DlLine == 61);
            Expect("br left", SaleGen.BlueLeft(Row("1", "2", "5")) == 0m && SaleGen.BlueLeft(Row("1", "4", "1.5")) == 2.5m);
        }

        static void CheckRefusals()
        {
            Expect("br over", Refused(delegate { SaleGen.PlanBlueLines(Rows3(), new object[] { Line(11, 4) }); }, 409));
            Expect("br done line", Refused(delegate { SaleGen.PlanBlueLines(Rows3(), new object[] { Line(12, 1) }); }, 409));
            Expect("br zero line", Refused(delegate { SaleGen.PlanBlueLines(Rows3(), new object[] { Line(13, 1) }); }, 409));
            Expect("br unknown", Refused(delegate { SaleGen.PlanBlueLines(Rows3(), new object[] { Line(99, 1) }); }, 400));
            Expect("br dup", Refused(delegate { SaleGen.PlanBlueLines(Rows3(), new object[] { Line(11, 1), Line(11, 1) }); }, 400));
            Expect("br bad qty", Refused(delegate { SaleGen.PlanBlueLines(Rows3(), new object[] { Line(11, 0) }); }, 400));
            List<Dictionary<string, object>> spent = new List<Dictionary<string, object>>();
            spent.Add(Row("12", "3", "3"));
            Expect("br all done", Refused(delegate { SaleGen.PlanBlueLines(spent, new object[0]); }, 409));
        }

        static void CheckMismatch()
        {
            List<SaleGen.BlueLine> plan = SaleGen.PlanBlueLines(Rows3(), new object[] { Line(11, 2) });
            Dictionary<int, decimal> linked = new Dictionary<int, decimal>();
            linked[11] = 2m;
            Dictionary<int, decimal> lost = new Dictionary<int, decimal>();
            lost[0] = 2m;
            Expect("br saved ok", SaleGen.BlueMismatch(plan, 1, 0, 2m, linked, true).Length == 0);
            Expect("br saved count", SaleGen.BlueMismatch(plan, 2, 0, 2m, linked, true).Length > 0);
            Expect("br saved sign", SaleGen.BlueMismatch(plan, 1, 1, 2m, linked, true).Length > 0);
            Expect("br saved total", SaleGen.BlueMismatch(plan, 1, 0, 1m, linked, true).Length > 0);
            Expect("br saved link", SaleGen.BlueMismatch(plan, 1, 0, 2m, lost, true).Length > 0);
            Expect("br saved nolink", SaleGen.BlueMismatch(plan, 1, 0, 2m, lost, false).Length == 0);
        }

        static void CheckSql()
        {
            Expect("br line sql", Count(SaleGen.BlueLineSql) == 1 && Count(SaleGen.BlueLineLockSql) == 1);
            Expect("br lock sql", SaleGen.BlueLineLockSql.Contains("from SaleBillVouchs b with (updlock, holdlock) where b.SBVID=?"));
            Expect("br link sql", SaleGen.BlueLineSql.Contains("r.iSBVID=b.AutoID"));
            Expect("br saved type", SaleGen.BlueNewSql.Contains("h.SBVID=? and h.cVouchType=?")
                && SaleGen.RInvByIdSql.Contains("h.SBVID=? and h.cVouchType=?") && SaleGen.RInvByIdSql.Contains("h.bReturnFlag=1"));
            Expect("br snap sql", Count(SaleGen.BlueSnapSql) == 3 && Count(SaleGen.BlueNewHeadSql) == 1);
        }

        static Dictionary<string, object> Row(string id, string q, string back)
        {
            Dictionary<string, object> row = new Dictionary<string, object>();
            row["AutoID"] = id;
            row["iDLsID"] = "61";
            row["iSOsID"] = "71";
            row["q"] = q;
            row["back"] = back;
            return row;
        }

        static Dictionary<string, object> Line(int id, object qty)
        {
            Dictionary<string, object> line = new Dictionary<string, object>();
            line["source_line_id"] = id;
            line["quantity"] = qty;
            return line;
        }

        static bool Refused(Action act, int status)
        {
            try
            {
                act();
            }
            catch (BridgeException ex)
            {
                return ex.Status == status;
            }
            return false;
        }

        static int Count(string text)
        {
            int n = 0;
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] == '?')
                {
                    n++;
                }
            }
            return n;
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
