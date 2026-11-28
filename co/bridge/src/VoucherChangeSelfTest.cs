using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的已审核单据变更（vouchers/change）部分：类型闸门、reason、修改 / 变更的数量规则切换、已审核判断、
    // 被改 / 删的行、采购订单数量下限、路由登记（写入分类、写闸门、预演模式）。不连库、不建 COM。
    internal static class VoucherChangeSelfTest
    {
        public static void Run()
        {
            CheckKinds();
            CheckReason();
            CheckQtyMode();
            CheckVerified();
            CheckTouched();
            CheckFloors();
            CheckRoutes();
        }

        static void CheckKinds()
        {
            VoucherChange.GuardKind(Kinds.Find("dispatch"));
            VoucherChange.GuardKind(Kinds.Find("sale_order"));
            VoucherChange.GuardKind(Kinds.Find("purchase_order"));
            Code("kind invoice", 400, "bad_request", delegate { VoucherChange.GuardKind(Kinds.Find("sale_invoice")); });
            Code("kind null", 400, "bad_request", delegate { VoucherChange.GuardKind(null); });
            Expect("rule key", VoucherChange.RuleKey("dispatch") == "write:voucher:dispatch:change");
        }

        static void CheckReason()
        {
            VoucherKind dl = Kinds.Find("dispatch");
            Expect("reason none", VoucherChange.ReasonOf(Body(null), dl) == null);
            Expect("reason trim", VoucherChange.ReasonOf(Body("  客户追加  "), dl) == "客户追加");
            Code("reason so", 400, "bad_request", delegate { VoucherChange.ReasonOf(Body("x"), Kinds.Find("sale_order")); });
            Code("reason po", 400, "bad_request", delegate { VoucherChange.ReasonOf(Body("x"), Kinds.Find("purchase_order")); });
            Code("reason blank", 400, "bad_request", delegate { VoucherChange.ReasonOf(Body("   "), dl); });
            Code("reason long", 400, "bad_request", delegate { VoucherChange.ReasonOf(Body(new string('a', 121)), dl); });
            Expect("reason max", VoucherChange.ReasonOf(Body(new string('a', 120)), dl).Length == 120);
            Code("reason ctl", 400, "bad_request", delegate { VoucherChange.ReasonOf(Body("a\nb"), dl); });
            Dictionary<string, object> num = new Dictionary<string, object>();
            num["reason"] = 5;
            Code("reason number", 400, "bad_request", delegate { VoucherChange.ReasonOf(num, dl); });
        }

        // 修改（Change 为 null）只能减少数量；变更可以增加。两者都要大于 0。
        static void CheckQtyMode()
        {
            SaleEditPlan plan = new SaleEditPlan();
            plan.Kind = Kinds.Find("dispatch");
            SaleEditRow row = new SaleEditRow();
            row.Old = 100m;
            Code("update up", 400, "bad_request", delegate { SaleEditMore.NewQty(plan, row, 120m); });
            Expect("update down", SaleEditMore.NewQty(plan, row, 80m) == 80m);
            plan.Change = new ChangeAsk();
            Expect("change up", SaleEditMore.NewQty(plan, row, 120m) == 120m);
            Expect("change down", SaleEditMore.NewQty(plan, row, 80m) == 80m);
            Code("change zero", 400, "bad_request", delegate { SaleEditMore.NewQty(plan, row, 0m); });
        }

        static void CheckVerified()
        {
            VoucherChangeGate.RequireVerified(Snap("op001", "", ""), false);
            Code("sa date only", 409, "state_mismatch", delegate { VoucherChangeGate.RequireVerified(Snap("", "2026-10-05", ""), false); });
            VoucherChangeGate.RequireVerified(Snap("op001", "", "1"), true);
            Code("sa unverified", 409, "state_mismatch", delegate { VoucherChangeGate.RequireVerified(Snap("", "", ""), false); });
            Code("po state 0", 409, "state_mismatch", delegate { VoucherChangeGate.RequireVerified(Snap("op001", "", "0"), true); });
            Code("po no verifier", 409, "state_mismatch", delegate { VoucherChangeGate.RequireVerified(Snap("", "", "1"), true); });
            try
            {
                VoucherChangeGate.RequireVerified(Snap("", "", ""), false);
            }
            catch (BridgeException ex)
            {
                Expect("unverified text", ex.Message == VoucherChange.UnverifiedMsg);
            }
        }

        // 只取 op 不是 add 且带 line_id 的行。
        static void CheckTouched()
        {
            object[] lines = new object[] { Line("update", 11), Line("delete", 12), Line("add", 0), Line("UPDATE", 13), "x" };
            List<int> ids = VoucherChangeGate.Touched(lines);
            Expect("touched", ids.Count == 3 && ids.Contains(11) && ids.Contains(12) && ids.Contains(13));
            Expect("touched none", VoucherChangeGate.Touched(null).Count == 0);
        }

        // 下限 = max(已到货, 已入库, 已开票)；改了数量的行低于下限、删有累计的行 → 409；新增行、等于下限放行。
        static void CheckFloors()
        {
            Dictionary<int, PoFloor> floors = new Dictionary<int, PoFloor>();
            floors[7] = Floor(3, 200m, PoFloor.Max(150m, 150m, 120m, 90m));
            floors[8] = Floor(4, 50m, 0m);
            Expect("floor max", floors[7].Min == 150m && !floors[8].Below(1m) && floors[7].Below(149m) && !floors[7].Below(150m));
            PurchaseEdit.RefuseBelow(Ops(PoOp("update", 7, "150"), PoOp("delete", 8, null), PoOp("add", 0, "1")), floors);
            PurchaseEdit.RefuseBelow(Ops(PoOp("update", 7, null)), floors);
            Code("floor below", 409, "state_mismatch", delegate { PurchaseEdit.RefuseBelow(Ops(PoOp("update", 7, "149.5")), floors); });
            Code("floor delete", 409, "state_mismatch", delegate { PurchaseEdit.RefuseBelow(Ops(PoOp("delete", 7, null)), floors); });
            try
            {
                PurchaseEdit.RefuseBelow(Ops(PoOp("update", 7, "1")), floors);
            }
            catch (BridgeException ex)
            {
                Expect("floor text", ex.Message == "第 3 行数量不能小于已到货/已入库/已开票数量");
            }
        }

        // 写入分类单列 change（不是 update）；写闸门、幂等、预演（rollback，只认三种类型）。
        static void CheckRoutes()
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["type"] = "purchase_order";
            WriteRequestInfo info = WriteClass.Of(VoucherChange.Path, body);
            Expect("class", info != null && info.Type == "purchase_order" && info.Op == VoucherChange.Op);
            Expect("write gate", WriteGate.IsWrite(VoucherChange.Path) && IdemReq.Supports(VoucherChange.Path));
            Expect("dry dispatch", DryRunModes.Lookup("vouchers/change", "dispatch", "change", "") == DryRunModes.Rollback);
            Expect("dry so", DryRunModes.Lookup("vouchers/change", "sale_order", "change", "") == DryRunModes.Rollback);
            Expect("dry po", DryRunModes.Lookup("vouchers/change", "purchase_order", "change", "") == DryRunModes.Rollback);
            Expect("dry invoice", DryRunModes.Lookup("vouchers/change", "sale_invoice", "change", "") != DryRunModes.Rollback);
            Dictionary<string, object> meta = MetaDryRun.Routes()["vouchers/change"] as Dictionary<string, object>;
            Expect("meta change", meta != null && (string)meta["purchase_order"] == DryRunModes.Rollback && (string)meta["*"] == "refuse");
            Expect("op name",Array.IndexOf(WritePolicySnapshot.OpNames, VoucherChange.Op) >= 0);
            Expect("perm rules", PermRegistry.ForKey(VoucherChange.RuleKey("dispatch")) != null
                && PermRegistry.ForKey(VoucherChange.RuleKey("sale_order")) != null
                && PermRegistry.ForKey(VoucherChange.RuleKey("purchase_order")) != null
                && PermRegistry.ForKey(VoucherChange.RuleKey("sale_invoice")) == null);
        }

        static Dictionary<string, object> Body(string reason)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            if (reason != null)
            {
                body["reason"] = reason;
            }
            return body;
        }

        static Dictionary<string, object> Snap(string verifier, string date, string state)
        {
            Dictionary<string, object> snap = new Dictionary<string, object>();
            snap["verifier"] = verifier;
            snap["verify_date"] = date;
            snap["cstate"] = state;
            return snap;
        }

        static Dictionary<string, object> Line(string op, int id)
        {
            Dictionary<string, object> line = new Dictionary<string, object>();
            line["op"] = op;
            if (id > 0)
            {
                line["line_id"] = id;
            }
            return line;
        }

        static PoFloor Floor(int no, decimal qty, decimal min)
        {
            PoFloor f = new PoFloor();
            f.No = no;
            f.Qty = qty;
            f.Min = min;
            return f;
        }

        static PuOp PoOp(string op, int id, string qty)
        {
            PuOp o = new PuOp();
            o.Op = op;
            o.Id = id;
            o.Fields = new Dictionary<string, string>();
            if (qty != null)
            {
                o.Fields["iquantity"] = qty;
            }
            return o;
        }

        static List<PuOp> Ops(params PuOp[] ops)
        {
            return new List<PuOp>(ops);
        }

        delegate void Step();

        static void Code(string name, int status, string code, Step step)
        {
            try
            {
                step();
            }
            catch (BridgeException ex)
            {
                Expect(name + " (" + ex.Status + " " + ex.Code + ")", ex.Status == status && ex.Code == code);
                return;
            }
            throw new InvalidOperationException("change " + name + " 未报错");
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("change " + name);
            }
        }
    }
}
