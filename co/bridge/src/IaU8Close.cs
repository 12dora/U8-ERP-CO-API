using System;
using System.Collections.Generic;
using System.Xml;

namespace U8Co
{
    // U8IARPASrv.DoActionT10 返回 XML 的安全映射结果：只向调用方返回固定中文文案，原文仅进审计日志。
    internal sealed class IaRpaReply
    {
        public bool Ok;
        public int Status;
        public string Code;
        public string Message;
        public string AuditRaw;
    }

    // 非五项核算设置的存货核算月末结账（periods/close module=ia action=close）：
    // 调用 U8 自己的 U8IARPASrv.clsProductFacade（RPAExecute 预热登录 + DoActionT10 结账）。
    // 该组件自行提交事务并更新 UFSystem..UA_Account_Sub.iModiPeri（同 U8 客户端），因此像 PeriodGlRun 一样
    // 在 PeriodClose 请求事务提交/回滚之后、PeriodGlRun 之前执行；预演停在调用之前（validate 模式，先做只读预检）。
    internal static class IaU8Close
    {
        public const string RpaProgId = "U8IARPASrv.clsProductFacade";
        const string RpaTaskId = "IA01";
        const string RpaPrimeXml = "<root/>";
        const string RpaMsgId = "M1";
        const int MaxAuditLen = 300;

        public const string UnendedText = "本月尚未执行期末处理，请先执行期末处理（ia/period_end）";
        public const string GenericRejectText = "U8 拒绝：存货核算月末结账未通过，请在 U8 月末结账的月结检查里查看";
        public const string UnknownText = "已调用存货核算月末结账组件，未能确认结账状态，请先用 reports/close_status 核对";
        public const string RpaFailedText = "存货核算月末结账组件调用出错";

        const string FlagSql = "SELECT TOP 1 CONVERT(varchar(10), CONVERT(int, ISNULL(bflag_IA,0)))"
            + " FROM GL_mend WHERE iyear=? AND iperiod=?";

        const string UnendedSql = "SELECT TOP 1 'x' FROM IA_Summary"
            + " WHERE iYear=? AND iMonth=? AND ISNULL(iDirect,0)=0 AND ISNULL(iPeriod,0)<>1";

        const string ReadSql = "SELECT TOP 1 CONVERT(varchar(10), CONVERT(int, ISNULL(bflag_IA,0))) AS flag,"
            + " (SELECT COUNT(*) FROM IA_Summary WHERE iYear=? AND iMonth=?) AS sm,"
            + " (SELECT COUNT(*) FROM IA_Summary WHERE iYear=? AND iMonth=?) AS sn"
            + " FROM GL_mend WHERE iyear=? AND iperiod=?";

        // 这一步走 U8IARPASrv（在请求事务之后执行，事务里不写 GL_mend）。纯函数，--selftest 用。
        internal static bool ByRpa(PeriodRun run, int[] step)
        {
            return run != null && run.IaRpaSteps.Contains(step);
        }

        // 收集本次计划里要走 U8IARPASrv 的存货核算步骤：仅限结账、账套在五项核算设置之外且该期有数据。
        public static void Collect(object conn, PeriodRun run)
        {
            run.IaRpaSteps.Clear();
            if (!run.Ask.Close || IaRun.Unsupported(conn) == null)
            {
                return;
            }
            foreach (int[] step in run.Steps)
            {
                if (step[0] == PeriodModules.Ia && PeriodIa.HasData(conn, step[1], step[2]))
                {
                    run.IaRpaSteps.Add(step);
                }
            }
            if (run.IaRpaSteps.Count > 0)
            {
                string badOpt = IaU8Stage.CheckOptions(conn);
                if (badOpt != null)
                {
                    throw new BridgeException(409, "state_mismatch", badOpt);
                }
            }
        }

        // 校验 through 顺序：非五项存货核算由 RPA 在事务外结账，必须先于总账结账；glCloseViaService=false 时总账会在事务里先提交，拒绝。
        // 另：若同一 through 含后续未结转存货核算期间（不在 IaRpaSteps 里），也会在事务里先写标志，同样拒绝。纯函数，--selftest 用。
        internal static string CheckThroughOrder(PeriodRun run, bool glViaServiceConfig)
        {
            if (run == null || run.IaRpaSteps.Count == 0)
            {
                return null;
            }
            bool seenRpa = false;
            foreach (int[] step in run.Steps)
            {
                if (ByRpa(run, step))
                {
                    seenRpa = true;
                    continue;
                }
                if (seenRpa && step[0] == PeriodModules.Ia)
                {
                    return "非五项核算设置暂不支持跨多期 through 逐月结账；请逐月结账";
                }
                if (!glViaServiceConfig && step[0] == PeriodModules.Gl)
                {
                    return "非五项核算设置且未开启总账服务结账（glCloseViaService=false）时，不支持 through 逐月结账（存货核算须先于总账结账）；请逐模块结账或开启 glCloseViaService";
                }
            }
            return null;
        }

