using System;
using System.Collections.Generic;

namespace U8Co
{
    // 无界面 U8 制单引擎（ArapZdEngine）的路由协调层（处理制单 RunProc + 路由判定；单据制单见 ArapZdDocsRoute）：
    // 1. 处理制单（arap/process/voucher）：承接 9P 核销（第一级）、外币 9G 坏账发生、以及直接转销法（iJtStyle=4 / iBadAccDeal=4）的 9G / 9H；
    // 2. 单据制单（arap/voucher）：承接现结发票（XJ，第二级测试账套）、任一合并选项（bUniteDigest / bUniteSettle / bUniteNote / iUniteDefine）
    //    开启时的合并制单，以及 dry_run 下的 use_engine 对照预演。
    // 原有单张非 XJ 单据、合并选项全关的合并制单、本币非直接转销法 9F / 9G / 9H 及其他处理均不经这里，保持原行为不变。
    internal static class ArapZdRoute
    {
        internal const string WriteoffDisabled = "核销制单选项 bHXNeedZd 未开启，无需对核销（9P）制单";
        internal const string EngineDryMessage =
            "预演完成：已调用 U8 制单引擎生成分录并消耗一个外部业务号（Ap_CancelNo），未写入总账凭证和单据回写";
        internal const string BadStyleChangedText = "坏账处理方式（iJtStyle / iBadAccDeal）在制单过程中发生变化，请重新提交制单";

