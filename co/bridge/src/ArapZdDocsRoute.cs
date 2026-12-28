using System;
using System.Collections.Generic;

namespace U8Co
{
    // 无界面 U8 制单引擎（ArapZdEngine）的单据制单协调层（从 ArapZdRoute 拆分，保持单文件 <=500 行）：
    // 承接现结发票（XJ，受第二级测试账套闸门约束）、开启 bUnite* / iUniteDefine 时的合并制单，以及 dry_run 下的 use_engine 对照预演。
    internal static class ArapZdDocsRoute
    {
        // 单据制单引擎入口（调用前无未提交事务）。
        public static ApiResult RunDocs(WorkContext ctx, VoucherAsk ask, PermRule rule, int loginYear)
        {
            object conn = ctx.Conn;
            List<VoucherDoc> docs = LoadDocs(ctx, ask, rule);
            string date = ask.Date.Length > 0 ? ask.Date : ArapVoucherDoc.LastDate(docs);
            for (int i = 0; i < docs.Count; i++)
            {
                ArapVoucherDoc.CheckDate(conn, docs[i], date, loginYear);
            }
            ZdOutput output = ArapZdEngine.Generate(ctx, BuildDocReq(conn, ask, docs, date, loginYear));
            ArapZdRoute.RequireCleanTrans(conn);
            VoucherPlan plan = BindDocPlan(ask, docs, output);
            ArapZdBack.CheckDocEntriesMatched(plan, output.BackRows);
            CheckGlOrder(conn, ask, plan, date);
            if (DryRun.Active)
            {
                ArapVoucherDry.Plan(plan, true);
                DryRun.Stop(ctx, GlDryRun.SaveStop(), ArapZdRoute.EngineDryMessage);
            }
            ArapVoucherSave.Save(ctx, plan);
            FinishDocs(ctx, plan, output);
            return ReadbackDocs(ctx, plan);
        }

        static List<VoucherDoc> LoadDocs(WorkContext ctx, VoucherAsk ask, PermRule rule)
        {
            List<VoucherDoc> docs = new List<VoucherDoc>();
            for (int i = 0; i < ask.Refs.Count; i++)
            {
                VoucherDocRef one = ask.Refs[i];
                try
                {
                    docs.Add(LoadOneDoc(ctx, ask, rule, one));
                }
                catch (BridgeException ex)
                {
                    throw WrapDocError(ask, i, one.Id, ex);
                }
            }
            return docs;
        }

        internal static BridgeException WrapDocError(VoucherAsk ask, int index, int id, BridgeException ex)
        {
            if (!ask.Merge)
            {
                return ex;
            }
            string prefix = "ids 第 " + ArapVoucherView.Int(index + 1) + " 张（id "
                + ArapVoucherView.Int(id) + "）：";
            return ex.WithPrefix(prefix).WithField(FieldPath.Item("ids", index));
        }

        internal static bool UseEngineDocLoader(WorkItem item)
        {
            return TestAccountGate.Allowed(item);
        }

        static VoucherDoc LoadOneDoc(WorkContext ctx, VoucherAsk ask, PermRule rule, VoucherDocRef one)
        {
            VoucherDoc doc = UseEngineDocLoader(ctx.Item)
                ? ArapVoucherDoc.LoadForEngine(ctx.Conn, ask, one.Kind, one.Id)
                : ArapVoucherDoc.Load(ctx.Conn, ask, one.Kind, one.Id);
            if (doc.IsXj && ask.BridgeOnly)
            {
                throw ArapVoucherDoc.Refuse("现结发票暂不支持 income_accounts、opposite_accounts");
            }
            CheckNoOrphan(ctx.Conn, doc);
            if (!PermCheck.RowAllowed(PermCheck.Of(ctx), rule, doc.Head))
            {
                throw new BridgeException(403, "no_permission", PermCheck.DeniedData);
            }
            return doc;
        }

