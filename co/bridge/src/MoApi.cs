using System;
using System.Collections.Generic;
using System.Data;
using System.IO;
using System.Text.RegularExpressions;

namespace U8Co
{
    // 生产订单审核 / 弃审（vouchers/verify，type=production_order），登录子系统 MO，与 U8 客户端同一套组件（MoOrderU8）：
    // BFMOrder_LoadData → BFMomProcess_MOStatusProcess（RLS / UNR），在 U8 自己的事务里提交，不包 CoTrans；
    // 之后在新连接上回读 mom_orderdetail.Status（3 审核、1/2 未审、4 关闭）。
    internal static class MoApi
    {
        const string RowsSql = "select o.MoCode, convert(varchar(20), d.MoDId) as MoDId, convert(varchar(10), d.Status) as Status,"
            + " convert(varchar(10), isnull(d.IsWFControlled,0)) as wf, d.RelsUser,"
            + " convert(varchar(10), d.RelsDate, 23) as RelsDate"
            + " from mom_order o join mom_orderdetail d on d.MoId=o.MoId where o.MoId=? order by d.SortSeq, d.MoDId";
        static readonly Regex ExPrefix = new Regex(@"^[A-Za-z_][\w.]*Exception:\s*", RegexOptions.CultureInvariant);
        // 堆栈帧：空白 +「在 」+ 至少两段、以 ASCII 标识符组成的带点类型名。
        static readonly Regex StackFrame = new Regex(@"\s+(?:在|at)\s+[A-Za-z_][A-Za-z0-9_`]*(?:\.[A-Za-z_][A-Za-z0-9_`<>]*)+",
            RegexOptions.CultureInvariant);
        static readonly Regex Doubled = new Regex(@"^(.+?)\1UFSoft\.[A-Za-z0-9_.]+$", RegexOptions.CultureInvariant);

        public static ApiResult Verify(WorkContext ctx, VoucherKind kind, int id, string action)
        {
            U8Resolve.Enter();
            try
            {
                return VerifyCore(ctx, kind, id, action);
            }
            finally
            {
                U8Resolve.Leave();
            }
        }

        static ApiResult VerifyCore(WorkContext ctx, VoucherKind kind, int id, string action)
        {
            if (kind == null || kind.Name != "production_order")
            {
                throw new BridgeException(400, "bad_request", "该单据类型不支持");
            }
            if (action != "verify" && action != "unverify")
            {
                throw new BridgeException(400, "bad_request", "action 只能是 verify 或 unverify");
            }
            List<Dictionary<string, object>> rows = LineCap.QueryLines(ctx.Conn, RowsSql, new object[] { id });
            if (rows.Count == 0)
            {
                throw new BridgeException(404, "not_found", "单据不存在");
            }
            Gate(rows, action);
            string code = CoRows.Col(rows[0], "MoCode");
            Exception lost = Execute(ctx, id, action);
            List<Dictionary<string, object>> after = Reread(ctx, id, action, code);
            Confirm(after, rows, action, code, lost);
            return Result(kind, id, code, action, after);
        }

        static Exception Execute(WorkContext ctx, int id, string action)
        {
            if (ctx.Session == null)
            {
                throw new BridgeException(500, "internal", "没有 U8 登录");
            }
            bool verify = action == "verify";
            using (MoU8Ctx u8 = MoU8Ctx.Open(ctx.Session.Token))
            {
                MoOrderU8 bf = MoOrderU8.Bind(u8, ctx.Item);
                DataSet ds = bf.LoadHeaderLines(id);
                MoStatusPlan plan = MoStatusPlan.Build(ds, verify);
                DryRun.Stop(ctx, verify ? "U8 BFMomProcess_MOStatusProcess(RLS)" : "U8 BFMomProcess_MOStatusProcess(UNR)");
                return bf.Status(plan, verify);
            }
        }

        // 提交时出了异常（lost 非空）：回读已到目标状态就算成功，否则结果未知（504）。
        // U8 正常返回而各行状态与调用前相同，就是没有执行：409。
        static void Confirm(List<Dictionary<string, object>> after, List<Dictionary<string, object>> before, string action, string code, Exception lost)
        {
            MoCount seen = Count(after);
            bool reached = action == "verify" ? seen.Open == 0 : seen.Released == 0;
            if (after.Count > 0 && reached)
            {
                return;
            }
            if (lost != null)
            {
                throw Lost(lost, action, code);
            }
            if (SameStatus(before, after))
            {
                throw new BridgeException(409, "u8_rejected", action == "verify" ? "U8 未审核该生产订单"
                    : "U8 未弃审该生产订单，请检查是否已有报检、领料或入库");
            }
            throw CommitReadback.Mismatch("状态不符");
        }

        static BridgeException Lost(Exception lost, string action, string code)
        {
            string what = action == "verify" ? "审核" : "弃审";
            string text = FirstLine(lost.Message);
            return new BridgeException(504, "outcome_unknown",
                "U8 " + what + "提交异常，结果未知，生产订单 " + code + (text.Length > 0 ? "：" + text : ""));
        }

