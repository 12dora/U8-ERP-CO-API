using System;
using System.Collections.Generic;
using System.Threading;

namespace U8Co
{
    // --selftest 的 U8 制单引擎（ArapZdEngine / ArapZdNorm / ArapZdBack / ArapZdRoute）纯函数自检：
    // 1. 临时表名白名单正则（WbTableName / TmpZD1 / TmpZD2 防注入）；
    // 2. coutid 尾部 cmergeno 剥离；
    // 3. 按 code 表清理多余辅助项、非外币科目误带外币列、无计量单位数量列、非银行/现金科目误带结算列；
    // 4. 借贷平衡校验（含 9P 同侧正负冲抵与不平拒绝）；
    // 5. AccOption.ParseInt 解析（iUniteDefine / iBadAccDeal）与 TmpZD1 行匹配；
    // 6. 9P 升为第一级写入（不进 TestAccountGate）且 DropProcStyles / BackPatch SQL 参数个数正确。
    internal static class ArapZdSelfTest
    {
        public static void Run()
        {
            CheckTableNames();
            CheckStripOutId();
            CheckNormalizeFxAndAux();
            CheckNormalizeSettleAndQty();
            CheckBalance();
            CheckOptionInt();
            CheckMatchBackRow();
            CheckDerivedAndCaps();
            CheckSweepAndLocks();
            CheckGatesAndSql();
        }

        static void CheckTableNames()
        {
            Expect("zd wb valid", ArapZdNorm.IsValidWbTable(
                "[tempdb]..[tmpuf_1541603379_GL_VouchOtherHOST-A@0000000000000000000000000000000000000000_AR]"));
            Expect("zd wb bare valid", ArapZdNorm.IsValidWbTable("tempdb..tmpuf_1234567890_GL_VouchOther_AR"));
            Expect("zd wb bad inject", !ArapZdNorm.IsValidWbTable("[tempdb]..[tmpuf_12345678]; drop table GL_accvouch"));
            Expect("zd wb bad prefix", !ArapZdNorm.IsValidWbTable("dbo.GL_accvouch"));
            Expect("zd tmp valid", ArapZdNorm.IsValidTmpTable("tempdb..U8CO_a1b2c3_TmpZD1_a1b2c3d4e5f6"));
            Expect("zd tmp fl valid", ArapZdNorm.IsValidTmpTable("tempdb..U8CO_a1b2c3_TmpZD1_a1b2c3d4e5f6_fl"));
            Expect("zd tmp untagged bad", !ArapZdNorm.IsValidTmpTable("tempdb..U8CO_TmpZD1_a1b2c3d4e5f6"));
            Expect("zd tmp bad", !ArapZdNorm.IsValidTmpTable("tempdb..U8CO_a1b2c3_TmpZD3_a1b2c3d4e5f6"));
            Expect("zd tmp bad len", !ArapZdNorm.IsValidTmpTable("tempdb..U8CO_a1b2c3_TmpZD1_abc"));
        }

        static void CheckStripOutId()
        {
            Expect("zd strip padded", ArapZdNorm.StripOutId("INV202604010001               1", "1") == "INV202604010001");
            Expect("zd strip merge 4", ArapZdNorm.StripOutId("REC202608010002               4", "4") == "REC202608010002");
            Expect("zd strip mismatch kept", ArapZdNorm.StripOutId("REC202608010002 99", "4") == "REC202608010002 99");
            Expect("zd strip no space", ArapZdNorm.StripOutId("NOTE00000000000000000000000001", "1") == "NOTE00000000000000000000000001");
            Expect("zd strip empty", ArapZdNorm.StripOutId("", "1") == "");
        }

