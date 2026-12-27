using System;
using System.Collections.Generic;

namespace U8Co
{
    // 稳定原因码（detail.reason）与当前值（detail.current）及透传的自检（不连库、不建 COM）。
    internal static class ReasonsSelfTest
    {
        const int ModSa = 1;

        public static void Run()
        {
            CheckConstants();
            CheckHelperMethods();
            CheckByLineUnsupported();
            CheckZeroTotal();
            CheckPeriodClosed();
            CheckYearMissing();
            CheckArchiveMissing();
            CheckRouteDocAndConn();
            CheckCurrentValues();
            CheckPassThrough();
        }

        static void CheckConstants()
        {
            Expect("const by_line_unsupported", Reasons.ByLineUnsupported == "by_line_unsupported");
            Expect("const zero_total", Reasons.ZeroTotal == "zero_total");
            Expect("const period_closed", Reasons.PeriodClosed == "period_closed");
            Expect("const year_missing", Reasons.YearMissing == "year_missing");
            Expect("const archive_missing", Reasons.ArchiveMissing == "archive_missing");
            Expect("const route_missing", Reasons.RouteMissing == "route_missing");
            Expect("const document_missing", Reasons.DocumentMissing == "document_missing");
            Expect("const document_unreadable", Reasons.DocumentUnreadable == "document_unreadable");
            Expect("const no_connection", Reasons.NoConnection == "no_connection");
        }

        static void CheckRouteDocAndConn()
        {
            BridgeException route = Reasons.RouteNotFound();
            AssertReason("route shape", route, 404, "not_found", Reasons.RouteMissing);
            Expect("route message", route.Message == "未知路径" && Reasons.HasReason(route));
            BridgeException doc = Reasons.DocumentNotFound("单据不存在");
            AssertReason("doc shape", doc, 404, "not_found", Reasons.DocumentMissing);
            Expect("doc message", doc.Message == "单据不存在");
            AssertReason("unreadable shape", Reasons.DocumentUnreadableError("单据不存在"), 404, "not_found", Reasons.DocumentUnreadable);
            AssertReason("or unreadable missing", Reasons.DocumentOrUnreadable(false, "单据不存在"), 404, "not_found", Reasons.DocumentMissing);
            AssertReason("or unreadable exists", Reasons.DocumentOrUnreadable(true, "单据不存在"), 404, "not_found", Reasons.DocumentUnreadable);
            int probes = 0;
            AssertReason("classify missing",
                Reasons.ClassifyEmptyLoad(new BridgeException(404, "not_found", "单据不存在"), delegate { probes++; return false; }),
                404, "not_found", Reasons.DocumentMissing);
            AssertReason("classify unreadable",
                Reasons.ClassifyEmptyLoad(new BridgeException(404, "not_found", "单据不存在"), delegate { probes++; return true; }),
                404, "not_found", Reasons.DocumentUnreadable);
            BridgeException keep = Reasons.ClassifyEmptyLoad(new BridgeException(503, "com_unavailable", "x"), delegate { probes++; return true; });
            Expect("classify skips non-404", keep.Status == 503 && keep.Detail == null && probes == 2);
            Expect("has reason false", !Reasons.HasReason(new BridgeException(404, "not_found", "x")));
            WorkContext unknownCtx = new WorkContext();
            unknownCtx.Item = new WorkItem();
            unknownCtx.Item.Path = "/u8co/v1/no-such-route";
            AssertReason("dispatch route_missing", Catch(delegate { Dispatch.Handle(unknownCtx); }), 404, "not_found", Reasons.RouteMissing);
            AssertReason("acct get route_missing", Catch(delegate { AccountOpsRoute.ExtractJobId("/bad"); }), 404, "not_found", Reasons.RouteMissing);
            AssertReason("acct post route_missing",
                Catch(delegate { AccountOpsRoute.ParsePost("/bad", new Dictionary<string, object>()); }), 404, "not_found", Reasons.RouteMissing);
            AccConnStore.Clear();
            BridgeException noConn = Catch(delegate { AccConnStore.ResolveSqlClient(new BridgeConfig(), "801"); });
            AssertReason("no_connection", noConn, 503, "unavailable", Reasons.NoConnection);
            CheckUnavailableSerialized(noConn);
        }