        static void CheckNoOrphan(object conn, VoucherDoc doc)
        {
            if (!doc.IsXj)
            {
                ArapVoucherDoc.NoOrphan(conn, doc);
                return;
            }
            string xjOrphanSql = "select top 1 isnull(g.coutno_id,N'') as pz, convert(varchar(6), g.iyear) as y, "
                + "convert(varchar(4), g.iperiod) as p, g.csign as s, convert(varchar(12), g.ino_id) as n from GL_accvouch g "
                + "where (g.coutsysname=? or g.coutsysname=N'GL') and g.coutbillsign=? and " + GlOutId.Cond("g")
                + " and isnull(g.coutno_id,N'')<>N'' "
                + "and not exists (select 1 from Ar_Detail d where d.cPZid=g.coutno_id) "
                + "and not exists (select 1 from Ap_Detail d where d.cPZid=g.coutno_id)";
            object[] args = GlSql.With(new object[] { doc.Flag, doc.VType }, GlOutId.Args(doc.Code));
            Dictionary<string, object> hit = Rows.One(conn, xjOrphanSql, args);
            if (hit == null)
            {
                return;
            }
            string at = CoRows.Col(hit, "y") + "年" + CoRows.Col(hit, "p") + "期 " + CoRows.Col(hit, "s") + "-" + CoRows.Col(hit, "n");
            string pz = CoRows.Col(hit, "pz");
            throw ArapVoucherDoc.Refuse("现结发票已有一张未回写的凭证 " + at + (pz.Length > 0 ? "（外部业务号 " + pz + "）" : "")
                + "，请先核对并用 arap/voucher/delete 或在 U8 客户端删除后再制单");
        }

        static ZdRequest BuildDocReq(object conn, VoucherAsk ask, List<VoucherDoc> docs, string date, int year)
        {
            ZdRequest req = new ZdRequest();
            req.Flag = ask.Flag;
            req.Year = year;
            req.Date = date;
            req.Sign = ask.Sign;
            req.DefaultSign = DefaultDocSign(docs[0]);
            req.DefaultOutSign = ArapVoucherRule.OutSign(docs[0].DocKind, ask.Flag);
            req.Digest = ask.Digest;
            req.FixedNo = ask.No;
            req.DocKind = docs[0].DocKind;
            req.CashByColumn = ArapVoucherRule.IsRefund(docs[0].DocKind);
            req.CashItems = ask.CashItems;
            req.LineDigests = ask.LineDigests;
            string sign = GlSign.Tentative(conn, req.Sign, req.DefaultSign);
            for (int i = 0; i < docs.Count; i++)
            {
                req.Items.Add(BuildDocItem(docs[i], sign, date));
            }
            return req;
        }

        static string DefaultDocSign(VoucherDoc doc)
        {
            if (doc.IsXj)
            {
                return doc.Flag == "AP" ? ArapVoucherRule.Pay : ArapVoucherRule.Receive;
            }
            if (doc.DocKind == "ar_receipt" || doc.DocKind == "ap_refund")
            {
                return ArapVoucherRule.Receive;
            }
            if (doc.DocKind == "ap_payment" || doc.DocKind == "ar_refund")
            {
                return ArapVoucherRule.Pay;
            }
            return ArapVoucherRule.Transfer;
        }

        static ZdItem BuildDocItem(VoucherDoc doc, string sign, string date)
        {
            ZdItem item = new ZdItem();
            item.Flag = doc.Flag;
            item.Group = "1";
            item.Date = date;
            item.DwCode = doc.Dw;
            item.Sign = sign;
            if (doc.IsXj)
            {
                item.ProcStyle = "XJ";
                item.CancelNo = doc.XjCancelNo;
                item.VouchId = doc.XjVouchId.Length > 0 ? doc.XjVouchId : doc.Code;
                item.ProcSign = doc.Flag;
                return item;
            }
            item.ProcStyle = doc.VType;
            item.CancelNo = doc.CancelNo.Length > 0 ? doc.CancelNo : (doc.Flag + doc.VType + doc.Code);
            item.VouchId = doc.Code;
            item.ProcSign = ArapVoucherRule.OutSign(doc.DocKind, doc.Flag);
            return item;
        }

        static VoucherPlan BindDocPlan(VoucherAsk ask, List<VoucherDoc> docs, ZdOutput output)
        {
            VoucherPlan plan = output.Plan;
            plan.Docs = docs;
            plan.Doc = docs[0];
            plan.Bills.Clear();
            for (int i = 0; i < output.Lines.Count; i++)
            {
                plan.Bills.Add(FindDocIndex(docs, output.Lines[i].OutId));
            }
            return plan;
        }

        static int FindDocIndex(List<VoucherDoc> docs, string outId)
        {
            for (int i = 0; i < docs.Count; i++)
            {
                if (string.Equals(docs[i].Code, outId, StringComparison.OrdinalIgnoreCase))
                {
                    return i;
                }
            }
            return 0;
        }

        static void CheckGlOrder(object conn, VoucherAsk ask, VoucherPlan plan, string date)
        {
            if (ask.No > 0)
            {
                plan.Key.No = GlFxCheck.SpecificNumber(conn, plan.Key.Year, plan.Key.Period, plan.Key.Sign, ask.No);
                plan.FixedNo = true;
                GlCheck.OrderForFixedNo(conn, plan.Key, date);
            }
            else
            {
                GlCheck.Order(conn, plan.Key, date, false);
            }
        }