        // 判断处理制单是否走 U8 制单引擎：9P 核销、外币 9G、或直接转销法（iBadAccDeal=4 / Ar_BadPara.iJtStyle=4）下的 9G / 9H。
        public static bool UseForProc(object conn, ProcVoucherAsk ask, List<ProcVoucherRow> rows)
        {
            if (ask.Style == "9P")
            {
                return true;
            }
            if (ask.Style != "9G" && ask.Style != "9H")
            {
                return false;
            }
            if (IsDirectWriteoff(conn, rows))
            {
                return true;
            }
            if (ask.Style == "9G")
            {
                string local = WriteoffSql.LocalCurrency(conn);
                for (int i = 0; i < rows.Count; i++)
                {
                    if (rows[i].Cur.Length > 0 && rows[i].Cur != local)
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        internal static bool IsDirectWriteoff(object conn, List<ProcVoucherRow> rows)
        {
            if (AccOption.Int(conn, "AR", "iBadAccDeal", 0) == 4)
            {
                return true;
            }
            HashSet<int> years = new HashSet<int>();
            for (int i = 0; i < rows.Count; i++)
            {
                if (rows[i].RegYear > 0 && years.Add(rows[i].RegYear))
                {
                    string st = Rows.Scalar(conn, "select top 1 convert(varchar(4), isnull(iJtStyle,0)) from Ar_BadPara "
                        + "where iYear=? order by autoid desc", new object[] { rows[i].RegYear });
                    if (st != null && st.Trim() == "4")
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        // 判断单据制单（arap/voucher）是否应走 U8 制单引擎：
        // 1) dry_run 且显式指定 use_engine（对照预演）；
        // 2) 合并制单（ids）且任一合并选项（bUnite* / iUniteDefine）开启且未传 with_arap_verify / income_accounts / opposite_accounts；
        // 3) 仅在测试账套上：含现结发票（XJ，按原口径 cVouchType / cVouchID 匹配）时走引擎；非测试账套不进引擎，保持原 409 文案。
        public static bool ShouldUseForDocs(object conn, WorkItem item, VoucherAsk ask)
        {
            if (ask.WithVerify)
            {
                return false;
            }
            if (ask.UseEngine && DryRun.Active)
            {
                return true;
            }
            if (ask.Merge && !ask.BridgeOnly && ArapZdBack.UniteOptionsOn(conn, ask.Flag))
            {
                return true;
            }
            return TestAccountGate.Allowed(item) && HasAnyCashSettled(conn, ask);
        }

        static bool HasAnyCashSettled(object conn, VoucherAsk ask)
        {
            for (int i = 0; i < ask.Refs.Count; i++)
            {
                VoucherDocRef one = ask.Refs[i];
                if (IsInvoiceKind(one.Kind) && ArapVoucherDoc.HasCashSettled(conn, ask.Flag, one.Kind, one.Id))
                {
                    return true;
                }
            }
            return false;
        }

        internal static bool IsInvoiceKind(string kind)
        {
            return kind == "sale_invoice" || kind == "purchase_invoice";
        }

        public static ApiResult RunDocs(WorkContext ctx, VoucherAsk ask, PermRule rule, int loginYear)
        {
            return ArapZdDocsRoute.RunDocs(ctx, ask, rule, loginYear);
        }

        // 处理制单引擎入口（调用前无未提交事务）。
        public static ApiResult RunProc(WorkContext ctx, ProcVoucherAsk ask, PermRule rule, int loginYear)
        {
            object conn = ctx.Conn;
            ProcPlan plan = new ProcPlan();
            plan.Ask = ask;
            plan.Rows = ArapProcVoucherLoad.Load(conn, ask, false);
            ArapProcVoucherLoad.CheckRows(conn, ask, plan.Rows);
            ArapProcVoucherLoad.Allowed(ctx, rule, ask, plan.Rows);
            ArapProcVoucherLoad.NoOrphan(conn, ask, plan.Rows);
            if (ask.Style == "9P" && !AccOption.Bool(conn, ask.Flag, "bHXNeedZd", false))
            {
                throw ArapVoucherDoc.Refuse(WriteoffDisabled);
            }
            bool routedDirect = (ask.Style == "9G" || ask.Style == "9H") && IsDirectWriteoff(conn, plan.Rows);
            string date = ArapProcVoucherLoad.Date(conn, ask, plan.Rows, loginYear);
            ZdOutput output = ArapZdEngine.Generate(ctx, BuildProcReq(conn, ask, plan.Rows, date, loginYear));
            RequireCleanTrans(conn);
            BindProcPlan(plan, output);
            GlCheck.Order(conn, plan.Gl.Key, date, false);
            if (DryRun.Active)
            {
                ArapProcVoucherPlan.Dry(plan, true);
                DryRun.Stop(ctx, GlDryRun.SaveStop(), EngineDryMessage);
            }
            ArapVoucherSave.Save(ctx, plan.Gl);
            FinishProc(ctx, plan, output, routedDirect);
            return ArapProcVoucher.Readback(ctx, plan);
        }

        // AP_ZD 返回后、保存凭证前确认请求连接上没有残留事务。
        internal static void RequireCleanTrans(object conn)
        {
            if (CoTrans.Count(conn) != "0")
            {
                throw new BridgeException(500, "internal", "U8 制单引擎返回后连接上仍有未结束的事务，已中止保存");
            }
        }

        static ZdRequest BuildProcReq(object conn, ProcVoucherAsk ask, List<ProcVoucherRow> rows, string date, int year)
        {
            ZdRequest req = new ZdRequest();
            req.Flag = ask.Flag;
            req.Year = year;
            req.Date = date;
            req.Sign = ask.Sign;
            req.DefaultSign = ArapProcVoucherReq.SignOf(ask);
            req.DefaultOutSign = ArapProcVoucherReq.OutSign(ask.Style, ask.Flag);
            req.Digest = ask.Digest;
            req.CashItems = ask.CashItems;
            string sign = GlSign.Tentative(conn, req.Sign, req.DefaultSign);
            for (int i = 0; i < ask.CancelNos.Count; i++)
            {
                string no = ask.CancelNos[i];
                ZdItem item = new ZdItem();
                item.Flag = ask.Flag;
                item.ProcStyle = ask.Style;
                item.CancelNo = no;
                item.VouchId = "";
                item.ProcSign = req.DefaultOutSign;
                item.Group = "1";
                item.Sign = sign;
                item.Date = date;
                item.DwCode = FirstDw(rows, no);
                req.Items.Add(item);
            }
            return req;
        }

        static string FirstDw(List<ProcVoucherRow> rows, string cancelNo)
        {
            for (int i = 0; i < rows.Count; i++)
            {
                if (rows[i].CancelNo == cancelNo && rows[i].Dw.Length > 0)
                {
                    return rows[i].Dw;
                }
            }
            return "";
        }

        static void BindProcPlan(ProcPlan plan, ZdOutput output)
        {
            plan.Gl = output.Plan;
            VoucherDoc doc = new VoucherDoc();
            doc.Flag = plan.Ask.Flag;
            doc.Detail = WriteoffSql.Detail(plan.Ask.Flag);
            doc.VType = output.Lines[0].OutBillSign;
            doc.Code = output.Lines[0].OutId;
            for (int i = 0; i < plan.Rows.Count; i++)
            {
                if (plan.Rows[i].Aid.Length > 0)
                {
                    Dictionary<string, object> one = new Dictionary<string, object>();
                    one["aid"] = plan.Rows[i].Aid;
                    doc.Rows.Add(one);
                }
            }
            plan.Gl.Doc = doc;
            plan.Gl.Docs = new List<VoucherDoc>();
            plan.Gl.Docs.Add(doc);
        }

        static void FinishProc(WorkContext ctx, ProcPlan plan, ZdOutput output, bool routedDirect)
        {
            object conn = ctx.Conn;
            bool open = false;
            try
            {
                if (CoTrans.Count(conn) != "0")
                {
                    throw ArapVoucherSave.Saved(plan.Gl, "保存凭证后连接上仍有未结束的事务，未回写往来明细");
                }
                CoTrans.Begin(conn);
                open = true;
                WriteProc(conn, plan, output, ctx.Item.Acc, routedDirect);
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
                CoRows.Note(ctx.Item, "引擎处理制单回写 " + ex.Message);
                throw ArapProcVoucher.Compensate(ctx, plan, known != null ? known.Message : "回写往来明细出错");
            }
        }

        static void WriteProc(object conn, ProcPlan plan, ZdOutput output, string acc, bool routedDirect)
        {
            if (GlState.LockOwned(conn, plan.Gl.Key, plan.Gl.PzId) == null)
            {
                throw ArapVoucherSave.Saved(plan.Gl, "回写前凭证已被改动或不存在，未回写往来明细");
            }
            CheckBadStyleStable(conn, plan, routedDirect);
            ArapZdBack.PatchGl(conn, output, plan.Ask.Flag, acc);
            ArapZdBack.MarkProc(conn, plan, output);
            string clash = ArapVoucherBack.Clash(conn, plan.Gl);
            plan.Gl.Clash = clash != null;
            string problem = ArapProcVoucherBack.Mismatch(conn, plan)
                ?? ArapZdBack.ProcEntryMismatch(conn, plan) ?? clash;
            if (problem != null)
            {
                throw ArapVoucherDoc.Refuse(problem);
            }
        }

        // 回写事务内重读坏账处理方式（iJtStyle / iBadAccDeal），与路由时不一致则拒绝并补偿删除刚保存的凭证。
        static void CheckBadStyleStable(object conn, ProcPlan plan, bool routedDirect)
        {
            if (plan.Ask.Style != "9G" && plan.Ask.Style != "9H")
            {
                return;
            }
            if (IsDirectWriteoff(conn, plan.Rows) != routedDirect)
            {
                throw ArapVoucherDoc.Refuse(BadStyleChangedText);
            }
        }
    }
}