        static void CheckUnavailableSerialized(BridgeException noConn)
        {
            Dictionary<string, object> extra = new Dictionary<string, object>();
            extra["reason"] = Reasons.NoConnection;
            extra["secret"] = "drop";
            ApiResult res = ApiResult.From(new BridgeException(503, "unavailable", noConn.Message, null, "先登录").WithDetail(extra));
            Dictionary<string, object> detail = res.Body["detail"] as Dictionary<string, object>;
            Expect("503 body reason only", res.Status == 503 && (string)res.Body["hint"] == "先登录"
                && detail != null && detail.Count == 1 && (string)detail["reason"] == Reasons.NoConnection);
            string wire = new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(res.Body);
            Expect("503 json wire", wire.IndexOf("\"detail\":{\"reason\":\"no_connection\"}", StringComparison.Ordinal) >= 0
                && wire.IndexOf("secret", StringComparison.Ordinal) < 0);
            ApiResult otherReason = ApiResult.From(Reasons.WithReason(new BridgeException(503, "unavailable", "x"), "other"));
            ApiResult otherCode = ApiResult.From(Reasons.WithReason(new BridgeException(503, "busy_timeout", "x"), Reasons.NoConnection));
            Expect("503 drops unknown", !otherReason.Body.ContainsKey("detail") && !otherCode.Body.ContainsKey("detail"));
        }

        static void AssertReason(string name, BridgeException ex, int status, string code, string reason)
        {
            Expect(name, ex != null && ex.Status == status && ex.Code == code && ReasonOf(ex) == reason);
        }

        static void CheckHelperMethods()
        {
            AssertStateReason("state shape", Reasons.State("已结账", Reasons.PeriodClosed), "已结账", Reasons.PeriodClosed);

            Dictionary<string, object> existing = new Dictionary<string, object>();
            existing["keep"] = 42;
            BridgeException with = new BridgeException(422, "login_failed", "原文", "date", "提示").WithDetail(existing);
            Reasons.WithReason(with, Reasons.YearMissing);
            Expect("with status", with.Status == 422);
            Expect("with code", with.Code == "login_failed");
            Expect("with message", with.Message == "原文");
            Expect("with field", with.Field == "date");
            Expect("with hint", with.Hint == "提示");
            Expect("with keeps existing", (int)with.Detail["keep"] == 42);
            Expect("with sets reason", ReasonOf(with) == Reasons.YearMissing);
            Expect("with copies dict", !existing.ContainsKey("reason"));

            Reasons.Require(true, "ok", Reasons.PeriodClosed);
            BridgeException req = Catch(delegate { Reasons.Require(false, "期间已结账", Reasons.PeriodClosed); });
            AssertStateReason("require throws", req, "期间已结账", Reasons.PeriodClosed);

            BridgeException cur = Reasons.Current("不符", "person", "P900001");
            AssertStateCurrent("current helper", cur, "不符", "person", "P900001");

            BridgeException pref = Reasons.State("已结账", Reasons.PeriodClosed).WithField("date").WithHint("换期间");
            BridgeException prefixed = pref.WithPrefix("第 1 项：");
            Expect("prefix keep meta", prefixed.Status == 409 && prefixed.Code == "state_mismatch"
                && prefixed.Field == "date" && prefixed.Hint == "换期间" && prefixed.Message == "第 1 项：已结账");
            Expect("prefix keep detail", ReasonOf(prefixed) == Reasons.PeriodClosed && !ReferenceEquals(pref.Detail, prefixed.Detail));

            BridgeException arcDefault = Reasons.ArchiveNotFound();
            Expect("archive default status", arcDefault.Status == 404 && arcDefault.Code == "not_found");
            Expect("archive default msg", arcDefault.Message == "档案不存在");
            Expect("archive default reason", ReasonOf(arcDefault) == Reasons.ArchiveMissing);

            BridgeException arcCustom = Reasons.ArchiveNotFound("客户 C900001 不存在");
            Expect("archive custom status", arcCustom.Status == 404 && arcCustom.Code == "not_found");
            Expect("archive custom msg", arcCustom.Message == "客户 C900001 不存在");
            Expect("archive custom reason", ReasonOf(arcCustom) == Reasons.ArchiveMissing);
        }