        static void CheckNormalizeFxAndAux()
        {
            // 非外币科目（6701 / 1231）：清掉 AP_ZD 误带的外币、汇率、原币与客户辅助项。
            ZdCodeMeta rmb = Meta("6701", false, false, false, false, "");
            Dictionary<string, object> row = WbRow("6701", "70.23", "0", "CUS001", "2");
            WithFx(row, "美元", "7.023", "10", "0");
            row["nd_s"] = "10";
            ZdLineInfo info = ArapZdNorm.NormalizeLine(row, 1, 1, "1", rmb, "");
            Expect("zd rmb clears fx", info.Line.Currency == "" && info.Line.Rate == 0m && info.Line.Fc == 0m);
            Expect("zd rmb clears cus", info.Line.Customer == "" && info.Operator == "");
            Expect("zd rmb clears settle", info.Line.Settle == "" && info.Line.Qty == 0m);
            Expect("zd rmb outid stripped", info.OutId == "INV202601010001");
            // 外币客户受控科目（112202）：保留外币、汇率、原币、客户与受控标记。
            ZdCodeMeta fx = Meta("112202", true, false, false, false, "美元");
            fx.Control = "AR";
            Dictionary<string, object> fxRow = WbRow("112202", "0", "70.23", "CUS001", "2");
            WithFx(fxRow, "美元", "7.023", "0", "10");
            ZdLineInfo fxInfo = ArapZdNorm.NormalizeLine(fxRow, 2, 2, "2", fx, "自定义摘要");
            Expect("zd fx keeps cur", fxInfo.Line.Currency == "美元" && fxInfo.Line.Rate == 7.023m && fxInfo.Line.Fc == 10m);
            Expect("zd fx keeps cus", fxInfo.Line.Customer == "CUS001" && fxInfo.Controlled && fxInfo.Control == "AR");
            Expect("zd fx override digest", fxInfo.Line.Digest == "自定义摘要" && fxInfo.Operator == "-");
        }

        static void CheckNormalizeSettleAndQty()
        {
            // 银行科目保留 csettle / cn_id；计量单位科目保留数量。
            ZdCodeMeta bank = Meta("100201", false, true, false, true, "");
            Dictionary<string, object> bRow = WbRow("100201", "18400", "0", "CUS002", "2");
            bRow["cn_id"] = "PJ0001";
            bRow["dt_date"] = "2026-08-07";
            ZdLineInfo bInfo = ArapZdNorm.NormalizeLine(bRow, 1, 1, "1", bank, "");
            Expect("zd bank keeps settle", bInfo.Line.Settle == "2" && bInfo.Line.DocNo == "PJ0001" && bInfo.CashBank);
            ZdCodeMeta qtyMeta = Meta("600101", false, false, false, false, "");
            qtyMeta.Measure = "KG";
            Dictionary<string, object> qRow = WbRow("600101", "0", "100.00", "CUS002", "2");
            qRow["nc_s"] = "25.5";
            ZdLineInfo qInfo = ArapZdNorm.NormalizeLine(qRow, 2, 2, "2", qtyMeta, "");
            Expect("zd qty kept settle cleared", qInfo.Line.Qty == 25.5m && qInfo.Line.Settle == "");
            // 票据收款单（coutbillsign=48）的 112101 保留 csettle / cn_id（与 U8 原生合并制单一致）。
            ZdCodeMeta noteMeta = Meta("112101", true, false, false, false, "");
            Dictionary<string, object> nRow = WbRow("112101", "800000", "0", "CUS003", "20");
            nRow["coutbillsign"] = "48";
            nRow["cn_id"] = "NOTE001";
            ZdLineInfo nInfo = ArapZdNorm.NormalizeLine(nRow, 1, 1, "1", noteMeta, "");
            Expect("zd note 48 keeps settle", nInfo.Line.Settle == "20" && nInfo.Line.DocNo == "NOTE001");
            // 缺少必填客户辅助项时 409。
            ZdCodeMeta needCus = Meta("112201", true, false, false, false, "");
            Dictionary<string, object> noCus = WbRow("112201", "100", "0", "", "");
            Status("zd missing cus", 409, delegate { ArapZdNorm.NormalizeLine(noCus, 1, 1, "1", needCus, ""); });
        }

