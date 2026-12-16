using System;
using System.Collections.Generic;
using System.Web.Script.Serialization;

namespace U8Co
{
    // --selftest 的总账凭证新增、修改经 U8 应用服务保存（GlSaveSvc / GlSaveDto）部分：只测纯逻辑（VoucherDto JSON 的形状、
    // 回应 id 的解析、未保存的定性、配置开关、预演停止点、签名表的路由），不连库、不发 HTTP。由 GlPostSelfTest 调用。
    internal static class GlSaveSvcSelfTest
    {
        public static void Run()
        {
            CheckCreate();
            CheckAuto();
            CheckUpdate();
            CheckUpdateArap();
            CheckForeign();
            CheckRed();
            CheckRedForeign();
            CheckAux();
            CheckNo();
            CheckSwitch();
            // 回读核对与结果定性（GlSaveCheckSelfTest）。
            GlSaveCheckSelfTest.Run();
        }

        static GlKey Key(int no)
        {
            GlKey key = new GlKey();
            key.Year = 2026;
            key.Period = 11;
            key.Sign = "转";
            key.No = no;
            return key;
        }

        static GlLine Line(string account, decimal debit, decimal credit)
        {
            GlLine line = new GlLine();
            line.Account = account;
            line.Digest = "测试";
            line.Debit = debit;
            line.Credit = credit;
            return line;
        }

        static GlDraft Draft()
        {
            GlDraft draft = new GlDraft();
            draft.Sign = "转";
            GlLine one = Line("6602", 1m, 0m);
            one.Dept = "D01";
            GlFlow flow = new GlFlow();
            flow.Item = "07";
            flow.Debit = 1m;
            one.Flows.Add(flow);
            draft.Lines.Add(one);
            draft.Lines.Add(Line("2241", 0m, 1m));
            return draft;
        }