        static void CheckByLineUnsupported()
        {
            WriteoffTarget target = new WriteoffTarget();
            target.Kind = WriteoffKind.Of("sale_invoice");
            target.Code = "FP001";
            target.Amount = 5m;
            target.Before = 30m;
            target.LineBefore = new SortedDictionary<int, decimal>();
            target.LineBefore[11] = 10m;
            target.LineBefore[12] = 20m;
            WriteoffDocAsk doc = new WriteoffDocAsk();
            doc.Amount = 5m;
            doc.Lines[12] = 5m;

            BridgeException ex = Catch(delegate { ArapWriteoffMerge.Shape(target, doc, false); });
            AssertStateReason("by_line_unsupported", ex, ArapWriteoffMerge.NoLineMode, Reasons.ByLineUnsupported);
        }

        static void CheckZeroTotal()
        {
            BridgeException empty = Catch(delegate { ArapVoucherPlan.Order(new List<VoucherRow>()); });
            AssertStateReason("voucher plan order zero", empty, "发票合计为 0，无需制单", Reasons.ZeroTotal);

            VoucherRow zeroRow = new VoucherRow();
            zeroRow.Line = new GlLine();
            BridgeException bal = Catch(delegate { ArapVoucherPlan.Balance(new List<VoucherRow>(new VoucherRow[] { zeroRow })); });
            AssertStateReason("voucher plan balance zero", bal, "发票合计为 0，无需制单", Reasons.ZeroTotal);

            ZdLineInfo zdZero = new ZdLineInfo();
            zdZero.Line = new GlLine();
            BridgeException zd = Catch(delegate { ArapZdNorm.CheckBalance(new List<ZdLineInfo>(new ZdLineInfo[] { zdZero })); });
            AssertStateReason("zd norm zero", zd, "凭证合计为 0，无需制单", Reasons.ZeroTotal);
        }

        static void CheckPeriodClosed()
        {
            int[] iaClosed = new int[] { 50003, 50020, 50030, 50040, 50051 };
            for (int i = 0; i < iaClosed.Length; i++)
            {
                BridgeException ex = IaRun.Refusal(iaClosed[i], "closed", null);
                Expect("ia closed " + iaClosed[i], ex.Status == 409 && ex.Code == "state_mismatch"
                    && ReasonOf(ex) == Reasons.PeriodClosed);
            }
            Expect("ia unclosed prev no reason", ReasonOf(IaRun.Refusal(50041, "prev: 2026-01", null)) == null);
            Expect("ia u8_rejected no reason", ReasonOf(IaRun.Refusal(50000, "p: x", null)) == null);

            Expect("opening ia 50115", ReasonOf(OpeningIa.Refusal(50115)) == Reasons.PeriodClosed);
            Expect("opening ia 50114", ReasonOf(OpeningIa.Refusal(50114)) == null);

            Expect("arap bad 50102", ReasonOf(ArapBad.Refused(Refusal(50102, "closed"), null)) == Reasons.PeriodClosed);
            Expect("arap bad 50103", ReasonOf(ArapBad.Refused(Refusal(50103, "changed"), null)) == null);
            Expect("arap prov 50161", ReasonOf(ArapBadProvisionSql.Refused(Refusal(50161, "closed"), 2026, 3)) == Reasons.PeriodClosed);
            Expect("arap prov 50166", ReasonOf(ArapBadProvisionSql.Refused(Refusal(50166, "zero"), 2026, 3)) == null);
            Expect("arap exgain 50020", ReasonOf(ArapExGainSql.Refused(Refusal(50020, "closed"))) == Reasons.PeriodClosed);
            Expect("arap exgain 50035", ReasonOf(ArapExGainSql.Refused(Refusal(50035, "closed"))) == Reasons.PeriodClosed);
            Expect("arap exgain 50022", ReasonOf(ArapExGainSql.Refused(Refusal(50022, "rate"))) == null);
            Expect("arap cancel bad 50141", ReasonOf(ArapProcCancelBadSql.Refused(Refusal(50141, "closed"), "1")) == Reasons.PeriodClosed);
            Expect("arap cancel bad 50142", ReasonOf(ArapProcCancelBadSql.Refused(Refusal(50142, "para"), "1")) == null);

            CheckPeriodClosedPureGates();
        }

