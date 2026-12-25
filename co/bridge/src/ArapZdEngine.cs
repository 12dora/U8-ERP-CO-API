using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace U8Co
{
    // U8 应收 / 应付无界面制单引擎（U8ApVoucher.Voucher_Proc）唯一属主：
    // 仅允许调用 AP_ZD(list, bCheck=true, bHide=false) 生成凭证分录（绝不调用 bCheck=false、AP_ZD_One、PZCancel、PZModify，
    // 它们在 session 0 会弹出 FrmZDKJ / US_PZ 模态窗口挂死）。
    // AP_ZD(bCheck=true) 在内部用 UfDatabase 独立连接执行分录生成、#ARPZ_hb 合并与 Ap_Proc_CancelNo 取号，
    // 把结果写入 TmpZD1 / TmpZD2 与 $vp.Pubzz.WbTableName 后直接返回 False；调用前 ctx.Conn 上不能有未结束的事务。
    // finally 里无论成败均删除三张临时表、清除本次工作站的 LockVouch 并释放全部 COM 对象。
    internal static class ArapZdEngine
    {
        const string WbCols = "convert(varchar(12), isnull(inid,0)) as inid, isnull(csign,N'') as csign, "
            + "isnull(cdigest,N'') as cdigest, isnull(ccode,N'') as ccode, "
            + "{md} as md, {mc} as mc, {mdf} as md_f, {mcf} as mc_f, {rate} as nfrat, "
            + "{nds} as nd_s, {ncs} as nc_s, isnull(cexch_name,N'') as cur, "
            + "isnull(cdept_id,N'') as cdept_id, isnull(cperson_id,N'') as cperson_id, "
            + "isnull(ccus_id,N'') as ccus_id, isnull(csup_id,N'') as csup_id, "
            + "isnull(citem_class,N'') as citem_class, isnull(citem_id,N'') as citem_id, "
            + "isnull(cname,N'') as cname, isnull(csettle,N'') as csettle, isnull(cn_id,N'') as cn_id, "
            + "case when dt_date is null then N'' else convert(varchar(10), dt_date, 23) end as dt_date, "
            + "isnull(coutsign,N'') as coutsign, isnull(coutno_id,N'') as coutno_id, "
            + "isnull(coutbillsign,N'') as coutbillsign, isnull(coutid,N'') as coutid, "
            + "case when doutdate is null then N'' else convert(varchar(10), doutdate, 23) end as doutdate, "
            + "convert(varchar(12), isnull(idoc,0)) as idoc";

        internal const string LockedText = "单据正在 U8 中制单，请稍后重试";
        internal const string MissingTempText = "U8 制单引擎未生成完整的回写映射暂存表（TmpZD1 / TmpZD2），已中止制单";

        // SQL 豁免：TmpZD1 是 U8 制单组件运行时建的暂存表，不在库结构快照里。
        const string Tmp1Cols = "isnull(cmergeno,N'') as m, isnull(cTableName,N'') as tbl, "
            + "isnull(convert(nvarchar(130), iBillno_id),N'') as bid, isnull(cprocstyle,N'') as ps, "
            + "isnull(ccancelno,N'') as cno, convert(varchar(10), isnull(iLink,0)) as ilink, "
            + "isnull(ccode,N'') as ccode, isnull(ccodecontrol,N'') as ctl, "
            + "isnull(coutbillsign,N'') as bt, isnull(coutid,N'') as oid";

        // SQL 豁免：TmpZD2 是 U8 制单组件运行时建的暂存表，不在库结构快照里。
        const string Tmp2Cols = "isnull(convert(nvarchar(40), cMergeno),N'') as m, "
            + "convert(varchar(12), isnull(t_inid,0)) as inid";

        sealed class SessionCom
        {
            public object Acc;
            public object Pub;
            public object Pubzz;
            public object Ufdb;
            public object Vp;
            public object VpPubzz;
            public object ZdList;
            public readonly List<object> ZdItems = new List<object>();
            public string Tmp1 = "";
            public string Tmp2 = "";
            public string WbTable = "";
            public string Workstation = "";
        }

        // 执行无界面引擎制单并规范化输出。调用前连接上不能有未提交事务（防止与 UfDatabase 互锁）。
        public static ZdOutput Generate(WorkContext ctx, ZdRequest req)
        {
            if (ctx == null || ctx.Session == null)
            {
                throw new BridgeException(500, "internal", "缺少 U8 登录");
            }
            if (req == null || req.Items.Count == 0)
            {
                throw new BridgeException(500, "internal", "制单引擎缺少待制单目标");
            }
            object conn = ctx.Conn;
            if (CoTrans.Count(conn) != "0")
            {
                throw new BridgeException(500, "internal", "调用 U8 制单引擎前连接上仍有未结束的事务");
            }
            string tag = ArapZdSweep.TagFor(ctx.Config);
            string uid = Guid.NewGuid().ToString("N").Substring(0, 12);
            SessionCom com = new SessionCom();
            com.Tmp1 = "tempdb..U8CO_" + tag + "_TmpZD1_" + uid;
            com.Tmp2 = "tempdb..U8CO_" + tag + "_TmpZD2_" + uid;
            com.Workstation = "U8CO_" + tag + "_" + uid;
            ArapZdSweep.SweepCurrentOnce(ctx);
            ArapZdSweep.Enter();
            try
            {
                CheckLockVouch(conn, req, com.Workstation);
                InitEngine(ctx, com, req.Flag);
                RunApZd(com, req);
                return ReadAndNormalize(conn, com, req);
            }
            finally
            {
                try
                {
                    Cleanup(conn, com);
                }
                finally
                {
                    ArapZdSweep.Leave();
                }
            }
        }

        // 调用 AP_ZD 前检查 LockVouch（cVouchType='ZD' 及目标单号/批次号）是否已被其他工作站锁定（U8ApVoucher 的锁定检查）。
        static void CheckLockVouch(object conn, ZdRequest req, string workstation)
        {
            List<string> ids = CollectLockIds(req.Items);
            for (int start = 0; start < ids.Count; start += 200)
            {
                int count = Math.Min(200, ids.Count - start);
                string inList = "(?" + new StringBuilder().Insert(0, ",?", count - 1).ToString() + ")";
                object[] args = new object[count + 1];
                for (int i = 0; i < count; i++)
                {
                    args[i] = ids[start + i];
                }
                args[count] = workstation;
                // SQL 豁免：占用标记，U8 客户端也用 NOLOCK 读；别的会话未提交的占用也要算占用。
                string sql = "select top 1 isnull(cWorkStation,N'') from LockVouch with(nolock) "
                    + "where cVouchType=N'ZD' and ID in " + inList + " and isnull(cWorkStation,N'')<>?";
                if (Rows.Scalar(conn, sql, args) != null)
                {
                    throw ArapVoucherDoc.Refuse(LockedText);
                }
            }
        }

        internal static List<string> CollectLockIds(List<ZdItem> items)
        {
            List<string> ids = new List<string>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < items.Count; i++)
            {
                AddLockId(ids, seen, items[i].CancelNo);
                AddLockId(ids, seen, items[i].VouchId);
            }
            return ids;
        }

        static void AddLockId(List<string> ids, HashSet<string> seen, string raw)
        {
            string val = (raw ?? "").Trim();
            if (val.Length > 0 && seen.Add(val))
            {
                ids.Add(val);
            }
        }

        static void InitEngine(WorkContext ctx, SessionCom com, string flag)
        {
            object login = ctx.Session.Login;
            object conn = ctx.Conn;
            // 登录 by-ref 交给 UFAPBO / U8ApVoucher，本次登录用完即关、不放回 LoginCache。
            ctx.DropLogin();
            com.Acc = NeedCom("UFAPBO.clsAccount_AP");
            ComUtil.CallRef(com.Acc, "Init", new object[] { login, flag }, new int[] { 0 });
            com.Pub = NeedCom("UFAPBO.clsPub_AP");
            ComUtil.CallRef(com.Pub, "Init", new object[] { login, conn, com.Acc, flag }, new int[] { 0, 1, 2, 3 });
            com.Pubzz = ComUtil.Call(com.Pub, "Pubzz", new object[0]);
            com.Ufdb = NeedCom("UfDbKit.UfDatabase");
            string connStr = AdoXml.ConnectionString(login, ctx.Config);
            ComUtil.Call(com.Ufdb, "OpenDatabase", new object[] { connStr, false, false, "" });
            com.Vp = NeedCom("U8ApVoucher.Voucher_Proc");
            object[] args = new object[]
            {
                com.Tmp1, com.Tmp2, com.Pubzz, login, com.Workstation, com.Acc, com.Pub, conn, com.Ufdb, ""
            };
            object ok = ComUtil.CallRef(com.Vp, "init", args, new int[] { 2, 3, 5, 6, 7, 8 });
            if (!Values.Flag(ok))
            {
                throw new BridgeException(500, "internal", "U8 制单引擎 Voucher_Proc.init 返回失败");
            }
        }

        static void RunApZd(SessionCom com, ZdRequest req)
        {
            com.ZdList = NeedCom("U8ApVoucher.clsZDList");
            for (int i = 0; i < req.Items.Count; i++)
            {
                object zd = BuildZdItem(req.Items[i], req);
                com.ZdItems.Add(zd);
                ComUtil.CallRef(com.ZdList, "Add", new object[] { zd }, new int[] { 0 });
            }
            // 固定 bCheck=true, bHide=false：无界面生成分录后即返回，不打开 FrmZDKJ / US_PZ。
            ComUtil.CallRef(com.Vp, "AP_ZD", new object[] { com.ZdList, true, false }, new int[] { 0, 2 });
            string msg = Values.Text(ComUtil.Get(com.Vp, "ProcessMessage")).Trim();
            com.VpPubzz = ComUtil.Get(com.Vp, "Pubzz");
            com.WbTable = com.VpPubzz == null ? "" : Values.Text(ComUtil.Get(com.VpPubzz, "WbTableName")).Trim();
            if (com.WbTable.Length == 0 || !ArapZdNorm.IsValidWbTable(com.WbTable))
            {
                string why = msg.Length > 0 ? "U8 制单引擎拒绝：" + msg : "U8 制单引擎未生成凭证暂存表";
                throw ArapVoucherDoc.Refuse(why);
            }
        }

        static object BuildZdItem(ZdItem item, ZdRequest req)
        {
            object zd = NeedCom("U8ApVoucher.clsZD");
            string dateText = item.Date.Length > 0 ? item.Date : req.Date;
            DateTime billDate = DateTime.ParseExact(dateText, "yyyy-MM-dd", CultureInfo.InvariantCulture);
            string sign = item.Sign.Length > 0 ? item.Sign : (req.Sign.Length > 0 ? req.Sign : req.DefaultSign);
            ComUtil.Set(zd, "cProcStyle", item.ProcStyle);
            ComUtil.Set(zd, "cCancelNo", item.CancelNo);
            ComUtil.Set(zd, "CVouchId", item.VouchId);
            ComUtil.Set(zd, "cProcSign", item.ProcSign.Length > 0 ? item.ProcSign : req.DefaultOutSign);
            ComUtil.Set(zd, "cPH", item.Group.Length > 0 ? item.Group : "1");
            ComUtil.Set(zd, "cPzlb", sign);
            ComUtil.Set(zd, "dBillDate", billDate);
            ComUtil.Set(zd, "cDwCode", item.DwCode);
            ComUtil.Set(zd, "bIncludeEP", item.IncludeEp);
            ComUtil.Set(zd, "cFlag", item.Flag.Length > 0 ? item.Flag : req.Flag);
            return zd;
        }

        static ZdOutput ReadAndNormalize(object conn, SessionCom com, ZdRequest req)
        {
            if (Rows.Scalar(conn, "select object_id(?)", new object[] { com.WbTable }) == null)
            {
                string msg = Values.Text(ComUtil.Get(com.Vp, "ProcessMessage")).Trim();
                throw ArapVoucherDoc.Refuse(msg.Length > 0 ? "U8 制单引擎拒绝：" + msg : "U8 制单引擎未生成凭证分录");
            }
            string wbSql = "select " + WbCols
                .Replace("{md}", WriteoffSql.Dec("isnull(md,0)", 2))
                .Replace("{mc}", WriteoffSql.Dec("isnull(mc,0)", 2))
                .Replace("{mdf}", WriteoffSql.Dec("isnull(md_f,0)", 2))
                .Replace("{mcf}", WriteoffSql.Dec("isnull(mc_f,0)", 2))
                .Replace("{rate}", WriteoffSql.Dec("isnull(nfrat,0)", 10))
                .Replace("{nds}", WriteoffSql.Dec("isnull(nd_s,0)", 6))
                .Replace("{ncs}", WriteoffSql.Dec("isnull(nc_s,0)", 6))
                + " from " + com.WbTable + " order by inid";
            List<Dictionary<string, object>> wbRows = Rows.Query(conn, wbSql, null, ArapVoucherPlan.MaxEntries + 1);
            ArapZdNorm.CheckRowCount(wbRows);
            List<Dictionary<string, object>> tmp1 = QueryTemp(conn, com.Tmp1,
                // SQL 豁免：iPos 是 TmpZD1 的列（见 Tmp1Cols）。
                "select " + Tmp1Cols + " from " + com.Tmp1 + " order by iPos", ArapZdNorm.Tmp1Cap + 1, wbRows.Count > 0);
            List<Dictionary<string, object>> tmp2 = QueryTemp(conn, com.Tmp2,
                "select " + Tmp2Cols + " from " + com.Tmp2, ArapVoucherPlan.MaxEntries + 1, wbRows.Count > 0);
            return ArapZdNorm.Build(conn, req, wbRows, tmp1, tmp2);
        }

        static List<Dictionary<string, object>> QueryTemp(object conn, string table, string sql, int limit, bool wbHasRows)
        {
            bool exists = Rows.Scalar(conn, "select object_id(?)", new object[] { table }) != null;
            if (!exists)
            {
                ArapZdNorm.RequireTempRows(wbHasRows, false, 0);
                return new List<Dictionary<string, object>>();
            }
            List<Dictionary<string, object>> rows = Rows.Query(conn, sql, null, limit);
            ArapZdNorm.RequireTempRows(wbHasRows, true, rows.Count);
            return rows;
        }

        static void Cleanup(object conn, SessionCom com)
        {
            DropTable(conn, com.WbTable, true);
            DropTable(conn, com.Tmp1, false);
            DropTable(conn, com.Tmp2, false);
            DropTable(conn, com.Tmp1 + "_fl", false);
            Unlock(conn, com.Workstation);
            ReleaseCom(com);
        }

        static void DropTable(object conn, string name, bool wb)
        {
            if (string.IsNullOrEmpty(name))
            {
                return;
            }
            bool safe = wb ? ArapZdNorm.IsValidWbTable(name) : ArapZdNorm.IsValidTmpTable(name);
            if (!safe)
            {
                return;
            }
            try
            {
                if (Rows.Scalar(conn, "select object_id(?)", new object[] { name }) != null)
                {
                    GlSql.Exec(conn, "drop table " + name, new object[0]);
                }
            }
            catch (Exception)
            {
            }
        }

        static void Unlock(object conn, string workstation)
        {
            if (string.IsNullOrEmpty(workstation))
            {
                return;
            }
            try
            {
                GlSql.Exec(conn, "delete from LockVouch where cVouchType=N'ZD' and cWorkStation=?", new object[] { workstation });
            }
            catch (Exception)
            {
            }
        }

        static void ReleaseCom(SessionCom com)
        {
            CloseUfdb(com.Ufdb);
            for (int i = com.ZdItems.Count - 1; i >= 0; i--)
            {
                ComUtil.Final(com.ZdItems[i]);
            }
            ComUtil.Final(com.ZdList);
            ComUtil.Final(com.VpPubzz);
            ComUtil.Final(com.Vp);
            ComUtil.Final(com.Ufdb);
            ComUtil.Final(com.Pubzz);
            ComUtil.Final(com.Pub);
            ComUtil.Final(com.Acc);
        }

        static void CloseUfdb(object ufdb)
        {
            if (ufdb == null)
            {
                return;
            }
            try
            {
                ComUtil.Call(ufdb, "oClose", new object[0]);
            }
            catch (Exception)
            {
            }
        }

        static object NeedCom(string progId)
        {
            object obj = ComUtil.Create(progId);
            if (obj == null)
            {
                throw new BridgeException(503, "com_unavailable", "U8 组件未注册：" + progId);
            }
            return obj;
        }
    }
}
