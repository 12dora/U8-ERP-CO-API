using System;
using System.Collections.Generic;
using System.Text;

namespace U8Co
{
    // --selftest 的存货核算暂估成本录入部分（ia/estimate_cost）：请求校验、锁键、路由登记（写闸门、预演模式、权限、写入分类）、
    // 行闸门（已记账、已结算、不支持的单据）、目标单价和金额的取法、写后核对与「可恢复」的比较。不连库、不建 COM。
    internal static class IaEstimateSelfTest
    {
        public static void Run()
        {
            CheckParse();
            CheckBad();
            CheckRoutes();
            CheckGate();
            CheckTarget();
            CheckWrite();
        }

        static void CheckParse()
        {
            IaEstimateAsk ask = IaEstimateReq.Parse(Body("{\"lines\":[{\"inbound_line\":9,\"unit_cost\":\"7.89825\"},"
                + "{\"inbound_line\":3,\"unit_cost\":2,\"amount\":10.5}],\"expect\":[{\"inbound_line\":3,\"unit_cost\":null,\"amount\":null}]}"));
            Expect("ie lines", All(ask.Lines.Count == 2, ask.Lines[0].Line == 9, ask.Lines[0].Cost == 7.89825m, ask.Lines[0].Amount == null,
                ask.Lines[1].Amount == 10.5m));
            Expect("ie expect", All(ask.Expect.Count == 1, ask.Expect[0].Line == 3, !ask.Expect[0].HasCost, ask.Expect[0].Amount == null));
            IaEstimateAsk bare = IaEstimateReq.Parse(Body("{\"lines\":[{\"inbound_line\":3,\"unit_cost\":1}],\"expect\":[{\"inbound_line\":3}]}"));
            Expect("ie expect bare", All(bare.Expect.Count == 1, !bare.Expect[0].HasCost, bare.Expect[0].Amount == null));
            string keys = string.Join("|", IaEstimateReq.LockKeys(Body("{\"lines\":[{\"inbound_line\":9,\"unit_cost\":1},{\"inbound_line\":3,\"unit_cost\":0}]}")));
            Expect("ie keys", keys == "period:ia|ia:estimate:9|ia:estimate:3");
            Expect("ie bad keys", IaEstimateReq.LockKeys(Body("{\"lines\":[]}")).Length == 0);
            Expect("ie title", IaEstimateReq.Title(ask).IndexOf("2", StringComparison.Ordinal) > 0);
            Expect("ie plain", All(IaEstimateReq.Plain(7.8982500000m) == "7.89825", IaEstimateReq.Plain(100m) == "100", IaEstimateReq.Plain(0m) == "0"));
        }

        static void CheckBad()
        {
            Bad("ie none", "{}", "lines");
            Bad("ie empty", "{\"lines\":[]}", "lines");
            Bad("ie too many", "{\"lines\":[" + Lines(IaEstimateReq.LineMax + 1) + "]}", "lines");
            Bad("ie id", "{\"lines\":[{\"inbound_line\":0,\"unit_cost\":1}]}", "lines.0.inbound_line");
            Bad("ie id text", "{\"lines\":[{\"inbound_line\":\"5\",\"unit_cost\":1}]}", "lines.0.inbound_line");
            Bad("ie cost missing", "{\"lines\":[{\"inbound_line\":1}]}", "lines.0.unit_cost");
            Bad("ie cost negative", "{\"lines\":[{\"inbound_line\":1,\"unit_cost\":-1}]}", "lines.0.unit_cost");
            Bad("ie cost exp", "{\"lines\":[{\"inbound_line\":1,\"unit_cost\":\"1e3\"}]}", "lines.0.unit_cost");
            Bad("ie cost scale", "{\"lines\":[{\"inbound_line\":1,\"unit_cost\":\"1.12345678901\"}]}", "lines.0.unit_cost");
            Bad("ie amount scale", "{\"lines\":[{\"inbound_line\":1,\"unit_cost\":1,\"amount\":\"1.00001\"}]}", "lines.0.amount");
            Bad("ie extra", "{\"lines\":[{\"inbound_line\":1,\"unit_cost\":1,\"x\":1}]}", "lines.0.x");
            Bad("ie dup", "{\"lines\":[{\"inbound_line\":1,\"unit_cost\":1},{\"inbound_line\":1,\"unit_cost\":2}]}", "lines.1");
            Bad("ie expect shape", "{\"lines\":[{\"inbound_line\":1,\"unit_cost\":1}],\"expect\":{}}", "expect");
            Bad("ie expect unknown", "{\"lines\":[{\"inbound_line\":1,\"unit_cost\":1}],\"expect\":[{\"inbound_line\":2,\"unit_cost\":1,\"amount\":1}]}",
                "expect.0.inbound_line");
            Bad("ie expect cost", "{\"lines\":[{\"inbound_line\":1,\"unit_cost\":1}],\"expect\":[{\"inbound_line\":1,\"unit_cost\":-1}]}",
                "expect.0.unit_cost");
        }