        static ScriptRefusal Refusal(int number, string text)
        {
            return new ScriptRefusal(number, text, null);
        }

        static void CheckPeriodClosedPureGates()
        {
            OpeningFlags postClosed = new OpeningFlags();
            postClosed.HasZero = true;
            postClosed.Zero = false;
            postClosed.ClosedFromStart = true;
            Expect("opening post closed", OpeningPost.IsClosedRefusal(true, postClosed));
            Expect("opening unpost not posted", !OpeningPost.IsClosedRefusal(false, postClosed));

            DateTime day = new DateTime(2026, 5, 10);
            Expect("fa period closed", FaPeriod.IsClosedRefusal(day, "5", "2026-05-01", PeriodState.Closed));
            Expect("fa period wrong month", !FaPeriod.IsClosedRefusal(day, "6", "2026-06-01", PeriodState.Closed));
            Expect("fa period open", !FaPeriod.IsClosedRefusal(day, "5", "2026-05-01", PeriodState.Open));

            List<int[]> rows = new List<int[]>();
            rows.Add(new int[] { 2026, 1, 1, 1, 1, 0, 0, 0, 0 });
            rows.Add(new int[] { 2026, 2, 1, 0, 0, 0, 0, 0, 0 });
            PeriodMend mend = PeriodMend.From(rows);
            bool[] started = new bool[] { true, true, true, false, false, false, false };
            Expect("period close already", PeriodGate.IsClosedCause(mend, PeriodModules.Pu, 2026, 1, started, true));
            Expect("period close open", !PeriodGate.IsClosedCause(mend, ModSa, 2026, 2, started, true));
            Expect("period reopen later", PeriodGate.IsClosedCause(mend, PeriodModules.Pu, 2026, 1, started, false));
            Expect("period reopen dependent", PeriodGate.IsClosedCause(mend, ModSa, 2026, 1, started, false));
            Expect("period reopen open", !PeriodGate.IsClosedCause(mend, ModSa, 2026, 2, started, false));

            CheckGlPostAndIaClosed();
        }