        static void CheckBalance()
        {
            // 9P 同侧正负冲抵（贷 +100 与 贷 -100）：debit==credit==0 但 gross>0，合法。
            List<ZdLineInfo> neg = new List<ZdLineInfo> { PairLine(0m, 100m), PairLine(0m, -100m) };
            ArapZdNorm.CheckBalance(neg);
            // 借贷不平 → 409。
            List<ZdLineInfo> bad = new List<ZdLineInfo> { PairLine(100m, 0m), PairLine(0m, 90m) };
            Status("zd unbalanced", 409, delegate { ArapZdNorm.CheckBalance(bad); });
            // 全 0 → 409。
            List<ZdLineInfo> zero = new List<ZdLineInfo> { PairLine(0m, 0m), PairLine(0m, 0m) };
            Status("zd zero", 409, delegate { ArapZdNorm.CheckBalance(zero); });
        }

        static void CheckOptionInt()
        {
            Expect("zd int num", AccOption.ParseInt("4", 0) == 4);
            Expect("zd int zero", AccOption.ParseInt("0", 9) == 0);
            Expect("zd int blank", AccOption.ParseInt("  ", 3) == 3);
            Expect("zd int true", AccOption.ParseInt("True", 0) == 1);
            Expect("zd int null", AccOption.ParseInt(null, 7) == 7);
        }

        static void CheckMatchBackRow()
        {
            VoucherDoc doc = new VoucherDoc();
            doc.Code = "REC202608010001";
            List<ZdBackRow> back = new List<ZdBackRow>();
            ZdBackRow b1 = new ZdBackRow();
            b1.TableName = "AP_CloseBill";
            b1.OutId = doc.Code;
            b1.Link = 6;
            b1.Code = "112101";
            b1.Entry = 1;
            back.Add(b1);
            ZdBackRow b2 = new ZdBackRow();
            b2.TableName = "AP_CloseBills";
            b2.BillNoId = "7001";
            b2.OutId = doc.Code;
            b2.Code = "112201";
            b2.Entry = 4;
            back.Add(b2);
            Dictionary<string, object> r1 = new Dictionary<string, object>();
            r1["iflag"] = "6";
            r1["bvid"] = "0";
            r1["cid"] = "0";
            r1["cCode"] = "112101";
            Dictionary<string, object> r2 = new Dictionary<string, object>();
            r2["iflag"] = "0";
            r2["bvid"] = "0";
            r2["cid"] = "7001";
            r2["cCode"] = "112201";
            Expect("zd match settle row", ArapZdBack.MatchDocRowEntry(doc, r1, back) == 1);
            Expect("zd match merged ar row", ArapZdBack.MatchDocRowEntry(doc, r2, back) == 4);
            // 未匹配的 iFlag=0 行必须 409 拒绝，不再写 ino_id=0。
            Dictionary<string, object> miss = new Dictionary<string, object>();
            miss["aid"] = "999";
            miss["iflag"] = "0";
            miss["bvid"] = "0";
            miss["cid"] = "999999";
            miss["cCode"] = "999999";
            doc.Rows.Add(miss);
            Status("zd unmatched iflag0", 409, delegate { ArapZdBack.GroupDocRowEntries(doc, back); });
        }

