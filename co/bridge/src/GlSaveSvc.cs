using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // config.json 的 glSaveViaService：已停用，保留读取以免既有配置无法启动，填写后不生效（所有凭证均经本机 U8 应用服务保存）。
    internal static class GlSaveConfig
    {
        internal const string Key = "glSaveViaService";

        public static void Load(Dictionary<string, object> map)
        {
            ConfigRules.OptionalBool(map, Key, true);
        }
    }

    // 总账凭证新增、修改经本机 U8 应用服务（U8FAGHttpPool）的 voucher/SaveVoucher，同 U8 客户端：GlSave 的检查都做完之后才到这里，
    // U8 自己写库、补 GL_CashTable.csign、生成凭证线索号 cpzchcode 并提交，所以不包 CoTrans、不补 SQL。
    // 发送前取高水位（数据库时间 since 和 GL_accvouch 最大的 i_id；本次写的行 i_id 都更大，U8 保存时写 tvouchtime）；
    // 登录失效、404 不回读，直接 502。其余在一条新连接上回读：修改按键读；新增（含复制）发送前先取外部业务号 coutno_id 随凭证送出
    // （U8 只在它为空时才自己取，同一个过程、同一个计数），回读只按这个号找，不按制单人和分录内容猜；
    // 能证明是本次写的（GlSaveCheck.Ours）才算成功，定性见 GlSaveCheck.Verdict。
    internal static class GlSaveSvc
    {
        // 发送前要剩下的时间（秒）：一次调用的最短等待 5 秒加回读预留 10 秒，再留余量。不够就不发送。
        internal const int SaveSeconds = 20;
        internal const string TimeShort = "本请求剩余时间不足，未发送保存请求，未保存";
        const string LineCols = "CONVERT(varchar(20), i_id) id, inid, ISNULL(ccode,'') ccode, md, mc, ISNULL(cdigest,'') cdigest, ISNULL(cbill,'') cbill,"
            + " ISNULL(cpzchcode,'') code, CONVERT(varchar(23), tvouchtime, 121) t,"
            + " ISNULL(coutsysname,'') outsys, ISNULL(coutno_id,'') outno,"
            + " CONVERT(int, ISNULL(bvalueedit,1)) ve, CONVERT(int, ISNULL(bcodeedit,1)) ce, ISNULL(ccodecontrol,'') cc,"
            + " CONVERT(varchar(12), i_id) + '/' + ISNULL(CONVERT(varchar(40), RowGuid),'') mark FROM GL_accvouch";
        internal const string LineSql = "SELECT " + LineCols + GlState.KeyWhere + " ORDER BY inid";
        // 新增的凭证按外部业务号一次读出全部分录（不先找号再按号读：两次之间凭证号可能被整理）；i_id 高于发送前，
        // 号即使与旧凭证重复也不会读到旧的。正常只有一张，多张是重号。
        internal const string OutNoSql = "SELECT ino_id, " + LineCols + " WHERE iyear=? AND iperiod=? AND csign=?"
            + " AND coutno_id=? AND i_id > CONVERT(bigint, ?) ORDER BY ino_id, inid";
        internal const string ArapAimSql = "SELECT CONVERT(varchar(12), COUNT(*)) FROM {detail} d WHERE d.cPZid=? AND ISNULL(d.ino_id,0)>0"
            + " AND NOT EXISTS (SELECT 1 FROM GL_accvouch g WHERE g.iyear=? AND g.iperiod=? AND g.csign=? AND g.ino_id=?"
            + " AND g.inid=d.ino_id AND g.ccode=d.cCode)";
        // U8 填制凭证的取号过程（VoucherRule：GetXHNum("PZ", "GL")），自带事务并提交；没有保存成功只留断号，与 U8 一样。
        const string NumberSql = "SET NOCOUNT ON; DECLARE @n nvarchar(30); "
            + "EXEC Ap_Proc_CancelNo @cType=?, @cFlag=?, @cID=N'', @iNum=@n OUTPUT; SELECT @n AS no";
        const string StartSql = "SELECT CONVERT(varchar(23), GETDATE(), 121) t, CONVERT(varchar(20), ISNULL(MAX(i_id),0)) id FROM GL_accvouch";

        public static ApiResult Create(WorkContext ctx, GlSaveAsk ask)
        {
            Insert(ctx, ask);
            return ApiResult.Ok(GlOps.Body(ask.Key));
        }

        // 新增一张凭证，全部凭证新增共用。没有指定凭证号时：手工编号（总账选项 bProofSndSprt）由桥取号（本期该类别最大号 + 1），
        // 自动编号由 U8 保存时取号；没有给外部业务号时先取号。返回即已保存并核对，凭证号在 ask.Key.No；
        // U8 拒绝 409 u8_rejected、没有送出 409 / 502、结果不明 504 outcome_unknown。
        internal static void Insert(WorkContext ctx, GlSaveAsk ask)
        {
            RequireTime(ctx);
            GlKey key = ask.Key;
            try
            {
                if (key.No == 0)
                {
                    bool manual;
                    key.No = GlFxCheck.Number(ctx.Conn, key.Year, key.Period, key.Sign, 0, out manual);
                    ask.Known = manual;
                }
                if (ask.OutNo.Length == 0)
                {
                    ask.OutNo = NewOutNo(ctx.Conn);
                }
            }
            catch (BridgeException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw PreSendError(ctx, "取号", ex);
            }
            Save(ctx, ask, null);
        }

        static string NewOutNo(object conn)
        {
            string no = (Rows.Scalar(conn, NumberSql, new object[] { "PZ", "GL" }) ?? "").Trim();
            if (no.Length == 0)
            {
                throw new BridgeException(409, "u8_rejected", "U8 未返回外部业务号（Ap_Proc_CancelNo 返回空），未保存");
            }
            return no;
        }

        public static ApiResult Update(WorkContext ctx, GlSaveAsk ask)
        {
            Replace(ctx, ask);
            if (ask.Carry.IsArap && !string.IsNullOrEmpty(ask.OutNo))
            {
                FinishArap(ctx, ask);
            }
            return ApiResult.Ok(GlOps.Body(ask.Key));
        }

        // 原号整张替换：U8 整张删掉重插（同一凭证号，新的 i_id / RowGuid）。保存前记下第 1 行，回读时用来判断是否已被替换。
        // 结果的含义同 Insert；往来明细的指向和摘要由调用方处理。
        internal static void Replace(WorkContext ctx, GlSaveAsk ask)
        {
            RequireTime(ctx);
            string before;
            try
            {
                before = Mark(Rows.Query(ctx.Conn, LineSql, GlSql.KeyArgs(ask.Key), 1));
            }
            catch (BridgeException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw PreSendError(ctx, "读取原凭证", ex);
            }
            Save(ctx, ask, before);
        }

        static void Save(WorkContext ctx, GlSaveAsk ask, string before)
        {
            RequireTime(ctx);
            GlSaveStart start = ReadStart(ctx);
            GlFxReply reply = Post(ctx, ask);
            BridgeException idle = GlSaveCheck.NotRun(reply);
            if (idle != null)
            {
                throw idle;
            }
            GlKey key = ask.Key;
            int no = IdNo(ask, reply);
            if (no < 0)
            {
                CoRows.Note(ctx.Item, "GlSave reply " + Clip(reply.Body));
                throw GlSaveCheck.Unknown(key, "U8 返回的凭证号与请求不符");
            }
            GlSaveFacts facts = Look(ctx, ask, no, start, before);
            BridgeException ex = GlSaveCheck.Verdict(key, reply, facts, ask.Update);
            if (ex != null)
            {
                throw ex;
            }
            CoRows.Note(ctx.Item, "凭证 " + key.Text());
        }

        // AR / AP 凭证保存后：事务起始先以归属锁确认凭证未变，再在锁内核对往来明细 ino_id 并按 bFillbackDigest 同步回写项目与摘要。
        static void FinishArap(WorkContext ctx, GlSaveAsk ask)
        {
            object conn = ctx.Conn;
            bool open = false;
            try
            {
                CoTrans.Begin(conn);
                open = true;
                if (GlState.LockOwned(conn, ask.Key, ask.OutNo) == null)
                {
                    throw new BridgeException(504, "outcome_unknown", GlSave.Saved(ask.Key, "回写前凭证已被改动或不存在"));
                }
                string detail = WriteoffSql.Detail(ask.Carry.OutSys.ToUpperInvariant());
                string bad = Rows.Scalar(conn, ArapAimSql.Replace("{detail}", detail), GlSql.With(new object[] { ask.OutNo }, GlSql.KeyArgs(ask.Key)));
                if (CoRows.AsId(bad) != 0)
                {
                    throw new BridgeException(504, "outcome_unknown", GlSave.Saved(ask.Key, "往来明细 ino_id 与凭证分录科目不符"));
                }
                ArapVoucherFill.SyncByPzId(conn, ask.Carry.OutSys, ask.Key, ask.OutNo);
                CoTrans.CommitSeen(conn);
                open = false;
            }
            catch (Exception ex)
            {
                CoRows.CatchTran(conn, ctx.Item, open);
                BridgeException known = ex as BridgeException;
                if (known != null && known.Code == "outcome_unknown")
                {
                    throw;
                }
                CoRows.Note(ctx.Item, "GlSaveArapFill " + GlPostTx.FirstLine(ex.Message));
                throw new BridgeException(504, "outcome_unknown", GlSave.Saved(ask.Key, "往来明细摘要 / 项目回写失败"));
            }
        }

        // 回应里的凭证号：0 没有；-1 格式不对、与年度期间或类别不符，或键已知时与请求的号不同。
        internal static int IdNo(GlSaveAsk ask, GlFxReply reply)
        {
            if (reply.Status != 200)
            {
                return 0;
            }
            int no = GlSaveDto.NoOf(reply.Body, GlSaveDto.YPeriod(ask.Key), ask.Seq);
            return no > 0 && ask.Known && no != ask.Key.No ? -1 : no;
        }

        static GlSaveStart ReadStart(WorkContext ctx)
        {
            try
            {
                return Start(ctx.Conn);
            }
            catch (BridgeException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw PreSendError(ctx, "读取高水位", ex);
            }
        }

        static GlSaveStart Start(object conn)
        {
            Dictionary<string, object> row = Rows.One(conn, StartSql, new object[0]);
            GlSaveStart start = new GlSaveStart();
            start.Since = GlSql.Col(row, "t");
            long id;
            long.TryParse(GlSql.Col(row, "id"), NumberStyles.None, CultureInfo.InvariantCulture, out id);
            start.BeforeId = id;
            return start;
        }

        // 回读一张凭证的行数上限：复制的草稿可以超过 1000 行（GlReverseSrc.MaxLines），多读一行才看得出多了。
        internal static int Limit(GlSaveAsk ask)
        {
            return Math.Max(1000, ask.Draft.Lines.Count + 1);
        }

        static GlFxReply Post(WorkContext ctx, GlSaveAsk ask)
        {
            if (ctx.Session == null)
            {
                throw new BridgeException(500, "internal", "总账凭证保存需要登录对象");
            }
            string token = ReadToken(ctx, delegate { return ctx.Session.Token; });
            string json = BuildJson(ctx, ask);
            RequireTime(ctx);
            CoRows.Note(ctx.Item, "GlSave SaveVoucher " + (ask.Update ? "update " : "create ") + Desc(ask.Key) + " " + ask.OutNo);
            int seconds = GlFxSave.Budget(GlFxConfig.Seconds, ctx.Item.DeadlineUtcTicks, DateTime.UtcNow.Ticks);
            GlFxReply reply = SendSafe(delegate { return GlFxHttp.Post(GlFxConfig.Base + GlFxHttp.SavePath, token, json, seconds); });
            reply.Body = GlFxHttp.Scrub(reply.Body, token);
            reply.Error = GlFxHttp.Scrub(reply.Error, token);
            if (!reply.Sent)
            {
                throw new BridgeException(502, "u8_service_error", "无法连接本机 U8 应用服务（" + GlFxConfig.Base + "）：" + reply.Error
                    + "；请确认 U8FAGHttpPool 服务已启动，未保存");
            }
            CoRows.Note(ctx.Item, "GlSave HTTP " + Int(reply.Status) + (reply.TimedOut ? " timeout" : "")
                + (reply.Status == 200 ? "" : " " + Clip(GlPostTx.FirstLine(reply.Body))));
            return reply;
        }

        // 读取登录凭据：COM 等意外异常归入发送前转换（502 未保存），保留显式 BridgeException 与 CheckToken 校验。
        internal static string ReadToken(WorkContext ctx, Func<string> read)
        {
            string token;
            try
            {
                token = read();
            }
            catch (BridgeException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw PreSendError(ctx, "读取登录凭据", ex);
            }
            GlFxHttp.CheckToken(token);
            return token;
        }

        static string BuildJson(WorkContext ctx, GlSaveAsk ask)
        {
            try
            {
                return GlSaveDto.Json(ask);
            }
            catch (BridgeException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw PreSendError(ctx, "组装凭证报文", ex);
            }
        }

        internal static void RequireTime(WorkContext ctx)
        {
            long deadline = ctx != null && ctx.Item != null ? ctx.Item.DeadlineUtcTicks : 0;
            if (!PeriodGlRun.Enough(deadline, DateTime.UtcNow.Ticks, SaveSeconds))
            {
                throw new BridgeException(409, "state_mismatch", TimeShort);
            }
        }

        // 发送前的意外异常（尚未发往 U8 应用服务）：一律转为 502 u8_service_error「…，未保存」。
        internal static BridgeException PreSendError(WorkContext ctx, string step, Exception ex)
        {
            string detail = GlFxHttp.Scrub(GlPostTx.FirstLine(ex == null ? "" : ex.Message), "");
            if (ctx != null && ctx.Item != null)
            {
                CoRows.Note(ctx.Item, "GlSavePreSend " + step + " " + detail);
            }
            return new BridgeException(502, "u8_service_error", "保存凭证前" + step + "失败，请稍后重试，未保存");
        }

        // 发送中的意外异常按已发出处理，交由后续回读定性。
        internal static GlFxReply SendSafe(Func<GlFxReply> call)
        {
            try
            {
                return call();
            }
            catch (Exception ex)
            {
                GlFxReply reply = new GlFxReply();
                reply.Sent = true;
                reply.Error = GlPostTx.FirstLine(ex.Message);
                return reply;
            }
        }

        // 在一条新连接上回读，填定性用的事实。no：回应里的凭证号（0 没有）。回读失败 504。
        static GlSaveFacts Look(WorkContext ctx, GlSaveAsk ask, int no, GlSaveStart start, string before)
        {
            object fresh = null;
            try
            {
                fresh = ctx.OpenFresh();
                if (no > 0)
                {
                    ask.Key.No = no;
                }
                return ask.Update ? ByKey(fresh, ask, no > 0, start, before) : ByOutNo(fresh, ask, no, start);
            }
            catch (Exception ex)
            {
                CoRows.Note(ctx.Item, "GlSaveReadback " + GlPostTx.FirstLine(ex.Message));
                throw no > 0 ? new BridgeException(504, "outcome_unknown", GlSave.Saved(ask.Key, "回读失败"))
                    : GlSaveCheck.Unknown(ask.Key, "回读失败");
            }
            finally
            {
                AdoXml.Close(fresh);
            }
        }

        static GlSaveFacts ByKey(object conn, GlSaveAsk ask, bool idValid, GlSaveStart start, string before)
        {
            List<Dictionary<string, object>> rows = Rows.Query(conn, LineSql, GlSql.KeyArgs(ask.Key), Limit(ask));
            GlSaveFacts f = new GlSaveFacts();
            f.IdValid = idValid;
            f.KeyRows = rows.Count > 0;
            f.KeyChanged = before != null && f.KeyRows && Mark(rows) != before;
            if (GlSaveCheck.Ours(ask, rows, start, before))
            {
                f.Ours = true;
                f.OursCode = GlSaveCheck.HasCode(rows);
            }
            return f;
        }

        // 新增：按本次送出的外部业务号找。no：回应里的凭证号（0 没有），有时须与找到的相同。找到恰好一张且不与已知号冲突时填进键。
        static GlSaveFacts ByOutNo(object conn, GlSaveAsk ask, int no, GlSaveStart start)
        {
            GlKey key = ask.Key;
            List<Dictionary<string, object>> rows = Rows.Query(conn, OutNoSql, new object[] { key.Year, key.Period, key.Sign, ask.OutNo,
                start.BeforeId.ToString(CultureInfo.InvariantCulture) }, Limit(ask));
            return FactsByOutNo(ask, no, start, rows);
        }

        // 纯逻辑（--selftest 直接覆盖）：发送前凭证号已知且找到的凭证号不同时不接受（Sent=1、Ours=false，不改写 key.No，记录实际找到的号）。
        internal static GlSaveFacts FactsByOutNo(GlSaveAsk ask, int no, GlSaveStart start, List<Dictionary<string, object>> rows)
        {
            GlKey key = ask.Key;
            GlSaveFacts f = new GlSaveFacts();
            f.IdValid = no > 0;
            f.OutNo = ask.OutNo ?? "";
            if (rows.Count == 0)
            {
                return f;
            }
            int first = GlSql.Int(rows[0], "ino_id");
            f.Sent = first == GlSql.Int(rows[rows.Count - 1], "ino_id") ? 1 : 2;
            if (f.Sent > 1)
            {
                return f;
            }
            f.FoundNo = first;
            if (ask.Known && first != key.No)
            {
                return f;
            }
            key.No = first;
            if ((no == 0 || no == first) && GlSaveCheck.Ours(ask, rows, start, null))
            {
                f.Ours = true;
                f.OursCode = GlSaveCheck.HasCode(rows);
            }
            return f;
        }

        // 第 1 行（inid 最小）的 i_id / RowGuid；没有行时为空串。
        static string Mark(List<Dictionary<string, object>> rows)
        {
            return rows.Count == 0 ? "" : GlSql.Col(rows[0], "mark");
        }

        static string Desc(GlKey key)
        {
            return Int(key.Year) + "-" + Int(key.Period) + "-" + key.Sign + "-" + Int(key.No);
        }

        static string Clip(string text)
        {
            string t = text ?? "";
            return t.Length > 200 ? t.Substring(0, 200) : t;
        }

        static string Int(int value)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }
    }
}
