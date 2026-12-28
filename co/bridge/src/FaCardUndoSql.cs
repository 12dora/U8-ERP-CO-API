using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 撤销本期新增卡片（archives/delete fa_card）的受控 SQL：在单个 CoTrans 事务内锁定卡片与计数器，
    // 过既有撤销闸门与受控写入闸门，删除 6 张关联表行、恢复 fa_Total、回退 lByUsed 与最大卡片号，
    // 事务内回读并对账（不符回滚）。表名列名全部常量，参数只走 ?。
    internal static class FaCardUndoSql
    {
        const string LockCardSql = "SELECT TOP 3 sCardID AS id, sCardNum AS num, sAssetNum AS asset,"
            + " sDeptNum AS dept, sTypeNum AS typ, sOrgAddID AS org, sStatusID AS st, sDeprMethodID AS meth,"
            + " CONVERT(decimal(28,6), ISNULL(dblValue, 0)) AS val,"
            + " CONVERT(decimal(28,6), ISNULL(dblDecPreValueT, 0)) AS decpre,"
            + " CONVERT(decimal(28,6), ISNULL(dblRetDecPreValueT, 0)) AS retpre,"
            + " CONVERT(int, ISNULL(bMultiDept, 0)) AS multi, ISNULL(sLockedBy, N'') AS locked"
            + " FROM fa_Cards WITH (UPDLOCK, HOLDLOCK) WHERE sCardNum=? ORDER BY sCardID";
        const string EditLockSql = "SELECT COUNT(*) FROM fa_Control WHERE sID=?";
        const string EqRefSql = "SELECT TOP 1 cEQCode AS c FROM EQ_EQData WHERE cAssetNum=?";
        const string CardScaleSql = "SELECT"
            + " (SELECT COUNT(*) FROM fa_DeptScale WHERE sCardNum=?) AS ds,"
            + " (SELECT COUNT(*) FROM fa_Cards_Detail WHERE sCardNum=?) AS cd,"
            + " (SELECT COUNT(*) FROM fa_DeprTransactions WHERE sCardNum=?) AS dt,"
            + " (SELECT COUNT(*) FROM fa_DeprTransactions_Detail WHERE sCardNum=?) AS dd";
        // 覆盖库结构快照中全部含 sCardNum / sCardID 的其他 fa_ 关联表：任一有行均拒绝撤销（409）。
        internal const string ExtraLinkedSql = "SELECT"
            + " CASE WHEN EXISTS (SELECT 1 FROM fa_WorkLoad WHERE sCardNum=?) THEN 1 ELSE 0 END"
            + " + CASE WHEN EXISTS (SELECT 1 FROM fa_WorkLoad_Detail WHERE sCardNum=?) THEN 1 ELSE 0 END"
            + " + CASE WHEN EXISTS (SELECT 1 FROM fa_WorkLoad_SourceDetail WHERE sCardNum=?) THEN 1 ELSE 0 END"
            + " + CASE WHEN EXISTS (SELECT 1 FROM fa_SourceScale WHERE sCardNum=?) THEN 1 ELSE 0 END"
            + " + CASE WHEN EXISTS (SELECT 1 FROM fa_Cards_SourceDetail WHERE sCardNum=? OR sCardID=?) THEN 1 ELSE 0 END"
            + " + CASE WHEN EXISTS (SELECT 1 FROM fa_DeprTransactions_SourceDetail WHERE sCardNum=?) THEN 1 ELSE 0 END"
            + " + CASE WHEN EXISTS (SELECT 1 FROM fa_CardsSheets WHERE sCardNum=?) THEN 1 ELSE 0 END"
            + " + CASE WHEN EXISTS (SELECT 1 FROM fa_CardOfInv WHERE sCardNum=?) THEN 1 ELSE 0 END"
            + " + CASE WHEN EXISTS (SELECT 1 FROM fa_AssetAttached WHERE sCardNum=?) THEN 1 ELSE 0 END"
            + " + CASE WHEN EXISTS (SELECT 1 FROM fa_DeptProScale WHERE sCardNum=?) THEN 1 ELSE 0 END"
            + " + CASE WHEN EXISTS (SELECT 1 FROM fa_ApplyDeptProScale WHERE sCardNum=?) THEN 1 ELSE 0 END"
            + " + CASE WHEN EXISTS (SELECT 1 FROM fa_CheckCompare WHERE sCardNum=?) THEN 1 ELSE 0 END"
            + " + CASE WHEN EXISTS (SELECT 1 FROM fa_CheckDataCache WHERE scardnum=? OR scardid=?) THEN 1 ELSE 0 END"
            + " + CASE WHEN EXISTS (SELECT 1 FROM fa_EvaluateVouchers WHERE sCardNum=?) THEN 1 ELSE 0 END"
            + " + CASE WHEN EXISTS (SELECT 1 FROM fa_EvaluateVouchers_Detail WHERE sCardNum=?) THEN 1 ELSE 0 END"
            + " + CASE WHEN EXISTS (SELECT 1 FROM fa_EvaluateVouchers_SourceDetail WHERE sCardNum=?) THEN 1 ELSE 0 END"
            + " + CASE WHEN EXISTS (SELECT 1 FROM FA_SourceVouchers WHERE sCardNum=? OR sCardID=?) THEN 1 ELSE 0 END"
            + " + CASE WHEN EXISTS (SELECT 1 FROM fa_splitCards WHERE sCardNum=?) THEN 1 ELSE 0 END"
            + " + CASE WHEN EXISTS (SELECT 1 FROM fa_Vouchers_Detail WHERE sCardNum=?) THEN 1 ELSE 0 END"
            + " + CASE WHEN EXISTS (SELECT 1 FROM fa_Vouchers_Group WHERE sCardNum=?) THEN 1 ELSE 0 END"
            + " + CASE WHEN EXISTS (SELECT 1 FROM fa_Vouchers_GroupDetail WHERE sCardNum=?) THEN 1 ELSE 0 END"
            + " + CASE WHEN EXISTS (SELECT 1 FROM fa_Vouchers_SourceDetail WHERE sCardNum=?) THEN 1 ELSE 0 END"
            + " + CASE WHEN EXISTS (SELECT 1 FROM FA_AccAttachs WHERE sCardID=?) THEN 1 ELSE 0 END"
            + " + CASE WHEN EXISTS (SELECT 1 FROM FA_ApplyDetail WHERE sCardID=? OR cardNum=?) THEN 1 ELSE 0 END";
        const string DeprRowSql = "SELECT iInputPeriod AS inper,"
            + " CONVERT(decimal(28,6), ISNULL(dblInputDeprTotal, 0)) AS indepr,"
            + " CONVERT(decimal(28,6), ISNULL(dblPeriodValue, 0)) AS perval,"
            + " CONVERT(decimal(28,6), ISNULL(dblPeriodDeprTotal, 0)) AS perdepr,"
            + " CONVERT(decimal(28,6), ISNULL(dblThisMonthDecPreValueT, 0)) AS tmdec"
            + " FROM fa_DeprTransactions WITH (UPDLOCK, HOLDLOCK) WHERE sCardNum=? AND iyear=?";
        const string DelDeprDetailSql = "DELETE FROM fa_DeprTransactions_Detail WHERE sCardNum=? AND iyear=?";
        const string DelDeprSql = "DELETE FROM fa_DeprTransactions WHERE sCardNum=? AND iyear=?";
        const string DelCardDetailSql = "DELETE FROM fa_Cards_Detail WHERE sCardNum=?";
        const string DelDeptScaleSql = "DELETE FROM fa_DeptScale WHERE sCardNum=?";
        const string DelManualSql = "DELETE FROM fa_ItemsManual WHERE sCardNum=?";
        const string DelCardSql = "DELETE FROM fa_Cards WHERE sCardNum=?";
        const string MarkLogSql = "UPDATE fa_Cards_log SET bDeletedRst=1 WHERE sCardNum=? AND bDeletedRst=0";
        const string LeftoverSql = "SELECT"
            + " (SELECT COUNT(*) FROM fa_Cards WHERE sCardNum=?) AS c,"
            + " (SELECT COUNT(*) FROM fa_DeptScale WHERE sCardNum=?) AS ds,"
            + " (SELECT COUNT(*) FROM fa_Cards_Detail WHERE sCardNum=?) AS cd,"
            + " (SELECT COUNT(*) FROM fa_DeprTransactions WHERE sCardNum=?) AS dt,"
            + " (SELECT COUNT(*) FROM fa_DeprTransactions_Detail WHERE sCardNum=?) AS dd,"
            + " (SELECT COUNT(*) FROM fa_ItemsManual WHERE sCardNum=?) AS im";

        internal static ApiResult Apply(WorkContext ctx, ArcReq req, FaPeriod period)
        {
            object conn = ctx.Conn;
            Dictionary<int, int> counters = FaCardTotalSql.LockCounters(conn);
            period = FaPeriod.Require(ctx, true);
            List<Dictionary<string, object>> locked = Rows.Query(conn, LockCardSql, new object[] { req.Code }, 3);
            if (locked.Count == 0)
            {
                throw Reasons.ArchiveNotFound();
            }
            FaCardOptions opts = FaCardTotalSql.ReadOptions(conn, period.Year);
            opts.CheckSupported(false);
            string asset = FaCardSql.CheckUndo(ctx, req.Code, period);
            if (asset.Length == 0)
            {
                throw ArcGuard.State("卡片 " + req.Code + " 没有资产编号，请在 U8 客户端处理");
            }
            Dictionary<string, object> card = locked[0];
            Dictionary<string, object> depr = CheckSafeUndo(conn, req.Code, asset, card, period);
            DeleteRows(conn, req.Code, period.Year);
            string dept = GlSql.Col(card, "dept");
            string type = GlSql.Col(card, "typ");
            decimal[] amounts = new decimal[]
            {
                FaCardTotalSql.Dec(card, "val"),
                FaCardTotalSql.Dec(depr, "indepr"),
                FaCardTotalSql.Dec(depr, "perval"),
                FaCardTotalSql.Dec(depr, "perdepr")
            };
            FaCardTotalSql.SubTotal(conn, dept, type, period, amounts);
            FaCardTotalSql.DecUsage(conn, type, dept, GlSql.Col(card, "org"), GlSql.Col(card, "st"), GlSql.Col(card, "meth"));
            FaCardTotalSql.RollbackCardNum(conn, req.Code, counters[5], opts);
            VerifyGone(conn, req.Code);
            FaCardTotalSql.Reconcile(conn, dept, type, period);
            ArcDryRun.Set(req.Kind.Name, req.Code, "delete", null);
            Dictionary<string, object> body = ArcRead.Head(req);
            body["deleted"] = true;
            return ApiResult.Ok(body);
        }

        static Dictionary<string, object> CheckSafeUndo(object conn, string code, string asset,
            Dictionary<string, object> card, FaPeriod period)
        {
            CheckLockAndRef(conn, code, asset, card);
            CheckExtraTables(conn, code, GlSql.Int(card, "id"));
            Dictionary<string, object> depr = Rows.One(conn, DeprRowSql, new object[] { code, period.Year });
            if (depr == null || GlSql.Int(depr, "inper") != period.Period || FaCardTotalSql.Dec(depr, "tmdec") != 0m)
            {
                throw ArcGuard.State("卡片 " + code + " 的折旧台账状态不符合本期撤销条件，请在 U8 客户端处理");
            }
            return depr;
        }

        static void CheckLockAndRef(object conn, string code, string asset, Dictionary<string, object> card)
        {
            if (GlSql.Col(card, "locked").Length > 0
                || (Rows.Scalar(conn, EditLockSql, new object[] { code }) ?? "0").Trim() != "0")
            {
                throw ArcGuard.State("卡片 " + code + " 正被 U8 里的其他用户编辑，请稍后再试");
            }
            string eq = Rows.Scalar(conn, EqRefSql, new object[] { asset });
            if (eq != null && eq.Trim().Length > 0)
            {
                throw ArcGuard.State("卡片 " + code + " 已被设备台账 " + eq.Trim() + " 关联，不能撤销新增");
            }
            if (GlSql.Int(card, "multi") != 0
                || FaCardTotalSql.Dec(card, "decpre") != 0m || FaCardTotalSql.Dec(card, "retpre") != 0m)
            {
                throw ArcGuard.State("卡片 " + code + " 为多部门或含减值准备数据，请在 U8 客户端处理");
            }
        }

        static void CheckExtraTables(object conn, string code, int cardId)
        {
            Dictionary<string, object> sc = Rows.One(conn, CardScaleSql, new object[] { code, code, code, code });
            if (GlSql.Int(sc, "ds") != 1 || GlSql.Int(sc, "cd") != 1
                || GlSql.Int(sc, "dt") != 1 || GlSql.Int(sc, "dd") != 1)
            {
                throw ArcGuard.State("卡片 " + code + " 的部门或折旧明细不是单部门单版本，请在 U8 客户端处理");
            }
            string hits = (Rows.Scalar(conn, ExtraLinkedSql, ExtraLinkedArgs(code, cardId)) ?? "0").Trim();
            if (hits != "0")
            {
                throw ArcGuard.State("卡片 " + code + " 存在关联明细、附件、项目分配、评估或附表记录，请在 U8 客户端处理");
            }
        }

        internal static object[] ExtraLinkedArgs(string code, int cardId)
        {
            string idText = cardId.ToString(CultureInfo.InvariantCulture);
            return new object[]
            {
                code, code, code, code, code, cardId, code, code, code, code,
                code, code, code, code, idText, code, code, code, code, cardId,
                code, code, code, code, code, cardId, cardId, code
            };
        }

        static void DeleteRows(object conn, string code, int year)
        {
            GlSql.Exec(conn, DelDeprDetailSql, new object[] { code, year });
            GlSql.Exec(conn, DelDeprSql, new object[] { code, year });
            GlSql.Exec(conn, DelCardDetailSql, new object[] { code });
            GlSql.Exec(conn, DelDeptScaleSql, new object[] { code });
            GlSql.Exec(conn, DelManualSql, new object[] { code });
            GlSql.Exec(conn, DelCardSql, new object[] { code });
            GlSql.Exec(conn, MarkLogSql, new object[] { code });
        }

        static void VerifyGone(object conn, string code)
        {
            Dictionary<string, object> left = Rows.One(conn, LeftoverSql,
                new object[] { code, code, code, code, code, code });
            if (GlSql.Int(left, "c") != 0 || GlSql.Int(left, "ds") != 0 || GlSql.Int(left, "cd") != 0
                || GlSql.Int(left, "dt") != 0 || GlSql.Int(left, "dd") != 0 || GlSql.Int(left, "im") != 0)
            {
                throw new BridgeException(500, "internal", "固定资产卡片撤销后仍有残留记录，已回滚");
            }
        }
    }
}