        static Dictionary<string, object> Parse(GlSaveAsk ask)
        {
            return (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(GlSaveDto.Json(ask));
        }

        static GlSaveAsk Ask(int no, GlDraft draft, GlCarry carry)
        {
            return GlSaveAsk.Of(Key(no), 3, draft, new string[] { "2026-11-29", "张三" }, carry);
        }

        static Dictionary<string, object> At(Dictionary<string, object> map, string list, int i)
        {
            return (Dictionary<string, object>)((object[])map[list])[i];
        }

        static void CheckCreate()
        {
            Dictionary<string, object> h = Parse(Ask(5, Draft(), null));
            Is("create", h, new object[] { "_status", "Insert", "iyear", 2026, "iperiod", 11, "iYPeriod", 202611, "csign", "转",
                "isignseq", 3, "ino_id", 5, "cbill", "张三", "dbill_date", "2026-11-29T00:00:00", "idoc", 0,
                "ioutperiod", 11, "bvouchAddordele", true, "bvouchmoneyhold", true });
            // 空备注不送（U8 存 NULL，同 U8 客户端）。
            Lacks("create", h, "id", "coutno_id", "coutsign", "coutsysname", "ctext1", "ctext2");
            Is("create line 1", At(h, "details", 0), new object[] { "_status", "Insert", "inid", 1, "ccode", "6602", "cdigest", "测试",
                "md", 1, "mc", 0, "cdept_id", "D01" });
            Dictionary<string, object> d2 = At(h, "details", 1);
            Is("create line 2", d2, new object[] { "_status", "Insert", "inid", 2, "md", 0, "mc", 1 });
            Lacks("create line 2", d2, "cdept_id", "cname", "coutid", "coutbillsign", "md_f", "mc_f", "nd_s", "nc_s", "iprice", "dt_date");
            Expect("create flows", ((object[])h["cashflows"]).Length == 1);
            Is("create flow", At(h, "cashflows", 0), new object[] { "inid", 1, "ccashitem", "07", "md", 1, "mc", 0, "ccode", "6602" });
        }

        static void CheckAuto()
        {
            GlDraft draft = Draft();
            draft.Lines[0].Flows.Clear();
            draft.Attachments = 2;
            Dictionary<string, object> h = Parse(Ask(0, draft, null));
            Lacks("auto", h, "ino_id", "id");
            Is("auto", h, new object[] { "idoc", 2 });
            Expect("auto flows", ((object[])h["cashflows"]).Length == 0);
        }

        static void CheckUpdate()
        {
            GlCarry carry = new GlCarry();
            carry.Memo1 = "备注一";
            carry.OutSign = "期间损益";
            carry.Put(2, "2241", new string[] { "R0", "0000000001", "P01" });
            GlSaveAsk ask = Ask(5, Draft(), carry);
            ask.OutNo = "GL0000000000001";
            Dictionary<string, object> h = Parse(ask);
            Is("update", h, new object[] { "_status", "Update", "id", "202611-3-5", "ino_id", 5, "ctext1", "备注一",
                "coutsign", "期间损益", "coutno_id", "GL0000000000001" });
            Lacks("update", h, "ctext2");
            Expect("update out no", GlSaveDto.OutNoOf(ask) == "GL0000000000001");
            Dictionary<string, object> d1 = At(h, "details", 0);
            Is("update line 1", d1, new object[] { "_status", "Update" });
            Lacks("update line 1", d1, "cname", "coutid", "coutbillsign");
            Is("update line 2", At(h, "details", 1), new object[] { "_status", "Update", "coutbillsign", "R0", "coutid", "0000000001",
                "cname", "P01" });
            GlSaveAsk create = Ask(5, Draft(), null);
            create.OutNo = "GL0000000000001";
            Expect("create keeps no out no", GlSaveDto.OutNoOf(create) == "");
            // 第二条备注有值、原凭证没有外部业务号：送 ctext2，不送 ctext1、coutno_id、coutsign。
            GlCarry other = new GlCarry();
            other.Memo2 = "备注二";
            Dictionary<string, object> h2 = Parse(Ask(5, Draft(), other));
            Is("update memo2", h2, new object[] { "_status", "Update", "ctext2", "备注二" });
            Lacks("update memo2", h2, "ctext1", "coutno_id", "coutsign");
        }

        static void CheckUpdateArap()
        {
            GlCarry carry = new GlCarry();
            carry.OutSys = "AR";
            carry.OutSign = "AR";
            carry.OutAccSet = "801";
            carry.OutYear = 2026;
            carry.OutPeriod = 11;
            carry.AddOrDele = true;
            carry.MoneyHold = false;
            carry.DefaultOutBillDate = "2026-11-29";
            carry.DefaultOutDate = "2026-11-28";
            carry.DefaultBillType = "26";
            carry.DefaultBillId = "SO001";
            GlCarryLine l1 = new GlCarryLine();
            l1.BillType = "26";
            l1.BillId = "SO001";
            l1.Op = "op001";
            l1.OutBillDate = "2026-11-29";
            l1.OutDate = "2026-11-28";
            l1.ValueEdit = false;
            l1.PcsEdit = false;
            l1.CusSupInput = false;
            l1.CodeControl = "AR";
            l1.Debit = 100m;
            l1.Customer = "C01";
            carry.PutDetail(1, "1122", l1);
            GlCarryLine l2 = new GlCarryLine();
            l2.BillType = "26";
            l2.BillId = "SO001";
            l2.OutBillDate = "2026-11-29";
            l2.OutDate = "2026-11-28";
            l2.ValueEdit = true;
            l2.CodeEdit = false;
            l2.CodeControl = ArapVoucherParity.Uncontrolled;
            l2.Credit = 100m;
            carry.PutDetail(2, "6001", l2);
            GlDraft draft = new GlDraft();
            draft.Sign = "转";
            GlLine d1 = Line("1122", 100m, 0m);
            d1.Customer = "C01";
            draft.Lines.Add(d1);
            draft.Lines.Add(Line("6001", 0m, 100m));
            carry.Match(draft);
            GlSaveAsk ask = Ask(5, draft, carry);
            ask.OutNo = "AR0000000000001";
            ask.Roles = new List<string>(new string[] { "AR", "" });
            Dictionary<string, object> h = Parse(ask);
            Is("arap head", h, new object[] { "coutsysname", "AR", "coutsign", "AR", "coutno_id", "AR0000000000001",
                "coutaccset", "801", "ioutyear", 2026, "ioutperiod", 11, "bvouchAddordele", true, "bvouchmoneyhold", false });
            Is("arap line 1", At(h, "details", 0), new object[] { "coutbillsign", "26", "coutid", "SO001", "cname", "op001",
                "doutbilldate", "2026-11-29T00:00:00", "doutdate", "2026-11-28T00:00:00",
                "bvalueedit", false, "bPCSedit", false, "bCusSupInput", false, "ccodecontrol", "AR" });
            Is("arap line 2", At(h, "details", 1), new object[] { "coutbillsign", "26", "coutid", "SO001",
                "doutbilldate", "2026-11-29T00:00:00", "doutdate", "2026-11-28T00:00:00",
                "bvalueedit", true, "bcodeedit", false, "bPCSedit", true, "bCusSupInput", true, "ccodecontrol", "! AR AP #" });
            CheckArapLocks(carry, draft);
        }

        static void CheckArapLocks(GlCarry carry, GlDraft baseDraft)
        {
            // bvalueedit=0 锁金额、客户、科目、原币、数量。
            GlDraft badAmt = CopyDraft(baseDraft);
            badAmt.Lines[0].Debit = 90m;
            badAmt.Lines[1].Credit = 90m;
            Refused("arap lock amount", delegate { carry.Match(badAmt); });
            GlDraft badCus = CopyDraft(baseDraft);
            badCus.Lines[0].Customer = "C02";
            Refused("arap lock customer", delegate { carry.Match(badCus); });
            // bcodeedit=0 锁科目。
            GlDraft badCode = CopyDraft(baseDraft);
            badCode.Lines[1].Account = "600101";
            Refused("arap lock codeedit", delegate { carry.Match(badCode); });
            // 受控分录不可调序或删除。
            GlDraft swapped = CopyDraft(baseDraft);
            GlLine first = swapped.Lines[0];
            swapped.Lines[0] = swapped.Lines[1];
            swapped.Lines[1] = first;
            Refused("arap lock reorder", delegate { carry.Match(swapped); });
            // bvouchAddordele=0 禁增删分录。
            carry.AddOrDele = false;
            GlDraft extra = CopyDraft(baseDraft);
            extra.Lines.Add(Line("6602", 0m, 0m));
            Refused("arap lock addordele", delegate { carry.Match(extra); });
            carry.AddOrDele = true;
            // bvalueedit=0 且原行有受控标记：BuildDetail 复用 ArapVoucherParity 并大写 ccodecontrol。
            GlCarryLine built = carry.DetailAt(3, "6602", "ar");
            Expect("arap parity upper", built != null && !built.ValueEdit && built.CodeControl == "AR");
            string syncSql = ArapVoucherFill.SyncPageSql("Ar_Detail");
            Expect("arap fill sync orig", syncSql.Contains("cProcStyle=cVouchType") && syncSql.Contains("Auto_ID>convert(bigint, ?)"));
        }

        static GlDraft CopyDraft(GlDraft src)
        {
            GlDraft copy = new GlDraft();
            copy.Sign = src.Sign;
            foreach (GlLine ln in src.Lines)
            {
                GlLine c = Line(ln.Account, ln.Debit, ln.Credit);
                c.Customer = ln.Customer;
                c.Supplier = ln.Supplier;
                c.Currency = ln.Currency;
                c.Rate = ln.Rate;
                c.Fc = ln.Fc;
                c.Qty = ln.Qty;
                copy.Lines.Add(c);
            }
            return copy;
        }

        static void Refused(string name, Action run)
        {
            try
            {
                run();
            }
            catch (BridgeException ex)
            {
                if (ex.Status == 409)
                {
                    return;
                }
            }
            throw new InvalidOperationException("glsave expected 409: " + name);
        }

        static void CheckForeign()
        {
            GlDraft draft = Draft();
            GlLine fx = Line("1002", 100m, 0m);
            fx.Currency = "USD";
            fx.Rate = 7m;
            fx.Qty = 3m;
            fx.Settle = "1";
            fx.DocNo = "N01";
            fx.DocDate = "2026-11-20";
            draft.Lines[0] = fx;
            GlLine back = Line("2241", 0m, 100m);
            back.Currency = "USD";
            back.Rate = 7m;
            back.Fc = 15m;
            back.Qty = 4m;
            draft.Lines[1] = back;
            Dictionary<string, object> h = Parse(Ask(5, draft, null));
            Dictionary<string, object> d1 = At(h, "details", 0);
            Dictionary<string, object> d2 = At(h, "details", 1);
            Is("fx debit", d1, new object[] { "cexch_name", "USD", "nfrat", 7, "md_f", 14.29m, "nd_s", 3, "iprice", 33.333333m,
                "csettle", "1", "cn_id", "N01", "dt_date", "2026-11-20T00:00:00" });
            Lacks("fx debit", d1, "mc_f", "nc_s");
            Is("fx credit", d2, new object[] { "mc_f", 15, "nc_s", 4, "iprice", 25 });
            Lacks("fx credit", d2, "md_f", "nd_s");
        }

        // 红字：借方负数仍记借方（同 GlXml.Entry）。
        static void CheckRed()
        {
            GlDraft draft = Draft();
            draft.Lines[0] = Line("6602", -50m, 0m);
            draft.Lines[1] = Line("2241", 0m, -50m);
            Dictionary<string, object> h = Parse(Ask(5, draft, null));
            Is("red debit", At(h, "details", 0), new object[] { "md", -50, "mc", 0 });
            Is("red credit", At(h, "details", 1), new object[] { "md", 0, "mc", -50 });
        }

        // 红字数量（复制红字凭证）：数量与金额同号，单价为正；红字外币和现金流量同号。
        static void CheckRedForeign()
        {
            GlDraft draft = Draft();
            GlLine red = Line("1002", -50m, 0m);
            red.Currency = "USD";
            red.Rate = 5m;
            red.Fc = -10m;
            red.Qty = -2m;
            GlFlow flow = new GlFlow();
            flow.Item = "07";
            flow.Debit = -50m;
            red.Flows.Add(flow);
            draft.Lines[0] = red;
            GlLine back = Line("2241", 0m, -50m);
            back.Qty = -2m;
            draft.Lines[1] = back;
            Dictionary<string, object> h = Parse(Ask(5, draft, null));
            Is("red fx", At(h, "details", 0), new object[] { "md", -50, "mc", 0, "md_f", -10, "nd_s", -2, "iprice", 25 });
            Is("red qty credit", At(h, "details", 1), new object[] { "md", 0, "mc", -50, "nc_s", -2, "iprice", 25 });
            Is("red flow", At(h, "cashflows", 0), new object[] { "inid", 1, "md", -50, "mc", 0, "ccode", "1002" });
        }

        static void CheckAux()
        {
            GlDraft draft = Draft();
            GlLine line = draft.Lines[1];
            line.Person = "P01";
            line.Customer = "C01";
            line.Supplier = "S01";
            line.ItemClass = "00";
            line.Item = "I01";
            Dictionary<string, object> d = At(Parse(Ask(5, draft, null)), "details", 1);
            Is("aux", d, new object[] { "cperson_id", "P01", "ccus_id", "C01", "csup_id", "S01", "citem_class", "00", "citem_id", "I01" });
            Is("aux dept", At(Parse(Ask(5, draft, null)), "details", 0), new object[] { "cdept_id", "D01" });
        }

        static void CheckNo()
        {
            Expect("no ok", GlSaveDto.NoOf("{\"id\":\"202611-3-5\"}", 202611, 3) == 5);
            Expect("no message", GlSaveDto.NoOf("{\"id\":\"202611-3-12\",\"message\":\"x\"}", 202611, 3) == 12);
            Expect("no period", GlSaveDto.NoOf("{\"id\":\"202610-3-5\"}", 202611, 3) == -1);
            Expect("no seq", GlSaveDto.NoOf("{\"id\":\"202611-4-5\"}", 202611, 3) == -1);
            foreach (string bad in new string[] { "{\"id\":\"202611-3-x\"}", "{\"id\":\"202611-3-0\"}", "{\"id\":\"5\"}" })
            {
                Expect("no bad " + bad, GlSaveDto.NoOf(bad, 202611, 3) == -1);
            }
            foreach (string none in new string[] { "{}", "", "not json", "\"WebApiException:x\"", "{\"message\":\"x\"}" })
            {
                Expect("no none " + none, GlSaveDto.NoOf(none, 202611, 3) == 0);
            }
            Expect("id text", GlSaveDto.Id(202611, 3, 5) == "202611-3-5");
            Expect("yperiod", GlSaveDto.YPeriod(Key(1)) == 202611);
            Expect("no empty id", GlSaveDto.NoOf("{\"id\":\"\"}", 202611, 3) == 0);
            Expect("no overflow", GlSaveDto.NoOf("{\"id\":\"202611-3-99999999999\"}", 202611, 3) == -1);
        }

        // 开关：缺省经 U8 应用服务；false 退回凭证导入（预演停止点、签名表一并切换）。预演模式两种都是 validate。
        static void CheckSwitch()
        {
            Dictionary<string, object> map = new Dictionary<string, object>();
            try
            {
                GlSaveConfig.Load(map);
                Expect("switch default", GlSaveConfig.ViaService);
                Dictionary<string, object> keys = new Dictionary<string, object>();
                keys[GlSaveConfig.Key] = true;
                BridgeConfig.CheckKeys(keys);
                Expect("stop default", GlDryRun.SaveStop() == "U8FAGHttpPool voucher/SaveVoucher");
                Expect("sig on create", !SigHas("/u8co/v1/gl/vouchers/create"));
                Expect("sig on custom", SigHas("/u8co/v1/gl/transfer/custom"));
                map[GlSaveConfig.Key] = false;
                GlSaveConfig.Load(map);
                Expect("switch off", !GlSaveConfig.ViaService);
                Expect("stop off", GlDryRun.SaveStop() == "U8PzInsert.Transact");
                foreach (string op in new string[] { "create", "update", "copy" })
                {
                    Expect("sig off " + op, SigHas("/u8co/v1/gl/vouchers/" + op));
                }
                map[GlSaveConfig.Key] = "false";
                bool refused = false;
                try
                {
                    GlSaveConfig.Load(map);
                }
                catch (InvalidOperationException)
                {
                    refused = true;
                }
                Expect("switch string", refused);
            }
            finally
            {
                GlSaveConfig.Load(new Dictionary<string, object>());
            }
            Expect("sig no pnl", !SigHas("/u8co/v1/gl/transfer/pnl"));
            foreach (string route in new string[] { "create", "update", "copy" })
            {
                Expect("dry " + route, DryRunModes.Lookup("gl/vouchers/" + route, "", "", "") == DryRunModes.Validate);
            }
        }

        static bool SigHas(string route)
        {
            foreach (SigNeed need in SigTable.Build())
            {
                if (need.Feature == "gl-write" && Array.IndexOf(need.Routes.Split(','), route) >= 0)
                {
                    return true;
                }
            }
            return false;
        }

        // pairs：键, 期望值, 键, 期望值 ...（字符串、布尔按值比，数字按 decimal 比）。
        static void Is(string name, Dictionary<string, object> map, object[] pairs)
        {
            for (int i = 0; i + 1 < pairs.Length; i += 2)
            {
                string key = (string)pairs[i];
                object want = pairs[i + 1];
                object got;
                map.TryGetValue(key, out got);
                Expect(name + " " + key, Same(got, want));
            }
        }

        static bool Same(object got, object want)
        {
            if (got == null)
            {
                return false;
            }
            if (want is string || want is bool)
            {
                return want.Equals(got);
            }
            return !(got is string) && Convert.ToDecimal(got) == Convert.ToDecimal(want);
        }

        static void Lacks(string name, Dictionary<string, object> map, params string[] keys)
        {
            foreach (string key in keys)
            {
                Expect(name + " no " + key, !map.ContainsKey(key));
            }
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("glsave " + name);
            }
        }
    }
}