        static void CheckRoutes()
        {
            string path = IaEstimateReq.Path;
            Expect("ie write", All(WriteGate.IsWrite(path), IdemReq.Supports(path), DryRunReq.Accepts(path)));
            Expect("ie dry mode", DryRunModes.Lookup(path, "", "", "") == DryRunModes.Rollback);
            Expect("ie meta dry", (string)MetaDryRun.Routes()["ia/estimate_cost"] == DryRunModes.Rollback);
            Expect("ie not read", !PermRegistry.IsRead(path));
            PermRule rule = PermRegistry.ForKey(IaEstimateReq.RuleKey);
            Expect("ie perm", All(rule != null, rule.Objs.Length == 2, rule.Objs[0].Obj == PermObj.Warehouse, rule.Objs[1].Obj == PermObj.Inventory));
            WriteRequestInfo info = WriteClass.Of(path, new Dictionary<string, object>());
            Expect("ie class", All(info != null, info.Type == "ia", info.Op == "estimate_cost"));
            Expect("ie action", IaEstimateReq.Action == "ia_estimate_cost");
        }

        static void CheckGate()
        {
            Gate("ie gate ok", Row("0", "普通采购", "0", "0", ""), 0);
            Gate("ie gate posted", Row("0", "普通采购", "0", "0", "张三"), 409);
            Gate("ie gate settled row", Row("1", "普通采购", "0", "0", ""), 409);
            Gate("ie gate settled qty", Row("0", "普通采购", "0", "5", ""), 409);
            Gate("ie gate bustype", Row("0", "委外加工", "0", "0", ""), 409);
            Gate("ie gate byproduct", Row("0", "普通采购", "1", "0", ""), 409);
            IaEstimateRow nocost = Row("0", "普通采购", "0", "0", "");
            nocost.Raw["wcost"] = "0";
            Gate("ie gate wh cost", nocost, 409);
            IaEstimateRow fc = Row("0", "普通采购", "0", "0", "");
            fc.Raw["fc"] = "0";
            Gate("ie gate currency", fc, 409);
            IaEstimateRow bak = Row("0", "普通采购", "0", "0", "");
            bak.Raw["bak"] = "1";
            Gate("ie gate bak", bak, 409);
            IaEstimateRow neg = Row("0", "普通采购", "0", "0", "");
            neg.Qty = -1m;
            Gate("ie gate qty", neg, 409);
            IaEstimateRow rate = Row("0", "普通采购", "0", "0", "");
            rate.Raw["rate"] = "0";
            Gate("ie gate rate", rate, 409);
            IaEstimateRow tax = Row("0", "普通采购", "0", "0", "");
            tax.Raw["dtt"] = "1";
            tax.Raw["taxr"] = "100";
            Gate("ie gate tax 100", tax, 409);
            IaEstimateRow tax100 = Row("0", "普通采购", "0", "0", "");
            tax100.Raw["taxr"] = "100";
            Gate("ie gate tax 100 plain", tax100, 0);
            IaEstimateRow vmi = Row("0", "普通采购", "0", "0", "");
            vmi.Raw["vt"] = "70";
            Gate("ie gate vouch type", vmi, 409);
        }

        static void CheckTarget()
        {
            IaEstimateRow row = Row("0", "普通采购", "0", "0", "");
            row.Qty = 80m;
            row.Ask = Ask(7.89825m, null);
            IaEstimateLoad.Target(row);
            Expect("ie target default", All(row.Cost == 7.89825m, row.Amount == 631.86m));
            row.Qty = 3m;
            row.Ask = Ask(0.835m, null);
            IaEstimateLoad.Target(row);
            Expect("ie target round up", row.Amount == 2.51m);
            row.Ask = Ask(0.835m, 2.5m);
            IaEstimateLoad.Target(row);
            Expect("ie target given", row.Amount == 2.5m);
            row.Ask = Ask(3.3333m, 10000m);
            row.Qty = 3000m;
            IaEstimateLoad.Target(row);
            Expect("ie target given as is", All(row.Cost == 3.3333m, row.Amount == 10000m));
            row.Ask = Ask(0m, null);
            IaEstimateLoad.Target(row);
            Expect("ie target zero", row.Amount == 0m);
            row.Ask = Ask(999999999999m, null);
            BadTarget("ie target money", row);
            row.Qty = 1000000000000000000000m;
            BadTarget("ie target overflow", row);
        }