        static void CheckDerivedAndCaps()
        {
            ZdOutput out9p = new ZdOutput();
            ZdLineInfo ctlLine = PairLine(100m, 0m);
            ctlLine.Entry = 1;
            ctlLine.Control = "AR";
            out9p.Lines.Add(ctlLine);
            ZdBackRow br = new ZdBackRow();
            br.Entry = 1;
            br.Link = 3;
            br.ProcStyle = "9P";
            br.Control = "AR";
            out9p.BackRows.Add(br);
            List<ZdItem> items = new List<ZdItem>();
            ZdItem item = new ZdItem();
            item.ProcStyle = "9P";
            items.Add(item);
            Status("zd derived ilink3 9p", 409, delegate { ArapZdNorm.CheckDerivedRows(out9p, items); });
            br.Link = 6;
            Status("zd derived ilink6 9p", 409, delegate { ArapZdNorm.CheckDerivedRows(out9p, items); });
            br.Link = 0;
            ArapZdNorm.CheckDerivedRows(out9p, items);
            br.Link = 6;
            br.Control = "";
            ctlLine.Control = "";
            ArapZdNorm.CheckDerivedRows(out9p, items);
            // TmpZD1 超过上限（5000 行）拒绝 409。
            List<Dictionary<string, object>> big = new List<Dictionary<string, object>>(ArapZdNorm.Tmp1Cap + 1);
            for (int i = 0; i <= ArapZdNorm.Tmp1Cap; i++)
            {
                big.Add(new Dictionary<string, object>());
            }
            Status("zd tmp1 cap", 409, delegate { ArapZdNorm.CheckTempCaps(big, null); });
            // WbTable 有行但 TmpZD1 / TmpZD2 缺失或为空时 fail closed 返回 500。
            Status("zd missing tmp table", 500, delegate { ArapZdNorm.RequireTempRows(true, false, 0); });
            Status("zd empty tmp table", 500, delegate { ArapZdNorm.RequireTempRows(true, true, 0); });
            ArapZdNorm.RequireTempRows(true, true, 2);
            // XJ 发票表体回写过滤：仅 iLink in (0, 1, 5, 6) 且为 AR/AP 受控科目行。
            CheckXjBackFilters();
        }

        static void CheckXjBackFilters()
        {
            Expect("zd xj link allow", ArapZdBack.IsXjInvoiceLink(0) && ArapZdBack.IsXjInvoiceLink(1)
                && ArapZdBack.IsXjInvoiceLink(5) && ArapZdBack.IsXjInvoiceLink(6));
            Expect("zd xj link reject", !ArapZdBack.IsXjInvoiceLink(2) && !ArapZdBack.IsXjInvoiceLink(3));
            List<ZdLineInfo> lines = new List<ZdLineInfo>();
            ZdLineInfo ctl = PairLine(100m, 0m);
            ctl.Entry = 1;
            ctl.Control = "AR";
            lines.Add(ctl);
            ZdBackRow br = new ZdBackRow();
            br.Entry = 1;
            br.TableName = "SaleBillVouchs";
            br.BillNoId = "1001";
            br.Control = "AR";
            br.Link = 5;
            Expect("zd xj ctl hit", ArapZdBack.IsXjInvoiceControlRow(br, "SaleBillVouchs", lines));
            br.Link = 3;
            Expect("zd xj ctl ilink3 rejected", !ArapZdBack.IsXjInvoiceControlRow(br, "SaleBillVouchs", lines));
            // MarkProc 期望回写 ino_id 行数：排除 iFlag=6 与他方账。
            ProcPlan pp = new ProcPlan();
            pp.Ask = new ProcVoucherAsk { Flag = "AR", Style = "9P" };
            pp.Rows.Add(new ProcVoucherRow { Ledger = "AR", Aid = "1", IFlag = 0 });
            pp.Rows.Add(new ProcVoucherRow { Ledger = "AR", Aid = "2", IFlag = 6 });
            pp.Rows.Add(new ProcVoucherRow { Ledger = "AP", Aid = "3", IFlag = 0 });
            Expect("zd proc expected ino rows", ArapZdBack.ExpectedProcEntryRows(pp) == 1);
        }

