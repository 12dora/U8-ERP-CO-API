using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的固定资产写入与设备台账部分（FaCardReq、FaCardCalc、FaPeriod、FaCardSql、ArcEq）：
    // 只测纯逻辑（档案登记、请求校验、选项与推导、对账公式、期间与撤销闸门、预演模式、写入分类、权限登记），不连库、不建 COM。
    internal static class FaWriteSelfTest
    {
        public static void Run()
        {
            CheckKinds();
            CheckOtherKinds();
            CheckCardReq();
            CheckCalc();
            CheckOptionsAndTotal();
            CheckSqlGuards();
            CheckCommitRecovery();
            CheckEqInsert();
            CheckGates();
            CheckWiring();
            FaCardEditSelfTest.Run();
        }

        static void CheckKinds()
        {
            ArcKind fa = ArcKind.Find(ArcFa.Name);
            Expect("fa kind", !fa.ReadOnly && fa.RoRead && !fa.NoUpdate && !fa.NoDelete);
            Expect("fa map", !Paths.U8HomePresent
                || (ArcMap.Of(fa).Canon("original_value") != null && ArcMap.Of(fa).Canon("asset_num") == null));
        }

        static void CheckOtherKinds()
        {
            ArcKind eq = ArcKind.Find(ArcEq.Name);
            Expect("eq kind", !eq.ReadOnly && eq.RoRead && eq.NoUpdate && eq.NoDelete && eq.Ts == "ufts" && eq.Table == "EQ_EQData");
            Expect("eq map", !Paths.U8HomePresent
                || (ArcMap.Of(eq).Canon("CEQTYPECODE") != null && ArcMap.Of(eq).Canon("cmaker") == null));
        }

        static void CheckCardReq()
        {
            ArcReq req = Arc(ArcFa.Name, "create", "900001", Card());
            FaCardPlan plan = FaCardReq.Plan(req);
            Expect("fa plan", plan.AssetNum == "900001" && plan.Dept == "0101" && plan.Value == 1200m && !plan.Tags.ContainsKey("deptno")
                && plan.Tags["life"] == "60" && plan.Tags["originalvalue"] == "1200" && plan.Currency == null);
            Rejected("fa update value", ArcFa.Name, "update", "00001", Fields("original_value", 1), "变动单");
            Rejected("fa no type", ArcFa.Name, "create", "900001", Without(Card(), "type_code"), "type_code");
            Rejected("fa bad date", ArcFa.Name, "create", "900001", With(Card(), "start_date", "2026/08/01"), "yyyy-mm-dd");
            Rejected("fa depr cap", ArcFa.Name, "create", "900001", With(Card(), "accumulated_depreciation", 1300), "原值");
            Rejected("fa rate", ArcFa.Name, "create", "900001", With(Card(), "net_salvage_rate", 1), "小于 1");
            Rejected("fa zero", ArcFa.Name, "create", "900001", With(Card(), "original_value", 0), "大于 0");
            Rejected("fa tiny", ArcFa.Name, "create", "900001", With(Card(), "original_value", 0.004), "大于 0");
            Rejected("fa life", ArcFa.Name, "create", "900001", With(Card(), "useful_life_months", 12000), "整数");
            Rejected("fa unknown", ArcFa.Name, "create", "900001", With(Card(), "asset_num", "1"), "未知字段");
            Dictionary<string, object> body = Body(ArcFa.Name, "900001", Card());
            body["template"] = "00001";
            Expect("fa template", Status(delegate { ArcReq.Parse("create", body); }) == 400);
            Expect("fa delete ok", ArcReq.Parse("delete", Body(ArcFa.Name, "00508", null)).Code == "00508");
            Rejected("eq update", ArcEq.Name, "update", "ZZ01", Fields("name", "x"), "只支持新增");
            Rejected("eq delete", ArcEq.Name, "delete", "ZZ01", null, "不支持删除");
            Rejected("eq date", ArcEq.Name, "create", "ZZ01", Fields("name", "设备", "dtgmdate", "2026-13-01"), "yyyy-mm-dd");
            Rejected("eq int", ArcEq.Name, "create", "ZZ01", Fields("name", "设备", "intdjnum", "1.5"), "整数");
            Rejected("eq maker", ArcEq.Name, "create", "ZZ01", Fields("name", "设备", "cmaker", "张三"), "未知字段");
            Expect("eq ok", ArcReq.Parse("create", Body(ArcEq.Name, "ZZ01", Fields("name", "设备", "intsynx", 8.5))).Code == "ZZ01");
        }

        static void CheckCalc()
        {
            FaPeriod period = FaPeriod.Of(new DateTime(2026, 9, 15));
            FaCardOptions opts = FaCardOptions.Parse(new Dictionary<string, string>(), 2026);
            FaCardAddLookups refs = Lookups(60, 0.05m, false);
            FaCardPlan plan = FaCardReq.Plan(Arc(ArcFa.Name, "create", "900001", Card()));
            FaCardResolved r = FaCardCalc.Resolve(plan, refs, period, opts);
            Expect("calc value", r.Value == 1200m && r.Bv == 60m && r.BvRate == 0.05m && r.Life == 60);
            Expect("calc period", r.UsedMonths == 0 && r.PeriodValue == 0m && r.PeriodDeprTotal == 0m && r.Keeper == "");
            CheckCalcDerived(period, opts, refs);
            CheckCalcRejects(period, opts, refs);
        }

        static void CheckCalcDerived(FaPeriod period, FaCardOptions opts, FaCardAddLookups refs)
        {
            FaCardPlan prevYr = FaCardReq.Plan(Arc(ArcFa.Name, "create", "900002",
                With(With(Card(), "start_date", "2025-06-15"), "accumulated_depreciation", 100)));
            FaCardResolved rPrev = FaCardCalc.Resolve(prevYr, refs, period, opts);
            Expect("calc prior year", rPrev.PeriodValue == 1200m && rPrev.PeriodDeprTotal == 100m);
            // 缺省使用类别的 iLife、dblBVRate；只给净残值时反算净残值率。
            Dictionary<string, object> minimal = Without(Without(Card(), "useful_life_months"), "net_salvage_rate");
            FaCardResolved rDef = FaCardCalc.Resolve(FaCardReq.Plan(Arc(ArcFa.Name, "create", "900003", minimal)), refs, period, opts);
            Expect("calc type default", rDef.Life == 60 && rDef.BvRate == 0.05m && rDef.Bv == 60m);
            FaCardResolved rBv = FaCardCalc.Resolve(
                FaCardReq.Plan(Arc(ArcFa.Name, "create", "900004", With(minimal, "net_salvage", 120))), refs, period, opts);
            Expect("calc bv to rate", rBv.Bv == 120m && rBv.BvRate == 0.1m);
        }

        static void CheckCalcRejects(FaPeriod period, FaCardOptions opts, FaCardAddLookups refs)
        {
            FaCardPlan badBv = FaCardReq.Plan(Arc(ArcFa.Name, "create", "900005", With(Card(), "net_salvage", 50)));
            Expect("calc bv mismatch", Status(delegate { FaCardCalc.Resolve(badBv, refs, period, opts); }) == 400);
            FaCardPlan overDepr = FaCardReq.Plan(Arc(ArcFa.Name, "create", "900006",
                With(Card(), "accumulated_depreciation", 1150)));
            Expect("calc depr over net", Status(delegate { FaCardCalc.Resolve(overDepr, refs, period, opts); }) == 400);
            FaCardPlan zeroLife = FaCardReq.Plan(Arc(ArcFa.Name, "create", "900007", With(Card(), "useful_life_months", 0)));
            Expect("calc life zero", Status(delegate { FaCardCalc.Resolve(zeroLife, refs, period, opts); }) == 400);
            FaCardAddLookups noDepr = Lookups(0, 0m, false);
            noDepr.MethodNeedDepr = false;
            Expect("calc no depr zero life", FaCardCalc.Resolve(zeroLife, noDepr, period, opts).Life == 0);
            FaCardPlan overUsed = FaCardReq.Plan(Arc(ArcFa.Name, "create", "900008", With(Card(), "used_months", 1)));
            Expect("calc used over", Status(delegate { FaCardCalc.Resolve(overUsed, refs, period, opts); }) == 400);
            FaCardAddLookups work = Lookups(60, 0.05m, true);
            Expect("calc work refused", Status(delegate { FaCardCalc.Resolve(overUsed, work, period, opts); }) == 400);
            FaCardPlan imp = FaCardReq.Plan(Arc(ArcFa.Name, "create", "900009", With(Card(), "impairment", 10)));
            Expect("calc impairment refused", Status(delegate { FaCardCalc.Resolve(imp, refs, period, opts); }) == 409);
            try
            {
                FaCardCalc.Resolve(imp, refs, period, opts);
                Expect("calc impairment threw", false);
            }
            catch (BridgeException ex)
            {
                Expect("calc impairment msg", Has(ex.Message, "U8 客户端") && !Has(ex.Message, "变动单"));
            }
            FaCardPlan tiny = FaCardReq.Plan(Arc(ArcFa.Name, "create", "900010", With(Without(Card(), "net_salvage_rate"), "net_salvage", 0)));
            tiny.Value = 0.004m;
            Expect("calc tiny value 400", Status(delegate { FaCardCalc.Resolve(tiny, refs, period, opts); }) == 400);
            Expect("fa value one rounding", FaCardReq.Dec(FaCardReq.Money("100.00499999999", "original_value", "x")) == 100.00499999999m
                && FaCardCalc.Round2(FaCardReq.Dec(FaCardReq.Money("100.00499999999", "original_value", "x"))) == 100.00m);
            FaCardPlan ownRate = FaCardReq.Plan(Arc(ArcFa.Name, "create", "900012", With(With(With(Card(), "original_value", 30000),
                "net_salvage", 1000), "net_salvage_rate", 0.033333)));
            FaCardResolved own = FaCardCalc.Resolve(ownRate, refs, period, opts);
            Expect("fa own rate", own.Bv == 1000m && own.BvRate == 0.033333m);
            FaCardPlan centBv = FaCardReq.Plan(Arc(ArcFa.Name, "create", "900011", With(Card(), "net_salvage", 60.01)));
            Expect("calc bv cent mismatch", Status(delegate { FaCardCalc.Resolve(centBv, refs, period, opts); }) == 400);
        }

        static void CheckOptionsAndTotal()
        {
            Dictionary<string, string> raw = new Dictionary<string, string>();
            raw["bAutoFillNumber"] = "False";
            raw["iCardNumLen"] = "6";
            raw["sBeginCardNum"] = "00010";
            raw["dStartDate"] = "2026-01-01";
            FaCardOptions o = FaCardOptions.Parse(raw, 2026);
            o.CheckSupported(true);
            Expect("opts parsed", !o.AutoFillNumber && o.CardNumLen == 6 && o.BeginCardNum == 10 && o.YearStart == new DateTime(2026, 1, 1));
            Expect("fmt card num", FaCardCalc.FormatCardNum(7, 5) == "00007" && FaCardCalc.FormatCardNum(123456, 5) == "123456");
            Expect("next card start", FaCardCalc.NextCardStart(10, 0) == 10 && FaCardCalc.NextCardStart(10, 9) == 10
                && FaCardCalc.NextCardStart(10, 12) == 13);
            Expect("rollback counter", FaCardCalc.RollbackCounter(10, 0) == 9 && FaCardCalc.RollbackCounter(10, 5) == 9
                && FaCardCalc.RollbackCounter(10, 11) == 11 && FaCardCalc.RollbackCounter(1, 0) == 0);
            o.DeprBySource = true;
            Expect("opts source refused", Status(delegate { o.CheckSupported(true); }) == 409);
            o.DeprBySource = false;
            o.CardNumType = "2";
            Expect("opts non-numeric refused", Status(delegate { o.CheckSupported(true); }) == 409);
            CheckTotalRows();
        }

        static void CheckTotalRows()
        {
            FaTotalRow empty = new FaTotalRow();
            Expect("total empty", FaCardCalc.TotalEmpty(empty) && FaCardCalc.TotalMatches(null, 0m, 0m, 0m));
            FaTotalRow cent = new FaTotalRow();
            cent.Value = 0.01m;
            Expect("total cent not empty", !FaCardCalc.TotalEmpty(cent));
            FaTotalRow hist = new FaTotalRow();
            hist.LastDepr = 0.01m;
            Expect("total hist not empty", !FaCardCalc.TotalEmpty(hist));
            FaTotalRow work = new FaTotalRow();
            work.LastWork = 1m;
            Expect("total work not empty", !FaCardCalc.TotalEmpty(work));
            FaTotalRow row = new FaTotalRow();
            row.MonthCount = 1m;
            row.Count = 2m;
            row.MonthValue = 1000m;
            row.AddValue = 1200m;
            row.Value = 2200m;
            row.MonthDeprTotal = 100m;
            row.TransInDeprTotal = 50m;
            row.DeprTotal = 150m;
            Expect("total match", !FaCardCalc.TotalEmpty(row) && FaCardCalc.TotalMatches(row, 2m, 2200m, 150m));
            Expect("total match dust", FaCardCalc.TotalMatches(row, 2m, 2200.00001m, 150m));
            Expect("total mismatch cent", !FaCardCalc.TotalMatches(row, 2m, 2200.01m, 150m));
            Expect("total mismatch sum", !FaCardCalc.TotalMatches(row, 2m, 2100m, 150m));
            row.AddValue = 1100m;
            Expect("total mismatch eq", !FaCardCalc.TotalMatches(row, 2m, 2200m, 150m));
        }

        static void CheckSqlGuards()
        {
            Expect("opt sql default lock", Has(FaCardTotalSql.OptSql, "cDefault") && Has(FaCardTotalSql.OptSql, "HOLDLOCK"));
            Expect("period sql lock", Has(FaPeriod.OptionSql(true), "HOLDLOCK") && Has(FaPeriod.OptionSql(true), "cDefault")
                && !Has(FaPeriod.OptionSql(false), "HOLDLOCK"));
            string[] totalCols = new string[]
            {
                "lMonthCount", "lCount", "dblYearValue", "dblYearDeprTotal",
                "dblLastAccrualValue", "dblLastDepr", "dblLastAddValue", "dblLastDecValue",
                "dblLastWork", "dblLastWorkTotal", "dblWork", "dblWorkT",
                "dblMonthValue", "dblValue", "dblMonthDeprTotal", "dblDeprTotal",
                "dblAddValue", "dblDecValue", "dblTransInDeprTotal", "dblTransOutDeprTotal",
                "dblAccrualValue", "dblDepr"
            };
            for (int i = 0; i < totalCols.Length; i++)
            {
                Expect("del total col " + totalCols[i], Has(FaCardTotalSql.DelTotalSql, totalCols[i]));
            }
            string[] linked = new string[]
            {
                "fa_CardOfInv", "fa_AssetAttached", "fa_DeptProScale", "fa_ApplyDeptProScale",
                "FA_AccAttachs", "FA_ApplyDetail", "fa_CheckCompare", "fa_CheckDataCache",
                "fa_EvaluateVouchers", "fa_EvaluateVouchers_Detail", "fa_EvaluateVouchers_SourceDetail",
                "FA_SourceVouchers", "fa_splitCards", "fa_Vouchers_Detail", "fa_Vouchers_Group",
                "fa_Vouchers_GroupDetail", "fa_Vouchers_SourceDetail", "fa_WorkLoad_SourceDetail"
            };
            for (int i = 0; i < linked.Length; i++)
            {
                Expect("undo linked " + linked[i], Has(FaCardUndoSql.ExtraLinkedSql, linked[i]));
            }
            int qCount = 0;
            for (int i = 0; i < FaCardUndoSql.ExtraLinkedSql.Length; i++)
            {
                if (FaCardUndoSql.ExtraLinkedSql[i] == '?')
                {
                    qCount++;
                }
            }
            Expect("undo linked args", qCount == FaCardUndoSql.ExtraLinkedArgs("00001", 10).Length);
        }

        static void CheckCommitRecovery()
        {
            ApiResult ok = ApiResult.Ok(new Dictionary<string, object>());
            int cleaned = 0;
            int confirmed = 0;
            ApiResult got = ArcCustomerRow.FinishCommit(null, "t", ok,
                delegate { throw new InvalidOperationException("ack lost"); },
                delegate { confirmed++; },
                delegate { cleaned++; });
            Expect("commit recover ok", object.ReferenceEquals(got, ok) && cleaned == 1 && confirmed == 1);
            Expect("commit no confirm 504", Status(delegate
            {
                ArcCustomerRow.FinishCommit(null, "t", ok,
                    delegate { throw new InvalidOperationException("ack lost"); },
                    null,
                    delegate { });
            }) == 504);
            Expect("commit confirm fail 504", Status(delegate
            {
                ArcCustomerRow.FinishCommit(null, "t", ok,
                    delegate { throw new InvalidOperationException("ack lost"); },
                    delegate { throw new BridgeException(504, "outcome_unknown", "未确认"); },
                    delegate { });
            }) == 504);
            Expect("commit fenced 409", Status(delegate
            {
                ArcCustomerRow.FinishCommit(null, "t", ok,
                    delegate { throw new BridgeException(409, "key_fenced", "已封存"); },
                    delegate { Expect("no confirm on fenced", false); },
                    delegate { });
            }) == 409);
            Expect("commit mark lost 504", Status(delegate
            {
                ArcCustomerRow.FinishCommit(null, "t", ok,
                    delegate { throw new BridgeException(504, "outcome_unknown", "台账未写入"); },
                    delegate { Expect("no confirm on mark lost", false); },
                    delegate { });
            }) == 504);
        }

        static FaCardAddLookups Lookups(int life, decimal bvRate, bool needWork)
        {
            FaCardAddLookups r = new FaCardAddLookups();
            r.Currency = "人民币";
            r.TypeLife = life;
            r.TypeBvRate = bvRate;
            r.TypeDeprType = 2;
            r.StatusNeedDepr = true;
            r.MethodNeedDepr = true;
            r.MethodNeedWork = needWork;
            r.DeptName = "示例部";
            return r;
        }

        static void CheckEqInsert()
        {
            ArcReq eq = ArcReq.Parse("create", Body(ArcEq.Name, "ZZ01",
                Fields("name", "设备", "ceqtypecode", "0101", "cstacode", "01", "cdepcode", "D901",
                    "dtgmdate", "2026-09-01", "intdjnum", "2", "intsynx", "8.5", "dblzdsj", "12.5", "cdefine3", "甲")));
            EqNew eqInfo = new EqNew();
            eqInfo.Code = eq.Code;
            eqInfo.Maker = "张三";
            eqInfo.Date = "2026-09-15";
            eqInfo.VtId = 11;
            eqInfo.LbCode = "1";
            eqInfo.AssetName = "固定资产甲";
            eqInfo.CardNum = "00001";
            List<object> eqArgs = new List<object>();
            string eqSql = ArcEqSql.BuildInsert(eq, eqInfo, eqArgs);
            Expect("eq insert sql", eqSql == "INSERT INTO EQ_EQData (cEQCode, cMaker, dtDate, intAudit, iNumEQ, EQScheduleFlag, "
                + "cSysBarCode, VT_ID, cLBCode, cAssetName, cCardNum, cEQName, ceqtypecode, cstacode, cdepcode, dtgmdate, "
                + "intdjnum, intsynx, dblzdsj, cdefine3) VALUES (?, ?, CONVERT(datetime, CONVERT(date, ?, 23)), ?, ?, ?, ?, "
                + "?, ?, ?, ?, ?, ?, ?, ?, CONVERT(datetime, CONVERT(date, ?, 23)), ?, CONVERT(float, ?), "
                + "CONVERT(decimal(18, 6), ?), ?)");
            Expect("eq insert count", eqArgs.Count == 20);
            Expect("eq insert code", (string)eqArgs[0] == "ZZ01");
            Expect("eq insert maker", (string)eqArgs[1] == "张三");
            Expect("eq insert date", (string)eqArgs[2] == "2026-09-15");
            Expect("eq insert audit", (int)eqArgs[3] == 0);
            Expect("eq insert numeq", (int)eqArgs[4] == 1);
            Expect("eq insert sched", (int)eqArgs[5] == 0);
            Expect("eq insert barcode", (string)eqArgs[6] == "||EQ02|ZZ01");
            Expect("eq insert vtid", (int)eqArgs[7] == 11);
            Expect("eq insert lb", (string)eqArgs[8] == "1");
            Expect("eq insert aname", (string)eqArgs[9] == "固定资产甲");
            Expect("eq insert card", (string)eqArgs[10] == "00001");
            Expect("eq insert name", (string)eqArgs[11] == "设备");
            Expect("eq insert djnum", (int)eqArgs[16] == 2);
            Expect("eq insert synx", (string)eqArgs[17] == "8.5");
            Expect("eq insert zdsj", (string)eqArgs[18] == "12.5");
            CheckEqNumbersAndLocks();
        }

        static void CheckEqNumbersAndLocks()
        {
            ArcReq eq = ArcReq.Parse("create", Body(ArcEq.Name, "ZZ02",
                Fields("name", "设备", "intdjnum", "2.0", "cdefine5", "1e2", "dblzdsj", "1e2", "intsynx", "1.5e1")));
            EqNew info = new EqNew();
            info.Code = eq.Code;
            info.Maker = "张三";
            info.Date = "2026-09-15";
            List<object> args = new List<object>();
            ArcEqSql.BuildInsert(eq, info, args);
            Expect("eq int 2.0", (int)args[8] == 2);
            Expect("eq int 1e2", (int)args[9] == 100);
            Expect("eq dec 1e2", (string)args[10] == "100");
            Expect("eq float 1.5e1", (string)args[11] == "1.5e1");
            Expect("eq lock type", Has(ArcEqSql.TypeSql, "WITH (HOLDLOCK)"));
            Expect("eq lock sta", Has(ArcEqSql.StaSql, "WITH (HOLDLOCK)"));
            Expect("eq lock cards", Has(ArcEqSql.AssetCardsSql, "WITH (HOLDLOCK)"));
            Expect("eq lock asset", Has(ArcEqSql.AssetSql, "WITH (HOLDLOCK)") && Has(ArcEqSql.AssetSql, "ORDER BY sCardID DESC"));
            for (int i = 2; i < ArcEqSql.OptionalRefs.Length; i += 3)
            {
                Expect("eq lock opt " + ArcEqSql.OptionalRefs[i - 2], Has(ArcEqSql.OptionalRefs[i], "WITH (HOLDLOCK)"));
            }
            List<Dictionary<string, object>> one = new List<Dictionary<string, object>>();
            one.Add(Fields("c", "00001"));
            Expect("eq pick one", ArcEqSql.PickCard(one, "A1") == "00001");
            Expect("eq pick none", Status(delegate { ArcEqSql.PickCard(new List<Dictionary<string, object>>(), "A1"); }) == 409);
            one.Add(Fields("c", "00002"));
            Expect("eq pick multi", Status(delegate { ArcEqSql.PickCard(one, "A1"); }) == 409);
        }

        static void CheckGates()
        {
            DateTime login = new DateTime(2026, 9, 15);
            Expect("period ok", FaPeriod.Judge(login, "9", "2026-09-01", PeriodState.Open) == null && FaPeriod.Judge(login, " 9 ", null, PeriodState.Missing) == null);
            Expect("period none", FaPeriod.Judge(login, null, null, PeriodState.Missing).IndexOf("未启用", StringComparison.Ordinal) >= 0);
            Expect("period month", FaPeriod.Judge(login, "8", "2026-08-01", PeriodState.Open).IndexOf("第 8 期", StringComparison.Ordinal) >= 0);
            Expect("period year", FaPeriod.Judge(login, "9", "2025-09-01", PeriodState.Open) != null);
            // 只按登录日期的年月与固定资产当前期间比，请求的账套库年度（year）不参与。
            Expect("period db year", FaPeriod.Judge(new DateTime(2026, 9, 1), "9", "2026-09-01", PeriodState.Open) == null
                && FaPeriod.Of(new DateTime(2026, 9, 1)).Year == 2026);
            Expect("period closed", FaPeriod.Judge(login, "9", "2026-09-01", PeriodState.Closed).IndexOf("已结账", StringComparison.Ordinal) >= 0);
            FaPeriod p = FaPeriod.Of(login);
            Expect("period span", p.First == "2026-09-01" && p.Last == "2026-09-30" && p.Label() == "2026 年第 9 期");
            Expect("undo ok", FaCardSql.UndoRefusal(Undo("2026-09-15", null, "0"), p) == null);
            Expect("undo disposed", FaCardSql.UndoRefusal(Undo("2026-09-15", "2026-09-30", "0"), p) != null);
            FaUndoFacts two = Undo("2026-09-15", null, "0");
            two.Versions = 2;
            Expect("undo versions", FaCardSql.UndoRefusal(two, p) != null
                && FaCardSql.UndoRefusal(Undo("2026-09-15", null, "1"), p) != null);
            Expect("undo period", FaCardSql.UndoRefusal(Undo("2026-08-31", null, "0"), p) != null
                && FaCardSql.UndoRefusal(Undo("2026-10-01", null, "0"), p) != null && FaCardSql.UndoRefusal(Undo(null, null, "0"), p) != null);
            CheckUndoMore(p);
        }

        // 录入方式、制单、本期折旧、资产编号唯一。
        static void CheckUndoMore(FaPeriod p)
        {
            FaUndoFacts f = Undo("2026-09-15", null, "0");
            f.OptType = "3";
            Expect("undo opt", Has(FaCardSql.UndoRefusal(f, p), "不是新增"));
            f.OptType = null;
            Expect("undo opt null", Has(FaCardSql.UndoRefusal(f, p), "不是新增"));
            f = Undo("2026-09-15", null, "0");
            f.Voucher = "1";
            Expect("undo voucher", Has(FaCardSql.UndoRefusal(f, p), "已制单"));
            f.Voucher = "0";
            Expect("undo voucher none", FaCardSql.UndoRefusal(f, p) == null);
            f.OptType = "1";
            Expect("undo original card", FaCardSql.UndoRefusal(f, p) == null);
            f = Undo("2026-09-15", null, "0");
            f.Depr = "1";
            Expect("undo depr", Has(FaCardSql.UndoRefusal(f, p), "已计提折旧"));
            f.Depr = "0";
            Expect("undo depr none", FaCardSql.UndoRefusal(f, p) == null);
            f.SameAsset = "2";
            Expect("undo shared asset", Has(FaCardSql.UndoRefusal(f, p), "其他卡片"));
            f.SameAsset = "1";
            Expect("undo unique asset", FaCardSql.UndoRefusal(f, p) == null);
        }

        static FaUndoFacts Undo(string input, string disposed, string changes)
        {
            FaUndoFacts f = new FaUndoFacts();
            f.Versions = 1;
            f.Input = input;
            f.Disposed = disposed;
            f.Changes = changes;
            f.OptType = "2";
            f.Depr = "0";
            f.SameAsset = "1";
            return f;
        }

        static bool Has(string text, string part)
        {
            return text != null && text.IndexOf(part, StringComparison.Ordinal) >= 0;
        }

        static void CheckWiring()
        {
            Expect("dry fa", DryRunModes.Lookup("archives/create", ArcFa.Name, "", "") == DryRunModes.Rollback
                && DryRunModes.Lookup("archives/delete", ArcFa.Name, "", "") == DryRunModes.Rollback
                && DryRunModes.Lookup("archives/create", ArcEq.Name, "", "") == DryRunModes.Rollback);
            Expect("class fa", WriteClass.Of(Requests.ArcRoot + "create", Body(ArcFa.Name, "1", null)).Type == ArcFa.Name
                && WriteClass.Of(Requests.ArcRoot + "delete", Body(ArcFa.Name, "1", null)).Type == ArcFa.Name
                && WriteClass.Of(Requests.ArcRoot + "create", Body(ArcEq.Name, "1", null)).Type == "archives");
            // 变动单不是单据类型（新增走 fa/changes/create，FaChangeSelfTest）。
            Expect("no change kind", Kinds.Find("fa_change") == null);
            string[] keys = new string[]
            {
                ArcGuard.RuleKey(ArcFa.Name, "create"), ArcGuard.RuleKey(ArcFa.Name, "delete"),
                "archive:" + ArcEq.Name, ArcGuard.RuleKey(ArcEq.Name, "create")
            };
            for (int i = 0; i < keys.Length; i++)
            {
                Expect("perm " + keys[i], PermRegistry.ForKey(keys[i]) != null);
            }
            Expect("perm ids", Array.IndexOf(PermRegistry.ForKey(ArcGuard.RuleKey(ArcFa.Name, "create")).Auths, "FA1502") >= 0);
        }

        static Dictionary<string, object> Card()
        {
            return Fields("name", "测试设备 & 夹具", "type_code", "50", "original_value", "1200.00", "start_date", "2026-08-15",
                "origin_code", "101", "status_code", "1001", "depreciation_method_code", "3", "dept_code", "0101",
                "useful_life_months", 60, "net_salvage_rate", 0.05);
        }

        static Dictionary<string, object> With(Dictionary<string, object> map, string key, object value)
        {
            map[key] = value;
            return map;
        }

        static Dictionary<string, object> Without(Dictionary<string, object> map, string key)
        {
            map.Remove(key);
            return map;
        }

        static ArcReq Arc(string archive, string op, string code, Dictionary<string, object> fields)
        {
            return ArcReq.Parse(op, Body(archive, code, fields));
        }

        static Dictionary<string, object> Body(string archive, string code, Dictionary<string, object> fields)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["archive"] = archive;
            body["code"] = code;
            if (fields != null)
            {
                body["fields"] = fields;
            }
            return body;
        }

        static Dictionary<string, object> Fields(params object[] pairs)
        {
            Dictionary<string, object> map = new Dictionary<string, object>();
            for (int i = 0; i + 1 < pairs.Length; i += 2)
            {
                map[(string)pairs[i]] = pairs[i + 1];
            }
            return map;
        }

        static void Rejected(string name, string archive, string op, string code, Dictionary<string, object> fields, string text)
        {
            try
            {
                Arc(archive, op, code, fields);
            }
            catch (BridgeException ex)
            {
                Expect(name, ex.Status == 400 && (ex.Message ?? "").IndexOf(text, StringComparison.Ordinal) >= 0);
                return;
            }
            throw new InvalidOperationException(name);
        }

        static int Status(Action act)
        {
            try
            {
                act();
            }
            catch (BridgeException ex)
            {
                return ex.Status;
            }
            return 0;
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