        // 两次读到的行（MoDId）和每行状态都相同；两次都按行号、MoDId 排序。
        internal static bool SameStatus(List<Dictionary<string, object>> before, List<Dictionary<string, object>> after)
        {
            if (before.Count != after.Count)
            {
                return false;
            }
            for (int i = 0; i < before.Count; i++)
            {
                if (CoRows.Col(before[i], "MoDId") != CoRows.Col(after[i], "MoDId")
                    || CoRows.Col(before[i], "Status") != CoRows.Col(after[i], "Status"))
                {
                    return false;
                }
            }
            return true;
        }

        // 先按行状态挡住，免得 U8 报「没有资料需要处理」。审批流控制的订单暂不支持。
        static void Gate(List<Dictionary<string, object>> rows, string action)
        {
            MoCount n = Count(rows);
            if (n.Workflow > 0)
            {
                throw new BridgeException(409, "workflow_enabled", "单据已启用审批流，本期不支持");
            }
            if (action == "verify" && n.Open == 0)
            {
                string text = n.Closed > 0 && n.Released == 0 ? "单据已关闭" : "单据已审核";
                throw new BridgeException(409, "state_mismatch", text);
            }
            if (action == "unverify" && n.Released == 0)
            {
                string text = n.Closed > 0 && n.Open == 0 ? "单据已关闭" : "单据未审核";
                throw new BridgeException(409, "state_mismatch", text);
            }
        }

        internal static BridgeException Failed(Exception ex)
        {
            if (ex is FileNotFoundException || ex is FileLoadException || ex is TypeLoadException
                || ex is BadImageFormatException)
            {
                return new BridgeException(503, "com_unavailable", "U8 生产制造组件加载失败");
            }
            return Refused(ex.Message);
        }

        // 拒绝原文取第一行、去掉 .NET 异常类型名。
        internal static BridgeException Refused(string err)
        {
            string text = err ?? "";
            string line = FirstLine(text);
            if (line.Length == 0)
            {
                line = "U8 拒绝了操作";
            }
            return new BridgeException(409, "u8_rejected", line);
        }

        internal static string FirstLine(string text)
        {
            string[] parts = (text ?? "").Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < parts.Length; i++)
            {
                string line = ExPrefix.Replace(parts[i].Trim(), "").Trim();
                line = CutStack(line);
                if (line.Length > 0)
                {
                    return line.Length > 300 ? line.Substring(0, 300) : line;
                }
            }
            return "";
        }

        // U8 的原文有时把堆栈接在同一行：「审核或关闭的生产订单不可删除!   在 UFSoft.…」。
        // 只在内层异常（「 ---> 」）或堆栈帧（空白 +「在 」+ 带点的类型名，如「 在 UFSoft.U8.X.Y(…)」）处截断，
        // 消息里普通的「 在 」（如「存货 A 在 仓库 01 没有现存量」）不截。
        // 数据检查的原文是同一句话重复两遍，后面接程序集名（「子件与母件不可相同子件与母件不可相同UFSoft.U8.MO.BE」），只留一遍。
        static string CutStack(string line)
        {
            int at = line.IndexOf(" ---> ", StringComparison.Ordinal);
            if (at > 0)
            {
                line = line.Substring(0, at).Trim();
            }
            Match m = StackFrame.Match(line);
            if (m.Success && m.Index > 0)
            {
                line = line.Substring(0, m.Index).Trim();
            }
            Match twice = Doubled.Match(line);
            if (twice.Success)
            {
                return twice.Groups[1].Value.Trim();
            }
            return line;
        }

        static List<Dictionary<string, object>> Reread(WorkContext ctx, int id, string action, string code)
        {
            object conn = null;
            try
            {
                conn = ctx.OpenFresh();
                return LineCap.QueryLines(conn, RowsSql, new object[] { id });
            }
            catch (Exception ex)
            {
                CoRows.Note(ctx.Item, "MoApi " + FirstLine(ex.Message));
                string what = action == "verify" ? "审核" : "弃审";
                throw new BridgeException(504, "outcome_unknown", "已提交" + what + "但未能回读状态，生产订单 " + code);
            }
            finally
            {
                AdoXml.Close(conn);
            }
        }

        static ApiResult Result(VoucherKind kind, int id, string code, string action,
            List<Dictionary<string, object>> rows)
        {
            MoCount n = Count(rows);
            Dictionary<string, object> state = new Dictionary<string, object>();
            state["verified"] = rows.Count > 0 && n.Released == rows.Count;
            state["closed"] = rows.Count > 0 && n.Closed == rows.Count;
            state["verifier"] = CoRows.Col(rows[0], "RelsUser");
            state["verified_at"] = CoRows.Col(rows[0], "RelsDate");
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["ok"] = true;
            body["type"] = kind.Name;
            body["id"] = id;
            body["code"] = code;
            body["action"] = action;
            body["state"] = state;
            return ApiResult.Ok(body);
        }

        static MoCount Count(List<Dictionary<string, object>> rows)
        {
            MoCount n = new MoCount();
            for (int i = 0; i < rows.Count; i++)
            {
                string status = CoRows.Col(rows[i], "Status");
                if (status == "3")
                {
                    n.Released++;
                }
                else if (status == "4")
                {
                    n.Closed++;
                }
                else
                {
                    n.Open++;
                }
                if (CoRows.Col(rows[i], "wf") == "1")
                {
                    n.Workflow++;
                }
            }
            return n;
        }

        sealed class MoCount
        {
            public int Open;
            public int Released;
            public int Closed;
            public int Workflow;
        }
    }
}