        public static void ValidateOrder(PeriodRun run, bool glViaServiceConfig)
        {
            string err = CheckThroughOrder(run, glViaServiceConfig);
            if (err != null)
            {
                throw new BridgeException(409, "state_mismatch", err);
            }
        }

        // 预演与正式非五项结账在事务提交前均执行的只读检查：无已结算 01 行、本期间汇总表必须全部已期末处理。
        public static string DryCheck(object conn, int year, int period)
        {
            if (IaU8Stage.HasSettledRd01(conn, year, period))
            {
                return IaU8Stage.SettledRd01Msg;
            }
            return PeriodCloseChecks.Has(conn, UnendedSql, year, period) ? UnendedText : null;
        }

        // 请求事务之后、PeriodGlRun 之前执行所有非五项设置的存货核算结账步骤。
        public static void Execute(WorkContext ctx, PeriodRun run)
        {
            if (run.IaRpaSteps.Count == 0 || DryRun.Active)
            {
                return;
            }
            List<int[]> done = PeriodClose.WrittenInTran(run);
            foreach (int[] step in run.IaRpaSteps)
            {
                RunOne(ctx, run, step, done);
            }
        }

        static void RunOne(WorkContext ctx, PeriodRun run, int[] step, List<int[]> done)
        {
            try
            {
                One(ctx, run, step[1], step[2]);
            }
            catch (BridgeException ex)
            {
                throw PeriodGlRun.Partial(run, done, ex);
            }
            catch (Exception ex)
            {
                CoRows.Note(ctx.Item, "IA RPA err: " + GlPostTx.FirstLine(ex.Message));
                if (done.Count == 0)
                {
                    throw;
                }
                throw PartialFailure(run, done, step);
            }
            done.Add(step);
            IdemMark.Touched();
        }

        // 部分提交后 RPA 抛非 BridgeException 时的固定安全错误（原始异常文本只进审计）。纯函数，--selftest 用。
        internal static BridgeException PartialFailure(PeriodRun run, List<int[]> done, int[] step)
        {
            string at = PeriodGate.At(PeriodModules.Ia, step[1], step[2]);
            return PeriodGlRun.Partial(run, done, new BridgeException(500, "internal", at + RpaFailedText));
        }

        // 经 XmlDocument 构造 DoActionT10 参数 XML，避免源码出现字面路径片段。纯函数，--selftest 用。
        internal static string BuildRpaParamXml()
        {
            XmlDocument doc = new XmlDocument();
            XmlElement root = doc.CreateElement("root");
            root.AppendChild(doc.CreateElement("param"));
            doc.AppendChild(root);
            return doc.OuterXml;
        }

        static void One(WorkContext ctx, PeriodRun run, int year, int period)
        {
            Watchdog.Restore();
            string at = PeriodGate.At(PeriodModules.Ia, year, period);
            BridgeException pre = CheckBefore(ReadFlag(ctx.Conn, year, period), year, period);
            if (pre != null)
            {
                throw pre;
            }
            U8Session extra = OpenPeriodLogin(ctx, run.Ask.Through, year, period);
            object rpa = null;
            object dom = null;
            try
            {
                object login = extra != null ? extra.Login : (ctx.Session == null ? null : ctx.Session.Login);
                if (login == null)
                {
                    throw new BridgeException(500, "internal", "存货核算月末结账需要登录对象");
                }
                if (extra == null)
                {
                    ctx.DropLogin();
                }
                rpa = CreateOrThrow(RpaProgId);
                dom = CreateOrThrow("MSXML2.DOMDocument");
                ComUtil.Call(dom, "loadXML", new object[] { BuildRpaParamXml() });
                string xml = CallComponent(ctx.Item, rpa, dom, login, year, period);
                bool unended;
                Dictionary<string, object> counts;
                int after = ReadAfter(ctx, year, period, out unended, out counts);
                IaRpaReply reply = MapResult(xml, after, unended);
                if (!reply.Ok)
                {
                    if (reply.AuditRaw.Length > 0)
                    {
                        CoRows.Note(ctx.Item, "IA RPA: " + reply.AuditRaw);
                    }
                    throw new BridgeException(reply.Status, reply.Code, at + reply.Message);
                }
                run.IaCounts[year * 100 + period] = counts;
            }
            finally
            {
                ComUtil.Final(dom);
                ComUtil.Final(rpa);
                if (extra != null)
                {
                    extra.Dispose();
                }
            }
        }