        static void CheckWrite()
        {
            IaEstimateRow row = Row("0", "普通采购", "0", "0", "");
            row.Cost = 7.89825m;
            row.Amount = 631.86m;
            Dictionary<string, string> snap = Snap("7.8982500000", "631.8600", "82.1400", "714.0000");
            Expect("ie landed", IaEstimateWrite.Landed(snap, row));
            Dictionary<string, string> bad = Snap("7.8982500000", "631.8600", "82.1400", "714.0100");
            Expect("ie landed sum", !IaEstimateWrite.Landed(bad, row));
            Dictionary<string, string> cost = Snap("7.9000000000", "631.8600", "82.1400", "714.0000");
            Expect("ie landed cost", !IaEstimateWrite.Landed(cost, row));
            Expect("ie same all", All(IaEstimateWrite.SameAll(snap, Snap("7.89825", "631.86", "82.14", "714")),
                !IaEstimateWrite.SameAll(snap, bad)));
            Dictionary<string, string> empty = Snap("", "", "", "");
            Expect("ie num null", All(IaEstimateWrite.Num(empty, "uc") == null, IaEstimateWrite.Shown(null) == null,
                (decimal)IaEstimateWrite.Shown(7.50m) == 7.5m));
            Expect("ie not landed null", !IaEstimateWrite.Landed(empty, row));
        }

        // 一行写后快照：单价、金额、税额、价税合计（原币列与本币相同）。
        static Dictionary<string, string> Snap(string cost, string amount, string tax, string sum)
        {
            Dictionary<string, string> s = new Dictionary<string, string>();
            s["uc"] = cost;
            s["fa"] = cost;
            s["pr"] = amount;
            s["ap"] = amount;
            s["tax"] = tax;
            s["sm"] = sum;
            s["om"] = amount;
            s["os"] = sum;
            s["ot"] = tax;
            s["oc"] = cost;
            s["otc"] = "";
            s["mb"] = "";
            s["mn"] = "";
            return s;
        }

        static IaEstimateRow Row(string settled, string busType, string productType, string settledQty, string accounter)
        {
            IaEstimateRow row = new IaEstimateRow();
            row.Line = 5;
            row.Qty = 80m;
            Dictionary<string, object> r = new Dictionary<string, object>();
            r["vt"] = "01";
            r["bt"] = busType;
            r["gift"] = "0";
            r["pt"] = productType;
            r["costing"] = "1";
            r["wcost"] = "1";
            r["fc"] = "1";
            r["bak"] = "0";
            r["settled"] = settled;
            r["sqty"] = settledQty;
            r["acct"] = accounter;
            r["rate"] = "1";
            r["dtt"] = "0";
            r["taxr"] = "13";
            row.Raw = r;
            return row;
        }

        static IaEstimateLine Ask(decimal cost, decimal? amount)
        {
            IaEstimateLine line = new IaEstimateLine();
            line.Line = 5;
            line.Cost = cost;
            line.HasCost = true;
            line.Amount = amount;
            return line;
        }

        static void Gate(string name, IaEstimateRow row, int status)
        {
            try
            {
                IaEstimateLoad.Gate(row);
            }
            catch (BridgeException ex)
            {
                Expect(name, All(status == 409, ex.Status == 409, ex.Code == "state_mismatch"));
                return;
            }
            Expect(name, status == 0);
        }

        static void BadTarget(string name, IaEstimateRow row)
        {
            try
            {
                IaEstimateLoad.Target(row);
            }
            catch (BridgeException ex)
            {
                Expect(name, All(ex.Status == 400, ex.Code == "bad_request"));
                return;
            }
            throw new InvalidOperationException(name);
        }

        static string Lines(int count)
        {
            StringBuilder many = new StringBuilder();
            for (int i = 1; i <= count; i++)
            {
                many.Append(i == 1 ? "" : ",").Append("{\"inbound_line\":").Append(i).Append(",\"unit_cost\":1}");
            }
            return many.ToString();
        }

        static Dictionary<string, object> Body(string json)
        {
            return Json.Parse(Encoding.UTF8.GetBytes(json));
        }

        static void Bad(string name, string json, string field)
        {
            try
            {
                IaEstimateReq.Parse(Body(json));
            }
            catch (BridgeException ex)
            {
                Expect(name, All(ex.Status == 400, ex.Code == "bad_request", ex.Field == field));
                return;
            }
            throw new InvalidOperationException(name);
        }

        // 多个条件：逗号分开，不在调用处用 &&（圈复杂度）。
        static bool All(params bool[] checks)
        {
            return Array.IndexOf(checks, false) < 0;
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