        static void CheckGlPostAndIaClosed()
        {
            BridgeException postClosed = GlPostCheck.PeriodRefusal(2026, 2, 3, PeriodState.Closed);
            AssertStateReason("gl post closed", postClosed, "该期间总账已结账", Reasons.PeriodClosed);
            BridgeException postMissingBefore = GlPostCheck.PeriodRefusal(2026, 2, 3, PeriodState.Missing);
            Expect("gl post missing before first", postMissingBefore != null && postMissingBefore.Status == 409
                && postMissingBefore.Message == "该期间总账已结账" && postMissingBefore.Detail == null);
            BridgeException postMissingAll = GlPostCheck.PeriodRefusal(2026, 2, null, PeriodState.Missing);
            Expect("gl post missing all", postMissingAll != null && postMissingAll.Status == 409
                && postMissingAll.Message == "总账没有 2026 年第 2 期" && postMissingAll.Detail == null);
            BridgeException postClosedAll = GlPostCheck.PeriodRefusal(2026, 2, null, PeriodState.Closed);
            AssertStateReason("gl post closed all", postClosedAll, "该期间总账已结账", Reasons.PeriodClosed);

            IaBill b1 = MakeSkippedIaBill("08", 1, "已结账", Reasons.PeriodClosed);
            IaBill b2 = MakeSkippedIaBill("09", 2, "单据：已结账", Reasons.PeriodClosed);
            BridgeException iaAllClosed = IaVoucherLoad.EmptyRefusal(new List<IaBill>(new IaBill[] { b1, b2 }));
            Expect("ia all closed reason", iaAllClosed.Status == 409 && ReasonOf(iaAllClosed) == Reasons.PeriodClosed);
            IaBill b3 = MakeSkippedIaBill("01", 3, "未算成本", "");
            BridgeException iaMixed = IaVoucherLoad.EmptyRefusal(new List<IaBill>(new IaBill[] { b1, b3 }));
            Expect("ia mixed no reason", iaMixed.Status == 409 && iaMixed.Detail == null);
            BridgeException iaEmpty = IaVoucherLoad.EmptyRefusal(new List<IaBill>());
            Expect("ia empty no reason", iaEmpty.Status == 409 && iaEmpty.Detail == null);
        }

        static IaBill MakeSkippedIaBill(string typeCode, int id, string skip, string reason)
        {
            IaBill bill = new IaBill();
            bill.Type = IaType.Find(typeCode);
            bill.Id = id;
            bill.Code = "RK00" + id.ToString();
            bill.Skip = skip;
            bill.SkipReason = reason;
            return bill;
        }

        static void CheckYearMissing()
        {
            Expect("decide no period rows", !LoginYearCheck.Decide(0, 0, 0));
            Expect("decide missing year", LoginYearCheck.Decide(24, 0, 0));
            Expect("decide incomplete year", !LoginYearCheck.Decide(11, 0, 11));
            Expect("decide date covered", !LoginYearCheck.Decide(24, 1, 12));
            Expect("decide non-calendar covered", !LoginYearCheck.Decide(24, 1, 0));

            Expect("seed prefers own", LoginYearCheck.SelectSeed("own", "sql") == "own");
            Expect("seed falls back to sql", LoginYearCheck.SelectSeed(null, "sql") == "sql");
            Expect("seed none", LoginYearCheck.SelectSeed(null, null) == null);
            AccConnStore.Clear();
            try
            {
                AccConnStore.Note("802", "Provider=SQLOLEDB;Data Source=192.0.2.2;Initial Catalog=UFDATA_802_2024;User ID=u8;Password=p");
                Expect("seed never uses AnyCached", LoginYearCheck.SelectSeed(AccConnStore.Cached("801"), null) == null);
            }
            finally
            {
                AccConnStore.Clear();
            }

            string conn = LoginYearCheck.ShortSqlClient("Provider=SQLOLEDB;Data Source=192.0.2.1;Initial Catalog=UFDATA_801_2024;User ID=u8;Password=p");
            Expect("short sql db", conn.IndexOf("UFSystem", StringComparison.OrdinalIgnoreCase) >= 0);
            Expect("short sql timeout 1s", conn.IndexOf("Connect Timeout=1", StringComparison.OrdinalIgnoreCase) >= 0);
            Expect("deadline remaining 0ms", LoginYearCheck.RemainingTimeoutSeconds(0) == 1);
            Expect("deadline remaining 1000ms", LoginYearCheck.RemainingTimeoutSeconds(1000) == 1);
            Expect("deadline remaining 1001ms", LoginYearCheck.RemainingTimeoutSeconds(1001) == 0);
            Expect("deadline remaining 2000ms", LoginYearCheck.RemainingTimeoutSeconds(2000) == 0);

            CheckLoginEnrichHooks();
            CheckOpenReleasesBeforeEnrich();
        }

