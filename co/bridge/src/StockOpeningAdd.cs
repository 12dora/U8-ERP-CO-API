using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 一次期初结存新增里已写入事务的单张单据（记录回读核对后的落库值）。
    internal sealed class OpeningCreated
    {
        public OpeningEntry Entry;
        public int Id;
        public int AutoId;
        public string Code;
        public string Wh;
        public string Inv;
        public decimal Qty;
    }

    // 期初结存单新增（stock_opening create）：走 USERPCO.VoucherCO.Insert("34", …)，在请求连接的单个 CoTrans 事务里
    // 逐行保存（每行建成一张单据，单号由 U8 按 ID 自编）。空白模板取 U8 期初视图 kcinit 并补 0 as id_1、'' as editprop：
    // USERPDMO.OtherInPst.Insert 无条件写 rsBody.Fields("Id_1")，KCQCHead/KCQCBody 及 Load("34", …, bGetBlank=true)
    // 均不含该列（缺列即报 ADO 3265「在对应所需名称或序数的集合中，未找到项目」）；U8 自身的 kcinit 录入与导入均用该结构。
    // 任一行失败整笔事务回滚，不留半截单据；预演走回滚模式（DryRunModes.Rollback）。
    internal static class StockOpeningAdd
    {
        internal const string BlankSql = "select *, 0 as id_1, '' as editprop from kcinit where 1=2";
        const string DetailSql = "select convert(varchar(20), h.ID) as id, isnull(h.cCode, N'') as code,"
            + " isnull(h.cWhCode, N'') as wh, convert(varchar(20), b.AutoID) as autoid,"
            + " isnull(b.cInvCode, N'') as inv, convert(varchar(40), isnull(b.iQuantity, 0)) as qty,"
            + " convert(varchar(40), isnull(b.iUnitCost, 0)) as cost, convert(varchar(40), isnull(b.iPrice, 0)) as price,"
            + " isnull(b.cBatch, N'') as batch"
            + " from rdrecord34 h join rdrecords34 b on b.ID=h.ID"
            + " where h.ID=? and h.cVouchType=N'34' and h.bIsSTQc=1";
        const string PosCheckSql = "select convert(varchar(20), RdsID) as rds, cWhCode as wh, cInvCode as inv, cPosCode as pos,"
            + " convert(varchar(40), isnull(iQuantity, 0)) as qty, convert(varchar(5), isnull(bRdFlag, 0)) as flag"
            + " from InvPosition where RdID=? and cVouchType=N'34'";

        sealed class SaveRun
        {
            public WorkContext Ctx;
            public VoucherKind Kind;
            public List<OpeningEntry> Entries;
            public List<Dictionary<string, string>> Projects;
            public string Maker;
            public string Vt;
            public HashSet<int> SeenIds = new HashSet<int>();
            public bool Wrote;
        }

        public static ApiResult Create(WorkContext ctx, VoucherKind kind, Dictionary<string, object> head, object[] lines,
            string day)
        {
            object[] rawLines = lines ?? new object[0];
            List<OpeningEntry> entries = StockOpeningEntries.Entries(head, rawLines, day);
            if (entries.Count == 0)
            {
                throw BridgeException.BadField("lines", LineCap.BodyRange(1));
            }
            StockOpeningCheck.Run(ctx.Conn, entries);
            SaveRun run = Prepare(ctx, kind, entries, rawLines);
            List<OpeningCreated> created = RunInTran(run);
            List<Dictionary<string, object>> docs = ConfirmCommitted(ctx, created);
            return Done(ctx, kind, docs, day);
        }

        static SaveRun Prepare(WorkContext ctx, VoucherKind kind, List<OpeningEntry> entries, object[] rawLines)
        {
            SaveRun run = new SaveRun();
            run.Ctx = ctx;
            run.Kind = kind;
            run.Entries = entries;
            run.Projects = ResolveProjects(ctx, entries, rawLines);
            run.Maker = ctx.Session.OperatorName == null ? "" : ctx.Session.OperatorName.Trim();
            run.Vt = MetaFieldsVt.Stamp(ctx.Conn, kind);
            return run;
        }

        // 在开事务之前完成项目字段校验与档案查询，并登记到 ctx.Projects 供事务内 Recheck 复核。
        static List<Dictionary<string, string>> ResolveProjects(WorkContext ctx, List<OpeningEntry> entries, object[] rawLines)
        {
            List<Dictionary<string, string>> list = new List<Dictionary<string, string>>();
            StockProject project = new StockProject(ctx);
            object blank = null;
            object emptyRow = null;
            try
            {
                for (int i = 0; i < entries.Count; i++)
                {
                    Dictionary<string, object> sent = rawLines[i] as Dictionary<string, object>;
                    if (!HasProjectKey(sent))
                    {
                        list.Add(null);
                        continue;
                    }
                    if (blank == null)
                    {
                        blank = DomRows.Blank(ctx.Conn, BlankSql);
                        emptyRow = DomRows.AddRow(blank);
                    }
                    list.Add(project.Resolve(sent, emptyRow, FieldPath.Item("lines", i)));
                }
                return list;
            }
            finally
            {
                ComUtil.ReleaseOne(emptyRow);
                ComUtil.Final(blank);
            }
        }

        static bool HasProjectKey(Dictionary<string, object> fields)
        {
            if (fields == null)
            {
                return false;
            }
            foreach (string key in fields.Keys)
            {
                if (StockProject.IsKey(key))
                {
                    return true;
                }
            }
            return false;
        }

        static List<OpeningCreated> RunInTran(SaveRun run)
        {
            WorkContext ctx = run.Ctx;
            object conn = ctx.Conn;
            object co = null;
            bool open = false;
            List<OpeningCreated> created = new List<OpeningCreated>();
            try
            {
                co = StockCall.OpenCo(ctx);
                CoTrans.Begin(conn);
                open = true;
                ctx.Item.TranBefore = CoTrans.Count(conn);
                StockProject.Recheck(ctx, conn);
                for (int i = 0; i < run.Entries.Count; i++)
                {
                    OpeningCreated one = InsertOne(run, co, run.Entries[i], run.Projects[i]);
                    created.Add(one);
                    DryRun.Created(run.Kind, one.Id);
                }
                DryRun.Set("entries", run.Entries.Count);
                IdemMark.Result(run.Kind.Name, created[0].Id, created[0].Code);
                ctx.Item.TranAfter = CoTrans.Count(conn);
                CoTrans.CommitSeen(conn);
                open = false;
                return created;
            }
            catch (DryRunDone)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw StockCall.FailIn(ctx, ex, open, run.Wrote);
            }
            finally
            {
                ComUtil.Final(co);
            }
        }

        static OpeningCreated InsertOne(SaveRun run, object co, OpeningEntry entry, Dictionary<string, string> project)
        {
            WorkContext ctx = run.Ctx;
            object domH = null;
            object domB = null;
            object pos = null;
            object msg = null;
            try
            {
                BuildDoms(run, entry, project, out domH, out domB);
                pos = Rows.NewDom();
                msg = Rows.NewDom();
                int[] refs;
                object[] args = StockCall.InsertArgs(run.Kind, StockCall.Forms(domH, domB, pos, ctx.Conn, msg), out refs);
                StockAt at = StockCall.AtFor("Insert", args, refs, null);
                SavedAsk saved = SavedVoucher.Track(at, ctx.Item, run.Kind, domH, false);
                OpeningCreated verified = new OpeningCreated();
                AttachSaveCheck(at, run, entry, saved, verified);
                RunInsert(ctx, co, at, entry.Line, run.Entries.Count > 1);
                run.Wrote = true;
                return verified;
            }
            finally
            {
                ComUtil.Final(msg);
                ComUtil.Final(pos);
                ComUtil.Final(domB);
                ComUtil.Final(domH);
            }
        }

        static void BuildDoms(SaveRun run, OpeningEntry entry, Dictionary<string, string> project, out object domH, out object domB)
        {
            object conn = run.Ctx.Conn;
            domH = DomRows.Blank(conn, BlankSql);
            domB = DomRows.Blank(conn, BlankSql);
            List<string> schema = DomRows.Schema(domH);
            Dictionary<string, string> row = StockOpeningEntries.RowValues(entry, schema, run.Maker, run.Vt, project != null);
            ApplyProject(schema, row, project);
            StockUnits.Apply(conn, schema, row, "iQuantity", "iNum", false);
            StockCall.AppendRow(domH, row);
            StockCall.AppendRow(domB, row);
        }

        static void ApplyProject(List<string> schema, Dictionary<string, string> row, Dictionary<string, string> project)
        {
            if (project == null)
            {
                return;
            }
            foreach (KeyValuePair<string, string> kv in project)
            {
                for (int i = 0; i < schema.Count; i++)
                {
                    if (string.Equals(schema[i], kv.Key, StringComparison.OrdinalIgnoreCase))
                    {
                        row[schema[i]] = kv.Value;
                        break;
                    }
                }
            }
        }

        static void AttachSaveCheck(StockAt at, SaveRun run, OpeningEntry entry, SavedAsk saved, OpeningCreated verified)
        {
            StockCheck inner = at.After;
            at.After = delegate(object conn)
            {
                if (inner != null)
                {
                    inner(conn);
                }
                if (saved.Id <= 0 || run.SeenIds.Contains(saved.Id))
                {
                    throw new BridgeException(409, "u8_rejected", "U8 保存后的期初结存单标识异常或重复，已回滚");
                }
                List<Dictionary<string, object>> details = Rows.Query(conn, DetailSql, new object[] { saved.Id }, 5);
                OpeningCreated got;
                if (!DetailMatches(details, entry, saved.Id, out got))
                {
                    throw new BridgeException(409, "u8_rejected", "U8 保存后的期初结存单明细与请求不一致，已回滚");
                }
                CheckPosAfter(conn, entry, saved.Id, got.AutoId);
                run.SeenIds.Add(saved.Id);
                CopyCreated(verified, got, saved.SavedCode);
            };
        }

        static void CheckPosAfter(object conn, OpeningEntry entry, int id, int autoId)
        {
            string wantPos;
            if (!entry.Fields.TryGetValue("cposition", out wantPos) || wantPos.Length == 0)
            {
                return;
            }
            List<Dictionary<string, object>> rows = Rows.Query(conn, PosCheckSql, new object[] { id }, 5);
            if (!InvPosMatches(rows, autoId, entry.Wh, entry.Inv, wantPos, entry.Qty))
            {
                throw new BridgeException(409, "u8_rejected", "U8 保存后的货位记录与请求不一致，已回滚");
            }
        }

        static void CopyCreated(OpeningCreated dst, OpeningCreated src, string fallbackCode)
        {
            dst.Entry = src.Entry;
            dst.Id = src.Id;
            dst.AutoId = src.AutoId;
            dst.Code = src.Code.Length > 0 ? src.Code : (fallbackCode ?? "");
            dst.Wh = src.Wh;
            dst.Inv = src.Inv;
            dst.Qty = src.Qty;
        }

        // 纯函数，--selftest 覆盖：保存后的单据恰好一条明细且标识、仓库、存货、数量、单价金额（送了时）与批号一致。
        internal static bool DetailMatches(List<Dictionary<string, object>> rows, OpeningEntry entry, int wantId,
            out OpeningCreated stored)
        {
            stored = null;
            if (rows == null || rows.Count != 1 || entry == null || wantId <= 0)
            {
                return false;
            }
            Dictionary<string, object> row = rows[0];
            int id = CoRows.AsId(CoRows.Col(row, "id"));
            int autoId = CoRows.AsId(CoRows.Col(row, "autoid"));
            decimal qty;
            if (id != wantId || autoId <= 0 || !StockUnits.Dec(CoRows.Col(row, "qty"), out qty)
                || StockUnits.Round6(qty) != StockUnits.Round6(entry.Qty))
            {
                return false;
            }
            if (!DetailFieldsMatch(row, entry))
            {
                return false;
            }
            stored = BuildCreated(entry, row, id, autoId, qty);
            return true;
        }

        static bool DetailFieldsMatch(Dictionary<string, object> row, OpeningEntry entry)
        {
            if (!Same(CoRows.Col(row, "wh"), entry.Wh) || !Same(CoRows.Col(row, "inv"), entry.Inv))
            {
                return false;
            }
            string wantBatch;
            entry.Fields.TryGetValue("cbatch", out wantBatch);
            if (!Same(CoRows.Col(row, "batch"), wantBatch ?? ""))
            {
                return false;
            }
            if (!entry.HasCost)
            {
                return true;
            }
            decimal cost;
            decimal price;
            return StockUnits.Dec(CoRows.Col(row, "cost"), out cost)
                && StockUnits.Dec(CoRows.Col(row, "price"), out price)
                && StockUnits.Round6(cost) == StockUnits.Round6(entry.Cost)
                && StockUnits.Round2(price) == StockUnits.Round2(entry.Price);
        }

        static OpeningCreated BuildCreated(OpeningEntry entry, Dictionary<string, object> row, int id, int autoId,
            decimal qty)
        {
            OpeningCreated s = new OpeningCreated();
            s.Entry = entry;
            s.Id = id;
            s.AutoId = autoId;
            s.Code = CoRows.Col(row, "code").Trim();
            s.Wh = CoRows.Col(row, "wh").Trim();
            s.Inv = CoRows.Col(row, "inv").Trim();
            s.Qty = decimal.Parse(StockOpeningValue.Format(qty), NumberStyles.Float, CultureInfo.InvariantCulture);
            return s;
        }

        // 纯函数，--selftest 覆盖：货位仓单行保存后，本单在 InvPosition 中恰好一条记录且 RdsID、仓库、存货、货位、方向与数量一致。
        internal static bool InvPosMatches(List<Dictionary<string, object>> rows, int autoId, string wh, string inv,
            string pos, decimal qty)
        {
            if (rows == null || rows.Count != 1 || autoId <= 0)
            {
                return false;
            }
            Dictionary<string, object> row = rows[0];
            decimal got;
            return CoRows.AsId(CoRows.Col(row, "rds")) == autoId
                && Same(CoRows.Col(row, "wh"), wh)
                && Same(CoRows.Col(row, "inv"), inv)
                && Same(CoRows.Col(row, "pos"), pos)
                && CoRows.Col(row, "flag") == "1"
                && StockUnits.Dec(CoRows.Col(row, "qty"), out got)
                && StockPosVerify.DecEq(got, qty);
        }

        static void RunInsert(WorkContext ctx, object co, StockAt at, int line, bool numbered)
        {
            try
            {
                StockCall.RunIn(ctx, co, at);
            }
            catch (BridgeException ex)
            {
                if (numbered && ex.Status == 409 && ex.Code == "u8_rejected")
                {
                    throw new BridgeException(409, "u8_rejected", FormatLineError(line, ex.Message, true));
                }
                throw;
            }
        }

        internal static string FormatLineError(int line, string message, bool numbered)
        {
            string text = (message ?? "").Trim();
            if (text.Length == 0)
            {
                text = "U8 拒绝了操作";
            }
            return numbered ? "第 " + (line + 1).ToString(CultureInfo.InvariantCulture) + " 行：" + text : text;
        }

        // 提交后在新连接上逐张回读确认已落库并核对明细；任一张读不到、重复、明细不符或查询异常一律 504 outcome_unknown。
        static List<Dictionary<string, object>> ConfirmCommitted(WorkContext ctx, List<OpeningCreated> created)
        {
            object conn = null;
            try
            {
                conn = ctx.OpenFresh();
                List<Dictionary<string, object>> docs = new List<Dictionary<string, object>>();
                HashSet<int> seen = new HashSet<int>();
                for (int i = 0; i < created.Count; i++)
                {
                    if (!seen.Add(created[i].Id))
                    {
                        throw new BridgeException(504, "outcome_unknown", UnknownText(created));
                    }
                    List<Dictionary<string, object>> rows = Rows.Query(conn, DetailSql, new object[] { created[i].Id }, 5);
                    OpeningCreated stored;
                    if (!DetailMatches(rows, created[i].Entry, created[i].Id, out stored))
                    {
                        throw new BridgeException(504, "outcome_unknown", UnknownText(created));
                    }
                    if (stored.Code.Length == 0)
                    {
                        stored.Code = created[i].Code;
                    }
                    docs.Add(Doc(stored));
                }
                return docs;
            }
            catch (BridgeException ex)
            {
                if (ex.Code == "outcome_unknown")
                {
                    throw;
                }
                CoRows.Note(ctx.Item, "期初新增提交后回读失败：" + ex.Message);
                throw new BridgeException(504, "outcome_unknown", UnknownText(created));
            }
            catch (Exception ex)
            {
                CoRows.Note(ctx.Item, "期初新增提交后回读失败：" + ex.Message);
                throw new BridgeException(504, "outcome_unknown", UnknownText(created));
            }
            finally
            {
                AdoXml.Close(conn);
            }
        }

        internal static Dictionary<string, object> Doc(OpeningCreated s)
        {
            Dictionary<string, object> doc = new Dictionary<string, object>();
            doc["id"] = s.Id;
            doc["code"] = s.Code ?? "";
            doc["line"] = s.Entry.Line;
            doc["wh"] = s.Wh ?? "";
            doc["inv"] = s.Inv ?? "";
            doc["qty"] = s.Qty;
            return doc;
        }

        static string UnknownText(List<OpeningCreated> created)
        {
            List<string> ids = new List<string>();
            for (int i = 0; i < created.Count; i++)
            {
                ids.Add(created[i].Id.ToString(CultureInfo.InvariantCulture));
            }
            return "已保存但提交后未能读回全部期初结存单，标识 " + string.Join(",", ids.ToArray());
        }

        // 响应：docs 每行一张（id、code、line 为请求下标、wh、inv、qty），顶层 id / code 取第一张（与其他类型的新增兼容）。
        static ApiResult Done(WorkContext ctx, VoucherKind kind, List<Dictionary<string, object>> docs, string day)
        {
            CoRows.Note(ctx.Item, "期初新增 ids=" + JoinIds(docs));
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["ok"] = true;
            body["type"] = kind.Name ?? "";
            body["id"] = docs[0]["id"];
            body["code"] = docs[0]["code"];
            body["docs"] = docs;
            body["count"] = docs.Count;
            body["date"] = day;
            return ApiResult.Ok(body);
        }

        static string JoinIds(List<Dictionary<string, object>> docs)
        {
            List<string> ids = new List<string>();
            for (int i = 0; i < docs.Count; i++)
            {
                ids.Add(((int)docs[i]["id"]).ToString(CultureInfo.InvariantCulture));
            }
            return string.Join(",", ids.ToArray());
        }

        static bool Same(string a, string b)
        {
            return string.Equals((a ?? "").Trim(), (b ?? "").Trim(), StringComparison.OrdinalIgnoreCase);
        }
    }
}