        static string CallComponent(WorkItem item, object rpa, object dom, object login, int year, int period)
        {
            string callErr;
            string xml = InvokeSafe(delegate
            {
                ComUtil.CallRef(rpa, "RPAExecute", new object[] { login, RpaTaskId, RpaPrimeXml }, new int[] { 0, 1, 2 });
                object[] args = new object[] { dom, RpaMsgId, PeriodGate.N(year), PeriodGate.N(period) };
                return Values.Text(ComUtil.CallRef(rpa, "DoActionT10", args, new int[] { 0 }));
            }, out callErr);
            if (callErr.Length > 0)
            {
                CoRows.Note(item, "IA RPA err: " + callErr);
            }
            return xml;
        }

        // 调用组件前核对 GL_mend.bflag_IA：0 放行；1 按期间已结账（带 period_closed）拒绝；缺行按期间不存在拒绝，均不调用组件。纯函数，--selftest 用。
        internal static BridgeException CheckBefore(int before, int year, int period)
        {
            if (before == 0)
            {
                return null;
            }
            string at = PeriodGate.At(PeriodModules.Ia, year, period);
            if (before == 1)
            {
                return Reasons.State(at + PeriodGate.AlreadyClosedText, Reasons.PeriodClosed);
            }
            return new BridgeException(409, "state_mismatch", at + PeriodGate.MissingText(year, period));
        }

        // 调用组件并捕获异常（原文只进审计日志），随后一律由新连接回读定性。纯函数包装，--selftest 用。
        internal static string InvokeSafe(Func<string> call, out string err)
        {
            err = "";
            try
            {
                return call();
            }
            catch (Exception ex)
            {
                err = GlPostTx.FirstLine(ex.Message);
                return "";
            }
        }

        // U8IARPASrv.DoActionT10 要求登录子系统为 IA、年度与登录日期落在结账期间内；不符时按该步年度与月末另开嵌套登录。
        static U8Session OpenPeriodLogin(WorkContext ctx, bool through, int year, int period)
        {
            if (!through && DateInMonth(ctx.Item == null ? null : ctx.Item.Date, year, period)
                && string.Equals((ctx.Item == null ? "" : ctx.Item.Year ?? "").Trim(), PeriodGate.N(year), StringComparison.Ordinal))
            {
                return null;
            }
            U8Open ask = BuildPeriodLogin(ctx.Item, year, period);
            LicenseHold.BeginNested();
            try
            {
                return U8Session.Open(ctx.Config, ask);
            }
            finally
            {
                LicenseHold.EndNested();
            }
        }

        // 构造该步骤对应的嵌套 IA 登录参数（年度取该步骤的 year，日期取该月末）。纯函数，--selftest 用。
        internal static U8Open BuildPeriodLogin(WorkItem item, int year, int period)
        {
            U8Open ask = WorkRun.LoginAsk(item);
            ask.SubId = IaReq.Sub;
            ask.Year = PeriodGate.N(year);
            ask.Date = PeriodStock.LastDay(year, period);
            return ask;
        }

        // 登录日期是否落在 (year, period) 月内（yyyy-MM-dd 前缀匹配）。纯函数，--selftest 用。
        internal static bool DateInMonth(string date, int year, int period)
        {
            string d = (date ?? "").Trim();
            string prefix = PeriodGate.N(year) + "-" + (period < 10 ? "0" : "") + PeriodGate.N(period) + "-";
            return d.StartsWith(prefix, StringComparison.Ordinal);
        }

        // 结转的下一个期间（12 月 → 次年 1 月，不写成 13）。纯函数，--selftest 用。
        internal static int[] NextPeriod(int year, int period)
        {
            return PeriodCloseChecks.Shift(year, period, 1);
        }

