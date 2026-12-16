using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // U8 制单引擎的库查询与计划装配（与 ArapZdNorm 纯规则分离）：
    // 读 code 表元数据与业务员部门、应用 line_digests、定凭证类别、挂现金流量项目（ArapCashItems）并查档案存在性。
    internal static class ArapZdPlan
    {
        const string CodeSql = "select isnull(ccode_name,N'') as nm, convert(int, isnull(bend,0)) as bend, "
            + "convert(int, isnull(bclose,0)) as bclose, convert(int, isnull(bcus,0)) as bcus, "
            + "convert(int, isnull(bsup,0)) as bsup, convert(int, isnull(bdept,0)) as bdept, "
            + "convert(int, isnull(bperson,0)) as bperson, convert(int, isnull(bitem,0)) as bitem, "
            + "isnull(cass_item,N'') as cass, convert(int, isnull(bbank,0)) as bbank, "
            + "convert(int, isnull(bcash,0)) as bcash, convert(int, isnull(bCashItem,0)) as bcashitem, "
            + "isnull(cother,N'') as cother, isnull(cexch_name,N'') as cur, isnull(cmeasure,N'') as unit "
            + "from code where iyear=? and ccode=?";

        sealed class BuildState
        {
            public object Conn;
            public ZdRequest Req;
            public Dictionary<int, string> InidToMerge;
            public readonly Dictionary<string, ZdCodeMeta> MetaCache =
                new Dictionary<string, ZdCodeMeta>(StringComparer.OrdinalIgnoreCase);
            public readonly Dictionary<string, string> PersonDepts =
                new Dictionary<string, string>(StringComparer.Ordinal);
        }

        public static ZdOutput Build(
            object conn, ZdRequest req,
            List<Dictionary<string, object>> wbRows,
            List<Dictionary<string, object>> tmp1Rows,
            List<Dictionary<string, object>> tmp2Rows)
        {
            ArapZdNorm.CheckRowCount(wbRows);
            ArapZdNorm.CheckTempCaps(tmp1Rows, tmp2Rows);
            BuildState state = new BuildState();
            state.Conn = conn;
            state.Req = req;
            state.InidToMerge = ArapZdNorm.BuildInidToMerge(tmp2Rows);
            ZdOutput output = new ZdOutput();
            output.Date = req.Date;
            output.OutSign = ArapZdNorm.ResolveOutSign(wbRows, req.DefaultOutSign);
            output.PzId = ArapZdNorm.ResolvePzId(wbRows);
            output.Attachments = ArapZdNorm.ResolveAttachments(wbRows, req.Items.Count);
            Dictionary<int, int> rawToEntry = new Dictionary<int, int>();
            for (int i = 0; i < wbRows.Count; i++)
            {
                ZdLineInfo info = BuildLine(state, wbRows[i], i + 1);
                rawToEntry[info.RawInId] = info.Entry;
                output.Lines.Add(info);
            }
            ArapZdNorm.CheckBalance(output.Lines);
            output.BackRows = ArapZdNorm.MapBackRows(tmp1Rows, ArapZdNorm.BuildMergeToEntry(tmp2Rows, rawToEntry));
            ArapZdNorm.CheckDerivedRows(output, req.Items);
            ApplyLineDigests(req, output);
            FinalizePlan(conn, req, output);
            return output;
        }

        static ZdLineInfo BuildLine(BuildState state, Dictionary<string, object> row, int entry)
        {
            string code = CoRows.Col(row, "ccode").Trim();
            if (code.Length == 0)
            {
                throw ArapVoucherDoc.Refuse("U8 制单引擎第 " + entry.ToString(CultureInfo.InvariantCulture)
                    + " 行分录缺少科目编码（请检查基本科目 / 对方科目 / 结算科目设置）");
            }
            ZdCodeMeta meta = LoadCodeMeta(state.Conn, state.Req.Year, code, state.MetaCache);
            int rawInId = CoRows.AsId(CoRows.Col(row, "inid"));
            string mergeNo;
            if (!state.InidToMerge.TryGetValue(rawInId, out mergeNo))
            {
                mergeNo = "";
            }
            ZdLineInfo info = ArapZdNorm.NormalizeLine(row, entry, rawInId, mergeNo, meta, state.Req.Digest);
            if (meta.Person && info.Line.Dept.Length == 0 && info.Line.Person.Length > 0)
            {
                info.Line.Dept = LookupPersonDept(state.Conn, info.Line.Person, state.PersonDepts);
                if (info.Line.Dept.Length == 0)
                {
                    throw ArapVoucherDoc.Refuse("科目 " + meta.Code + " 核算个人，业务员 " + info.Line.Person + " 缺少部门");
                }
            }
            return info;
        }

        // 若调用方给了 line_digests，按 TmpZD1.iBillno_id 对到分录并改写摘要；同分录多条来源给出不同摘要时拒绝 409。
        static void ApplyLineDigests(ZdRequest req, ZdOutput output)
        {
            if (req.LineDigests == null || req.LineDigests.Count == 0)
            {
                return;
            }
            Dictionary<int, string> chosen = new Dictionary<int, string>();
            HashSet<int> used = new HashSet<int>();
            for (int i = 0; i < output.BackRows.Count; i++)
            {
                CollectLineDigest(output.BackRows[i], req.LineDigests, chosen, used);
            }
            foreach (int id in req.LineDigests.Keys)
            {
                if (!used.Contains(id))
                {
                    throw new BridgeException(400, "bad_request", "line_digests 里的行 " + id.ToString(CultureInfo.InvariantCulture)
                        + " 不属于本次制单的单据", FieldPath.Join(ArapVoucherLineDigest.Field, id.ToString(CultureInfo.InvariantCulture)));
                }
            }
            foreach (KeyValuePair<int, string> pair in chosen)
            {
                output.Lines[pair.Key - 1].Line.Digest = pair.Value;
            }
        }

        static void CollectLineDigest(
            ZdBackRow br, Dictionary<int, string> given, Dictionary<int, string> chosen, HashSet<int> used)
        {
            int bid;
            string digest;
            if (br.Entry <= 0 || !int.TryParse(br.BillNoId, NumberStyles.Integer, CultureInfo.InvariantCulture, out bid)
                || !given.TryGetValue(bid, out digest))
            {
                return;
            }
            used.Add(bid);
            string prev;
            if (chosen.TryGetValue(br.Entry, out prev) && !string.Equals(prev, digest, StringComparison.Ordinal))
            {
                throw ArapVoucherDoc.Refuse("合并制单后同一分录对应多条不同 line_digests，请改用 digest 或关闭合并选项");
            }
            chosen[br.Entry] = digest;
        }

        static void FinalizePlan(object conn, ZdRequest req, ZdOutput output)
        {
            string sign = ResolveSign(conn, req, output.Lines);
            output.Sign = sign;
            output.Seq = GlState.SignSeq(conn, sign);
            VoucherPlan plan = output.Plan;
            plan.Date = req.Date;
            plan.Key.Year = req.Year;
            plan.Key.Period = DateTime.ParseExact(req.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture).Month;
            plan.Key.Sign = sign;
            plan.Seq = output.Seq;
            plan.OutSign = output.OutSign;
            plan.PzId = output.PzId;
            plan.Digest = output.Lines[0].Line.Digest;
            plan.Draft.Sign = sign;
            plan.Draft.Date = req.Date;
            plan.Draft.Attachments = output.Attachments;
            FillLinesAndFlows(conn, req, output, plan);
        }

        static void FillLinesAndFlows(object conn, ZdRequest req, ZdOutput output, VoucherPlan plan)
        {
            List<bool> cashFlags = new List<bool>(output.Lines.Count);
            List<VoucherRow> refRows = new List<VoucherRow>(output.Lines.Count);
            for (int i = 0; i < output.Lines.Count; i++)
            {
                ZdLineInfo info = output.Lines[i];
                plan.Draft.Lines.Add(info.Line);
                plan.Names.Add(info.AccountName);
                cashFlags.Add(info.CashItem);
                if (info.Operator.Length > 0)
                {
                    plan.Operators[info.Entry] = info.Operator;
                }
                if (info.Controlled)
                {
                    plan.Controlled.Add(info.Entry);
                    plan.Controls[info.Entry] = info.Control;
                }
                VoucherRow vr = new VoucherRow();
                vr.Line = info.Line;
                refRows.Add(vr);
            }
            if (req.CashItems != null)
            {
                req.CashItems.ByColumn = req.CashByColumn;
            }
            ArapCashItems.Flows(conn, plan.Draft.Lines, cashFlags, req.Year, req.Date, req.CashItems);
            ArapVoucherRefs.Check(conn, refRows);
        }

        static string ResolveSign(object conn, ZdRequest req, List<ZdLineInfo> lines)
        {
            string sign = req.Sign;
            if (sign.Length == 0)
            {
                sign = req.DocKind.Length > 0 ? DocSign(req.DocKind, lines) : req.DefaultSign;
            }
            string adjust = Rows.Scalar(conn, "select convert(varchar(4), isnull(iAdjustFlag,0)) from dsign where csign=?",
                new object[] { sign });
            if (adjust == null || adjust.Trim() == "1")
            {
                throw ArapVoucherDoc.Refuse("凭证类别 " + sign + " 不存在或是调整期凭证类别"
                    + (req.Sign.Length == 0 ? "，请用 sign 指定" : ""));
            }
            return sign;
        }

        static string DocSign(string docKind, List<ZdLineInfo> lines)
        {
            for (int i = 0; i < lines.Count; i++)
            {
                if (!lines[i].CashBank)
                {
                    continue;
                }
                if (docKind == "ar_receipt" || docKind == "ap_refund")
                {
                    return ArapVoucherRule.Receive;
                }
                if (docKind == "ap_payment" || docKind == "ar_refund")
                {
                    return ArapVoucherRule.Pay;
                }
                return lines[i].Line.Debit != 0m ? ArapVoucherRule.Receive : ArapVoucherRule.Pay;
            }
            return ArapVoucherRule.Transfer;
        }

        static ZdCodeMeta LoadCodeMeta(object conn, int year, string code, Dictionary<string, ZdCodeMeta> cache)
        {
            ZdCodeMeta meta;
            if (cache.TryGetValue(code, out meta))
            {
                return meta;
            }
            Dictionary<string, object> row = Rows.One(conn, CodeSql, new object[] { year, code });
            if (row == null)
            {
                throw ArapVoucherDoc.Refuse("科目 " + code + " 在 " + year.ToString(CultureInfo.InvariantCulture) + " 年度不存在");
            }
            meta = new ZdCodeMeta();
            meta.Code = code;
            meta.Name = CoRows.Col(row, "nm").Trim();
            meta.End = GlSql.Bit(row, "bend");
            meta.Closed = GlSql.Bit(row, "bclose");
            meta.Cus = GlSql.Bit(row, "bcus");
            meta.Sup = GlSql.Bit(row, "bsup");
            meta.Dept = GlSql.Bit(row, "bdept");
            meta.Person = GlSql.Bit(row, "bperson");
            meta.Item = GlSql.Bit(row, "bitem");
            meta.ItemClass = CoRows.Col(row, "cass").Trim();
            meta.Bank = GlSql.Bit(row, "bbank");
            meta.Cash = GlSql.Bit(row, "bcash");
            meta.CashItem = GlSql.Bit(row, "bcashitem");
            meta.Control = CoRows.Col(row, "cother").Trim();
            meta.Currency = CoRows.Col(row, "cur").Trim();
            meta.Measure = CoRows.Col(row, "unit").Trim();
            cache[code] = meta;
            return meta;
        }

        static string LookupPersonDept(object conn, string person, Dictionary<string, string> cache)
        {
            string dept;
            if (!cache.TryGetValue(person, out dept))
            {
                dept = (Rows.Scalar(conn, "select isnull(cDepCode,N'') from Person where cPersonCode=?",
                    new object[] { person }) ?? "").Trim();
                cache[person] = dept;
            }
            return dept;
        }
    }
}