        static void CheckSweepAndLocks()
        {
            string tagA = ArapZdSweep.ComputeTag("bridge-a", "http://+:18091/u8co/");
            string tagB = ArapZdSweep.ComputeTag("bridge-b", "http://+:18092/u8co/");
            Expect("zd sweep tag hex6", ArapZdSweep.IsValidTag(tagA) && ArapZdSweep.IsValidTag(tagB) && tagA != tagB);
            Expect("zd sweep tmp own ok", ArapZdSweep.IsSafeOrphanTempTable("U8CO_" + tagA + "_TmpZD1_a1b2c3d4e5f6", tagA));
            Expect("zd sweep tmp fl ok", ArapZdSweep.IsSafeOrphanTempTable("U8CO_" + tagA + "_TmpZD2_a1b2c3d4e5f6_fl", tagA));
            Expect("zd sweep tmp other tag rejected", !ArapZdSweep.IsSafeOrphanTempTable("U8CO_" + tagB + "_TmpZD1_a1b2c3d4e5f6", tagA));
            Expect("zd sweep tmp untagged rejected", !ArapZdSweep.IsSafeOrphanTempTable("U8CO_TmpZD1_a1b2c3d4e5f6", tagA));
            Expect("zd sweep tmpuf rejected", !ArapZdSweep.IsSafeOrphanTempTable("tmpuf_1234567890_GL_VouchOtherHOST-A_AR", tagA));
            Expect("zd sweep station own", ArapZdSweep.IsOwnWorkstation("U8CO_" + tagA + "_a1b2c3d4e5f6", tagA));
            Expect("zd sweep station other", !ArapZdSweep.IsOwnWorkstation("U8CO_" + tagB + "_a1b2c3d4e5f6", tagA));
            Expect("zd sweep station short", !ArapZdSweep.IsOwnWorkstation("U8CO_" + tagA + "_a1b2", tagA));
            Expect("zd sweep sql age10", ArapZdSweep.TempSelectSql(tagA).Contains("DATEADD(minute, -10, GETDATE())")
                && ArapZdSweep.StationLikePattern(tagA).StartsWith("U8CO[_]" + tagA + "[_]", StringComparison.Ordinal));
            HashSet<string> allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "801" };
            Expect("zd sweep db allowed", ArapZdSweep.IsAllowedAccountDb("UFDATA_801_2026", allowed));
            Expect("zd sweep db other blocked", !ArapZdSweep.IsAllowedAccountDb("UFDATA_802_2026", allowed));
            Expect("zd sweep db bad", !ArapZdSweep.IsAllowedAccountDb("master", allowed)
                && !ArapZdSweep.IsAllowedAccountDb("UFDATA_801;drop", allowed));
            CheckSweepClaimOnce();
            CheckSweepConcurrencyAndAppName();
            List<ZdItem> items = new List<ZdItem>();
            ZdItem a = new ZdItem { CancelNo = "HXAR0001", VouchId = "INV001" };
            ZdItem b = new ZdItem { CancelNo = "HXAR0001", VouchId = "" };
            items.Add(a);
            items.Add(b);
            List<string> ids = ArapZdEngine.CollectLockIds(items);
            Expect("zd lock ids dedup", ids.Count == 2 && ids[0] == "HXAR0001" && ids[1] == "INV001");
            // 引擎预演文案如实陈述已调 U8 引擎并消耗外部业务号，不得出现旧回滚文案。
            Expect("zd dry msg truthful", !ArapZdRoute.EngineDryMessage.Contains("未调用 U8 组件")
                && !ArapZdRoute.EngineDryMessage.Contains("已随回滚撤销")
                && !ArapVoucherDry.EnginePzIdNote.Contains("已随回滚撤销"));
        }

        static void CheckSweepClaimOnce()
        {
            BridgeConfig cfg = new BridgeConfig();
            cfg.ListenPrefix = "http://+:18091/u8co/";
            cfg.AllowedAccounts = new string[] { "801" };
            ArapZdSweep.ResetForTest(cfg, "u8co-test");
            bool t1;
            bool t2;
            Expect("zd claim first", ArapZdSweep.TryClaimDb("UFDATA_801_2026", out t1) && t1);
            Expect("zd claim dup blocked", !ArapZdSweep.TryClaimDb("UFDATA_801_2026", out t2) && !t2);
            Expect("zd claim second db no temp", ArapZdSweep.TryClaimDb("UFDATA_802_2026", out t2) && !t2);
            Expect("zd claim second dup blocked", !ArapZdSweep.TryClaimDb("UFDATA_802_2026", out t2));
        }

