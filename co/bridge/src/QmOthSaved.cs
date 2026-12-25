using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 其他报检单新增、其他检验单生单保存之后：AddVoucher 已在 U8 自己的连接上提交，回读一律在新连接上做。
    // 其他报检单：保存前最大主键之后、本操作员建的单据全部取出，表体与请求相同的恰好一张才认；单号不作依据（U8 可能换号，
    // 原号可能已被别的会话的单据占用）。
    // 找到恰好一张、制单人是本操作员、U8 没报错才算成功（U8 换了单号只记审计）；之后核对表体，对不上 504（已保存但不完整）。
    // 找到了但 U8 报错或有多张：504（可能已保存）；没找到：U8 原文 409，其他异常或「成功却没有单据」504。
    internal static class QmOthSaved
    {
        // 表头和表体一条语句读，共享锁留到语句结束：读到表头之后、读表体之前，别的会话删不掉这张单据。
        const string InsByMakerSql = "select convert(varchar(20), h.ID) as ID, h.CINSPECTCODE as code, h.CMAKER as maker,"
            + " h.CVERIFIER as verifier, convert(varchar(19), h.DVERIFYDATE, 120) as verify_date,"
            + " convert(varchar(20), b.AUTOID) as line_id, b.CINVCODE, convert(varchar(40), isnull(b.FQUANTITY,0)) as qty"
            + " from QMINSPECTVOUCHER h with (repeatableread)"
            + " left join QMINSPECTVOUCHERS b with (repeatableread) on b.ID=h.ID"
            + " where h.CVOUCHTYPE=? and h.ID>? and h.CMAKER=? order by h.ID, b.AUTOID";
        const string ChkFoundSql = "select convert(varchar(20), ID) as ID, CCHECKCODE as code, CMAKER as maker,"
            + " CVERIFIER as verifier, convert(varchar(19), DVERIFYDATE, 120) as verify_date"
            + " from QMCHECKVOUCHER where INSPECTAUTOID=? and CVOUCHTYPE=? order by ID";
        const string ChkItemsSql = "select count(*) from QMCHECKVOUCHERS where ID=?";
        internal const string LineFlagSql = "select convert(varchar(5), isnull(BFLAG,0)) from QMINSPECTVOUCHERS where AUTOID=?";

        public static ApiResult Inspect(QmOthInsJob job, QmOutcome outcome, string code, int before)
        {
            WorkContext ctx = job.Ctx;
            object conn = null;
            string maker = ctx.OperatorName.Trim();
            List<Dictionary<string, object>> found = null;
            List<Dictionary<string, object>> lines = null;
            try
            {
                conn = ctx.OpenFresh();
                List<List<Dictionary<string, object>>> bodies = Bodies(
                    LineCap.QueryAll(conn, InsByMakerSql, new object[] { job.Spec.VouchType, before, maker }));
                List<int> same = Matching(job, bodies);
                if (same.Count > 0)
                {
                    bodies = same.ConvertAll(delegate(int i) { return bodies[i]; });
                }
                found = bodies.ConvertAll(delegate(List<Dictionary<string, object>> body) { return body[0]; });
                lines = bodies.Count == 1 ? bodies[0] : null;
            }
            catch (Exception ex)
            {
                CoRows.Note(ctx.Item, "QmOthSaved " + ex.Message);
                found = null;
            }
            finally
            {
                AdoXml.Close(conn);
            }
            Judge(ctx, job.Spec.Title, outcome, found, code);
            string head = "U8 已保存" + job.Spec.Title + " " + CoRows.Col(found[0], "code") + "，但";
            if (!Covers(job, lines))
            {
                throw new BridgeException(504, "outcome_unknown", head + "回读的表体（存货、数量）与请求不一致，需在 U8 中核对");
            }
            return ApiResult.Ok(Body(job.Spec, found[0], lines.Count));
        }

        // 按单据分组（rows 已按 ID 排序，每行带表头列）。有单据没有表体时候选不完整（正在被删除），抛错按回读失败处理。
        internal static List<List<Dictionary<string, object>>> Bodies(List<Dictionary<string, object>> rows)
        {
            List<List<Dictionary<string, object>>> bodies = new List<List<Dictionary<string, object>>>();
            string last = null;
            foreach (Dictionary<string, object> row in rows)
            {
                if (CoRows.Col(row, "line_id").Length == 0)
                {
                    throw new InvalidOperationException("报检单 " + CoRows.Col(row, "code") + " 没有表体");
                }
                string id = CoRows.Col(row, "ID");
                if (id != last)
                {
                    bodies.Add(new List<Dictionary<string, object>>());
                    last = id;
                }
                bodies[bodies.Count - 1].Add(row);
            }
            return bodies;
        }

        // 表体与请求相同的候选单据的下标；一张都没有时由后面的核对报 504。
        internal static List<int> Matching(QmOthInsJob job, List<List<Dictionary<string, object>>> bodies)
        {
            List<int> same = new List<int>();
            for (int i = 0; i < bodies.Count; i++)
            {
                if (Covers(job, bodies[i]))
                {
                    same.Add(i);
                }
            }
            return same;
        }

        public static ApiResult Check(QmChkJob job, QmOthSpec spec, QmOutcome outcome, string code)
        {
            WorkContext ctx = job.Ctx;
            int line = job.LineAsk.SourceLineId;
            object conn = null;
            List<Dictionary<string, object>> found = null;
            int items = 0;
            string flag = "";
            try
            {
                conn = ctx.OpenFresh();
                found = QmSql.Many(conn, ChkFoundSql, 3, line, spec.VouchType);
                if (found.Count == 1)
                {
                    items = (int)QmSql.Dec(QmSql.Scalar(conn, ChkItemsSql, CoRows.AsId(CoRows.Col(found[0], "ID"))));
                    flag = QmSql.Scalar(conn, LineFlagSql, line);
                }
            }
            catch (Exception ex)
            {
                CoRows.Note(ctx.Item, "QmOthSaved " + ex.Message);
                found = null;
            }
            finally
            {
                AdoXml.Close(conn);
            }
            Judge(ctx, spec.Title, outcome, found, code);
            CheckDone(spec, CoRows.Col(found[0], "code"), items, job.ProjectLines.Count, flag);
            Dictionary<string, object> body = Body(spec, found[0], 1);
            body["items"] = items;
            body["source_type"] = QmOthSpec.InspectKind;
            body["source_id"] = job.InspectId;
            return ApiResult.Ok(body);
        }

        // 检验项目行数等于方案行数、报检单行 BFLAG 已置 1，否则 504（已保存但不完整）。
        static void CheckDone(QmOthSpec spec, string code, int items, int want, string flag)
        {
            string head = "U8 已保存" + spec.Title + " " + code + "，但";
            if (items != want)
            {
                throw new BridgeException(504, "outcome_unknown", head + "检验项目回读到 " + items.ToString(CultureInfo.InvariantCulture)
                    + " 行，检验方案是 " + want.ToString(CultureInfo.InvariantCulture) + " 行，需在 U8 中核对");
            }
            if (flag != "1")
            {
                throw new BridgeException(504, "outcome_unknown", head + "其他报检单行的检验标记（BFLAG）没有置 1，需在 U8 中核对");
            }
        }

        internal static void Judge(WorkContext ctx, string title, QmOutcome outcome, List<Dictionary<string, object>> found,
            string code)
        {
            if (found == null)
            {
                throw new BridgeException(504, "outcome_unknown", "已调用 U8 新增" + title + "（单号 " + code + "），回读失败，结果未知");
            }
            if (found.Count == 1 && outcome.Ok && CoRows.Col(found[0], "maker") == ctx.OperatorName.Trim())
            {
                if (CoRows.Col(found[0], "code") != code)
                {
                    CoRows.Note(ctx.Item, "U8 换了单号 " + code + " → " + CoRows.Col(found[0], "code"));
                }
                return;
            }
            throw Unsettled(title, outcome, found.Count, code);
        }

        // 认定不了新单时的错误：同时新增的多张、可能已保存、U8 拒绝、回读不到。
        static BridgeException Unsettled(string title, QmOutcome outcome, int found, string code)
        {
            if (found > 1 && outcome.Ok)
            {
                return new BridgeException(504, "outcome_unknown", "U8 已保存" + title + "（单号 " + code + "），但本操作员同时新增的单据有 "
                    + found.ToString(CultureInfo.InvariantCulture) + " 张对得上，无法认定是哪一张，需在 U8 中核对");
            }
            if (found > 0)
            {
                return new BridgeException(504, "outcome_unknown", "U8 可能已保存" + title + "（单号 " + code + "），结果未知："
                    + QmGen.Text(outcome));
            }
            if (outcome.Error.Length > 0)
            {
                return new BridgeException(409, "u8_rejected", outcome.Error);
            }
            string text = outcome.Lost == null ? "U8 返回成功但回读不到新" + title : "U8 新增" + title + "调用异常：" + QmGen.Text(outcome);
            return new BridgeException(504, "outcome_unknown", text + "，结果未知");
        }

        // 表体与请求逐行相同（存货不分大小写、数量按 6 位小数），行数相同。
        internal static bool Covers(QmOthInsJob job, List<Dictionary<string, object>> lines)
        {
            if (lines == null || lines.Count != job.Ask.Lines.Count)
            {
                return false;
            }
            List<string> want = new List<string>();
            List<string> got = new List<string>();
            for (int i = 0; i < lines.Count; i++)
            {
                want.Add(LineKey(CoRows.Col(job.Invs[i], "cInvCode"), job.Ask.Lines[i].Qty));
                got.Add(LineKey(CoRows.Col(lines[i], "CINVCODE"), QmSql.Dec(CoRows.Col(lines[i], "qty"))));
            }
            want.Sort(StringComparer.Ordinal);
            got.Sort(StringComparer.Ordinal);
            return string.Join("\n", want.ToArray()) == string.Join("\n", got.ToArray());
        }

        static string LineKey(string inv, decimal qty)
        {
            return (inv ?? "").Trim().ToUpperInvariant() + "|" + QmSql.Num(decimal.Round(qty, 6));
        }

        static Dictionary<string, object> Body(QmOthSpec spec, Dictionary<string, object> row, int lines)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["ok"] = true;
            body["type"] = spec.Kind;
            body["id"] = CoRows.AsId(CoRows.Col(row, "ID"));
            body["code"] = CoRows.Col(row, "code");
            body["state"] = CoRows.StateOf(row);
            body["lines"] = lines;
            return body;
        }
    }
}
