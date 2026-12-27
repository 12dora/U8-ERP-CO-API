using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的存货核算 U8 组件前向路径（IaU8Stage / IaU8Engine / IaU8Close / SigTableIa）：
    // 表头去重与无成本跳过、核算选项与空计价方式校验、直接供应与未审核预检、ca_tmpresult2 安全错误/告警映射、
    // DoActionT10 安全映射、嵌套登录年度、跨年 12 月次期、through 顺序闸门、meta 预演说明与签名表。
    internal static class IaU8SelfTest
    {
        public static void Run()
        {
            CheckSelectHeaders();
            CheckHelpers();
            CheckTmpErrors();
            CheckCombineError();
            CheckRpaMap();
            CheckRpaLoginAndNext();
            CheckRpaPartitionAndOrder();
            CheckUndoWording();
            CheckMetaAndIdem();
            CheckSigTable();
        }

        static void CheckSelectHeaders()
        {
            List<IaStageLine> lines = new List<IaStageLine>();
            lines.Add(Line(101, "08", "05", "A01", true, false));
            lines.Add(Line(101, "08", "05", "A02", true, false));
            lines.Add(Line(102, "09", "05", "A01", false, true));
            lines.Add(Line(103, "09", "05", "U99", false, true));
            int staged;
            List<IaStageHeader> all = IaU8Stage.SelectHeaders(lines, null, out staged);
            Expect("ia u8 stage all", all.Count == 3 && staged == 4 && all[0].Lines == 2 && all[1].Id == 102);

            HashSet<string> skip = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            skip.Add(IaU8Stage.Key("05", "U99"));
            List<IaStageHeader> kept = IaU8Stage.SelectHeaders(lines, skip, out staged);
            Expect("ia u8 stage skip wh", kept.Count == 2 && staged == 3 && kept[0].Id == 101 && kept[1].Id == 102);

            HashSet<string> skipTwo = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            skipTwo.Add(IaU8Stage.Key("05", "A02"));
            List<IaStageHeader> whole = IaU8Stage.SelectHeaders(lines, skipTwo, out staged);
            Expect("ia u8 stage skip whole header", whole.Count == 2 && staged == 2 && whole[0].Id == 102);

            List<IaStageHeader> empty = IaU8Stage.SelectHeaders(null, null, out staged);
            Expect("ia u8 stage empty", empty.Count == 0 && staged == 0);
        }

        static void CheckHelpers()
        {
            Expect("ia u8 opts ok", IaU8Stage.UnsupportedOptions("按仓库核算", "单到回冲", "发出商品", null, null) == null
                && IaU8Stage.UnsupportedOptions("按仓库核算", "月初回冲", "销售出库单", "", "") == null
                && IaU8Stage.UnsupportedOptions("", "", "", null, null) == null);
            string badInvVs = IaU8Stage.UnsupportedOptions("按存货核算", "单到回冲", "发出商品", null, null);
            Expect("ia u8 byinv refused", Has(badInvVs, "按存货核算") && Has(badInvVs, "（该方式尚未实测）"));
            string badSale = IaU8Stage.UnsupportedOptions("按仓库核算", "单到回冲", "销售发票", null, null);
            Expect("ia u8 sale refused", Has(badSale, "销售发票") && Has(badSale, "（该方式尚未实测）"));
            string badVs = IaU8Stage.UnsupportedOptions("按部门核算", "单到回冲", "发出商品", null, null);
            Expect("ia u8 vs refused", Has(badVs, "按部门核算") && Has(badVs, "（该方式尚未实测）"));
            string badEst = IaU8Stage.UnsupportedOptions("按仓库核算", "单到补差", "发出商品", null, null);
            Expect("ia u8 est refused", Has(badEst, "单到补差") && Has(badEst, "（该方式尚未实测）"));
            string badStyle = IaU8Stage.UnsupportedOptions("按仓库核算", "单到回冲", "发出商品", "计划价法", null);
            Expect("ia u8 style refused", Has(badStyle, "计划价法") && Has(badStyle, "（该方式尚未实测）"));
            string emptyWh = IaU8Stage.UnsupportedOptions("按仓库核算", "单到回冲", "发出商品", null, "05");
            Expect("ia u8 empty wh refused", Has(emptyWh, "仓库 05") && Has(emptyWh, "未设置计价方式"));
            CheckDirectAndVerified();
        }

        static void CheckDirectAndVerified()
        {
            List<IaStageLine> lines = new List<IaStageLine>();
            lines.Add(Line(1, "11", "05", "A01", false, true));
            Expect("ia u8 ds false", !IaU8Stage.HasDirectSupply(lines) && !IaU8Stage.HasDirectSupply(null));
            lines[0].DirectSupply = true;
            Expect("ia u8 ds true", IaU8Stage.HasDirectSupply(lines));

            Dictionary<string, object> opts = new Dictionary<string, object>();
            opts["chk"] = "True";
            opts["stSd"] = "2024-01-01";
            Expect("ia u8 req verified true", IaU8Stage.RequiresVerified(opts));
            opts["chk"] = "False";
            Expect("ia u8 req verified false", !IaU8Stage.RequiresVerified(opts));
            opts["chk"] = "True";
            opts["stSd"] = "";
            Expect("ia u8 req verified no st", !IaU8Stage.RequiresVerified(opts));
        }

        static void CheckTmpErrors()
        {
            IaTmpParsed empty = IaU8Stage.ParseTmpRows(null);
            Expect("ia u8 tmp empty", empty.Error == null && empty.Warnings.Count == 0);
            List<Dictionary<string, object>> rows = new List<Dictionary<string, object>>();
            rows.Add(TmpRow("U8.IA.Convolution.004", "0", "", ""));
            IaTmpParsed p = IaU8Stage.ParseTmpRows(rows);
            Expect("ia u8 tmp 004", Has(p.Error, "cZero") && Has(p.Error, "手工输入") && p.Warnings.Count == 0);
            CheckTmpSafeAndWarnings();
        }

        static void CheckTmpSafeAndWarnings()
        {
            List<Dictionary<string, object>> rows = new List<Dictionary<string, object>>();
            rows.Add(TmpRow("U8.IA.Convolution.030", "1", "某客户单据@DOC-0001@", ""));
            IaTmpParsed p = IaU8Stage.ParseTmpRows(rows);
            Expect("ia u8 tmp 030 safe", Has(p.Error, "未审核单据") && Has(p.Error, "DOC-0001"));
            Expect("ia u8 tmp 030 no leak", !Has(p.Error, "某客户单据") && Has(p.AuditRaw, "某客户单据"));

            rows.Clear();
            rows.Add(TmpRow("存货 某敏感名称 校验失败", "0", "某仓库名@0501@", "0501"));
            rows.Add(TmpRow("U8.IA.Convolution.013", "2", "05@0502@", "0502"));
            p = IaU8Stage.ParseTmpRows(rows);
            Expect("ia u8 tmp unknown safe", Has(p.Error, "存货核算校验未通过") && Has(p.Error, "0501"));
            Expect("ia u8 tmp unknown no leak", !Has(p.Error, "某敏感名称") && !Has(p.Error, "某仓库名"));
            Expect("ia u8 tmp warn level2", p.Warnings.Count == 1 && Has(p.Warnings[0], "05 0502"));

            IaAsk post = IaReq.Parse(IaReq.PostPath, Body(2026, 9, "post"));
            IaEngineOut outObj = new IaEngineOut();
            outObj.Warnings = p.Warnings;
            Dictionary<string, object> body = IaU8Engine.AttachWarnings(IaRun.Body(post, new Dictionary<string, object>()), outObj);
            List<string> gotWarn = body["warnings"] as List<string>;
            Expect("ia u8 body warnings", gotWarn != null && gotWarn.Count == 1);
        }

        static void CheckCombineError()
        {
            Expect("ia u8 combine ok", IaU8Engine.CombineError(null, "", true, "P") == null);
            Expect("ia u8 combine false", Has(IaU8Engine.CombineError(null, "", false, "P"), "P 返回失败"));
            string m = IaU8Engine.CombineError(null, "站点 WORKSTATION-01 操作员 张三 正在运行", true, "P");
            Expect("ia u8 combine mutex safe", m == IaU8Engine.MutexBusyText && !Has(m, "张三"));
            Expect("ia u8 combine both", IaU8Engine.CombineError("行错", "互斥", false, "P") == "行错；" + IaU8Engine.MutexBusyText);
        }

        static void CheckRpaMap()
        {
            Expect("ia rpa flag parse", IaU8Close.ParseFlag("0") == 0 && IaU8Close.ParseFlag("1") == 1
                && IaU8Close.ParseFlag(null) == -1 && IaU8Close.ParseFlag("") == -1 && IaU8Close.ParseFlag("2") == -1);
            CheckRpaBefore();
            CheckRpaInvoke();
            CheckRpaReadRow();
            IaRpaReply ok = IaU8Close.MapResult("<result><code>00</code><msgdata><ctext>月结成功。</ctext></msgdata></result>", 1, false);
            Expect("ia rpa ok", ok.Ok && ok.Status == 200);
            IaRpaReply okEn = IaU8Close.MapResult("<result><code>00</code><msgdata><ctext>Month-end close succeeded</ctext></msgdata></result>", 1, false);
            Expect("ia rpa ok other lang", okEn.Ok && okEn.Status == 200 && okEn.AuditRaw == "Month-end close succeeded");
            IaRpaReply okAfterThrow = IaU8Close.MapResult("", 1, false);
            Expect("ia rpa ok after throw", okAfterThrow.Ok && okAfterThrow.Status == 200);
            ExpectRpaFail("unended", IaU8Close.MapResult("<result><msgdata><ctext>检测到您本期间有未期末处理的记录</ctext></msgdata></result>", 0, true),
                409, "state_mismatch", IaU8Close.UnendedText, "");
            ExpectRpaFail("unended other lang", IaU8Close.MapResult("<result><msgdata><ctext>Period-end processing not completed</ctext></msgdata></result>", 0, true),
                409, "state_mismatch", IaU8Close.UnendedText, "Period-end");
            ExpectRpaFail("unended after throw", IaU8Close.MapResult("", 0, true),
                409, "state_mismatch", IaU8Close.UnendedText, "");
            ExpectRpaFail("false ok text still open", IaU8Close.MapResult("<result><msgdata><ctext>月结成功。</ctext></msgdata></result>", 0, false),
                409, "u8_rejected", IaU8Close.GenericRejectText, "");
            ExpectRpaFail("bad cond other lang", IaU8Close.MapResult("<result><msgdata><ctext>ItemSecret failed close check</ctext></msgdata></result>", 0, false),
                409, "u8_rejected", IaU8Close.GenericRejectText, "ItemSecret");
            ExpectRpaFail("other", IaU8Close.MapResult("<result><msg>含敏感词的未知错误</msg></result>", 0, false),
                409, "u8_rejected", IaU8Close.GenericRejectText, "敏感词");
            ExpectRpaFail("throw still open", IaU8Close.MapResult("", 0, false),
                409, "u8_rejected", IaU8Close.GenericRejectText, "");
            ExpectRpaFail("after unreadable", IaU8Close.MapResult("<result><msgdata><ctext>月结成功。</ctext></msgdata></result>", -1, false),
                504, "outcome_unknown", IaU8Close.UnknownText, "");
            ExpectRpaFail("after invalid", IaU8Close.MapResult("<result><msgdata><ctext>ok</ctext></msgdata></result>", 2, false),
                504, "outcome_unknown", IaU8Close.UnknownText, "");
        }

        static void CheckRpaBefore()
        {
            Expect("ia rpa before open", IaU8Close.CheckBefore(0, 2026, 9) == null);
            BridgeException closed = IaU8Close.CheckBefore(1, 2026, 9);
            Expect("ia rpa before closed status", closed != null && closed.Status == 409 && closed.Code == "state_mismatch");
            Expect("ia rpa before closed msg", Has(closed.Message, PeriodGate.AlreadyClosedText));
            Expect("ia rpa before closed reason", (string)closed.Detail[Reasons.ReasonKey] == Reasons.PeriodClosed);
            BridgeException missing = IaU8Close.CheckBefore(-1, 2026, 9);
            Expect("ia rpa before missing status", missing != null && missing.Status == 409 && missing.Code == "state_mismatch");
            Expect("ia rpa before missing msg", Has(missing.Message, PeriodGate.MissingText(2026, 9)) && !Reasons.HasReason(missing));
        }

        static void CheckRpaInvoke()
        {
            string err;
            Expect("ia rpa invoke ok", IaU8Close.InvokeSafe(delegate { return "<ok/>"; }, out err) == "<ok/>" && err == "");
            string got = IaU8Close.InvokeSafe(delegate { throw new InvalidOperationException("COM fault\nsecond line"); }, out err);
            Expect("ia rpa invoke caught", got == "" && err == "COM fault");
        }

        static void CheckRpaReadRow()
        {
            Dictionary<string, object> counts;
            Expect("ia rpa read null", IaU8Close.ParseReadRow(null, out counts) == -1 && counts == null);
            Dictionary<string, object> openRow = new Dictionary<string, object>();
            openRow["flag"] = "0";
            openRow["sm"] = "3";
            openRow["sn"] = "0";
            Expect("ia rpa read open", IaU8Close.ParseReadRow(openRow, out counts) == 0 && counts == null);
            Dictionary<string, object> closedRow = new Dictionary<string, object>();
            closedRow["flag"] = "1";
            closedRow["sm"] = "5";
            closedRow["sn"] = "4";
            Expect("ia rpa read closed flag", IaU8Close.ParseReadRow(closedRow, out counts) == 1 && counts != null);
            Expect("ia rpa read closed counts", (long)counts["bflag_IA"] == 1L && (long)counts["summary_M"] == 5L);
            Expect("ia rpa read closed next", (long)counts["summary_Mplus1"] == 4L && (string)counts["engine"] == "u8_rpa");
            Dictionary<string, object> badRow = new Dictionary<string, object>();
            badRow["flag"] = "2";
            Expect("ia rpa read invalid", IaU8Close.ParseReadRow(badRow, out counts) == -1 && counts == null);
        }

        static void ExpectRpaFail(string name, IaRpaReply r, int status, string code, string wantMsg, string secret)
        {
            Expect("ia rpa " + name + " status", !r.Ok && r.Status == status && r.Code == code);
            Expect("ia rpa " + name + " msg", r.Message == wantMsg);
            if (secret.Length > 0)
            {
                Expect("ia rpa " + name + " secret", !Has(r.Message, secret) && Has(r.AuditRaw, secret));
            }
        }

        static void CheckRpaLoginAndNext()
        {
            WorkItem item = new WorkItem();
            item.Acc = "801";
            item.Year = "2026";
            item.Operator = "op001";
            item.Date = "2026-10-01";
            U8Open open = IaU8Close.BuildPeriodLogin(item, 2025, 12);
            Expect("ia rpa login step year", open.SubId == IaReq.Sub && open.Year == "2025" && open.Date == "2025-12-31");
            Expect("ia rpa date match", IaU8Close.DateInMonth("2026-09-30", 2026, 9) && !IaU8Close.DateInMonth("2026-12-16", 2026, 9)
                && !IaU8Close.DateInMonth(null, 2026, 9));

            int[] decNext = IaU8Close.NextPeriod(2026, 12);
            int[] sepNext = IaU8Close.NextPeriod(2026, 9);
            Expect("ia rpa next dec", decNext[0] == 2027 && decNext[1] == 1);
            Expect("ia rpa next sep", sepNext[0] == 2026 && sepNext[1] == 10);
        }

        static void CheckRpaPartitionAndOrder()
        {
            PeriodRun run = new PeriodRun();
            run.Ask = new PeriodAsk();
            run.Ask.Close = true;
            run.GlViaService = true;
            int[] st = new int[] { PeriodModules.St, 2026, 9 };
            int[] ia = new int[] { PeriodModules.Ia, 2026, 9 };
            int[] gl = new int[] { PeriodModules.Gl, 2026, 9 };
            run.Steps.Add(st);
            run.Steps.Add(ia);
            run.Steps.Add(gl);
            run.IaRpaSteps.Add(ia);
            Expect("ia rpa byrpa", IaU8Close.ByRpa(run, ia) && !IaU8Close.ByRpa(run, st) && !IaU8Close.ByRpa(run, gl));
            List<int[]> written = PeriodClose.WrittenInTran(run);
            Expect("ia rpa written", written.Count == 1 && object.ReferenceEquals(written[0], st));
            Expect("ia rpa through svc ok", IaU8Close.CheckThroughOrder(run, true) == null);
            Expect("ia rpa through no svc refused", Has(IaU8Close.CheckThroughOrder(run, false), "glCloseViaService"));

            int[] iaNext = new int[] { PeriodModules.Ia, 2026, 10 };
            run.Steps.Insert(2, iaNext);
            Expect("ia rpa through multi refused", Has(IaU8Close.CheckThroughOrder(run, true), "跨多期"));
            BridgeException partial = IaU8Close.PartialFailure(run, written, ia);
            Expect("ia rpa partial fixed", partial.Status == 500 && Has(partial.Message, IaU8Close.RpaFailedText));
            System.Xml.XmlDocument doc = new System.Xml.XmlDocument();
            doc.XmlResolver = null;
            doc.LoadXml(IaU8Close.BuildRpaParamXml());
            Expect("ia rpa param xml", doc.DocumentElement != null && doc.DocumentElement.Name == "root"
                && doc.DocumentElement.SelectSingleNode("param") != null);
        }

        static void CheckUndoWording()
        {
            string[] reasons = new string[]
            {
                IaRun.UnsupportedReason("按存货核算", "单到回冲", "发出商品", null, null),
                IaRun.UnsupportedReason("按仓库核算", "单到回冲", "发出商品", "05", null),
                IaRun.UnsupportedReason("按仓库核算", "月初回冲", "发出商品", null, null),
                IaRun.UnsupportedReason("按仓库核算", "单到回冲", "销售发票", null, null),
                IaRun.UnsupportedReason("按仓库核算", "单到回冲", "发出商品", null, "True"),
            };
            for (int i = 0; i < reasons.Length; i++)
            {
                Expect("ia undo wording " + i, Has(reasons[i], "U8 没有可调用组件，请在 U8 客户端操作"));
            }
            Expect("ia undo vs reverse", Has(reasons[0], "反向操作只支持按仓库核算"));
            Expect("ia undo est reverse", Has(reasons[2], "反向操作只支持单到回冲"));
        }

        static void CheckMetaAndIdem()
        {
            Dictionary<string, object> notes = MetaDryRun.Notes();
            Expect("ia meta notes post", Has((string)notes["ia/post"], DryRunModes.Validate) && !Has((string)notes["ia/post"], "bOnlyCheck"));
            Expect("ia meta notes end", Has((string)notes["ia/period_end"], DryRunModes.Validate));
            Expect("ia meta notes close", Has((string)notes["periods/close"], DryRunModes.Validate)
                && Has((string)notes["periods/close"], "事务回滚，不调用组件"));
            Expect("ia idem atomic route", !IdemMark.ServiceCommits(IaReq.PostPath) && !IdemMark.ServiceCommits(IaReq.PeriodEndPath));
            CheckIdemPaths();
        }

        static void CheckIdemPaths()
        {
            IdemFakeLedger fake = new IdemFakeLedger();
            IdemMark.End();
            IdemMark.ResetTrack();
            IdemLedger.Use(fake, IdemLedger.DefaultName);
            try
            {
                CheckIdem5Option(fake);
                CheckIdemNon5(fake);
                CheckIdemNon5Failures(fake);
            }
            finally
            {
                IdemMark.End();
                IdemMark.ResetTrack();
                IdemLedger.Reset();
            }
        }

        static void CheckIdem5Option(IdemFakeLedger fake)
        {
            fake.Tran = 1;
            WorkItem item = IaItem("ia-5opt-1", IaReq.PostPath);
            Expect("ia 5opt atomic", IdemMark.AtomicRoute(item));
            IdemMarkState s = IdemMark.Start(IdemMarkSelfTest.Conn, item);
            Expect("ia 5opt no pre-claim", !s.Claimed && fake.StateOf("ia-5opt-1") == null);
            IdemMark.AtCommit(IdemMarkSelfTest.Conn);
            IdemMark.After(IdemMarkSelfTest.Conn, s, 200, null, null);
            IdemMark.End();
            Expect("ia 5opt executed", fake.StateOf("ia-5opt-1") == IdemMark.Executed);
            Dictionary<string, object> st = StatusOf(fake, "ia-5opt-1", IaReq.PostPath);
            Expect("ia 5opt status atomic", (string)st["state"] == "executed" && (bool)st["atomic"]);
        }

        static void CheckIdemNon5(IdemFakeLedger fake)
        {
            WorkItem item = IaItem("ia-non5-ok", IaReq.PostPath);
            IdemMarkState s = IdemMark.Start(IdemMarkSelfTest.Conn, item);
            Expect("ia non5 start no claim", !s.Claimed && fake.StateOf("ia-non5-ok") == null);
            IdemMark.ClaimSelfCommit(IdemMarkSelfTest.Conn);
            Expect("ia non5 claimed before com", s.Claimed && !s.Atomic && fake.StateOf("ia-non5-ok") == IdemMark.ClaimedState);
            IdemMark.Touched();
            IdemMark.SelfCommitted(IdemMarkSelfTest.Conn);
            IdemMark.After(IdemMarkSelfTest.Conn, s, 200, null, null);
            IdemMark.End();
            Expect("ia non5 nonatomic", fake.StateOf("ia-non5-ok") == IdemMark.NonAtomic);
            Dictionary<string, object> st = StatusOf(fake, "ia-non5-ok", IaReq.PostPath);
            Expect("ia non5 status nonatomic", (string)st["state"] == "executed" && !(bool)st["atomic"]);
        }

        static void CheckIdemNon5Failures(IdemFakeLedger fake)
        {
            IdemMarkState fail = IdemMark.Start(IdemMarkSelfTest.Conn, IaItem("ia-non5-fail", IaReq.PeriodEndPath));
            IdemMark.ClaimSelfCommit(IdemMarkSelfTest.Conn);
            IdemMark.Touched();
            IdemMark.After(IdemMarkSelfTest.Conn, fail, 409, "u8_rejected", null);
            IdemMark.End();
            Expect("ia non5 fail keeps claim", fake.StateOf("ia-non5-fail") == IdemMark.ClaimedState);
            Dictionary<string, object> stFail = StatusOf(fake, "ia-non5-fail", IaReq.PeriodEndPath);
            Expect("ia non5 fail indeterminate", (string)stFail["state"] == "indeterminate");

            IdemMarkState pre = IdemMark.Start(IdemMarkSelfTest.Conn, IaItem("ia-non5-pre", IaReq.PostPath));
            IdemMark.After(IdemMarkSelfTest.Conn, pre, 409, "state_mismatch", null);
            IdemMark.End();
            Dictionary<string, object> stPre = StatusOf(fake, "ia-non5-pre", IaReq.PostPath);
            Expect("ia non5 pre not executed", (string)stPre["state"] == "not_executed" && (bool)stPre["fenced"]);

            IdemMark.Start(IdemMarkSelfTest.Conn, IaItem("ia-non5-fence", IaReq.PostPath));
            fake.Put(IdemMarkSelfTest.Conn, IdemMarkSelfTest.FenceRow("ia-non5-fence"));
            IdemMarkSelfTest.Expect409("ia non5 claim fenced", delegate { IdemMark.ClaimSelfCommit(IdemMarkSelfTest.Conn); });
            IdemMark.End();
        }

        static WorkItem IaItem(string key, string path)
        {
            WorkItem item = IdemMarkSelfTest.Item(key, "sale_order", "x");
            item.Path = path;
            item.Type = null;
            return item;
        }

        static Dictionary<string, object> StatusOf(IdemFakeLedger fake, string key, string route)
        {
            IdemStatusAsk ask = new IdemStatusAsk();
            ask.Key = key;
            ask.Caller = IdemMarkSelfTest.CallerA;
            ask.Route = route;
            IdemStatusProbe probe = new IdemStatusProbe();
            probe.File = delegate { return new IdemFileView(); };
            probe.Enter = delegate { return true; };
            probe.Leave = delegate { };
            return IdemStatus.Decide(fake, IdemMarkSelfTest.Conn, "801", ask, probe);
        }

        static void CheckSigTable()
        {
            SigNeed[] rows = SigTableIa.Rows();
            Expect("ia sig count", rows.Length == 6);
            Expect("ia sig autoacc", rows[0].ProgId == IaU8Engine.AutoAccProgId && rows[0].Member == "Initialize" && rows[0].ArgCount == 8);
            Expect("ia sig rollup", rows[2].ProgId == IaU8Engine.RollupProgId && rows[2].Member == "Initialize" && rows[2].OptionalTail == 1);
            Expect("ia sig rpa", rows[5].ProgId == IaU8Close.RpaProgId && rows[5].Member == "DoActionT10" && rows[5].ArgCount == 4);
        }

        static IaStageLine Line(int id, string vt, string wh, string inv, bool hasPrice, bool isOut)
        {
            IaStageLine l = new IaStageLine();
            l.Id = id;
            l.VouType = vt;
            l.Wh = wh;
            l.Inv = inv;
            l.HasPrice = hasPrice;
            l.IsOut = isOut;
            return l;
        }

        static Dictionary<string, object> TmpRow(string msg, string level, string errParams, string inv)
        {
            Dictionary<string, object> row = new Dictionary<string, object>();
            row["ErrMsg"] = msg;
            row["ErrLevel"] = level;
            row["ErrParams"] = errParams;
            row["cInvCode"] = inv;
            return row;
        }

        static Dictionary<string, object> Body(int year, int period, string action)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["fiscal_year"] = year;
            body["period"] = period;
            body["action"] = action;
            return body;
        }

        static bool Has(string text, string part)
        {
            return text != null && text.IndexOf(part, StringComparison.Ordinal) >= 0;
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