        static void CheckSweepConcurrencyAndAppName()
        {
            BridgeConfig cfg = new BridgeConfig();
            cfg.ListenPrefix = "http://+:18091/u8co/";
            ArapZdSweep.ResetForTest(cfg, "u8co-test");
            ArapZdSweep.Enter();
            Expect("zd sweep skipped while inflight", !ArapZdSweep.TryBeginSweep());
            ArapZdSweep.Leave();
            Expect("zd sweep allowed after leave", ArapZdSweep.TryBeginSweep());
            ManualResetEvent started = new ManualResetEvent(false);
            ManualResetEvent entered = new ManualResetEvent(false);
            Thread waiter = new Thread((ThreadStart)delegate
            {
                started.Set();
                ArapZdSweep.Enter();
                entered.Set();
                ArapZdSweep.Leave();
            });
            waiter.IsBackground = true;
            waiter.Start();
            Expect("zd sweep waiter started", started.WaitOne(2000));
            Expect("zd enter waits for sweep", !entered.WaitOne(80));
            ArapZdSweep.EndSweep();
            Expect("zd enter resumes after sweep", entered.WaitOne(2000));
            waiter.Join(2000);
            string fp = AccConnStore.ToSqlClient("Provider=SQLOLEDB;Data Source=.;Initial Catalog=UFDATA_801_2026;User ID=u;Password=p", null);
            string sw = ArapZdSweep.WithSweepAppName(fp);
            Expect("zd sweep own appname", sw.IndexOf(ArapZdSweep.SweepAppName, StringComparison.OrdinalIgnoreCase) >= 0
                && sw.IndexOf("u8co-fingerprint", StringComparison.OrdinalIgnoreCase) < 0);
        }

        static void CheckGatesAndSql()
        {
            // 9P 已升为第一级写入：即使未启用第二级写入也不应被 TestGate 拦截。
            ProcVoucherAsk ask9p = new ProcVoucherAsk();
            ask9p.Flag = "AR";
            ask9p.Style = "9P";
            ArapProcVoucherReq.TestGate(null, ask9p);
            Dictionary<string, object> engBody = new Dictionary<string, object>();
            engBody["flag"] = "AR";
            engBody["type"] = "ar_receipt";
            engBody["id"] = 1;
            engBody["use_engine"] = true;
            Expect("zd use_engine parse", ArapVoucherReq.Parse(engBody).UseEngine);
            engBody["use_engine"] = "yes";
            Status("zd use_engine bad type", 400, delegate { ArapVoucherReq.Parse(engBody); });
            Expect("zd head patch params", Count(ArapZdBack.HeadPatchSql, '?') == 18);
            Expect("zd line patch params", Count(ArapZdBack.LinePatchSql, '?') == 12);
            CheckNonTestParity();
        }

