using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 凭证重做的响应（预演同一形状，另有 dry_run、mode）：
    // {ok, acc, flag, type, pz_id, voucher:{year, period, sign, no, num, date, pz_id},
    //  bills:[{type, id, code, vouch_type, digest, lines:[{id, inv_code, inv_name, amount}]}], current_accounts:{行 id: 科目},
    //  （digest 是该单据现在的整张摘要，判断不出为 null），
    //  pooled_accounts:[{lines:[行 id], accounts:[科目]}]（金额、数量相同、落在几个科目上的行，分不出哪行是哪个科目），
    //  before:[行], after:[行], rows_hash（前像）, after_hash（后像）, hand_edited, reset_lines:[行 id], reset_digest_lines:[行 id],
    //  repaired, needs_repair,
    //  income_lines（重做才有）}。行见 ArapVoucherRedoRows.View。预演的 after 是拼出的分录，正式重做的 after 是回读核对过的
    // 同一份分录，repair 的 after 就是 before。
    // 凭证闸门拒绝（已审核、已记账、期间已结账等）的 409 在 detail 里带只读视图（Refused）：voucher、before、rows_hash、bills、
    // current_accounts、pooled_accounts，调用方照样能显示这张凭证。
    internal static class ArapVoucherRedoView
    {
        public static Dictionary<string, object> Body(WorkContext ctx, RedoWork work, bool dry)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["ok"] = true;
            if (dry)
            {
                body["dry_run"] = true;
                body["mode"] = DryRunModes.Validate;
            }
            body["acc"] = ctx.Item.Acc;
            body["flag"] = work.Ask.Flag;
            body["type"] = work.Ask.Kind;
            body["pz_id"] = work.Ask.PzId;
            Fill(body, work);
            body["after"] = ArapVoucherRedoRows.View(work.After);
            body["after_hash"] = work.AfterHash;
            body["hand_edited"] = work.HandEdited;
            body["reset_lines"] = work.Reset.ConvertAll<object>(delegate(int id) { return id; });
            body["reset_digest_lines"] = work.ResetDigests.ConvertAll<object>(delegate(int id) { return id; });
            body["repaired"] = work.Repaired;
            body["needs_repair"] = work.NeedsRepair;
            if (work.Ask.Rebuild)
            {
                body["rebuild"] = true;
            }
            if (work.Plan != null && (work.Ask.Kind == "sale_invoice" || work.Plan.Income.Count > 0))
            {
                body["income_lines"] = ArapVoucherIncome.View(work.Plan);
            }
            return body;
        }

        // 只读视图的几项（响应、拒绝的 detail 同用）。
        static void Fill(Dictionary<string, object> body, RedoWork work)
        {
            body["voucher"] = Voucher(work);
            body["bills"] = ArapVoucherRedoKeep.BillsView(work.Docs, work.Lines, work.BillDigests);
            body["current_accounts"] = ArapVoucherRedoKeep.CurrentView(work.Current, work.Pooled);
            body["pooled_accounts"] = ArapVoucherRedoKeep.PooledView(work.Current, work.Pooled);
            body["before"] = ArapVoucherRedoRows.View(work.Before);
            body["rows_hash"] = work.Hash;
        }

        static Dictionary<string, object> Voucher(RedoWork work)
        {
            Dictionary<string, object> voucher = new Dictionary<string, object>();
            voucher["year"] = work.Key.Year;
            voucher["period"] = work.Key.Period;
            voucher["sign"] = work.Key.Sign;
            voucher["no"] = work.Key.No;
            string no = work.Key.No.ToString(CultureInfo.InvariantCulture);
            voucher["num"] = work.Key.Sign + "-" + (no.Length < 4 ? new string('0', 4 - no.Length) : "") + no;
            voucher["date"] = work.Date;
            voucher["pz_id"] = work.Ask.PzId;
            return voucher;
        }

        // 只读视图：按凭证键读前像、引用它的发票（不过制单闸门，只查数据权限，没有权限 403）、收入行和认得出的现在的科目。
        // work 要有 Ask、Key、Date。后像 = 前像。
        public static void Snapshot(WorkContext ctx, RedoWork work, PermRule rule)
        {
            object conn = ctx.Conn;
            List<int> ids = ArapVoucherRedoCheck.SourceIds(conn, work.Ask.Kind, work.Ask.PzId);
            VoucherAsk ask = ArapVoucherRedoReq.ToAsk(work.Ask, ids, work.Key.Sign, work.Date);
            work.Docs = new List<VoucherDoc>();
            foreach (int id in ids)
            {
                VoucherDoc doc = ArapVoucherDoc.Read(conn, ask, work.Ask.Kind, id);
                if (!PermCheck.RowAllowed(PermCheck.Of(ctx), rule, doc.Head))
                {
                    throw new BridgeException(403, "no_permission", PermCheck.DeniedData);
                }
                work.Docs.Add(doc);
            }
            Current(conn, work);
            work.HandEdited = ArapVoucherRedoRows.Marked(work.Before, work.Ask.PzId, work.Ask.Flag);
            work.After = work.Before;
            work.AfterHash = work.Hash;
        }

        // 账套数量小数位、前像、行摘要、各发票的收入行、认得出的现在的科目和摘要（重做的 Build 与只读视图同用）。
        public static void Current(object conn, RedoWork work)
        {
            work.Digits = IaEstimateLoad.Digits(conn, "iStrsQuanDecDgt");
            work.Before = ArapVoucherRedoRows.Read(conn, work.Key);
            work.Hash = ArapVoucherRedoRows.Hash(work.Before, work.Digits);
            work.Lines = ArapVoucherRedoKeep.Lines(conn, work.Docs, work.Key.Year, work.Taxes);
            RedoCurrent found = ArapVoucherRedoKeep.Find(work.Ruled, work.Docs, work.Lines, work.Taxes);
            work.Current = found.Map;
            work.Pooled = found.Pooled;
            work.Recognized = ArapVoucherRedoKeep.CurrentDigests(work);
            work.Wholes = ArapVoucherRedoKeep.Wholes(work, work.Recognized);
        }

        // 凭证闸门的 409：detail 补上只读视图。读不出视图（没有数据权限、发票读不到等）时原样返回拒绝。
        public static BridgeException Refused(WorkContext ctx, RedoWork work, PermRule rule, BridgeException ex)
        {
            if (ex.Status != 409)
            {
                return ex;
            }
            try
            {
                RedoWork view = new RedoWork();
                view.Ask = work.Ask;
                view.Key = work.Key;
                view.Date = work.Head != null ? work.Head.Date : GlState.Need(ctx.Conn, work.Key, false).Date;
                Snapshot(ctx, view, rule);
                Dictionary<string, object> detail = ex.Detail != null ? new Dictionary<string, object>(ex.Detail) : new Dictionary<string, object>();
                Fill(detail, view);
                return ex.WithDetail(detail);
            }
            catch (Exception other)
            {
                CoRows.Note(ctx.Item, "重做拒绝时读凭证 " + other.Message);
                return ex;
            }
        }

        // 预览之后凭证变了（expect.rows_hash 不符，或导入前复核发现变了）：409，detail 带当前的行摘要。
        public static BridgeException Stale(string hash)
        {
            Dictionary<string, object> detail = new Dictionary<string, object>();
            detail["reason"] = "stale";
            detail["rows_hash"] = hash;
            return new BridgeException(409, "state_mismatch", "凭证在预览之后被改过，请重新预览后再提交").WithDetail(detail);
        }

        // 预览之后按当前设置重拼出的结果变了（expect.after_hash 不符）：409，detail 带当前的前后像摘要。
        public static BridgeException StaleAfter(string rowsHash, string afterHash)
        {
            Dictionary<string, object> detail = new Dictionary<string, object>();
            detail["reason"] = "stale";
            detail["rows_hash"] = rowsHash;
            detail["after_hash"] = afterHash;
            return new BridgeException(409, "state_mismatch", "重拼后的凭证分录与预览结果不同（可能科目或制单设置已变），请重新预览后再提交").WithDetail(detail);
        }

        // 保存（自行提交）之后的失败：504，凭证号和外部业务号不变；以新的幂等键重新提交重做即可按单据重拼并补完回写。
        public static BridgeException Unknown(RedoWork work, string why)
        {
            return new BridgeException(504, "outcome_unknown", "凭证 " + work.Key.Text() + "（外部业务号 " + work.Ask.PzId
                + "）可能已按新分录保存，" + why + "；请先核对该凭证，重新预演取得新的 rows_hash、after_hash 后，以新的幂等键再次提交以完成回写，"
                + "请勿在 U8 客户端修改该凭证");
        }
    }
}