        static void CheckLoginEnrichHooks()
        {
            U8Open ask = new U8Open();
            ask.Acc = "801";
            ask.Year = "2024";
            ask.Date = "2027-01-15";
            int calls = 0;
            try
            {
                LoginYearCheck.ProbeHook = delegate { calls++; return true; };
                BridgeException missing = U8Session.EnrichLoginFailure(new BridgeConfig(), ask,
                    new BridgeException(422, "login_failed", "账套年度不存在"));
                Expect("enrich status", missing.Status == 422 && missing.Code == "login_failed" && missing.Message == "账套年度不存在");
                Expect("enrich reason", ReasonOf(missing) == Reasons.YearMissing && calls == 1);

                BridgeException transient = U8Session.EnrichLoginFailure(new BridgeConfig(), ask,
                    LicenseRetry.StateError());
                Expect("enrich skips transient", transient.Detail == null && calls == 1);

                BridgeException full = U8Session.EnrichLoginFailure(new BridgeConfig(), ask,
                    new BridgeException(503, LicenseRetry.FullCode, "已饱和"));
                Expect("enrich skips license_full", full.Detail == null && calls == 1);

                LoginYearCheck.ProbeHook = delegate { calls++; return false; };
                BridgeException wrongPwd = U8Session.EnrichLoginFailure(new BridgeConfig(), ask,
                    new BridgeException(422, "login_failed", "口令不正确"));
                Expect("enrich wrong password", wrongPwd.Detail == null && calls == 2);

                LoginYearCheck.ProbeHook = delegate { calls++; throw new InvalidOperationException("boom"); };
                BridgeException err = U8Session.EnrichLoginFailure(new BridgeConfig(), ask,
                    new BridgeException(422, "login_failed", "失败"));
                Expect("enrich swallows probe error", err.Detail == null && calls == 3);
            }
            finally
            {
                LoginYearCheck.ProbeHook = null;
            }
        }

        static void CheckOpenReleasesBeforeEnrich()
        {
            U8Open ask = new U8Open { SubId = "SA", Acc = "801", Year = "2024", User = "op001", Date = "2027-01-15" };
            Func<BridgeConfig, U8Open, string, U8Session> savedOnce = U8Session.Once;
            int liveDuringProbe = -1;
            int openingDuringProbe = -1;
            LicenseHold.ResetForTest();
            WedgedLogin.Reset(2);
            try
            {
                U8Session.Once = delegate { throw new BridgeException(422, "login_failed", "账套年度不存在"); };
                LoginYearCheck.ProbeHook = delegate
                {
                    liveDuringProbe = LicenseHold.Live;
                    openingDuringProbe = WedgedLogin.OpeningCount(OperatorPin.Norm("op001"));
                    return true;
                };
                BridgeException ex = Catch(delegate { U8Session.Open(new BridgeConfig(), ask); });
                Expect("open enrich reason", ex != null && ex.Status == 422 && ReasonOf(ex) == Reasons.YearMissing);
                Expect("open releases license before enrich", liveDuringProbe == 0);
                Expect("open releases wedged before enrich", openingDuringProbe == 0);
            }
            finally
            {
                U8Session.Once = savedOnce;
                LoginYearCheck.ProbeHook = null;
                LicenseHold.ResetForTest();
                WedgedLogin.Reset(2);
            }
        }

        static void CheckArchiveMissing()
        {
            BridgeException ex = Reasons.ArchiveNotFound();
            ApiResult res = ApiResult.From(ex);
            Dictionary<string, object> detail = res.Body["detail"] as Dictionary<string, object>;
            Expect("archive 404 status", res.Status == 404);
            Expect("archive 404 code", (string)res.Body["code"] == "not_found");
            Expect("archive 404 msg", (string)res.Body["message"] == "档案不存在");
            Expect("archive 404 reason", detail != null && (string)detail["reason"] == Reasons.ArchiveMissing);

            BridgeException docMissing = new BridgeException(404, "not_found", "单据不存在");
            ApiResult docRes = ApiResult.From(docMissing);
            Expect("doc 404 no detail", docRes.Status == 404 && !docRes.Body.ContainsKey("detail"));

            BridgeException composed = Reasons.ArchiveNotFound("档案不存在").WithCompose(1, "archives/get", true);
            ApiResult compRes = ApiResult.From(composed);
            Dictionary<string, object> compDetail = compRes.Body["detail"] as Dictionary<string, object>;
            Expect("archive compose 404", compRes.Status == 404 && compDetail != null
                && (string)compDetail["reason"] == Reasons.ArchiveMissing);
        }