        static void CheckNonTestParity()
        {
            WorkItem prod = new WorkItem { Acc = "801", Config = new BridgeConfig() };
            WorkItem test = new WorkItem { Acc = "801", Config = new BridgeConfig { EnableReplicatedWrites = true, TestAccounts = new string[] { "801" } } };
            Expect("zd doc loader prod uses head", !ArapZdDocsRoute.UseEngineDocLoader(prod));
            Expect("zd doc loader test uses engine", ArapZdDocsRoute.UseEngineDocLoader(test));
            try { ArapVoucherDoc.CheckRowCount(0); Expect("zd xj only rows throws", false); }
            catch (BridgeException ex) { Expect("zd xj only rows msg", ex.Status == 409 && ex.Message == ArapVoucherDoc.NoRowsText); }
            string headPrefix = "只能取消销售发票、采购发票、收付款单、应收应付单、票据处理和坏账处理的制单（该凭证来源 ";
            Expect("zd drop prod xj lookup refusal", ArapVoucherDrop.FindRefusal("XJ", false) == headPrefix + "XJ）");
            Expect("zd drop prod unknown refusal", ArapVoucherDrop.FindRefusal("99", false) == headPrefix + "99）");
            Expect("zd drop prod 9p allowed", ArapVoucherDrop.FindRefusal("9P", false) == null);
            Expect("zd drop test xj allowed", ArapVoucherDrop.FindRefusal("XJ", true) == null);
            Expect("zd drop test unknown refusal", ArapVoucherDrop.FindRefusal("99", true)
                == "只能取消销售发票、采购发票、收付款单、应收应付单、现结、票据处理、核销和坏账处理的制单（该凭证来源 99）");
            VoucherAsk mergeAsk = new VoucherAsk { Merge = true };
            BridgeException raw403 = new BridgeException(403, "no_permission", PermCheck.DeniedData);
            BridgeException wrapped = ArapZdDocsRoute.WrapDocError(mergeAsk, 1, 42, raw403);
            Expect("zd merge 403 prefix and field", wrapped.Status == 403 && wrapped.Code == "no_permission"
                && wrapped.Field == "ids.1" && wrapped.Message == "ids 第 2 张（id 42）：" + PermCheck.DeniedData);
            BridgeException rawClosed = Reasons.State("应收已结账", Reasons.PeriodClosed).WithHint("换期间");
            BridgeException wrappedClosed = ArapZdDocsRoute.WrapDocError(mergeAsk, 1, 42, rawClosed);
            Expect("zd merge keeps detail and hint", wrappedClosed.Status == 409 && wrappedClosed.Field == "ids.1"
                && wrappedClosed.Hint == "换期间" && wrappedClosed.Detail != null
                && (string)wrappedClosed.Detail["reason"] == Reasons.PeriodClosed);
            VoucherAsk singleAsk = new VoucherAsk { Merge = false };
            Expect("zd single 403 unchanged", ReferenceEquals(ArapZdDocsRoute.WrapDocError(singleAsk, 0, 42, raw403), raw403));
        }

        static ZdCodeMeta Meta(string code, bool cus, bool bank, bool cash, bool cashItem, string cur)
        {
            ZdCodeMeta m = new ZdCodeMeta();
            m.Code = code;
            m.Name = code;
            m.End = true;
            m.Cus = cus;
            m.Bank = bank;
            m.Cash = cash;
            m.CashItem = cashItem;
            m.Currency = cur;
            return m;
        }

        static Dictionary<string, object> WbRow(string code, string md, string mc, string cus, string settle)
        {
            Dictionary<string, object> r = new Dictionary<string, object>();
            r["ccode"] = code;
            r["md"] = md;
            r["mc"] = mc;
            r["cur"] = "";
            r["nfrat"] = "0";
            r["md_f"] = "0";
            r["mc_f"] = "0";
            r["ccus_id"] = cus;
            r["csup_id"] = "";
            r["cdept_id"] = "";
            r["cperson_id"] = "";
            r["citem_class"] = "";
            r["citem_id"] = "";
            r["cname"] = "";
            r["csettle"] = settle;
            r["cn_id"] = "";
            r["dt_date"] = "";
            r["nd_s"] = "0";
            r["nc_s"] = "0";
            r["cdigest"] = "测试摘要";
            r["coutsign"] = "JT";
            r["coutbillsign"] = "27";
            r["coutid"] = "INV202601010001               1";
            r["doutdate"] = "2026-08-07";
            return r;
        }

        static void WithFx(Dictionary<string, object> row, string cur, string rate, string mdf, string mcf)
        {
            row["cur"] = cur;
            row["nfrat"] = rate;
            row["md_f"] = mdf;
            row["mc_f"] = mcf;
        }

        static ZdLineInfo PairLine(decimal d, decimal c)
        {
            ZdLineInfo info = new ZdLineInfo();
            info.Line = new GlLine();
            info.Line.Debit = d;
            info.Line.Credit = c;
            return info;
        }

        static void Status(string name, int status, Action act)
        {
            try
            {
                act();
            }
            catch (BridgeException ex)
            {
                Expect(name, ex.Status == status);
                return;
            }
            throw new InvalidOperationException(name);
        }

        static int Count(string text, char c)
        {
            int n = 0;
            for (int i = 0; i < text.Length; i++)
            {
                n += text[i] == c ? 1 : 0;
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
