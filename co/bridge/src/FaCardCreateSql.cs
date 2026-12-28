using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 固定资产卡片新增（archives/create fa_card）的受控 SQL：在单个 CoTrans 事务内锁定计数器、核对档案与选项、
    // 写入 fa_Cards / fa_DeptScale / fa_Cards_Detail / fa_DeprTransactions / fa_DeprTransactions_Detail /
    // fa_Total / fa_ItemsManual 及 lByUsed 计数、事务内回读并对账（不符回滚）。
    // 表名列名全部常量，参数只走 ?。
    internal static class FaCardCreateSql
    {
        const string InsertCardSql = "INSERT INTO fa_Cards ("
            + "sCardID, sCardNum, sAssetNum, sAssetName, lOptID, iOptType, iNewType,"
            + " sZWVoucherType, sZWVoucherNum, sDeptNum, sTypeNum, sOrgID, sOrgAddID,"
            + " sOrgDisposeID, sDisposeReason, sStatusID, sDeprMethodID, sCurrency,"
            + " sDeprSubjectNum, sDeprSubjectName, sProjectNum, sProjectName, sStyle,"
            + " dblBuildArea, lBuildNum, lMachinNum, dblMachinW, sSite, lLife,"
            + " dStartdate, dInputDate, dTransDate, dDisposeDate,"
            + " iInputPeriod, iTransPeriod, iDisposePeriod,"
            + " dblFCValue, dblExchangeRate, sOperator, sDisposer,"
            + " dblNetValueAct, lDeprMonthsAct, dblCanWorkAct, dblLegacy,"
            + " sVoucherNum, sEvaluateNum, dblValue,"
            + " dblDecDeprT, dblDecDepr, dblDecDeprRate, lDecDeprMonths, dblDecWorkT, dblDecPerDepr,"
            + " dblBV, dblBVRate, dblCanWork, dblPerDepr, lUsedMonths, sWorkUnit,"
            + " dblTransInDeprTCard, dblTransOutDeprTCard, iVouchsNextMonthAct,"
            + " sTransTypeNum, sTransDepteNum, sLockedBy,"
            + " dblDecPreValueT, dblRetDecPreValueT, bMultiDept, sDeptNames,"
            + " bNewDepring, sGroupNum, bSplit, dblAddTax, dblValueAndTax, bFromInv,"
            + " sKeeper, cVenCode, dPurDate, sSeriesNum, sCommodityCode)"
            + " VALUES (?, ?, ?, ?, ?, 1, 1,"
            + " NULL, ?, ?, ?, ?, ?,"
            + " NULL, NULL, ?, ?, ?,"
            + " NULL, NULL, NULL, NULL, NULLIF(?, N''),"
            + " 0, 0, 0, 0, NULLIF(?, N''), ?,"
            + " CONVERT(datetime, CONVERT(date, ?, 23)), CONVERT(datetime, CONVERT(date, ?, 23)), NULL, NULL,"
            + " ?, 0, 0,"
            + " 0, 1, ?, NULL,"
            + " CONVERT(float, ?), 0, 0, 0,"
            + " NULL, NULL, CONVERT(float, ?),"
            + " 0, 0, 0, 0, 0, 0,"
            + " CONVERT(float, ?), CONVERT(float, ?), 0, 0, ?, N'',"
            + " CONVERT(float, ?), 0, 0,"
            + " NULL, NULL, NULL,"
            + " 0, 0, 0, ?,"
            + " 0, NULL, 0, 0, CONVERT(float, ?), 0,"
            + " ?, NULL, NULL, NULL, NULL)";

        const string InsertDeptScaleSql = "INSERT INTO fa_DeptScale ("
            + "sID, sCardNum, lOptID, sDeptNum, dblScale,"
            + " sDeprSubjectNum, sDeprSubjectName, sProjectNum, sProjectName, cItemclsId)"
            + " VALUES (?, ?, ?, ?, 1, NULLIF(?, N''), NULLIF(?, N''), NULL, NULL, NULL)";

        const string InsertCardDetailSql = "INSERT INTO fa_Cards_Detail ("
            + "sCardID, sCardNum, sDeptNum, lOptID, dDisposeDate, iDisposePeriod,"
            + " dblValue, dblDecDeprT, dblBV, dblCanWork,"
            + " dblTransInDeprTCard, dblTransOutDeprTCard, dblDecPreValueT, dblRetDecPreValueT,"
            + " dblBuildArea, lBuildNum, lMachinNum, dblMachinW, dblAddTax, dblValueAndTax)"
            + " VALUES (?, ?, ?, ?, NULL, 0,"
            + " CONVERT(float, ?), 0, CONVERT(float, ?), 0,"
            + " CONVERT(float, ?), 0, 0, 0,"
            + " 0, 0, 0, 0, 0, CONVERT(float, ?))";

        const string InsertDeprSql = "INSERT INTO fa_DeprTransactions ("
            + "sCardNum, sDeprAssetNum, iInputPeriod,"
            + " dblInputValue, dblMonthValue, dblPeriodValue,"
            + " dblInputDeprTotal, dblMonthDeprTotal, dblPeriodDeprTotal,"
            + " dblInputBV, dblMonthBV, dblInputBVRate, dblMonthBVRate,"
            + " dblInputCanWork, dblInputWorkTotal, lInputLife, lInputDeprMonths, sMonthStatusID,"
            + " dblDepr0, dblDeprRate0, dblDeprT0, lDeprMonths0, lUsedMonths0,"
            + " dblDepr1, dblDeprRate1, dblDeprT1, lDeprMonths1, lUsedMonths1,"
            + " dblDepr2, dblDeprRate2, dblDeprT2, lDeprMonths2, lUsedMonths2,"
            + " dblDepr3, dblDeprRate3, dblDeprT3, lDeprMonths3, lUsedMonths3,"
            + " dblDepr4, dblDeprRate4, dblDeprT4, lDeprMonths4, lUsedMonths4,"
            + " dblDepr5, dblDeprRate5, dblDeprT5, lDeprMonths5, lUsedMonths5,"
            + " dblDepr6, dblDeprRate6, dblDeprT6, lDeprMonths6, lUsedMonths6,"
            + " dblDepr7, dblDeprRate7, dblDeprT7, lDeprMonths7, lUsedMonths7,"
            + " dblDepr8, dblDeprRate8, dblDeprT8, lDeprMonths8, lUsedMonths8,"
            + " dblDepr9, dblDeprRate9, dblDeprT9, lDeprMonths9, lUsedMonths9,"
            + " dblDepr10, dblDeprRate10, dblDeprT10, lDeprMonths10, lUsedMonths10,"
            + " dblDepr11, dblDeprRate11, dblDeprT11, lDeprMonths11, lUsedMonths11,"
            + " dblDepr12, dblDeprRate12, dblDeprT12, lDeprMonths12, lUsedMonths12,"
            + " dblMonthValue0, dblMonthValue1, dblMonthValue2, dblMonthValue3, dblMonthValue4,"
            + " dblMonthValue5, dblMonthValue6, dblMonthValue7, dblMonthValue8, dblMonthValue9,"
            + " dblMonthValue10, dblMonthValue11, dblMonthValue12,"
            + " dblThisMonthValue, dblThisMonthDepr, dblThisMonthDeprT, dblDeprThisYear,"
            + " sLockedBy, dblMonthDecPreValue0, dblThisMonthDecPreValueT, dblThisMonthRetDecPreValueT, iyear)"
            + " VALUES (?, ?, ?,"
            + " CONVERT(float, ?), CONVERT(float, ?), CONVERT(float, ?),"
            + " CONVERT(float, ?), CONVERT(float, ?), CONVERT(float, ?),"
            + " CONVERT(float, ?), CONVERT(float, ?), CONVERT(float, ?), CONVERT(float, ?),"
            + " 0, 0, ?, ?, ?,"
            + " 0, 0, 0, 0, 0,"
            + " 0, 0, CONVERT(float, ?), ?, ?,"
            + " 0, 0, CONVERT(float, ?), ?, ?,"
            + " 0, 0, CONVERT(float, ?), ?, ?,"
            + " 0, 0, CONVERT(float, ?), ?, ?,"
            + " 0, 0, CONVERT(float, ?), ?, ?,"
            + " 0, 0, CONVERT(float, ?), ?, ?,"
            + " 0, 0, CONVERT(float, ?), ?, ?,"
            + " 0, 0, CONVERT(float, ?), ?, ?,"
            + " 0, 0, CONVERT(float, ?), ?, ?,"
            + " 0, 0, CONVERT(float, ?), ?, ?,"
            + " 0, 0, CONVERT(float, ?), ?, ?,"
            + " 0, 0, CONVERT(float, ?), ?, ?,"
            + " CONVERT(float, ?), CONVERT(float, ?), CONVERT(float, ?), CONVERT(float, ?), CONVERT(float, ?),"
            + " CONVERT(float, ?), CONVERT(float, ?), CONVERT(float, ?), CONVERT(float, ?), CONVERT(float, ?),"
            + " CONVERT(float, ?), CONVERT(float, ?), CONVERT(float, ?),"
            + " 0, 0, 0, 0,"
            + " NULL, 0, 0, 0, ?)";

        const string InsertDeprDetailSql = "INSERT INTO fa_DeprTransactions_Detail ("
            + "sCardNum, sDeptNum,"
            + " dblDepr1, dblDeprT1, dblDepr2, dblDeprT2, dblDepr3, dblDeprT3,"
            + " dblDepr4, dblDeprT4, dblDepr5, dblDeprT5, dblDepr6, dblDeprT6,"
            + " dblDepr7, dblDeprT7, dblDepr8, dblDeprT8, dblDepr9, dblDeprT9,"
            + " dblDepr10, dblDeprT10, dblDepr11, dblDeprT11, dblDepr12, dblDeprT12,"
            + " dblMonthValue1, dblMonthValue2, dblMonthValue3, dblMonthValue4,"
            + " dblMonthValue5, dblMonthValue6, dblMonthValue7, dblMonthValue8,"
            + " dblMonthValue9, dblMonthValue10, dblMonthValue11, dblMonthValue12, dblMonthValue13,"
            + " dblDeprThisYear, iyear)"
            + " VALUES (?, ?,"
            + " 0, CONVERT(float, ?), 0, CONVERT(float, ?), 0, CONVERT(float, ?),"
            + " 0, CONVERT(float, ?), 0, CONVERT(float, ?), 0, CONVERT(float, ?),"
            + " 0, CONVERT(float, ?), 0, CONVERT(float, ?), 0, CONVERT(float, ?),"
            + " 0, CONVERT(float, ?), 0, CONVERT(float, ?), 0, CONVERT(float, ?),"
            + " CONVERT(float, ?), CONVERT(float, ?), CONVERT(float, ?), CONVERT(float, ?),"
            + " CONVERT(float, ?), CONVERT(float, ?), CONVERT(float, ?), CONVERT(float, ?),"
            + " CONVERT(float, ?), CONVERT(float, ?), CONVERT(float, ?), CONVERT(float, ?), CONVERT(float, ?),"
            + " 0, ?)";

        const string InsertManualSql = "INSERT INTO fa_ItemsManual (sCardNum) VALUES (?)";

        const string VerifyChildrenSql = "SELECT"
            + " (SELECT COUNT(*) FROM fa_DeptScale WHERE sCardNum=? AND lOptID=?) AS ds,"
            + " (SELECT COUNT(*) FROM fa_Cards_Detail WHERE sCardID=?) AS cd,"
            + " (SELECT COUNT(*) FROM fa_DeprTransactions WHERE sCardNum=? AND iyear=?) AS dt,"
            + " (SELECT COUNT(*) FROM fa_DeprTransactions_Detail WHERE sCardNum=? AND iyear=?) AS dd,"
            + " (SELECT COUNT(*) FROM fa_ItemsManual WHERE sCardNum=?) AS im";

        internal static ApiResult Apply(WorkContext ctx, ArcReq req, FaCardPlan plan, FaPeriod period, FaCardFound found)
        {
            object conn = ctx.Conn;
            Dictionary<int, int> counters = FaCardTotalSql.LockCounters(conn);
            period = FaPeriod.Require(ctx, true);
            FaCardOptions opts = FaCardTotalSql.ReadOptions(conn, period.Year);
            opts.CheckSupported(true);
            FaCardAddLookups refs = FaCardSql.CheckAddFull(conn, plan, period, opts);
            FaCardResolved r = FaCardCalc.Resolve(plan, refs, period, opts);
            FaCardSql.CheckKeeper(conn, r.Keeper);
            FaCardIds ids = FaCardTotalSql.AllocateIds(conn, opts, counters);
            WriteRows(ctx, plan, refs, r, period, ids);
            FaCardTotalSql.AddTotal(conn, plan, r, period);
            FaCardTotalSql.IncUsage(conn, plan.Type, plan.Dept, plan.Origin, plan.Status, plan.Method);
            Verify(conn, plan, period, ids, found);
            FaCardTotalSql.Reconcile(conn, plan.Dept, plan.Type, period);
            Dictionary<string, object> preview = FaCardSql.Preview(plan, refs.Currency);
            preview["code"] = found.CardNum;
            preview["card_id"] = found.CardId;
            DryRun.Set("fa_card", preview);
            ArcDryRun.Set(req.Kind.Name, req.Code, "create", preview);
            Dictionary<string, object> body = ArcRead.Head(req);
            body["code"] = found.CardNum;
            body["asset_num"] = plan.AssetNum;
            body["card_id"] = found.CardId;
            return ApiResult.Ok(body);
        }

        static void WriteRows(WorkContext ctx, FaCardPlan plan, FaCardAddLookups refs, FaCardResolved r,
            FaPeriod period, FaCardIds ids)
        {
            object conn = ctx.Conn;
            string v = FaCardReq.Format(r.Value);
            string bv = FaCardReq.Format(r.Bv);
            string bvr = FaCardReq.Format(r.BvRate);
            string depr = FaCardReq.Format(r.DeprTotal);
            string optStr = ids.OptId.ToString(CultureInfo.InvariantCulture);
            GlSql.Exec(conn, InsertCardSql, new object[]
            {
                ids.CardId, ids.CardNum, plan.AssetNum, plan.Name, ids.OptId,
                optStr, plan.Dept, plan.Type, plan.Origin, plan.Origin,
                plan.Status, plan.Method, refs.Currency,
                r.Spec ?? "", r.Location ?? "", r.Life,
                plan.Start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), ctx.Item.Date.Trim(),
                period.Period, ArcCustomerRow.Modifier(ctx),
                v, v, bv, bvr, r.UsedMonths, depr, refs.DeptName, v, r.Keeper
            });
            GlSql.Exec(conn, InsertDeptScaleSql, new object[]
            {
                ids.DeptScaleId.ToString(CultureInfo.InvariantCulture), ids.CardNum, ids.OptId, plan.Dept,
                refs.DeprSubjectNum ?? "", refs.DeprSubjectName ?? ""
            });
            GlSql.Exec(conn, InsertCardDetailSql, new object[]
            {
                ids.CardId, ids.CardNum, plan.Dept, ids.OptId, v, bv, depr, v
            });
            GlSql.Exec(conn, InsertDeprSql, DeprArgs(plan, r, period, ids.CardNum));
            GlSql.Exec(conn, InsertDeprDetailSql, DeprDetailArgs(plan, r, period, ids.CardNum));
            GlSql.Exec(conn, InsertManualSql, new object[] { ids.CardNum });
        }

        static object[] DeprArgs(FaCardPlan plan, FaCardResolved r, FaPeriod period, string cardNum)
        {
            string v = FaCardReq.Format(r.Value);
            string pv = FaCardReq.Format(r.PeriodValue);
            string d = FaCardReq.Format(r.DeprTotal);
            string pd = FaCardReq.Format(r.PeriodDeprTotal);
            string bv = FaCardReq.Format(r.Bv);
            string bvr = FaCardReq.Format(r.BvRate);
            List<object> args = new List<object>();
            args.Add(cardNum);
            args.Add(plan.AssetNum);
            args.Add(period.Period);
            args.Add(v);
            args.Add(v);
            args.Add(pv);
            args.Add(d);
            args.Add(d);
            args.Add(pd);
            args.Add(bv);
            args.Add(bv);
            args.Add(bvr);
            args.Add(bvr);
            args.Add(r.Life);
            args.Add(r.UsedMonths);
            args.Add(plan.Status);
            for (int m = 1; m <= 12; m++)
            {
                bool cur = m == period.Period;
                args.Add(cur ? d : "0");
                args.Add(cur ? r.UsedMonths : 0);
                args.Add(cur ? r.UsedMonths : 0);
            }
            args.Add(v);
            for (int m = 1; m <= 12; m++)
            {
                args.Add(m >= period.Period ? v : "0");
            }
            args.Add(period.Year);
            return args.ToArray();
        }

        static object[] DeprDetailArgs(FaCardPlan plan, FaCardResolved r, FaPeriod period, string cardNum)
        {
            string v = FaCardReq.Format(r.Value);
            string d = FaCardReq.Format(r.DeprTotal);
            List<object> args = new List<object>();
            args.Add(cardNum);
            args.Add(plan.Dept);
            for (int m = 1; m <= 12; m++)
            {
                args.Add(m == period.Period ? d : "0");
            }
            for (int m = 1; m <= 12; m++)
            {
                args.Add(m >= period.Period ? v : "0");
            }
            args.Add(v);
            args.Add(period.Year);
            return args.ToArray();
        }

        static void Verify(object conn, FaCardPlan plan, FaPeriod period, FaCardIds ids, FaCardFound found)
        {
            if (!FaCardSql.Created(conn, plan, found) || found.CardId != ids.CardId || found.CardNum != ids.CardNum)
            {
                throw new BridgeException(500, "internal", "固定资产卡片写入后回读不一致，已回滚");
            }
            Dictionary<string, object> row = Rows.One(conn, VerifyChildrenSql, new object[]
            {
                ids.CardNum, ids.OptId, ids.CardId, ids.CardNum, period.Year, ids.CardNum, period.Year, ids.CardNum
            });
            if (GlSql.Int(row, "ds") != 1 || GlSql.Int(row, "cd") != 1 || GlSql.Int(row, "dt") != 1
                || GlSql.Int(row, "dd") != 1 || GlSql.Int(row, "im") != 1)
            {
                throw new BridgeException(500, "internal", "固定资产卡片关联明细写入不完整，已回滚");
            }
        }
    }
}
