using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的复制凭证部分（GlCopy）：只测纯逻辑（请求校验、锁键、源分录闸门、草稿原样复制不取负、报文是总账来源、
    // 路由登记、写入分类 copy、权限规则），不连库、不建 COM。由 GlPostSelfTest 调用。
    internal static class GlCopySelfTest
    {
        public static void Run()
        {
            CheckParse();
            CheckKeys();
            CheckGate();
            CheckDraft();
            CheckXml();
            CheckPartial();
            CheckRegistered();
        }

        static Dictionary<string, object> Body()
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["period"] = 12;
            body["sign"] = "转";
            body["no"] = 9;
            return body;
        }

        static void CheckParse()
        {
            GlCopyAsk ask = GlCopyReq.Parse(Body(), 2026);
            Expect("parse", ask.Period == 12 && ask.Sign == "转" && ask.No == 9 && ask.Date == "" && ask.SignTo == ""
                && ask.Copies == 1 && ask.TargetSign() == "转" && ask.Source(2026).Year == 2026);
            Dictionary<string, object> body = Body();
            body["voucher_date"] = "2026-01-31";
            body["sign_to"] = "付";
            body["copies"] = 20;
            ask = GlCopyReq.Parse(body, 2026);
            Expect("parse full", ask.Date == "2026-01-31" && ask.TargetSign() == "付" && ask.Copies == 20);
            Expect("pre login", GlCopyReq.Parse(body, 0).Copies == 20);
            Dictionary<string, object> year = Body();
            year["voucher_date"] = "2025-12-31";
            Bad("date year", year, 2026, "voucher_date");
            year["voucher_date"] = "2026/01/31";
            Bad("date format", year, 0, "voucher_date");
            Dictionary<string, object> copies = Body();
            copies["copies"] = 0;
            Bad("copies low", copies, 0, "copies");
            copies["copies"] = 21;
            Bad("copies high", copies, 0, "copies");
            copies["copies"] = "2";
            Bad("copies text", copies, 0, "copies");
            Dictionary<string, object> sign = Body();
            sign["sign_to"] = "转账凭";
            Bad("sign_to long", sign, 0, "sign_to");
            Dictionary<string, object> no = Body();
            no.Remove("no");
            Bad("no missing", no, 0, "no");
        }

        static void CheckKeys()
        {
            string[] keys = GlCopyReq.LockKeys(Body(), "2026");
            Expect("keys", keys.Length == 2 && keys[0] == "gl:2026:12:转:9" && keys[1] == GlLocks.New);
            Dictionary<string, object> body = Body();
            body["sign_to"] = "付";
            Expect("keys target", GlCopyReq.LockKeys(body, "2026")[1] == GlLocks.New);
        }

        static List<Dictionary<string, object>> Source()
        {
            List<Dictionary<string, object>> rows = new List<Dictionary<string, object>>();
            rows.Add(GlReverseSelfTest.Row(1, "51019901", "1234.5000", "0.0000", "100.000000"));
            rows.Add(GlReverseSelfTest.Row(2, "22029902", "0.0000", "1234.5000", "0.000000"));
            // 来源与关联列不进草稿（Row 里没有这些列，这里补上证明不被读取）。
            rows[0]["outsys"] = "AR";
            rows[0]["outno"] = "GL0000000900001";
            rows[0]["bt"] = "XS";
            rows[0]["bid"] = "0000000001";
            return rows;
        }

        static void CheckGate()
        {
            GlCopySrc.Gate(Source());
            // 带自定义项、红字冲销关联的源凭证可以复制（这些不复制）。
            List<Dictionary<string, object>> extra = Source();
            extra[0]["defs"] = "1";
            extra[1]["blue"] = "GL0000000900001";
            GlCopySrc.Gate(extra);
            List<Dictionary<string, object>> side = Source();
            side[0]["nc"] = "3.000000";
            Refused("gate qty side", side);
            List<Dictionary<string, object>> fc = Source();
            fc[0]["exch"] = "美元";
            fc[0]["md_f"] = "100.0000";
            Refused("gate fc without rate", fc);
            fc[0]["rate"] = "7.1000000000";
            GlCopySrc.Gate(fc);
        }

        static void CheckDraft()
        {
            GlDraft draft = GlCopySrc.Draft("付", "2026-02-01", Source(), Cash());
            Expect("draft head", draft.Sign == "付" && draft.Date == "2026-02-01" && draft.Attachments == 0
                && draft.Lines.Count == 2);
            CheckDebitLine(draft.Lines[0]);
            CheckCreditLine(draft.Lines[1]);
            List<Dictionary<string, object>> fx = Source();
            fx[0]["exch"] = "美元";
            fx[0]["rate"] = "7.1000000000";
            fx[0]["md_f"] = "173.8700";
            GlDraft fxDraft = GlCopySrc.Draft("转", "2026-02-01", fx, Cash());
            GlLine foreign = fxDraft.Lines[0];
            Expect("draft fc", foreign.Currency == "美元" && foreign.Rate == 7.1m && foreign.Fc == 173.87m && foreign.HasFc && !fxDraft.Lines[1].HasFc);
            fx[0]["md_f"] = "0.0000";
            GlDraft zeroDraft = GlCopySrc.Draft("转", "2026-02-01", fx, Cash());
            Expect("draft zero fc", zeroDraft.Lines[0].HasFc && zeroDraft.Lines[0].Fc == 0m);
            Dictionary<string, object> dryZero = (Dictionary<string, object>)GlDryRun.Lines(zeroDraft)[0];
            Expect("dry zero fc", dryZero.ContainsKey("fc") && (decimal)dryZero["fc"] == 0m);
            string zeroJson = GlSaveDto.Json(GlSaveAsk.Of(new GlKey { Year = 2026, Period = 2, Sign = "转" }, 1, zeroDraft,
                new string[] { "2026-02-01", "op001" }, null));
            Expect("dto zero fc", zeroJson.Contains("\"md_f\":0"));
        }

        static List<Dictionary<string, object>> Cash()
        {
            List<Dictionary<string, object>> cash = new List<Dictionary<string, object>>();
            Dictionary<string, object> flow = new Dictionary<string, object>();
            flow["inid"] = "2";
            flow["item"] = "04";
            flow["md"] = "0.0000";
            flow["mc"] = "1234.5000";
            cash.Add(flow);
            return cash;
        }

        static void CheckDebitLine(GlLine one)
        {
            Expect("draft debit", one.Debit == 1234.50m && one.Credit == 0 && one.Qty == 100m && one.Flows.Count == 0);
            Expect("draft digest", one.Digest == "计提费用" && one.Account == "51019901");
        }

        static void CheckCreditLine(GlLine two)
        {
            Expect("draft credit", two.Credit == 1234.50m && two.Debit == 0 && two.Qty == 0 && two.Supplier == "S001");
            Expect("draft flow", two.Flows.Count == 1 && two.Flows[0].Item == "04" && two.Flows[0].Credit == 1234.50m);
        }

        // 新凭证报文是总账来源：不带外部系统、业务类型、单据号、业务员、备注。
        static void CheckXml()
        {
            GlKey key = new GlKey();
            key.Year = 2026;
            key.Period = 2;
            key.Sign = "转";
            GlDraft draft = GlCopySrc.Draft("转", "2026-02-01", Source(), new List<Dictionary<string, object>>());
            string json = GlSaveDto.Json(GlSaveAsk.Of(key, 1, draft, new string[] { "2026-02-01", "op001" }, null));
            Expect("json insert", json.Contains("\"_status\":\"Insert\"") && !json.Contains("\"ino_id\""));
            Expect("json no origin", !json.Contains("\"coutsysname\"") && !json.Contains("\"coutsign\"")
                && !json.Contains("\"ctext1\"") && !json.Contains("\"coutbillsign\"") && !json.Contains("\"coutid\""));
            Expect("json amount", json.Contains("\"md\":1234.5") && json.Contains("\"nd_s\":100"));
            Expect("json no origin ids", !json.Contains("GL0000000900001") && !json.Contains("0000000001"));
        }

        static GlKey Target()
        {
            GlKey target = new GlKey();
            target.Period = 2;
            target.Sign = "付";
            return target;
        }

        static List<int> Made()
        {
            List<int> made = new List<int>();
            made.Add(20);
            made.Add(21);
            return made;
        }

        // 第 2 份起失败：409 保留状态码并带 detail.created，504 保留原消息并列出已生成的凭证号，内部错误同样列出。
        static void CheckPartial()
        {
            BridgeException conflict = GlCopy.Partial(new BridgeException(409, "state_mismatch", "制单序时控制"), Made(), 3, Target());
            Expect("partial 409", conflict.Status == 409 && conflict.Code == "state_mismatch");
            Expect("partial 409 text", conflict.Message.StartsWith("第 3 份未生成（制单序时控制）", StringComparison.Ordinal)
                && conflict.Message.Contains("付 字 20、21 号"));
            Expect("partial detail head", conflict.Detail != null && conflict.Detail["period"].Equals(2)
                && conflict.Detail["sign"].Equals("付"));
            List<object> created = conflict.Detail["created"] as List<object>;
            Expect("partial created", created != null && created.Count == 2);
            Dictionary<string, object> first = created[0] as Dictionary<string, object>;
            Expect("partial created no", first != null && first["no"].Equals(20));
            CheckPartialOther();
        }

        static void CheckPartialOther()
        {
            BridgeException unknown = GlCopy.Partial(new BridgeException(504, "outcome_unknown", "凭证可能已保存"), Made(), 3, Target());
            Expect("partial 504", unknown.Status == 504 && unknown.Code == "outcome_unknown");
            Expect("partial 504 text", unknown.Message.StartsWith("凭证可能已保存；此前已生成", StringComparison.Ordinal)
                && unknown.Message.Contains("20、21"));
            BridgeException inner = GlCopy.Partial(new BridgeException(500, "internal", "第 3 份保存时出现内部错误，结果不明"),
                Made(), 3, Target());
            Expect("partial 500", inner.Status == 500 && inner.Message.Contains("20、21") && !inner.Message.Contains("未生成"));
            BridgeException closed = GlCopy.Partial(Reasons.State("该期间总账已结账", Reasons.PeriodClosed).WithHint("换期间"),
                Made(), 3, Target());
            Expect("partial keeps reason", closed.Status == 409 && closed.Hint == "换期间"
                && (string)closed.Detail["reason"] == Reasons.PeriodClosed
                && ((List<object>)closed.Detail["created"]).Count == 2);
        }

        static void CheckRegistered()
        {
            Expect("write gate", WriteGate.IsWrite(GlCopyReq.Path));
            Expect("write class", WriteClass.RuleOps(GlCopyReq.Path).Count == 1
                && WriteClass.RuleOps(GlCopyReq.Path)[0] == "copy" && WriteClass.IsOp("copy"));
            Expect("op names", Array.IndexOf(WritePolicySnapshot.OpNames, "copy") >= 0);
            PermRule rule = PermRegistry.ForKey(GlCopyReq.RuleKey);
            Expect("perm rule", rule != null && rule.Auths.Length == 1 && rule.Auths[0] == "GL0213");
        }

        static void Refused(string name, List<Dictionary<string, object>> rows)
        {
            try
            {
                GlCopySrc.Gate(rows);
            }
            catch (BridgeException ex)
            {
                Expect(name, ex.Status == 409 && ex.Code == "state_mismatch");
                return;
            }
            throw new InvalidOperationException("gl copy " + name + " 未拒绝");
        }

        static void Bad(string name, Dictionary<string, object> body, int year, string field)
        {
            try
            {
                GlCopyReq.Parse(body, year);
            }
            catch (BridgeException ex)
            {
                Expect(name, ex.Status == 400 && ex.Field == field);
                return;
            }
            throw new InvalidOperationException("gl copy " + name + " 未拒绝");
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("gl copy " + name);
            }
        }
    }
}
