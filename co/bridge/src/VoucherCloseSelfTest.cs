using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的单据关闭 / 打开统一分派部分（VoucherClose / VoucherCloseSpec / VoucherCloseRun）：
    // 闸门、形态、审批流、提交前核对、响应体与行序、类型表 / 预演 / 组合 / 签名接线。只跑纯函数，不连库。
    internal static class VoucherCloseSelfTest
    {
        public static void Run()
        {
            CheckGateVerified();
            CheckGateWhole();
            CheckGateLines();
            CheckShape();
            CheckWorkflow();
            CheckVerifyClosers();
            CheckBody();
            CheckWiring();
        }

        static void CheckGateVerified()
        {
            // 未审核放行：销售订单、到货单、采购退货单、报价单、领料申请单、调拨申请单。
            VoucherClose.Gate(Spec("sale_order"), "close", Head("", "", ""), Lines(11, ""), null);
            VoucherClose.Gate(Spec("arrival"), "close", Head("", "", ""), Lines(31, ""), null);
            VoucherClose.Gate(Spec("purchase_return"), "close", Head("", "", ""), Lines(31, ""), null);
            VoucherClose.Gate(Spec("sale_quote"), "close", Head("", "", ""), new Dictionary<int, string>(), null);
            VoucherClose.Gate(Spec("material_app"), "close", Head("", "", ""), Lines(41, ""), null);
            VoucherClose.Gate(Spec("transfer_request"), "close", Head("", "", ""), Lines(51, ""), null);
            // 未审核拒绝：采购订单、请购单、发货单、退货单。
            Refused("po unverified", "409 单据未审核", delegate { VoucherClose.Gate(Spec("purchase_order"), "close", Head("", "", ""), Lines(21, ""), null); });
            Refused("req unverified", "409 单据未审核", delegate { VoucherClose.Gate(Spec("purchase_requisition"), "close", Head("", "", ""), Lines(21, ""), null); });
            Refused("dl unverified", "409 单据未审核", delegate { VoucherClose.Gate(Spec("dispatch"), "close", Head("", "", ""), Lines(21, ""), null); });
            Refused("dl no verify date", "409 单据未审核", delegate { VoucherClose.Gate(Spec("dispatch"), "close", Head("演示", "", ""), Lines(21, ""), null); });
            Refused("sr unverified", "409 单据未审核", delegate { VoucherClose.Gate(Spec("sale_return"), "close", Head("", "", ""), Lines(21, ""), null); });
            // 打开不要求已审核。
            VoucherClose.Gate(Spec("arrival"), "open", Head("", "", "演示"), Lines(31, "演示"), null);
            VoucherClose.Gate(Spec("purchase_order"), "open", Head("", "", "演示"), Lines(21, "演示"), null);
        }

        static void CheckGateWhole()
        {
            Dictionary<string, object> openHead = Head("演示", "2026-09-28", "");
            Dictionary<string, object> shutHead = Head("演示", "2026-09-28", "演示");
            Dictionary<int, string> partial = Lines(31, "演示", 32, "");
            VoucherClose.Gate(Spec("arrival"), "close", openHead, partial, null);
            Refused("arr closed again", "409 单据已关闭", delegate { VoucherClose.Gate(Spec("arrival"), "close", shutHead, Lines(31, "演示"), null); });
            Refused("arr open open", "409 单据未关闭", delegate { VoucherClose.Gate(Spec("arrival"), "open", openHead, Lines(31, "", 32, ""), null); });
            // 到货单 / 采购订单部分行关闭时允许整单打开；销售订单 / 发货单 / 请购单须表头已关闭（组件实测）。
            VoucherClose.Gate(Spec("arrival"), "open", openHead, partial, null);
            VoucherClose.Gate(Spec("purchase_order"), "open", openHead, partial, null);
            Refused("so partial open", "409 单据未关闭", delegate { VoucherClose.Gate(Spec("sale_order"), "open", openHead, partial, null); });
            Refused("dl partial open", "409 单据未关闭", delegate { VoucherClose.Gate(Spec("dispatch"), "open", openHead, partial, null); });
            Refused("req partial open", "409 单据未关闭", delegate { VoucherClose.Gate(Spec("purchase_requisition"), "open", openHead, partial, null); });
            VoucherClose.Gate(Spec("sale_order"), "open", shutHead, Lines(31, "演示", 32, "演示"), null);
            VoucherClose.Gate(Spec("purchase_requisition"), "open", shutHead, Lines(31, "", 32, ""), null);
        }

        static void CheckGateLines()
        {
            Dictionary<int, string> lines = Lines(31, "", 32, "演示");
            Dictionary<string, object> head = Head("演示", "2026-09-28", "");
            VoucherClose.Gate(Spec("arrival"), "close", head, lines, new int[] { 31 });
            VoucherClose.Gate(Spec("arrival"), "open", head, lines, new int[] { 32 });
            Refused("sq row", "400 该单据类型只支持整单关闭或打开", delegate { VoucherClose.Gate(Spec("sale_quote"), "close", head, new Dictionary<int, string>(), new int[] { 1 }); });
            Refused("tr row", "400 该单据类型只支持整单关闭或打开", delegate { VoucherClose.Gate(Spec("transfer_request"), "close", head, lines, new int[] { 31 }); });
            Refused("empty lines", "400 没有要处理的明细", delegate { VoucherClose.Gate(Spec("arrival"), "close", head, lines, new int[0]); });
            Refused("many lines", "400 没有要处理的明细", delegate { VoucherClose.Gate(Spec("arrival"), "close", head, lines, new int[VoucherClose.LinesMax + 1]); });
            Refused("foreign line", "400 明细行不存在", delegate { VoucherClose.Gate(Spec("arrival"), "close", head, lines, new int[] { 99 }); });
            Refused("zero line", "400 明细行不存在", delegate { VoucherClose.Gate(Spec("arrival"), "close", head, lines, new int[] { 0 }); });
            Refused("dup line", "400 明细行重复", delegate { VoucherClose.Gate(Spec("arrival"), "close", head, lines, new int[] { 31, 31 }); });
            Refused("line closed", "409 单据已关闭", delegate { VoucherClose.Gate(Spec("arrival"), "close", head, lines, new int[] { 32 }); });
            Refused("line open", "409 单据未关闭", delegate { VoucherClose.Gate(Spec("arrival"), "open", head, lines, new int[] { 31 }); });
        }

        static void CheckShape()
        {
            Refused("arr red", "400 仅支持蓝字到货单", delegate { VoucherClose.GateShape(Spec("arrival"), Map("bill_type", "1")); });
            Refused("arr blank", "400 仅支持蓝字到货单", delegate { VoucherClose.GateShape(Spec("arrival"), Map("bill_type", "")); });
            VoucherClose.GateShape(Spec("arrival"), Map("bill_type", "0"));
            Refused("pr blue", "400 仅支持采购退货单", delegate { VoucherClose.GateShape(Spec("purchase_return"), Map("bill_type", "0")); });
            VoucherClose.GateShape(Spec("purchase_return"), Map("bill_type", "1"));
            Refused("dl red", "400 仅支持蓝字发货单", delegate { VoucherClose.GateShape(Spec("dispatch"), Map("bReturnFlag", "1", "cVouchType", "05", "bFirst", "0")); });
            Refused("dl type", "400 仅支持发货单类型 05", delegate { VoucherClose.GateShape(Spec("dispatch"), Map("bReturnFlag", "0", "cVouchType", "06", "bFirst", "0")); });
            Refused("dl first", "400 不支持期初发货单", delegate { VoucherClose.GateShape(Spec("dispatch"), Map("bReturnFlag", "0", "cVouchType", "05", "bFirst", "1")); });
            VoucherClose.GateShape(Spec("dispatch"), Map("bReturnFlag", "0", "cVouchType", "05", "bFirst", "0"));
            Refused("sr blue", "400 仅支持退货单", delegate { VoucherClose.GateShape(Spec("sale_return"), Map("bReturnFlag", "0", "cVouchType", "05", "bFirst", "0")); });
            VoucherClose.GateShape(Spec("sale_return"), Map("bReturnFlag", "1", "cVouchType", "05", "bFirst", "0"));
            Refused("req bus", "409 只支持普通采购的请购单", delegate { VoucherClose.GateShape(Spec("purchase_requisition"), Map("bus_type", "委外加工")); });
            VoucherClose.GateShape(Spec("purchase_requisition"), Map("bus_type", PuAppFields.Bus));
        }

        static void CheckWorkflow()
        {
            // 非审批流放行；未审核单据在途 / 受审批流控制拒绝（409 workflow_enabled）；
            // 已审核单据关闭 / 打开不新增审批流闸门（请购单沿用主干，已审核仍检查审批流）。
            VoucherClose.GateWorkflow(null, Kinds.Find("sale_order"), Spec("sale_order"), 1, "close", Map("wf", "0", "vstate", "0"));
            VoucherClose.GateWorkflow(null, Kinds.Find("arrival"), Spec("arrival"), 1, "close", Map("wf", "0"));
            VoucherClose.GateWorkflow(null, Kinds.Find("material_app"), Spec("material_app"), 1, "close", Map("wf", "0"));
            // 已审核放行（含审批流终审 vstate=2、wf=1）。
            VoucherClose.GateWorkflow(null, Kinds.Find("sale_order"), Spec("sale_order"), 1, "open",
                Map("verifier", "演示", "verify_date", "2026-09-28", "wf", "1", "vstate", "2"));
            VoucherClose.GateWorkflow(null, Kinds.Find("purchase_order"), Spec("purchase_order"), 1, "close",
                Map("verifier", "演示", "wf", "1"));
            VoucherClose.GateWorkflow(null, Kinds.Find("arrival"), Spec("arrival"), 1, "close",
                Map("verifier", "演示", "wf", "1"));
            VoucherClose.GateWorkflow(null, Kinds.Find("dispatch"), Spec("dispatch"), 1, "close",
                Map("verifier", "演示", "verify_date", "2026-09-28", "wf", "1", "vstate", "2"));
            VoucherClose.GateWorkflow(null, Kinds.Find("material_app"), Spec("material_app"), 1, "close",
                Map("verifier", "演示", "wf", "1"));
            // 请购单沿用主干行为：已审核仍拒绝。
            RefusedWf("req verified wf close", "purchase_requisition", "close", Map("verifier", "演示", "wf", "1"));
            // 未审核受审批流控制拒绝。
            RefusedWf("so wf close", "sale_order", "close", Map("wf", "1", "vstate", "1"));
            RefusedWf("so wf open", "sale_order", "open", Map("wf", "1", "vstate", "1"));
            RefusedWf("sq wf close", "sale_quote", "close", Map("wf", "1", "vstate", "1"));
            RefusedWf("dl wf close", "dispatch", "close", Map("wf", "1", "vstate", "1"));
            RefusedWf("arr wf close", "arrival", "close", Map("wf", "1"));
            RefusedWf("pr wf open", "purchase_return", "open", Map("wf", "1"));
            RefusedWf("po wf close", "purchase_order", "close", Map("wf", "1"));
            RefusedWf("req wf close", "purchase_requisition", "close", Map("wf", "1"));
            RefusedWf("ma wf close", "material_app", "close", Map("wf", "1"));
            RefusedWf("tr wf open", "transfer_request", "open", Map("wf", "1"));
        }

        static void CheckVerifyClosers()
        {
            Dictionary<int, string> open2 = Lines(31, "", 32, "");
            Dictionary<int, string> shut2 = Lines(31, "演示", 32, "演示");
            Dictionary<int, string> empty = new Dictionary<int, string>();
            // 常规整单：核对表头 + 全部行。
            VoucherCloseRun.VerifyClosers(Spec("sale_order"), "close", null, "演示", open2, shut2);
            Refused("so whole head miss", "409 U8 返回成功但表头关闭状态不符", delegate { VoucherCloseRun.VerifyClosers(Spec("sale_order"), "close", null, "", open2, shut2); });
            Refused("so whole line miss", "409 U8 没有处理任何行", delegate { VoucherCloseRun.VerifyClosers(Spec("sale_order"), "close", null, "演示", open2, Lines(31, "演示", 32, "")); });
            // 无表体关闭列（sale_quote）：只核对表头关闭人。
            VoucherCloseRun.VerifyClosers(Spec("sale_quote"), "close", null, "演示", empty, null);
            VoucherCloseRun.VerifyClosers(Spec("sale_quote"), "open", null, "", empty, null);
            Refused("sq head miss", "409 U8 返回成功但表头关闭状态不符", delegate { VoucherCloseRun.VerifyClosers(Spec("sale_quote"), "close", null, "", empty, null); });
            Refused("sq open miss", "409 U8 返回成功但表头关闭状态不符", delegate { VoucherCloseRun.VerifyClosers(Spec("sale_quote"), "open", null, "演示", empty, null); });
            // 请购单整单（CloseApp 只写表头、不写表体 cbcloser）：表头达目标即通过，不要求表体非空。
            VoucherCloseRun.VerifyClosers(Spec("purchase_requisition"), "close", null, "演示", open2, open2);
            Refused("req head miss", "409 U8 返回成功但表头关闭状态不符", delegate { VoucherCloseRun.VerifyClosers(Spec("purchase_requisition"), "close", null, "", open2, open2); });
            // 按行：核对所选行达目标且未选行不变。
            CheckReachedAndUntouched();
            CheckReturnsApply();
        }

        // 退货申请单：按审核人判断已审核；按行操作后表头随行。
        static void CheckReturnsApply()
        {
            VoucherCloseSpec spec = Spec("sale_return_apply");
            Dictionary<int, string> open2 = Lines(31, "", 32, "");
            Dictionary<int, string> half = Lines(31, "", 32, "演示");
            Dictionary<int, string> first = Lines(31, "演示", 32, "");
            Dictionary<int, string> shut2 = Lines(31, "演示", 32, "演示");
            VoucherClose.Gate(spec, "close", Head("演示", "", ""), open2, null);
            Refused("ra unverified", "409 单据未审核", delegate { VoucherClose.Gate(spec, "close", Head("", "", ""), open2, null); });
            int[] one = new int[] { 31 };
            const string want = "409 U8 返回成功但表头关闭状态与各行不符";
            VoucherCloseRun.VerifyClosers(spec, "close", one, "", open2, first);
            VoucherCloseRun.VerifyClosers(spec, "close", one, "演示", half, shut2);
            Refused("ra last close", want, delegate { VoucherCloseRun.VerifyClosers(spec, "close", one, "", half, shut2); });
            VoucherCloseRun.VerifyClosers(spec, "open", one, "", shut2, half);
            Refused("ra reopen", want, delegate { VoucherCloseRun.VerifyClosers(spec, "open", one, "演示", shut2, half); });
            VoucherCloseRun.VerifyClosers(Spec("dispatch"), "close", one, "", half, shut2);
        }

        static void CheckReachedAndUntouched()
        {
            Expect("reached close", VoucherCloseRun.Reached("close", null, Lines(31, "演示", 32, "演示")));
            Expect("partial close", !VoucherCloseRun.Reached("close", null, Lines(31, "演示", 32, "")));
            Expect("reached open", VoucherCloseRun.Reached("open", null, Lines(31, "", 32, "")));
            Expect("left closed", !VoucherCloseRun.Reached("open", null, Lines(31, "", 32, "演示")));
            Expect("line reached", VoucherCloseRun.Reached("close", new int[] { 31 }, Lines(31, "演示", 32, "")));
            Expect("line missed", !VoucherCloseRun.Reached("close", new int[] { 32 }, Lines(31, "演示", 32, "")));
            Expect("no lines", !VoucherCloseRun.Reached("close", null, new Dictionary<int, string>()));
            int[] one = new int[] { 31 };
            Dictionary<int, string> before = Lines(31, "", 32, "", 33, "演示");
            Expect("kept", VoucherCloseRun.Untouched(one, before, Lines(31, "演示", 32, "", 33, "演示")));
            Expect("other closed", !VoucherCloseRun.Untouched(one, before, Lines(31, "演示", 32, "演示", 33, "演示")));
            Expect("other opened", !VoucherCloseRun.Untouched(one, before, Lines(31, "演示", 32, "", 33, "")));
            Expect("line gone", !VoucherCloseRun.Untouched(one, before, Lines(31, "演示", 32, "")));
            Expect("line swapped", !VoucherCloseRun.Untouched(one, before, Lines(31, "演示", 32, "", 34, "演示")));
            Expect("whole skips", VoucherCloseRun.Untouched(null, before, Lines(31, "演示", 32, "演示", 33, "演示")));
            Refused("row touched other", "409 U8 同时改动了未选的明细行，已撤销", delegate
            {
                VoucherCloseRun.VerifyClosers(Spec("dispatch"), "close", one, "", before, Lines(31, "演示", 32, "演示", 33, "演示"));
            });
        }

        static void CheckBody()
        {
            Dictionary<string, object> arrHead = new Dictionary<string, object>();
            arrHead["closer"] = "演示";
            arrHead["closed_date"] = new DateTime(2026, 9, 28);
            List<Dictionary<string, object>> lines = new List<Dictionary<string, object>>();
            lines.Add(Row(31, "演示"));
            lines.Add(Row(32, ""));
            Dictionary<string, object> body = VoucherClose.Body(Spec("arrival"), 9, "close", arrHead, lines, true);
            List<Dictionary<string, object>> list = (List<Dictionary<string, object>>)body["lines"];
            Expect("arr body", (bool)body["ok"] && (bool)body["closed"] && (string)body["closed_at"] == "2026-09-28"
                && list.Count == 2 && (bool)list[0]["closed"] && !(bool)list[1]["closed"]);
            arrHead["closer"] = "";
            Dictionary<string, object> openBody = VoucherClose.Body(Spec("arrival"), 9, "open", arrHead, lines, true);
            Expect("arr body open", !(bool)openBody["closed"] && (string)openBody["closed_at"] == "");
            // 采购订单 / 请购单优先取 dCloseTime（含时分秒）；销售订单行序按 iRowNo, iSOsID。
            Dictionary<string, object> poHead = new Dictionary<string, object>();
            poHead["closer"] = "演示";
            poHead["closed_date"] = "2026-09-28";
            poHead["closed_sys"] = "2026-09-28 14:30:05";
            Dictionary<string, object> poBody = VoucherClose.Body(Spec("purchase_order"), 5, "close", poHead, lines, true);
            Expect("po closed_at time", (string)poBody["closed_at"] == "2026-09-28 14:30:05");
            Expect("po sys col", Spec("purchase_order").HeadSysCol == "dCloseTime"
                && Spec("purchase_requisition").HeadSysCol == "dCloseTime");
            Expect("so line order", VoucherClose.LineOrderSql(Kinds.Find("sale_order"), Spec("sale_order")) == "iRowNo, iSOsID");
            // 报价单行无关闭列：随表头 closed 返回。
            Dictionary<string, object> sqBody = VoucherClose.Body(Spec("sale_quote"), 7, "close",
                Map("closer", "演示"), lines, true);
            List<Dictionary<string, object>> sqLines = (List<Dictionary<string, object>>)sqBody["lines"];
            Expect("sq lines follow head", sqLines.Count == 2 && (bool)sqLines[0]["closed"] && (bool)sqLines[1]["closed"]);
            // 请购单整单保持主干响应形态 lines: []；按行返回明细行。
            Dictionary<string, object> reqWhole = VoucherClose.Body(Spec("purchase_requisition"), 8, "close",
                poHead, lines, true);
            Expect("req whole empty lines", ((List<Dictionary<string, object>>)reqWhole["lines"]).Count == 0);
            Dictionary<string, object> reqRow = VoucherClose.Body(Spec("purchase_requisition"), 8, "close",
                poHead, lines, false);
            Expect("req row lines", ((List<Dictionary<string, object>>)reqRow["lines"]).Count == 2);
        }

        static void CheckWiring()
        {
            string[] all = VoucherCloseSpec.AllClosableTypes();
            Expect("closable count", all.Length == 13);
            foreach (VoucherKind k in Kinds.All())
            {
                bool want = VoucherCloseSpec.IsClosable(k.Name);
                Expect("kind closable " + k.Name, k.Closable == want);
                string dry = DryRunModes.Lookup("/u8co/v1/vouchers/close", k.Name, "close", "");
                Expect("dry close " + k.Name, want ? dry == DryRunModes.Rollback : dry == DryRunModes.Refuse);
            }
            string[] comp = VoucherCloseSpec.ComposableTypes();
            for (int i = 0; i < comp.Length; i++)
            {
                Expect("compose close " + comp[i], ComposeRegistry.Check("vouchers/close", comp[i], "close", null) == null);
            }
            CheckSigs();
        }

        static void CheckSigs()
        {
            int found = 0;
            foreach (SigNeed need in SigTable.Build())
            {
                if (need.ProgId == "VoucherCO_PU.clsVoucherCO_PU" && (need.Member == "CloseArrItems" || need.Member == "OpenArrItems"))
                {
                    Expect("arr sig " + need.Member, need.ArgCount == 4 && need.ByRef != null && need.ByRef.Length == 1
                        && need.ByRef[0] == 2);
                    found++;
                }
            }
            Expect("arr sig rows", found == 2);
        }

        static VoucherCloseSpec Spec(string type)
        {
            return VoucherCloseSpec.Find(type);
        }

        static Dictionary<string, object> Head(string verifier, string verifyDate, string closer)
        {
            Dictionary<string, object> row = new Dictionary<string, object>();
            row["verifier"] = verifier;
            row["verify_date"] = verifyDate;
            row["closer"] = closer;
            return row;
        }

        static Dictionary<string, object> Map(params string[] pairs)
        {
            Dictionary<string, object> row = new Dictionary<string, object>();
            for (int i = 0; i + 1 < pairs.Length; i += 2)
            {
                row[pairs[i]] = pairs[i + 1];
            }
            return row;
        }

        static Dictionary<int, string> Lines(params object[] pairs)
        {
            Dictionary<int, string> map = new Dictionary<int, string>();
            for (int i = 0; i + 1 < pairs.Length; i += 2)
            {
                map[(int)pairs[i]] = (string)pairs[i + 1];
            }
            return map;
        }

        static Dictionary<string, object> Row(int id, string closer)
        {
            Dictionary<string, object> row = new Dictionary<string, object>();
            row["line_id"] = id;
            row["closer"] = closer;
            return row;
        }

        static void Refused(string name, string want, Action act)
        {
            try
            {
                act();
            }
            catch (BridgeException ex)
            {
                Expect(name, ex.Status + " " + ex.Message == want);
                return;
            }
            throw new InvalidOperationException(name);
        }

        static void RefusedWf(string name, string type, string action, Dictionary<string, object> head)
        {
            try
            {
                VoucherClose.GateWorkflow(null, Kinds.Find(type), Spec(type), 1, action, head);
            }
            catch (BridgeException ex)
            {
                Expect(name, ex.Status == 409 && ex.Code == "workflow_enabled");
                return;
            }
            throw new InvalidOperationException(name);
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
