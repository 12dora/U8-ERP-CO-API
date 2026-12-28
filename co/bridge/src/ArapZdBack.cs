using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace U8Co
{
    // U8 制单引擎（ArapZdEngine）生成的凭证保存后的参数化回写与核对（与 U8 一致）：
    // 全部语句均由调用方包在单一 CoTrans 事务里；表名与列名全为常量，业务值仅进参数。
    // 关键边界：SaleBillVouchs / PurBillVouchs 仅在 2* / 0* / XJ 样式回写，9P / 9G 绝不触碰发票表体。
    internal static class ArapZdBack
    {
        const string Day = "cast(convert(date, ?, 23) as datetime)";
        static readonly string[] Tables = new string[] { "Ar_Detail", "Ap_Detail" };

        internal const string HeadPatchSql = "update GL_accvouch set coutsysname=?, coutsign=?, coutno_id=?, coutbillsign=?, coutid=?, "
            + "coutaccset=?, ioutyear=?, ioutperiod=?, doutbilldate=" + Day + ", doutdate=" + Day + ", bvouchAddordele=1, "
            + ArapVoucherParity.HeadSet + GlState.KeyWhere + " and isnull(ibook,0)=0";

        internal const string LinePatchSql = "update GL_accvouch set coutbillsign=?, coutid=?, doutdate=" + Day + ", "
            + ArapVoucherParity.RoleSet + GlState.KeyWhere + " and isnull(ibook,0)=0 and inid=?";

        // 补齐凭证来源列、逐行 coutbillsign / coutid / doutdate / 受控编辑锁、GL_CodeRemark 与 GL_CashTable.csign。
        public static void PatchGl(object conn, ZdOutput output, string flag, string acc)
        {
            VoucherPlan plan = output.Plan;
            GlKey key = plan.Key;
            DateTime day = DateTime.ParseExact(plan.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture);
            ZdLineInfo first = output.Lines[0];
            object[] head = new object[]
            {
                flag, plan.OutSign, plan.PzId, first.OutBillSign, first.OutId, acc ?? "",
                day.Year, day.Month, plan.Date, LineDate(first, plan.Date)
            };
            GlSql.Exec(conn, HeadPatchSql, GlSql.With(GlSql.With(head, ArapVoucherParity.Role("")), GlSql.KeyArgs(key)));
            for (int i = 0; i < output.Lines.Count; i++)
            {
                ZdLineInfo line = output.Lines[i];
                object[] lead = new object[] { line.OutBillSign, line.OutId, LineDate(line, plan.Date) };
                object[] withRole = GlSql.With(lead, ArapVoucherParity.Role(line.Control));
                GlSql.Exec(conn, LinePatchSql, GlSql.With(GlSql.With(withRole, GlSql.KeyArgs(key)), new object[] { line.Entry }));
            }
            ArapVoucherParity.RestoreLineMeta(conn, key, plan.Draft, plan.Operators);
            GlSql.Exec(conn, ArapVoucherBack.RemarkDropSql, GlSql.KeyArgs(key));
            GlSql.Exec(conn, ArapVoucherBack.RemarkSql, GlSql.KeyArgs(key));
            GlSql.Exec(conn, "update GL_CashTable set csign=? where iyear=? and iPeriod=? and iSignSeq=? and iNo_id=? and csign is null",
                new object[] { key.Sign, key.Year, key.Period, plan.Seq, key.No });
        }

        static string LineDate(ZdLineInfo line, string fallback)
        {
            return line.OutDate != null && line.OutDate.Length == 10 ? line.OutDate : fallback;
        }

        // 处理制单回写（9P / 9G / 9H）：仅回写 Ar_Detail / Ap_Detail 与 9H 对应的收款单，绝不写发票表体 cClue。
        public static void MarkProc(object conn, ProcPlan plan, ZdOutput output)
        {
            VoucherPlan gl = plan.Gl;
            for (int i = 0; i < plan.Ask.CancelNos.Count; i++)
            {
                string no = plan.Ask.CancelNos[i];
                for (int t = 0; t < Tables.Length; t++)
                {
                    GlSql.Exec(conn, "update " + Tables[t] + " set cPZid=?, dPZDate=" + Day
                        + ", cGLSign=?, iGLno_id=?, isignseq=? where cCancelNo=? and cProcStyle=? and isnull(cPZid,N'')=N''",
                        new object[] { gl.PzId, gl.Date, gl.Key.Sign, gl.Key.No, gl.Key.Period, no, plan.Ask.Style });
                }
            }
            MarkProcEntries(conn, plan, output);
            if (plan.Ask.Style == "9H")
            {
                ArapProcVoucherBad.Mark(conn, plan);
            }
        }

        // 处理制单提交前核对：本方每条期望出分录（iFlag <> 6）的往来明细都已回写有效分录号（ino_id > 0）。
        public static string ProcEntryMismatch(object conn, ProcPlan plan)
        {
            int expected = ExpectedProcEntryRows(plan);
            if (expected == 0)
            {
                return null;
            }
            string table = WriteoffSql.Detail(plan.Ask.Flag);
            int linked = ArapProcVoucherBack.Count(conn,
                "select convert(varchar(12), count(*)) from " + table
                + " where cPZid=? and cProcStyle=? and isnull(iFlag,0)<>6 and isnull(ino_id,0)>0",
                new object[] { plan.Gl.PzId, plan.Ask.Style });
            if (linked != expected)
            {
                return "往来明细回写分录号（ino_id）" + linked.ToString(CultureInfo.InvariantCulture)
                    + " 行，应为 " + expected.ToString(CultureInfo.InvariantCulture) + " 行";
            }
            return null;
        }

        internal static int ExpectedProcEntryRows(ProcPlan plan)
        {
            int n = 0;
            for (int i = 0; i < plan.Rows.Count; i++)
            {
                ProcVoucherRow r = plan.Rows[i];
                if (r.Aid.Length > 0 && r.Ledger == plan.Ask.Flag && r.IFlag != 6)
                {
                    n++;
                }
            }
            return n;
        }

        static void MarkProcEntries(object conn, ProcPlan plan, ZdOutput output)
        {
            string table = WriteoffSql.Detail(plan.Ask.Flag);
            string pzId = plan.Gl.PzId;
            for (int i = 0; i < output.BackRows.Count; i++)
            {
                ZdBackRow br = output.BackRows[i];
                if (br.Entry <= 0 || br.CancelNo.Length == 0)
                {
                    continue;
                }
                MarkProcEntryRow(conn, table, pzId, plan.Ask.Style, br);
            }
        }

        static void MarkProcEntryRow(object conn, string table, string pzId, string style, ZdBackRow br)
        {
            long bid;
            if (IsInvoiceBodyTable(br.TableName) && long.TryParse(br.BillNoId, NumberStyles.Integer, CultureInfo.InvariantCulture, out bid))
            {
                GlSql.Exec(conn, "update " + table + " set ino_id=? where cPZid=? and cProcStyle=? and cCancelNo=? and iBVid=convert(bigint, ?) and cCode=?",
                    new object[] { br.Entry, pzId, style, br.CancelNo, br.BillNoId, br.Code });
                return;
            }
            if (br.TableName.Equals("Ap_CloseBills", StringComparison.OrdinalIgnoreCase)
                && long.TryParse(br.BillNoId, NumberStyles.Integer, CultureInfo.InvariantCulture, out bid))
            {
                GlSql.Exec(conn, "update " + table + " set ino_id=? where cPZid=? and cProcStyle=? and cCancelNo=? and iCoClosesID=convert(bigint, ?) and cCode=?",
                    new object[] { br.Entry, pzId, style, br.CancelNo, br.BillNoId, br.Code });
                return;
            }
            GlSql.Exec(conn, "update " + table + " set ino_id=? where cPZid=? and cProcStyle=? and cCancelNo=? and cCode=? and isnull(ino_id,0)=0",
                new object[] { br.Entry, pzId, style, br.CancelNo, br.Code });
        }

        // 合并制单（bUnite* 引擎路径）回写：回写每张单据的原始往来明细、ino_id / 摘要回填与单据表头 / 发票表体。
        public static void MarkDocs(object conn, VoucherPlan plan, ZdOutput output)
        {
            string num = plan.PzNum();
            bool digest = ArapVoucherFill.DigestByFlag(conn, plan.Doc.Flag);
            for (int i = 0; i < plan.Docs.Count; i++)
            {
                VoucherDoc doc = plan.Docs[i];
                object[] marks = new object[] { plan.PzId, plan.Date, plan.Key.Sign, plan.Key.No, plan.Key.Period };
                object[] own = new object[] { doc.Flag, doc.VType, doc.Code };
                GlSql.Exec(conn, ArapVoucherBack.MarkSql(doc.Detail), GlSql.With(marks, own));
                MarkDocEntries(conn, plan, doc, output.BackRows, digest);
                ArapVoucherBack.Heads(conn, doc, new object[] { plan.PzId, num, plan.Date });
            }
        }

        static void MarkDocEntries(
            object conn, VoucherPlan plan, VoucherDoc doc, List<ZdBackRow> backRows, bool digest)
        {
            Dictionary<int, List<object>> groups = GroupDocRowEntries(doc, backRows);
            foreach (KeyValuePair<int, List<object>> pair in groups)
            {
                for (int start = 0; start < pair.Value.Count; start += 200)
                {
                    List<object> chunk = pair.Value.GetRange(start, Math.Min(200, pair.Value.Count - start));
                    string sql = "update " + doc.Detail + " set ino_id=? where cPZid=? and Auto_ID in (?"
                        + new StringBuilder().Insert(0, ",?", chunk.Count - 1).ToString() + ")";
                    GlSql.Exec(conn, sql, GlSql.With(new object[] { pair.Key, plan.PzId }, chunk.ToArray()));
                    if (pair.Key > 0)
                    {
                        ArapVoucherFill.Apply(conn, plan, doc, pair.Key, chunk, digest);
                    }
                }
            }
        }

        // 保存前预检：非现结单据的每一条原始往来行（iFlag=0）必须能匹配到引擎生成的分录，否则 409（不写 ino_id=0）。
        internal static void CheckDocEntriesMatched(VoucherPlan plan, List<ZdBackRow> backRows)
        {
            for (int i = 0; i < plan.Docs.Count; i++)
            {
                if (!plan.Docs[i].IsXj)
                {
                    GroupDocRowEntries(plan.Docs[i], backRows);
                }
            }
        }

        internal static Dictionary<int, List<object>> GroupDocRowEntries(VoucherDoc doc, List<ZdBackRow> backRows)
        {
            Dictionary<int, List<object>> groups = new Dictionary<int, List<object>>();
            for (int i = 0; i < doc.Rows.Count; i++)
            {
                Dictionary<string, object> row = doc.Rows[i];
                int entry = MatchDocRowEntry(doc, row, backRows);
                if (entry <= 0)
                {
                    if (CoRows.Col(row, "iflag") == "0")
                    {
                        throw ArapVoucherDoc.Refuse("单据 " + doc.Code + " 的往来明细行（Auto_ID "
                            + CoRows.Col(row, "aid") + "）未能匹配到 U8 制单引擎生成的分录");
                    }
                    continue;
                }
                List<object> ids;
                if (!groups.TryGetValue(entry, out ids))
                {
                    ids = new List<object>();
                    groups[entry] = ids;
                }
                ids.Add(CoRows.Col(row, "aid"));
            }
            return groups;
        }

        internal static int MatchDocRowEntry(VoucherDoc doc, Dictionary<string, object> row, List<ZdBackRow> backRows)
        {
            string bvid = CoRows.Col(row, "bvid");
            string cid = CoRows.Col(row, "cid");
            string iflag = CoRows.Col(row, "iflag");
            string code = CoRows.Col(row, "cCode");
            int byAcct = 0;
            for (int i = 0; i < backRows.Count; i++)
            {
                ZdBackRow br = backRows[i];
                if (br.Entry <= 0 || !string.Equals(br.OutId, doc.Code, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                if (IsRowDirectHit(br, bvid, cid, iflag, code))
                {
                    return br.Entry;
                }
                if (byAcct == 0 && string.Equals(br.Code, code, StringComparison.OrdinalIgnoreCase))
                {
                    byAcct = br.Entry;
                }
            }
            return byAcct;
        }

        static bool IsRowDirectHit(ZdBackRow br, string bvid, string cid, string iflag, string code)
        {
            if (IsInvoiceBodyTable(br.TableName) && bvid != "0" && bvid == br.BillNoId)
            {
                return string.Equals(br.Code, code, StringComparison.OrdinalIgnoreCase);
            }
            if (br.TableName.Equals("Ap_CloseBills", StringComparison.OrdinalIgnoreCase) && cid != "0" && cid == br.BillNoId)
            {
                return string.Equals(br.Code, code, StringComparison.OrdinalIgnoreCase);
            }
            if (br.TableName.Equals("Ap_CloseBill", StringComparison.OrdinalIgnoreCase) && iflag == "6" && br.Link == 6)
            {
                return true;
            }
            return false;
        }

        // 现结发票（XJ）回写：回写 XJ 往来行、发票表体线索号（按 isnull(cClue,'')='' 保护，
        // 受控科目行另写 SaleBillVouchs.cIncomeSub / PurBillVouchs.cDebitHead）及关联的现结收付款单表头。
        public static void MarkXj(object conn, VoucherPlan plan, VoucherDoc doc, ZdOutput output)
        {
            int entry = XjEntry(output.BackRows);
            GlSql.Exec(conn, "update " + doc.Detail + " set cPZid=?, dPZDate=" + Day
                + ", cGLSign=?, iGLno_id=?, isignseq=?, ino_id=? where cFlag=? and cProcStyle=N'XJ' and cCancelNo=? and isnull(cPZid,N'')=N''",
                new object[] { plan.PzId, plan.Date, plan.Key.Sign, plan.Key.No, plan.Key.Period, entry, doc.Flag, doc.XjCancelNo });
            MarkXjInvoice(conn, plan, doc, output);
            if (doc.XjVouchId.Length > 0 && (doc.XjVouchType == "48" || doc.XjVouchType == "49"))
            {
                GlSql.Exec(conn, "update Ap_CloseBill set cPzID=?, cPZNum=?, doutbilldate=" + Day
                    + " where cFlag=? and cVouchType=? and cVouchID=? and isnull(cPzID,N'')=N''",
                    new object[] { plan.PzId, plan.PzNum(), plan.Date, doc.Flag, doc.XjVouchType, doc.XjVouchId });
            }
        }

        sealed class XjInvoiceSpec
        {
            public string Table;
            public string Fk;
            public string IdCol;
            public string SubCol;
        }

        static XjInvoiceSpec InvoiceSpecOf(string docKind)
        {
            if (docKind == "sale_invoice")
            {
                return new XjInvoiceSpec { Table = "SaleBillVouchs", Fk = "SBVID", IdCol = "AutoID", SubCol = "cIncomeSub" };
            }
            if (docKind == "purchase_invoice")
            {
                return new XjInvoiceSpec { Table = "PurBillVouchs", Fk = "PBVID", IdCol = "ID", SubCol = "cDebitHead" };
            }
            return null;
        }

        // U8 行为：保护 isnull(cClue,N'')=N'' 不覆写已制单表体；
        // 对 iLink in (0,1,5,6) 且 bCtrl=1（AR/AP 受控科目）的行回写 cIncomeSub/cDebitHead 及项目大类/编码/名称。
        static void MarkXjInvoice(object conn, VoucherPlan plan, VoucherDoc doc, ZdOutput output)
        {
            XjInvoiceSpec spec = InvoiceSpecOf(doc.DocKind);
            if (spec == null)
            {
                return;
            }
            GlSql.Exec(conn, "update " + spec.Table + " set cClue=?, cPZNum=?, dSignDate=" + Day
                + " where " + spec.Fk + "=? and isnull(cClue,N'')=N''",
                new object[] { plan.PzId, plan.PzNum(), plan.Date, doc.Id });
            for (int i = 0; i < output.BackRows.Count; i++)
            {
                ZdBackRow br = output.BackRows[i];
                if (IsXjInvoiceControlRow(br, spec.Table, output.Lines))
                {
                    MarkXjControlLine(conn, spec, doc.Id, plan.PzId, br, output.Lines[br.Entry - 1].Line);
                }
            }
        }

        internal static bool IsXjInvoiceLink(int link)
        {
            return link == 0 || link == 1 || link == 5 || link == 6;
        }

        internal static bool IsXjInvoiceControlRow(ZdBackRow br, string table, List<ZdLineInfo> lines)
        {
            long bid;
            if (br.Entry <= 0 || br.Entry > lines.Count || !IsXjInvoiceLink(br.Link))
            {
                return false;
            }
            return br.TableName.Equals(table, StringComparison.OrdinalIgnoreCase)
                && IsControlBackRow(br, lines)
                && long.TryParse(br.BillNoId, NumberStyles.Integer, CultureInfo.InvariantCulture, out bid);
        }

        static void MarkXjControlLine(object conn, XjInvoiceSpec spec, int docId, string pzId, ZdBackRow br, GlLine line)
        {
            GlSql.Exec(conn, "update " + spec.Table + " set " + spec.SubCol + "=? where " + spec.Fk + "=? and " + spec.IdCol
                + "=convert(bigint, ?) and cClue=?", new object[] { br.Code, docId, br.BillNoId, pzId });
            if (string.IsNullOrEmpty(line.Item) || string.IsNullOrEmpty(line.ItemClass))
            {
                return;
            }
            MarkXjLineItem(conn, spec, docId, br.BillNoId, pzId, line);
        }

        static void MarkXjLineItem(object conn, XjInvoiceSpec spec, int docId, string billNoId, string pzId, GlLine line)
        {
            Dictionary<string, object> fitem = Rows.One(conn,
                "select isnull(citem_name,N'') as cname, isnull(ctable,N'') as tbl from fitem where citem_class=?",
                new object[] { line.ItemClass });
            string className = fitem == null ? "" : CoRows.Col(fitem, "cname").Trim();
            string itemName = LookupItemName(conn, fitem == null ? "" : CoRows.Col(fitem, "tbl").Trim(), line.Item);
            GlSql.Exec(conn, "update " + spec.Table + " set cItem_Class=?, cItemCode=?, cItemName=?, cItem_CName=? "
                + "where " + spec.Fk + "=? and " + spec.IdCol + "=convert(bigint, ?) and cClue=?",
                new object[] { line.ItemClass, line.Item, itemName, className, docId, billNoId, pzId });
        }

        static string LookupItemName(object conn, string table, string itemCode)
        {
            string[] cols = ArapVoucherFill.ItemColumns(table);
            if (cols == null || string.IsNullOrEmpty(itemCode))
            {
                return "";
            }
            string found = Rows.Scalar(conn,
                "select convert(varchar(4), count(*)) from sys.columns where object_id=OBJECT_ID(N'dbo.' + ?, N'U') and name in (?,?)",
                new object[] { table, cols[0], cols[1] });
            if (found == null || found.Trim() != "2")
            {
                return "";
            }
            string name = Rows.Scalar(conn, "select top 1 isnull([" + cols[1] + "],N'') from [" + table + "] where [" + cols[0] + "]=?",
                new object[] { itemCode });
            return (name ?? "").Trim();
        }

        static bool IsControlBackRow(ZdBackRow br, List<ZdLineInfo> lines)
        {
            if (ArapZdNorm.IsArApControl(br.Control))
            {
                return true;
            }
            return br.Entry > 0 && br.Entry <= lines.Count && ArapZdNorm.IsArApControl(lines[br.Entry - 1].Control);
        }

        static int XjEntry(List<ZdBackRow> backRows)
        {
            for (int i = 0; i < backRows.Count; i++)
            {
                if (backRows[i].Entry > 0 && backRows[i].TableName.Equals("Ap_CloseBill", StringComparison.OrdinalIgnoreCase))
                {
                    return backRows[i].Entry;
                }
            }
            return backRows.Count > 0 && backRows[0].Entry > 0 ? backRows[0].Entry : 1;
        }

        // 引擎路径的回写核对（支持合并跨单据压缩分录，不要求每张单据独占一行 coutid）。
        public static string MismatchDocs(object conn, VoucherPlan plan)
        {
            for (int i = 0; i < plan.Docs.Count; i++)
            {
                VoucherDoc doc = plan.Docs[i];
                string why = doc.IsXj ? XjMismatch(conn, plan, doc) : ArapVoucherBack.DocMismatch(conn, plan, doc);
                if (why != null)
                {
                    return plan.Docs.Count > 1 ? "单据 " + doc.Code + "：" + why : why;
                }
            }
            int glCount = ArapProcVoucherBack.Count(conn, "select convert(varchar(12), count(*)) from GL_accvouch"
                + GlState.KeyWhere + " and coutno_id=?", GlSql.With(GlSql.KeyArgs(plan.Key), new object[] { plan.PzId }));
            if (glCount != plan.Draft.Lines.Count)
            {
                return "凭证上带外部业务号的分录 " + glCount.ToString(CultureInfo.InvariantCulture) + " 行，应为 "
                    + plan.Draft.Lines.Count.ToString(CultureInfo.InvariantCulture) + " 行";
            }
            return null;
        }

        static string XjMismatch(object conn, VoucherPlan plan, VoucherDoc doc)
        {
            int marked = ArapProcVoucherBack.Count(conn, "select convert(varchar(12), count(*)) from " + doc.Detail
                + " where cFlag=? and cProcStyle=N'XJ' and cCancelNo=? and cPZid=?",
                new object[] { doc.Flag, doc.XjCancelNo, plan.PzId });
            if (marked != doc.XjRowCount)
            {
                return "现结往来明细回写了 " + marked.ToString(CultureInfo.InvariantCulture) + " 行，应为 "
                    + doc.XjRowCount.ToString(CultureInfo.InvariantCulture) + " 行";
            }
            string invSql = doc.DocKind == "sale_invoice"
                ? "select convert(varchar(12), count(*)) from SaleBillVouchs where SBVID=? and isnull(cClue,N'')<>?"
                : "select convert(varchar(12), count(*)) from PurBillVouchs where PBVID=? and isnull(cClue,N'')<>?";
            if (ArapProcVoucherBack.Count(conn, invSql, new object[] { doc.Id, plan.PzId }) != 0)
            {
                return "现结发票表体的凭证线索号未写入";
            }
            if (doc.XjVouchId.Length > 0 && (doc.XjVouchType == "48" || doc.XjVouchType == "49"))
            {
                int cbBad = ArapProcVoucherBack.Count(conn, "select convert(varchar(12), count(*)) from Ap_CloseBill "
                    + "where cFlag=? and cVouchType=? and cVouchID=? and isnull(cPzID,N'')<>?",
                    new object[] { doc.Flag, doc.XjVouchType, doc.XjVouchId, plan.PzId });
                if (cbBad != 0)
                {
                    return "现结关联收付款单的凭证号未写入";
                }
            }
            return null;
        }

        internal static bool IsInvoiceBodyTable(string tableName)
        {
            return tableName.Equals("SaleBillVouchs", StringComparison.OrdinalIgnoreCase)
                || tableName.Equals("PurBillVouchs", StringComparison.OrdinalIgnoreCase)
                || tableName.Equals("Ap_Vouchs", StringComparison.OrdinalIgnoreCase);
        }

        // 判断是否开启任一合并制单选项（bUniteDigest / bUniteSettle / bUniteNote / iUniteDefine）。
        public static bool UniteOptionsOn(object conn, string flag)
        {
            return AccOption.Bool(conn, flag, "bUniteDigest", false)
                || AccOption.Bool(conn, flag, "bUniteSettle", false)
                || AccOption.Bool(conn, flag, "bUniteNote", false)
                || AccOption.Int(conn, flag, "iUniteDefine", 0) != 0;
        }
    }
}