        static void FinishDocs(WorkContext ctx, VoucherPlan plan, ZdOutput output)
        {
            object conn = ctx.Conn;
            bool open = false;
            try
            {
                if (CoTrans.Count(conn) != "0")
                {
                    throw ArapVoucherSave.Saved(plan, "保存凭证后连接上仍有未结束的事务，未回写单据");
                }
                CoTrans.Begin(conn);
                open = true;
                if (GlState.LockOwned(conn, plan.Key, plan.PzId) == null)
                {
                    throw ArapVoucherSave.Saved(plan, "回写前凭证已被改动或不存在，未回写单据");
                }
                ArapZdBack.PatchGl(conn, output, plan.Doc.Flag, ctx.Item.Acc);
                MarkAllDocs(conn, plan, output);
                string clash = ArapVoucherBack.Clash(conn, plan);
                plan.Clash = clash != null;
                string problem = ArapZdBack.MismatchDocs(conn, plan) ?? clash;
                if (problem != null)
                {
                    throw ArapVoucherDoc.Refuse(problem);
                }
                CoTrans.CommitSeen(conn);
                open = false;
            }
            catch (DryRunDone)
            {
                throw;
            }
            catch (Exception ex)
            {
                CoRows.CatchTran(conn, ctx.Item, open);
                BridgeException known = ex as BridgeException;
                if (known != null && known.Code == "outcome_unknown")
                {
                    throw;
                }
                CoRows.Note(ctx.Item, "引擎制单回写 " + ex.Message);
                throw ArapVoucher.Compensate(ctx, plan, known != null ? known.Message : "回写单据出错");
            }
        }

        static void MarkAllDocs(object conn, VoucherPlan plan, ZdOutput output)
        {
            bool anyXj = false;
            for (int i = 0; i < plan.Docs.Count; i++)
            {
                if (plan.Docs[i].IsXj)
                {
                    anyXj = true;
                    ArapZdBack.MarkXj(conn, plan, plan.Docs[i], output);
                }
            }
            if (!anyXj)
            {
                ArapZdBack.MarkDocs(conn, plan, output);
            }
            else
            {
                MarkNonXjDocs(conn, plan, output);
            }
        }

        static void MarkNonXjDocs(object conn, VoucherPlan plan, ZdOutput output)
        {
            VoucherPlan sub = new VoucherPlan();
            sub.Key = plan.Key;
            sub.PzId = plan.PzId;
            sub.Date = plan.Date;
            sub.Doc = plan.Doc;
            for (int i = 0; i < plan.Docs.Count; i++)
            {
                if (!plan.Docs[i].IsXj)
                {
                    sub.Docs.Add(plan.Docs[i]);
                }
            }
            if (sub.Docs.Count > 0)
            {
                ArapZdBack.MarkDocs(conn, sub, output);
            }
        }

        static ApiResult ReadbackDocs(WorkContext ctx, VoucherPlan plan)
        {
            object fresh = null;
            try
            {
                fresh = ctx.OpenFresh();
                List<Dictionary<string, object>> rows = Rows.Query(fresh, ArapVoucherView.LineSql,
                    new object[] { plan.Key.Year, plan.PzId }, ArapVoucherPlan.MaxEntries + 1);
                string marked = Rows.Scalar(fresh, "select convert(varchar(12), count(*)) from " + plan.Doc.Detail
                    + " where cPZid=? and (cProcStyle=cVouchType or cProcStyle=N'XJ')", new object[] { plan.PzId });
                if (rows.Count != plan.Draft.Lines.Count || CoRows.AsId(marked) != plan.RowCount())
                {
                    throw ArapVoucherSave.Saved(plan, "回读凭证行或往来明细不符");
                }
                string mismatch = ArapVoucherBack.QtyMismatch(plan, rows, IaEstimateLoad.Digits(fresh, "iStrsQuanDecDgt"))
                    ?? ArapVoucherBack.FcMismatch(plan, rows, null)
                    ?? ArapVoucherParity.LineMetaMismatch(plan, rows);
                if (mismatch != null)
                {
                    throw ArapVoucherSave.Saved(plan, mismatch);
                }
                return ApiResult.Ok(ArapVoucherView.Body(ctx, plan, rows));
            }
            catch (BridgeException)
            {
                throw;
            }
            catch (Exception ex)
            {
                CoRows.Note(ctx.Item, "引擎制单回读 " + ex.Message);
                throw ArapVoucherSave.Saved(plan, "回读失败");
            }
            finally
            {
                AdoXml.Close(fresh);
            }
        }
    }
}
