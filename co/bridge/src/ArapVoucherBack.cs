using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace U8Co
{
    // 制单后的回写（与 U8 制单后的回写一致，实测核对；往来明细的辅助项、摘要见 ArapVoucherFill）和取消制单的清除，都由调用方包在 CoTrans 里。
    // 表名、列名都是常量；调用方的值只进参数；日期参数一律 cast(convert(date, ?, 23) as datetime)。
    internal static class ArapVoucherBack
    {
        const string Day = "cast(convert(date, ?, 23) as datetime)";
        const string Own = " where cFlag=? and cVouchType=? and cVouchID=? and cProcStyle=cVouchType";

        // 按 U8 制单的样子统一补写凭证来源列与 U8 制单列（幂等）：coutsysname、coutsign、coutno_id、
        // coutbillsign、coutid、coutaccset、ioutyear、ioutperiod、doutbilldate（制单日期）、doutdate（单据日期）；bvouchAddordele=1；
        // 按受控系统的 bvalueedit / ccodecontrol / bPCSedit / bCusSupInput 和整张的 bvouchmoneyhold、iprice、ctext 见 ArapVoucherParity。
        // 只用凭证键、单据和科目设置（plan 的 Docs / Bills / Controls），凭证重做（ArapVoucherRedoNorm）同用这一段。
        internal const string PatchSql = "update GL_accvouch set coutsysname=?, coutsign=?, coutno_id=?, coutbillsign=?, coutid=?, "
            + "coutaccset=?, ioutyear=?, ioutperiod=?, doutbilldate=" + Day + ", doutdate=" + Day + ", bvouchAddordele=1, "
            + ArapVoucherParity.HeadSet + GlState.KeyWhere + " and isnull(ibook,0)=0";
        // GL_CodeRemark：U8 制的凭证大多每个分录一行（凭证键 + 分录号，iYPeriod = 年 × 100 + 期间），少数没有。
        // 桥一律每个分录写一行（只有键列，U8 删除凭证时一并删掉）；先删后插（重做时幂等）。
        internal const string RemarkDropSql = "delete from GL_CodeRemark where iyear=? and iPeriod=? and csign=? and iNo_id=?";
        internal const string RemarkSql = "insert into GL_CodeRemark (iPeriod, csign, iNo_id, inid, iyear, iYPeriod) "
            + "select iperiod, csign, ino_id, inid, iyear, iyear*100+iperiod from GL_accvouch" + GlState.KeyWhere;
        internal const string RoleSql = "update GL_accvouch set " + ArapVoucherParity.RoleSet + GlState.KeyWhere
            + " and isnull(ibook,0)=0 and inid=?";

        public static void PatchGl(object conn, VoucherPlan plan, string acc)
        {
            GlKey key = plan.Key;
            DateTime day = DateTime.ParseExact(plan.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture);
            object[] head = new object[]
            {
                plan.Doc.Flag, plan.OutSign, plan.PzId, plan.Doc.VType, plan.Doc.Code, acc ?? "", day.Year, day.Month, plan.Date,
                BillDate(plan, plan.Doc)
            };
            GlSql.Exec(conn, PatchSql, GlSql.With(GlSql.With(head, ArapVoucherParity.Role("")), GlSql.KeyArgs(key)));
            Bills(conn, plan);
            foreach (KeyValuePair<int, string> pair in plan.Controls)
            {
                object[] role = GlSql.With(ArapVoucherParity.Role(pair.Value), GlSql.KeyArgs(key));
                GlSql.Exec(conn, RoleSql, GlSql.With(role, new object[] { pair.Key }));
            }
            ArapVoucherParity.RestoreLineMeta(conn, key, plan.Draft, plan.Operators);
            GlSql.Exec(conn, RemarkDropSql, GlSql.KeyArgs(key));
            GlSql.Exec(conn, RemarkSql, GlSql.KeyArgs(key));
            // 兜底补齐 GL_CashTable.csign（仅 csign 为空的行）。
            GlSql.Exec(conn, "update GL_CashTable set csign=? where iyear=? and iPeriod=? and iSignSeq=? and iNo_id=? and csign is null",
                new object[] { key.Sign, key.Year, key.Period, plan.Seq, key.No });
        }

        // 合并制单：上面一条语句按第一张单据写了全部行，其余单据的分录行改成各自的 coutbillsign / coutid / doutdate（同 U8 合并制单，
        // 多张收款单合并成一张凭证时，每行 coutid 是该行来源收款单的单号）。
        static void Bills(object conn, VoucherPlan plan)
        {
            for (int bill = 1; bill < plan.Docs.Count; bill++)
            {
                List<object> entries = new List<object>();
                for (int i = 0; i < plan.Bills.Count; i++)
                {
                    if (plan.Bills[i] == bill)
                    {
                        entries.Add(i + 1);
                    }
                }
                if (entries.Count == 0)
                {
                    continue;
                }
                VoucherDoc doc = plan.Docs[bill];
                string sql = "update GL_accvouch set coutbillsign=?, coutid=?, doutdate=" + Day + GlState.KeyWhere
                    + " and isnull(ibook,0)=0 and inid in (?" + new StringBuilder().Insert(0, ",?", entries.Count - 1).ToString() + ")";
                object[] head = new object[] { doc.VType, doc.Code, BillDate(plan, doc) };
                object[] args = GlSql.With(GlSql.With(head, GlSql.KeyArgs(plan.Key)), entries.ToArray());
                GlSql.Exec(conn, sql, args);
            }
        }

        // doutdate：单据日期（VoucherDoc.VDate）；取不到时用制单日期。
        static string BillDate(VoucherPlan plan, VoucherDoc doc)
        {
            return doc.VDate != null && doc.VDate.Length == 10 ? doc.VDate : plan.Date;
        }

        // 回写全部单据（合并制单逐张，同一个外部业务号和凭证号）。
        public static void Mark(object conn, VoucherPlan plan)
        {
            for (int bill = 0; bill < plan.Docs.Count; bill++)
            {
                MarkDoc(conn, plan, bill);
            }
        }

        static void MarkDoc(object conn, VoucherPlan plan, int bill)
        {
            VoucherDoc doc = plan.Docs[bill];
            object[] own = new object[] { doc.Flag, doc.VType, doc.Code };
            string num = plan.PzNum();
            object[] marks = new object[] { plan.PzId, plan.Date, plan.Key.Sign, plan.Key.No, plan.Key.Period };
            GlSql.Exec(conn, MarkSql(doc.Detail), GlSql.With(marks, own));
            Entries(conn, plan, bill);
            Heads(conn, doc, new object[] { plan.PzId, num, plan.Date });
        }

        // 原始往来明细的回写：cPZid、dPZDate、cGLSign、iGLno_id，isignseq = 凭证的会计期间（同 U8 制单，ArapVoucherParity）。
        // detail 是常量表名（Ar_Detail / Ap_Detail）。
        internal static string MarkSql(string detail)
        {
            return "update " + detail + " set cPZid=?, dPZDate=" + Day + ", cGLSign=?, iGLno_id=?, isignseq=?" + Own + " and isnull(cPZid,N'')=N''";
        }

        // 发票表体 / 收付款单 / 应收应付单表头的凭证号（marks：外部业务号、凭证号、制单日期）。
        internal static void Heads(object conn, VoucherDoc doc, object[] marks)
        {
            switch (doc.DocKind)
            {
                case "sale_invoice":
                    Invoice(conn, marks, new string[] { "SaleBillVouchs", "SBVID", "cIncomeSub", "AutoID" }, doc);
                    break;
                case "purchase_invoice":
                    Invoice(conn, marks, new string[] { "PurBillVouchs", "PBVID", "cDebitHead", "ID" }, doc);
                    break;
                case "ar_receipt":
                case "ap_payment":
                case "ar_refund":
                case "ap_refund":
                    GlSql.Exec(conn, "update Ap_CloseBill set cPzID=?, cPZNum=?, doutbilldate=" + Day + " where iID=? and isnull(cPzID,N'')=N''",
                        GlSql.With(marks, new object[] { doc.Id }));
                    break;
                default:
                    GlSql.Exec(conn, "update Ap_Vouch set cPZid=?, cPZNum=?, doutbilldate=" + Day + " where Auto_ID=? and isnull(cPZid,N'')=N''",
                        GlSql.With(marks, new object[] { doc.Id }));
                    break;
            }
        }

        // 明细 ino_id 按行回写（U8 逐行写 ino_id = 该行所在分录号）：同一分录号的行一条语句，按 Auto_ID 每批 200 个；
        // 正负混行抵消为 0 而无往来分录的原始往来行（iFlag=0）写 ino_id=0（同 U8）；非 0 分录行另回写辅助项和摘要（ArapVoucherFill）。
        static void Entries(object conn, VoucherPlan plan, int bill)
        {
            VoucherDoc doc = plan.Docs[bill];
            Dictionary<int, List<object>> groups = new Dictionary<int, List<object>>();
            foreach (Dictionary<string, object> row in doc.Rows)
            {
                int entry = plan.EntryOf(bill, row);
                if (entry <= 0 && CoRows.Col(row, "iflag") != "0")
                {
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
            bool digest = ArapVoucherFill.Digest(conn, doc);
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

        // 发票表体：线索号 cClue = 外部业务号、cPZNum、dSignDate；销售发票 cIncomeSub、采购发票 cDebitHead 同步成往来明细的往来科目
        // （按 iBVid 对到表体行，同 U8）。
        // names：表体表、表头外键、科目列、表体主键（常量）。
        static void Invoice(object conn, object[] marks, string[] names, VoucherDoc doc)
        {
            string body = names[0];
            string fk = names[1];
            string subject = names[2];
            string line = names[3];
            GlSql.Exec(conn, "update " + body + " set cClue=?, cPZNum=?, dSignDate=" + Day + " where " + fk + "=?",
                GlSql.With(marks, new object[] { doc.Id }));
            GlSql.Exec(conn, "update a set a." + subject + "=d.cCode from " + body + " a inner join " + doc.Detail + " d on d.iBVid=a." + line
                + " and d.cFlag=? and d.cVouchType=? and d.cVouchID=? and d.cProcStyle=d.cVouchType and d.cPZid=? where a." + fk + "=?",
                new object[] { doc.Flag, doc.VType, doc.Code, marks[0], doc.Id });
        }

        // 提交前核对：原始往来明细全部带上本凭证号，发票表体线索号、收付款单 / 应收应付单表头凭证号都已写上。不符返回原因。
        // 合并制单逐张核对，原因前加单号。
        public static string Mismatch(object conn, VoucherPlan plan)
        {
            foreach (VoucherDoc doc in plan.Docs)
            {
                string problem = DocMismatch(conn, plan, doc);
                if (problem != null)
                {
                    return plan.Docs.Count > 1 ? "单据 " + doc.Code + "：" + problem : problem;
                }
            }
            return plan.Docs.Count > 1 ? LineSources(conn, plan) : null;
        }

        // 合并制单：每张单据的分录行数与凭证上 coutbillsign / coutid 是它的行数一致。
        static string LineSources(object conn, VoucherPlan plan)
        {
            for (int bill = 0; bill < plan.Docs.Count; bill++)
            {
                int want = 0;
                foreach (int one in plan.Bills)
                {
                    want += one == bill ? 1 : 0;
                }
                VoucherDoc doc = plan.Docs[bill];
                int got = Count(conn, "select convert(varchar(12), count(*)) from GL_accvouch" + GlState.KeyWhere
                    + " and coutbillsign=? and coutid=?", GlSql.With(GlSql.KeyArgs(plan.Key), new object[] { doc.VType, doc.Code }));
                if (got != want)
                {
                    return "凭证上来源单据是 " + doc.Code + " 的分录 " + got.ToString(CultureInfo.InvariantCulture) + " 行，应为 "
                        + want.ToString(CultureInfo.InvariantCulture) + " 行";
                }
            }
            return null;
        }

        internal static string DocMismatch(object conn, VoucherPlan plan, VoucherDoc doc)
        {
            int want = doc.Rows.Count;
            int marked = Count(conn, "select convert(varchar(12), count(*)) from " + doc.Detail + Own + " and cPZid=?",
                new object[] { doc.Flag, doc.VType, doc.Code, plan.PzId });
            if (marked != want)
            {
                return "往来明细回写了 " + marked.ToString(CultureInfo.InvariantCulture) + " 行，应为 "
                    + want.ToString(CultureInfo.InvariantCulture) + " 行（单据可能已在 U8 客户端制单）";
            }
            string sql;
            switch (doc.DocKind)
            {
                case "sale_invoice":
                    sql = "select convert(varchar(12), count(*)) from SaleBillVouchs where SBVID=? and isnull(cClue,N'')<>?";
                    break;
                case "purchase_invoice":
                    sql = "select convert(varchar(12), count(*)) from PurBillVouchs where PBVID=? and isnull(cClue,N'')<>?";
                    break;
                case "ar_receipt":
                case "ap_payment":
                case "ar_refund":
                case "ap_refund":
                    sql = "select convert(varchar(12), count(*)) from Ap_CloseBill where iID=? and isnull(cPzID,N'')<>?";
                    break;
                default:
                    sql = "select convert(varchar(12), count(*)) from Ap_Vouch where Auto_ID=? and isnull(cPZid,N'')<>?";
                    break;
            }
            return Count(conn, sql, new object[] { doc.Id, plan.PzId }) == 0 ? null : "单据的凭证号未写入";
        }

        // 提交后核对数量（rows 是 ArapVoucherView.LineSql 按 inid 排序回读的凭证行，digits 是账套数量小数位 iStrsQuanDecDgt）：
        // 行数与分录数相同、第 i 行 inid = i；每行的借方 / 贷方数量（nd_s / nc_s）与拼出的分录一致——数量在金额所在的方向，
        // 另一方向为 0；没有数量的行两边都是 0。比较带容差（QtyTolerance），但该有数量的行读回 0 一律算不符。
        // 不符返回原因（调用方 504，已提交，不要重投）。
        public static string QtyMismatch(VoucherPlan plan, List<Dictionary<string, object>> rows, int digits)
        {
            List<GlLine> lines = plan.Draft.Lines;
            if (rows.Count != lines.Count)
            {
                return "回读到 " + rows.Count.ToString(CultureInfo.InvariantCulture) + " 行分录，应为 "
                    + lines.Count.ToString(CultureInfo.InvariantCulture) + " 行";
            }
            for (int i = 0; i < rows.Count; i++)
            {
                int entry = CoRows.AsId(CoRows.Col(rows[i], "inid"));
                string at = "第 " + (i + 1).ToString(CultureInfo.InvariantCulture) + " 行分录";
                if (entry != i + 1)
                {
                    return at + "的分录号回读为 " + entry.ToString(CultureInfo.InvariantCulture);
                }
                string problem = EntryQty(lines[i], rows[i], digits);
                if (problem != null)
                {
                    return at + problem;
                }
            }
            return null;
        }

        static string EntryQty(GlLine line, Dictionary<string, object> row, int digits)
        {
            bool debit = line.Debit != 0;
            decimal want = line.Qty;
            decimal nd = WriteoffSql.Num(CoRows.Col(row, "nd_s"));
            decimal nc = WriteoffSql.Num(CoRows.Col(row, "nc_s"));
            decimal got = debit ? nd : nc;
            decimal other = debit ? nc : nd;
            decimal tol = QtyTolerance(want, digits);
            if (Math.Abs(got - want) <= tol && Math.Abs(other) <= tol && (want == 0 || got != 0))
            {
                return null;
            }
            string should = want == 0 ? "0" : (debit ? "借 " : "贷 ") + QtyText(want);
            return "的数量回读为借 " + QtyText(nd) + "、贷 " + QtyText(nc) + "，应为 " + should;
        }

        // 数量比较的容差：U8 若按账套数量小数位舍入，差半个末位（0.5 × 10^-digits）；回读按六位小数转换，再加 0.000001；
        // nd_s / nc_s 是 float（约 15 位有效数字），大数量另加数量的 1e-15 倍。
        internal static decimal QtyTolerance(decimal want, int digits)
        {
            decimal half = 0.5m;
            for (int i = 0; i < digits && i < 10; i++)
            {
                half /= 10m;
            }
            return half + 0.000001m + Math.Abs(want) * 0.000000000000001m;
        }

        // 提交后逐行核对外币列（cexch_name、nfrat、md_f、mc_f），不符返回原因（504）。
        // zeroFc 非空时（汇兑损益 9M）按 U8 规则核对 cexch_name 存在且 nfrat / md_f / mc_f 均为 0。
        public static string FcMismatch(VoucherPlan plan, List<Dictionary<string, object>> rows, Dictionary<int, string> zeroFc)
        {
            List<GlLine> lines = plan.Draft.Lines;
            if (rows.Count != lines.Count)
            {
                return "回读分录行数不符";
            }
            for (int i = 0; i < rows.Count; i++)
            {
                string problem = EntryFc(lines[i], rows[i], i + 1, zeroFc);
                if (problem != null)
                {
                    return "第 " + (i + 1).ToString(CultureInfo.InvariantCulture) + " 行分录" + problem;
                }
            }
            return null;
        }

        static string EntryFc(GlLine line, Dictionary<string, object> row, int entry, Dictionary<int, string> zeroFc)
        {
            string gotCur = CoRows.Col(row, "cur");
            decimal gotRate = WriteoffSql.Num(CoRows.Col(row, "rate"));
            decimal gotMdF = WriteoffSql.Num(CoRows.Col(row, "md_f"));
            decimal gotMcF = WriteoffSql.Num(CoRows.Col(row, "mc_f"));
            string zeroCur;
            if (zeroFc != null && zeroFc.TryGetValue(entry, out zeroCur))
            {
                return CheckZeroFc(gotCur, zeroCur, gotRate, gotMdF, gotMcF);
            }
            if (string.IsNullOrEmpty(line.Currency))
            {
                return CheckNoFc(gotCur, gotMdF, gotMcF);
            }
            return CheckWantFc(line, gotCur, gotRate, gotMdF, gotMcF);
        }

        static string CheckZeroFc(string gotCur, string zeroCur, decimal gotRate, decimal gotMdF, decimal gotMcF)
        {
            if (gotCur.Equals(zeroCur, StringComparison.OrdinalIgnoreCase) && gotRate == 0m && gotMdF == 0m && gotMcF == 0m)
            {
                return null;
            }
            return "的汇兑损益外币列回读不符";
        }

        static string CheckNoFc(string gotCur, decimal gotMdF, decimal gotMcF)
        {
            return gotCur.Length == 0 && gotMdF == 0m && gotMcF == 0m ? null : "非外币科目却回读到外币数据";
        }

        static string CheckWantFc(GlLine line, string gotCur, decimal gotRate, decimal gotMdF, decimal gotMcF)
        {
            bool debit = line.Debit != 0;
            decimal wantFc = WantFc(line, debit);
            decimal wantMdF = debit ? wantFc : 0m;
            decimal wantMcF = debit ? 0m : wantFc;
            if (!gotCur.Equals(line.Currency, StringComparison.OrdinalIgnoreCase)
                || Math.Abs(gotRate - line.Rate) > 0.000001m || gotMdF != wantMdF || gotMcF != wantMcF)
            {
                return "的外币列回读不符（期望 " + line.Currency + " @" + line.Rate.ToString("0.######", CultureInfo.InvariantCulture)
                    + " 借 " + wantMdF.ToString("0.00", CultureInfo.InvariantCulture) + " 贷 " + wantMcF.ToString("0.00", CultureInfo.InvariantCulture) + "）";
            }
            return null;
        }

        static decimal WantFc(GlLine line, bool debit)
        {
            if (line.HasFc || line.Fc != 0)
            {
                return line.Fc;
            }
            decimal amt = debit ? line.Debit : line.Credit;
            return line.Rate > 0 ? decimal.Round(amt / line.Rate, 2, MidpointRounding.AwayFromZero) : 0m;
        }

        static string QtyText(decimal value)
        {
            return value.ToString("0.######", CultureInfo.InvariantCulture);
        }

        // 提交前核对外部业务号没有撞号（U8 客户端取号是先读后 update … where iCancelNo<n，读的时候不等桥的锁）：
        // 总账里只有本凭证的行用这个号，两张往来明细表里用这个号的正好是本次全部单据的原始行。不符返回原因（调用方回滚、删本凭证、409）。
        public static string Clash(object conn, VoucherPlan plan)
        {
            object[] args = GlSql.With(new object[] { plan.PzId }, GlSql.KeyArgs(plan.Key));
            int foreign = Count(conn, "select convert(varchar(12), count(*)) from GL_accvouch where coutno_id=? "
                + "and not (iyear=? and iperiod=? and csign=? and ino_id=?)", args);
            if (foreign != 0)
            {
                return "外部业务号 " + plan.PzId + " 已被别的凭证占用（U8 客户端可能同时在制单）";
            }
            int rows = Count(conn, "select convert(varchar(12), (select count(*) from Ar_Detail where cPZid=?) "
                + "+ (select count(*) from Ap_Detail where cPZid=?))", new object[] { plan.PzId, plan.PzId });
            if (rows != plan.RowCount())
            {
                return "外部业务号 " + plan.PzId + " 已被别的单据的往来明细引用";
            }
            return null;
        }

        // 取消制单：与 U8 删除凭证后对单据的清除一致（实测核对）。9P 核销制单的删行不做（取消制单拒绝核销凭证）。
        public static void Clear(object conn, string flag, string pzId)
        {
            object[] args = new object[] { pzId };
            GlSql.Exec(conn, "update SaleBillVouchs set cClue=null, cPZNum=null, dSignDate=null where cClue=?", args);
            GlSql.Exec(conn, "update PurBillVouchs set cClue=null, cPZNum=null, dSignDate=null where cClue=?", args);
            GlSql.Exec(conn, "update Ar_BadPara set cPZid=null where cPZid=?", args);
            GlSql.Exec(conn, "update AR_RZDetail set cPZid=null, cGLSign=null, iGLno_id=null where cPZid=?", args);
            GlSql.Exec(conn, "update Ap_Vouch set cPZid=null, cPZNum=null, doutbilldate=null where cPZid=?", args);
            GlSql.Exec(conn, "update Ap_CloseBill set cPzID=null, cPZNum=null, doutbilldate=null, cPreCode=null where cPzID=?", args);
            GlSql.Exec(conn, "update Ap_Note_Sub set cPzID=null where cPzID=?", args);
            GlSql.Exec(conn, "update CM_Balance set cPZID=null, cPZNum=null, doutbilldate=null where cPZID=?", args);
            GlSql.Exec(conn, ClearSql(WriteoffSql.Detail(flag)), args);
        }

        // 往来明细的清除：cPZid、cGLSign、iGLno_id，连同制单时写的 isignseq（ArapVoucherParity）和 ino_id（没有凭证的原始行 ino_id 都是 NULL）。
        internal static string ClearSql(string detail)
        {
            return "update " + detail + " set cPZid=null, cGLSign=null, iGLno_id=null, isignseq=null, ino_id=null where cPZid=?";
        }

        // 删凭证：同总账删除（GlOps）的三张表，只删未记账的。
        public static void DeleteGl(object conn, GlKey key, int seq)
        {
            GlSql.Exec(conn, "delete from GL_CashTable where iyear=? and iPeriod=? and iSignSeq=? and iNo_id=?",
                new object[] { key.Year, key.Period, seq, key.No });
            GlSql.Exec(conn, "delete from GL_CodeRemark where iyear=? and iPeriod=? and csign=? and iNo_id=?", GlSql.KeyArgs(key));
            GlSql.Exec(conn, "delete from GL_accvouch" + GlState.KeyWhere + " and isnull(ibook,0)=0", GlSql.KeyArgs(key));
        }

        // 清除后核对：凭证行、应收和应付两张往来明细、发票线索号、表头凭证号都不再引用该外部业务号。
        public static int Left(object conn, string pzId)
        {
            string sql = "select convert(varchar(12), (select count(*) from GL_accvouch where coutno_id=?) "
                + "+ (select count(*) from Ar_Detail where cPZid=?) + (select count(*) from Ap_Detail where cPZid=?) "
                + "+ (select count(*) from SaleBillVouchs where cClue=?) + (select count(*) from PurBillVouchs where cClue=?) "
                + "+ (select count(*) from Ap_Vouch where cPZid=?) + (select count(*) from Ap_CloseBill where cPzID=?))";
            return Count(conn, sql, new object[] { pzId, pzId, pzId, pzId, pzId, pzId, pzId });
        }

        static int Count(object conn, string sql, object[] args)
        {
            return CoRows.AsId(Rows.Scalar(conn, sql, args));
        }
    }
}