        // 解析 GL_mend.bflag_IA：仅 0、1 有效，缺失或异常值为 -1（状态不明）。纯函数，--selftest 用。
        internal static int ParseFlag(string raw)
        {
            string text = (raw ?? "").Trim();
            if (text == "0")
            {
                return 0;
            }
            if (text == "1")
            {
                return 1;
            }
            return -1;
        }

        static int ReadFlag(object conn, int year, int period)
        {
            return ParseFlag(Rows.Scalar(conn, FlagSql, new object[] { year, period }));
        }

        // 调用 DoActionT10 后在新连接上单条查询同时读回 GL_mend.bflag_IA 与 IA_Summary 计数；仍为 0 补查 UnendedSql；读失败或无行返回 -1。
        static int ReadAfter(WorkContext ctx, int year, int period, out bool unended, out Dictionary<string, object> counts)
        {
            unended = false;
            counts = null;
            object fresh = null;
            try
            {
                fresh = ctx.OpenFresh();
                int[] next = NextPeriod(year, period);
                Dictionary<string, object> row = Rows.One(
                    fresh, ReadSql, new object[] { year, period, next[0], next[1], year, period });
                int after = ParseReadRow(row, out counts);
                if (after == 0)
                {
                    unended = PeriodCloseChecks.Has(fresh, UnendedSql, year, period);
                }
                return after;
            }
            catch (Exception ex)
            {
                CoRows.Note(ctx.Item, "IA RPA readback: " + GlPostTx.FirstLine(ex.Message));
                return -1;
            }
            finally
            {
                AdoXml.Close(fresh);
            }
        }

        // 解析单条回读行：返回同行的 bflag_IA（0 / 1 / -1），为 1 时同时产出与该标志一致的计数。纯函数，--selftest 用。
        internal static int ParseReadRow(Dictionary<string, object> row, out Dictionary<string, object> counts)
        {
            counts = null;
            if (row == null)
            {
                return -1;
            }
            int flag = ParseFlag(CoRows.Col(row, "flag"));
            if (flag == 1)
            {
                counts = new Dictionary<string, object>();
                counts["bflag_IA"] = 1L;
                counts["summary_M"] = (long)GlSql.Int(row, "sm");
                counts["summary_Mplus1"] = (long)GlSql.Int(row, "sn");
                counts["engine"] = "u8_rpa";
            }
            return flag;
        }

        // 按调用后单条回读的 GL_mend.bflag_IA 与 UnendedSql 判定结果；U8 返回文本只进 AuditRaw 供人工查看，不参与分支判定。纯函数，--selftest 用。
        internal static IaRpaReply MapResult(string xml, int after, bool unended)
        {
            string audit = ExtractAudit(xml);
            if (after == 1)
            {
                return BuildReply(true, 200, "ok", "月结成功。", audit);
            }
            if (after == 0)
            {
                return unended
                    ? BuildReply(false, 409, "state_mismatch", UnendedText, audit)
                    : BuildReply(false, 409, "u8_rejected", GenericRejectText, audit);
            }
            return BuildReply(false, 504, "outcome_unknown", UnknownText, audit);
        }

        static string ExtractAudit(string xml)
        {
            string raw = (xml ?? "").Trim();
            string ctext = raw.Length > 0 ? ReadNode(raw, "ctext") : "";
            string msg = raw.Length > 0 ? ReadNode(raw, "msg") : "";
            string audit = ctext.Length > 0 ? ctext : (msg.Length > 0 ? msg : raw);
            return audit.Length > MaxAuditLen ? audit.Substring(0, MaxAuditLen) : audit;
        }

        static IaRpaReply BuildReply(bool ok, int status, string code, string message, string audit)
        {
            IaRpaReply res = new IaRpaReply();
            res.Ok = ok;
            res.Status = status;
            res.Code = code;
            res.Message = message;
            res.AuditRaw = audit;
            return res;
        }

        static string ReadNode(string xml, string tag)
        {
            try
            {
                XmlDocument doc = new XmlDocument();
                doc.XmlResolver = null;
                doc.LoadXml(xml);
                XmlNode node = doc.SelectSingleNode("//" + tag);
                return node == null ? "" : (node.InnerText ?? "").Trim();
            }
            catch (XmlException)
            {
                return "";
            }
        }

        static object CreateOrThrow(string progId)
        {
            object obj = ComUtil.Create(progId);
            if (obj == null)
            {
                throw new BridgeException(503, "com_unavailable", "组件无法创建 " + progId);
            }
            return obj;
        }
    }
}