        static void CheckCurrentValues()
        {
            ArcPersonAsk personAsk = new ArcPersonAsk();
            personAsk.HasExpect = true;
            personAsk.Expect = "P900001";
            ArcPersonSnap personSnap = new ArcPersonSnap();
            personSnap.Person = "P900002";
            BridgeException personEx = Catch(delegate { ArcPersonSql.Gate(personAsk, personSnap); });
            AssertStateCurrent("person current", personEx, "当前专管业务员是P900002", "person", "P900002");

            CheckAddrCurrent();
            CheckHeadFixCurrent();
        }

        static void CheckAddrCurrent()
        {
            ArcCusAddrRow addrRow = new ArcCusAddrRow { Code = "01", Name = "原地址", Unit = "原单位", Default = true };
            List<ArcCusAddrRow> addrRows = new List<ArcCusAddrRow>(new ArcCusAddrRow[] { addrRow });

            ArcCusAddrAsk addrAsk = new ArcCusAddrAsk
            {
                Address = "01",
                Name = "新地址",
                ExpName = "错地址",
                Unit = "新单位",
                ExpUnit = "原单位"
            };
            AssertOnlyCurrent("addr update", Catch(delegate { ArcCusAddrPlanner.Make(addrAsk, addrRows); }), "name", "原地址");

            ArcCusAddrRowsAsk delAsk = new ArcCusAddrRowsAsk { Address = "01", ExpName = "错地址", ExpUnit = "原单位", ExpDefault = true };
            AssertOnlyCurrent("addr delete", Catch(delegate { ArcCusAddrRowsPlanner.MakeDelete(delAsk, addrRows); }), "name", "原地址");
        }

        static void CheckHeadFixCurrent()
        {
            HeadFixAsk ask = new HeadFixAsk();
            HeadFixField addr = new HeadFixField { Key = VoucherHeadFix.AddrKey, Column = "caddcode", Expect = "01", New = "02" };
            HeadFixField f = new HeadFixField { Key = VoucherHeadFix.PersonKey, Column = "cPersonCode", Expect = "P900001", New = "P900002" };
            ask.Fields.Add(addr);
            ask.Fields.Add(f);
            Dictionary<string, object> head = new Dictionary<string, object>();
            head["caddcode"] = "01";
            head["cPersonCode"] = "P900011";
            AssertOnlyCurrent("head_fix fill", Catch(delegate { VoucherHeadFixSql.Fill(ask, head); }),
                VoucherHeadFix.PersonKey, "P900011");

            ask.Fields.Remove(addr);
            ask.HasUndo = true;
            Dictionary<string, List<int>> tables = new Dictionary<string, List<int>>();
            tables["rdrecord32"] = new List<int>(new int[] { 101 });
            ask.Undo[VoucherHeadFix.PersonKey] = tables;
            f.Old = "P900002";
            f.New = "P900001";
            FakeHeadFixSource src = new FakeHeadFixSource("P900012");
            BridgeException undoEx = Catch(delegate { HeadFixUndo.Build(ask, ask.Fields, src); });
            Expect("head_fix undo msg", undoEx != null && undoEx.Message.IndexOf("当前是 P900012", StringComparison.Ordinal) >= 0);
            AssertOnlyCurrent("head_fix undo", undoEx, VoucherHeadFix.PersonKey, "P900012");
        }

        static void AssertOnlyCurrent(string name, BridgeException ex, string key, string value)
        {
            Expect(name + " status", ex != null && ex.Status == 409 && ex.Code == "state_mismatch");
            Dictionary<string, object> cur = CurrentOf(ex);
            Expect(name + " only mismatch", cur != null && cur.Count == 1 && (string)cur[key] == value);
        }

        static void CheckPassThrough()
        {
            BridgeException login = Reasons.WithReason(new BridgeException(422, "login_failed", "年度不存在"), Reasons.YearMissing);
            ApiResult loginRes = ApiResult.From(login);
            Dictionary<string, object> loginDetail = loginRes.Body["detail"] as Dictionary<string, object>;
            Expect("api result 422 status", loginRes.Status == 422);
            Expect("api result 422 reason", loginDetail != null && (string)loginDetail["reason"] == Reasons.YearMissing);

            BridgeException idem = Catch(delegate { IdemLogin.Check(loginRes); });
            Expect("idem login status", idem != null && idem.Status == 422 && idem.Code == "login_failed");
            Expect("idem login msg", idem.Message == "年度不存在");
            Expect("idem login reason", ReasonOf(idem) == Reasons.YearMissing);

            BridgeException composed = Reasons.State(ArapWriteoffMerge.NoLineMode, Reasons.ByLineUnsupported)
                .WithCompose(0, "arap/writeoff", true);
            ApiResult compRes = ApiResult.From(composed);
            Dictionary<string, object> compDetail = compRes.Body["detail"] as Dictionary<string, object>;
            Expect("compose status", compRes.Status == 409 && (int)compRes.Body["step"] == 0);
            Expect("compose rolled_back", (bool)compRes.Body["rolled_back"]);
            Expect("compose reason", compDetail != null && (string)compDetail["reason"] == Reasons.ByLineUnsupported);

            BridgeException redoWrapped = ArapVoucherRedoFix.WrapVoucherError(
                Reasons.State("此凭证所在期间已结账，不能修改", Reasons.PeriodClosed));
            Expect("redo fix keeps reason", redoWrapped.Status == 409 && redoWrapped.Code == "state_mismatch"
                && ReasonOf(redoWrapped) == Reasons.PeriodClosed
                && redoWrapped.Message.IndexOf("上次凭证重做未完成", StringComparison.Ordinal) == 0);
        }

        static void AssertStateReason(string name, BridgeException ex, string message, string reason)
        {
            Expect(name + " status", ex != null && ex.Status == 409 && ex.Code == "state_mismatch");
            Expect(name + " msg", ex.Message == message);
            Expect(name + " reason", ReasonOf(ex) == reason);
        }

        static void AssertStateCurrent(string name, BridgeException ex, string message, string key, string value)
        {
            Expect(name + " status", ex != null && ex.Status == 409 && ex.Code == "state_mismatch");
            Expect(name + " msg", ex.Message == message);
            Dictionary<string, object> cur = CurrentOf(ex);
            Expect(name + " current", cur != null && (string)cur[key] == value);
        }

        sealed class FakeHeadFixSource : IHeadFixSource
        {
            readonly string _person;

            public FakeHeadFixSource(string person)
            {
                _person = person;
            }

            public HeadFixDoc Doc(string table, int id)
            {
                HeadFixDoc doc = new HeadFixDoc();
                doc.Table = table;
                doc.Id = id;
                doc.Code = "DEMO-001";
                doc.Values[VoucherHeadFix.PersonKey] = _person;
                return doc;
            }

            public HeadFixArRow Ar(int autoId)
            {
                return null;
            }
        }

        static string ReasonOf(BridgeException ex)
        {
            object value;
            return ex != null && ex.Detail != null && ex.Detail.TryGetValue("reason", out value) ? value as string : null;
        }

        static Dictionary<string, object> CurrentOf(BridgeException ex)
        {
            object value;
            return ex != null && ex.Detail != null && ex.Detail.TryGetValue("current", out value)
                ? value as Dictionary<string, object>
                : null;
        }

        static BridgeException Catch(Action fn)
        {
            try
            {
                fn();
                return null;
            }
            catch (BridgeException ex)
            {
                return ex;
            }
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("ReasonsSelfTest: " + name);
            }
        }
    }
}
