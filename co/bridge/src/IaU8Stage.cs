using System;
using System.Collections.Generic;

namespace U8Co
{
    // 非五项核算设置的存货核算前向路径：单据筛选与 IA_AutoAccountVouch 暂存、无成本存货预检、
    // 实测账套选项校验、已结算 01 拒绝、未审核单据预检与共享表占用保护（ca_tmpresult2 在 IaU8Tmp.cs）。
    // 表名、列名只来自本类常量；纯函数供 --selftest 覆盖。
    internal static partial class IaU8Stage
    {
        const int MaxRows = 20000;
        public const string QueueBusyMsg = "U8 存货核算有未完成的自动记账队列，请稍后重试或在 U8 客户端处理";
        public const string SettledRd01Msg = "本月包含已结算的采购入库单，接口暂不支持（该方式尚未实测）；请在 U8 客户端操作";

        const string OptionCols =
            " (SELECT TOP 1 cValue FROM AccInformation WHERE cSysID=N'IA' AND cName=N'cValueStyle') vs,"
            + " (SELECT TOP 1 cValue FROM AccInformation WHERE cSysID=N'IA' AND cName=N'cEstimate') est,"
            + " (SELECT TOP 1 ISNULL(cValue, cDefault) FROM AccInformation WHERE cSysID=N'IA' AND cName=N'bSaleType') st,"
            + " (SELECT TOP 1 cWhCode FROM Warehouse WHERE ISNULL(LTRIM(RTRIM(cWhValueStyle)),N'')=N'' ORDER BY cWhCode) emptyWh,"
            + " (SELECT TOP 1 cWhValueStyle FROM Warehouse WHERE ISNULL(LTRIM(RTRIM(cWhValueStyle)),N'')<>N''"
            + "   AND cWhValueStyle NOT IN (N'全月平均法',N'移动平均法',N'先进先出法') ORDER BY cWhCode) badWh";

        const string PreCheckSql = "SELECT"
            + " (SELECT TOP 1 cValue FROM AccInformation WHERE cSysID=N'IA' AND cName=N'dIAStartDate') sd,"
            + " (SELECT TOP 1 cValue FROM AccInformation WHERE cSysID=N'IA' AND cName=N'dIAFirstDate') fd,"
            + " (SELECT TOP 1 cValue FROM AccInformation WHERE cSysID=N'IA' AND cName=N'cZero') cz,"
            + " (SELECT TOP 1 cValue FROM AccInformation WHERE cSysID=N'IA' AND cName=N'bcheckedpribooking') chk,"
            + " (SELECT TOP 1 cValue FROM AccInformation WHERE cSysID=N'ST' AND cName=N'dSTStartDate') stSd,"
            + " (SELECT COUNT(*) FROM GL_mend WHERE iyear=? AND iperiod=?) gl,"
            + " (SELECT TOP 1 CONVERT(int, ISNULL(bflag_IA,0)) FROM GL_mend WHERE iyear=? AND iperiod=?) flag,"
            + OptionCols;

        const string OptionsOnlySql = "SELECT" + OptionCols;

        const string HasDataSql = "SELECT TOP 1 'x' WHERE EXISTS"
            + " (SELECT 1 FROM IA_Subsidiary WHERE iYear=? AND iMonth=?)"
            + " OR EXISTS (SELECT 1 FROM IA_Summary WHERE iYear=? AND iMonth=? AND ISNULL(iDirect,0)=0)";

        const string SettledRd01Sql = "SELECT TOP 1 'x'"
            + " FROM rdrecord01 a INNER JOIN rdrecords01 b ON a.id=b.id"
            + " INNER JOIN Inventory i ON i.cInvCode=b.cInvCode"
            + " WHERE ISNULL(b.bCosting,1)=1 AND ISNULL(i.bService,0)=0 AND ISNULL(b.iQuantity,0)<>0"
            + " AND (ISNULL(a.biafirst,0)=1 OR (ISNULL(a.bomfirst,0)<>1 AND ISNULL(a.bpufirst,0)<>1 AND ISNULL(a.bisstqc,0)<>1))"
            + " AND ISNULL(a.dVeriDate,a.dDate)>=CONVERT(date,?,23) AND ISNULL(a.dVeriDate,a.dDate)<CONVERT(date,?,23)"
            + " AND (ISNULL(b.iSQuantity,0)<>0 OR b.dSDate IS NOT NULL"
            + "   OR EXISTS (SELECT 1 FROM PurSettleVouchs s WHERE s.iRdsID=b.AutoID AND s.cUpSoType=N'01'))";

        const string LoadJustSql = "SELECT nosub.iPZID id, nosub.cVouType vt, ISNULL(nosub.cWhCode,N'') wh, nosub.cInvCode inv,"
            + " ISNULL(nosub.cBatchia,N'') bt, CASE WHEN ISNULL(nosub.iprice,0)<>0 THEN 1 ELSE 0 END hp,"
            + " CASE WHEN nosub.cVouType=N'21' THEN 1 ELSE 0 END io, 0 ds"
            + " FROM justinvouchsIA870 nosub INNER JOIN Inventory i ON i.cInvCode=nosub.cInvCode"
            + " WHERE ISNULL(nosub.cAccounter,N'')=N'' AND ISNULL(i.bService,0)=0"
            + " AND nosub.dVouDate>=CONVERT(date,LEFT(?,10),23)"
            + " AND ISNULL(nosub.dtAudit,nosub.dVouDate)>=CONVERT(date,?,23)"
            + " AND ISNULL(nosub.dtAudit,nosub.dVouDate)<CONVERT(date,?,23)";

        const string LoadSaleSql = "SELECT nosub.iPZID id, nosub.cVouType vt, ISNULL(nosub.cWhCode,N'') wh, nosub.cInvCode inv,"
            + " ISNULL(nosub.cBatchia,N'') bt, 1 hp, 1 io, 0 ds"
            + " FROM SaleBillVouchsIA870 nosub"
            + " INNER JOIN IA_SA_UnAccountVouch u ON u.IDSUN=nosub.ID AND u.cVouTypeUN=nosub.cVouType"
            + " INNER JOIN Inventory i ON i.cInvCode=nosub.cInvCode"
            + " WHERE nosub.cVouType IN (N'26',N'27') AND ISNULL(nosub.cAccounter,N'')=N''"
            + " AND ISNULL(nosub.cChecker,N'')<>N'' AND ISNULL(i.bService,0)=0"
            + " AND nosub.dVouDate>=CONVERT(date,LEFT(?,10),23)"
            + " AND ISNULL(nosub.dtAudit,nosub.dVouDate)>=CONVERT(date,?,23)"
            + " AND ISNULL(nosub.dtAudit,nosub.dVouDate)<CONVERT(date,?,23)";

        const string CostByWhSql = "SELECT TOP 1 'x' WHERE EXISTS"
            + " (SELECT 1 FROM IA_Summary WHERE iYear=? AND iMonth=? AND cWhCode=? AND cInvCode=? AND ISNULL(iMoney,0)<>0)"
            + " OR EXISTS (SELECT 1 FROM IA_Subsidiary WHERE iYear=? AND iMonth=? AND cWhCode=? AND cInvCode=? AND ISNULL(iAInPrice,0)<>0)"
            + " OR EXISTS (SELECT 1 FROM IA_Subsidiary WHERE cWhCode=? AND cInvCode=? AND (ISNULL(iOutCost,0)>0 OR ISNULL(iInCost,0)>0))";

        const string RefCostSql = "SELECT TOP 1 'x' FROM Inventory WHERE cInvCode=? AND ISNULL(iInvRCost,0)>0";
        const string PlanCostSql = "SELECT TOP 1 'x' FROM Inventory i LEFT JOIN Warehouse w ON w.cWhCode=?"
            + " WHERE i.cInvCode=? AND ISNULL(i.iInvSPrice,0)>0 AND ISNULL(w.cWhValueStyle,N'')=N'计划价法'";

        const string CountQueueSql = "SELECT COUNT(*) c FROM IA_AutoAccountVouch";
        const string DeleteStageOneSql = "DELETE FROM IA_AutoAccountVouch WHERE IDUN=? AND cVouTypeUN=?";
        const string InsertStageOneSql = "INSERT INTO IA_AutoAccountVouch (IDUN, cVouTypeUN, dcreatetime) VALUES (?, ?, GETDATE())";
        const string CountStageOneSql = "SELECT COUNT(*) c FROM IA_AutoAccountVouch WHERE IDUN=? AND cVouTypeUN=?";

        static readonly string[] RdTypes = new string[] { "01", "08", "09", "10", "11", "32" };
        static readonly string[] StSyncTypes = new string[] { "01", "08", "09", "10", "11" };
        static readonly bool[] RdIsOut = new bool[] { false, false, true, false, true, true };
        static readonly string[] AllowedValueStyles = new string[] { "按仓库核算" };
        static readonly string[] AllowedEstimates = new string[] { "单到回冲", "月初回冲" };
        static readonly string[] AllowedSaleTypes = new string[] { "发出商品", "销售出库单" };

        // 尚未在非五项组件路径实测的账套选项与空计价方式仓库一律 409 拒绝（唯一属主：ia/post、ia/period_end、periods/close 共用）。
        // 拒绝空 cWhValueStyle 可防止 U8 IA_DataCheck 写 Convolution.008 (ErrLevel=0) 却仍提交。纯函数，--selftest 用。
        internal static string UnsupportedOptions(
            string valueStyle, string estimate, string saleType, string badStyle, string emptyWhCode)
        {
            string err = CheckAllowed(valueStyle, AllowedValueStyles, "存货核算方式是")
                ?? CheckAllowed(estimate, AllowedEstimates, "存货暂估方式是")
                ?? CheckAllowed(saleType, AllowedSaleTypes, "销售成本核算方式是");
            if (err != null)
            {
                return err;
            }
            string ew = (emptyWhCode ?? "").Trim();
            if (ew.Length > 0)
            {
                return "仓库 " + ew + " 未设置计价方式，无法调用 U8 存货核算组件；请在 U8 仓库档案中设置计价方式";
            }
            string bs = (badStyle ?? "").Trim();
            return bs.Length > 0 ? "计价方式「" + bs + "」，接口暂不支持（该方式尚未实测）；请在 U8 客户端操作" : null;
        }

        static string CheckAllowed(string raw, string[] allowed, string prefix)
        {
            string val = (raw ?? "").Trim();
            if (val.Length == 0 || Array.IndexOf(allowed, val) >= 0)
            {
                return null;
            }
            return prefix + "「" + val + "」，接口暂不支持（该方式尚未实测）；请在 U8 客户端操作";
        }

        static string UnsupportedFromRow(Dictionary<string, object> row)
        {
            return UnsupportedOptions(
                CoRows.Col(row, "vs"), CoRows.Col(row, "est"), CoRows.Col(row, "st"),
                CoRows.Col(row, "badWh"), CoRows.Col(row, "emptyWh"));
        }

        public static string CheckOptions(object conn)
        {
            return UnsupportedFromRow(Rows.One(conn, OptionsOnlySql, new object[0]));
        }

        // 执行前校验：实测核算选项、空计价方式仓库、启用月份、GL_mend 存在、dIAFirstDate 非空、本月未结账、无已结算 01 行。
        public static Dictionary<string, object> PreCheck(object conn, IaAsk ask)
        {
            Dictionary<string, object> row = Rows.One(conn, PreCheckSql, new object[] { ask.Year, ask.Period, ask.Year, ask.Period });
            string refusal = UnsupportedFromRow(row)
                ?? IaRun.BeforeStart(CoRows.Col(row, "sd"), ask.Year, ask.Period);
            if (refusal == null && GlSql.Int(row, "gl") == 0)
            {
                refusal = "总账期间表（GL_mend）没有 " + IaReq.MonthKey(ask) + "，请在 U8 里检查会计期间";
            }
            if (refusal != null)
            {
                throw new BridgeException(409, "state_mismatch", refusal);
            }
            if (CoRows.Col(row, "fd").Trim().Length == 0)
            {
                throw IaRun.Refusal(50002, "dIAFirstDate empty", null);
            }
            if (GlSql.Int(row, "flag") != 0)
            {
                throw IaRun.Refusal(ask.PeriodEnd ? 50020 : 50003, "IA month already closed", null);
            }
            if (HasSettledRd01(conn, ask.Year, ask.Period))
            {
                throw new BridgeException(409, "state_mismatch", SettledRd01Msg);
            }
            return row;
        }

        public static bool HasPeriodData(object conn, int year, int period)
        {
            return PeriodCloseChecks.Has(conn, HasDataSql, year, period, year, period);
        }

        // 非五项路径目前仅实测暂估采购入库单（01），本月包含已结算 01 行时 409 拒绝。
        public static bool HasSettledRd01(object conn, int year, int period)
        {
            return PeriodCloseChecks.Has(conn, SettledRd01Sql,
                PeriodCloseChecks.Day(year, period), PeriodCloseChecks.NextDay(year, period));
        }

        // 选项要求审核后记账且库存已启用时，U8 IA_DataCheck 会因未审核单据写 U8.IA.Convolution.030。纯函数，--selftest 用。
        internal static bool RequiresVerified(Dictionary<string, object> opts)
        {
            string chk = CoRows.Col(opts, "chk").Trim().ToLowerInvariant();
            return (chk == "true" || chk == "1") && CoRows.Col(opts, "stSd").Trim().Length > 0;
        }

        // 期末处理前只读检查未审核出入库单据（口径同 U8 IA_DataCheck），在调 U8IARollup 与写幂等 claimed 之前 409 拦截。
        public static int CountUnaudited(object conn, int year, int period, Dictionary<string, object> opts)
        {
            if (!RequiresVerified(opts))
            {
                return 0;
            }
            object[] args = new object[] { PeriodCloseChecks.NextDay(year, period) };
            int total = 0;
            for (int i = 0; i < RdTypes.Length; i++)
            {
                total += GlSql.Int(Rows.One(conn, UnauditedSql(RdTypes[i]), args), "c");
            }
            return total;
        }

        static string UnauditedSql(string vt)
        {
            string join = vt == "32"
                ? " INNER JOIN IA_ST_UnAccountVouch32 u ON u.IDUN=nosub.iPZID AND u.IDSUN=nosub.ID"
                : "";
            string extra = vt == "11" ? " AND ISNULL(nosub.cBusType,N'')<>N'假退料'" : "";
            return "SELECT COUNT(*) c FROM V_IA_rdrecords" + vt + " nosub" + join
                + " WHERE ISNULL(nosub.bCosting,1)=1 AND ISNULL(nosub.cVerifier,N'')=N''"
                + " AND nosub.dVouDate<CONVERT(date,?,23)" + extra;
        }

        // 刷新 U8 未记账临时索引表（仅正式记账调用，预演与期末处理不写；32 须调 IA_SP_WriteUnAccountVouchForST32）。
        public static void SyncUnAccount(object conn, bool enqueueSale)
        {
            for (int i = 0; i < StSyncTypes.Length; i++)
            {
                GlSql.Exec(conn, "EXEC IA_SP_WriteUnAccountVouchForST NULL, ?", new object[] { StSyncTypes[i] });
            }
            GlSql.Exec(conn, "EXEC IA_SP_WriteUnAccountVouchForST32 NULL, N'32'", new object[0]);
            if (enqueueSale)
            {
                GlSql.Exec(conn, "EXEC IA_SP_WriteUnAccountVouchForSA NULL, N'26'", new object[0]);
                GlSql.Exec(conn, "EXEC IA_SP_WriteUnAccountVouchForSA NULL, N'27'", new object[0]);
            }
        }

        static string RdSql(string vt, bool isOut, bool includeSale)
        {
            string extraJoin = vt == "11" ? " LEFT JOIN rdrecords11 r11 ON r11.AutoID=nosub.ID" : "";
            string dsExpr = vt == "11"
                ? "CASE WHEN ISNULL(nosub.cBusType,N'')=N'直接供应' AND r11.productinids IS NOT NULL THEN 1 ELSE 0 END"
                : "0";
            string extraWhere = vt == "32" && includeSale
                ? " AND ISNULL(nosub.csource,N'') NOT IN (N'出口销货单',N'出口退货单')"
                : "";
            return "SELECT nosub.iPZID id, nosub.cVouType vt, ISNULL(nosub.cWhCode,N'') wh, nosub.cInvCode inv,"
                + " ISNULL(nosub.cBatchia,N'') bt,"
                + " CASE WHEN ISNULL(nosub.iprice,0)<>0 OR ISNULL(nosub.iunitcost,0)<>0 THEN 1 ELSE 0 END hp,"
                + " " + (isOut ? "1" : "0") + " io, " + dsExpr + " ds"
                + " FROM V_IA_rdrecords" + vt + " nosub"
                + " INNER JOIN IA_ST_UnAccountVouch" + vt + " u ON u.IDSUN=nosub.ID AND u.cVouTypeUN=nosub.cVouType"
                + " INNER JOIN Inventory i ON i.cInvCode=nosub.cInvCode" + extraJoin
                + " WHERE ISNULL(nosub.cAccounter,N'')=N'' AND ISNULL(nosub.bCosting,1)=1 AND ISNULL(i.bService,0)=0"
                + " AND ISNULL(nosub.cVerifier,N'')<>N''"
                + " AND nosub.dVouDate>=CONVERT(date,LEFT(?,10),23)"
                + " AND ISNULL(nosub.dtAudit,nosub.dVouDate)>=CONVERT(date,?,23)"
                + " AND ISNULL(nosub.dtAudit,nosub.dVouDate)<CONVERT(date,?,23)" + extraWhere;
        }

        // 与五项脚本（IA_AccountLoad / Dispatch / Sale）同源：读 V_IA_rdrecords* + IA_ST_UnAccountVouch*、
        // justinvouchsIA870 与 SaleBillVouchsIA870 + IA_SA_UnAccountVouch。
        public static List<IaStageLine> LoadUnposted(object conn, int year, int period, string firstDate, bool includeSale)
        {
            object[] args = new object[]
            {
                firstDate, PeriodCloseChecks.Day(year, period), PeriodCloseChecks.NextDay(year, period)
            };
            List<IaStageLine> all = new List<IaStageLine>();
            for (int i = 0; i < RdTypes.Length; i++)
            {
                AppendLines(all, Rows.Query(conn, RdSql(RdTypes[i], RdIsOut[i], includeSale), args, MaxRows));
            }
            AppendLines(all, Rows.Query(conn, LoadJustSql, args, MaxRows));
            if (includeSale)
            {
                AppendLines(all, Rows.Query(conn, LoadSaleSql, args, MaxRows));
            }
            return all;
        }

        static void AppendLines(List<IaStageLine> dst, List<Dictionary<string, object>> rows)
        {
            foreach (Dictionary<string, object> row in rows)
            {
                IaStageLine line = new IaStageLine();
                line.Id = GlSql.Int(row, "id");
                line.VouType = CoRows.Col(row, "vt").Trim();
                line.Wh = CoRows.Col(row, "wh").Trim();
                line.Inv = CoRows.Col(row, "inv").Trim();
                line.Batch = CoRows.Col(row, "bt").Trim();
                line.HasPrice = GlSql.Int(row, "hp") != 0;
                line.IsOut = GlSql.Int(row, "io") != 0;
                line.DirectSupply = GlSql.Int(row, "ds") != 0;
                if (line.Id > 0 && line.VouType.Length > 0)
                {
                    dst.Add(line);
                }
            }
        }

        // 本月待记账行中是否存在「直接供应」材料出库（与五项路径 50060 同步拒绝）。纯函数，--selftest 用。
        internal static bool HasDirectSupply(List<IaStageLine> lines)
        {
            if (lines == null)
            {
                return false;
            }
            foreach (IaStageLine line in lines)
            {
                if (line.DirectSupply)
                {
                    return true;
                }
            }
            return false;
        }

        // 预检 U8 会静默按 0.0000 记账的无成本存货：返回 (50061 用的行列表, 需跳过的 wh\0inv 集合)。
        public static List<Dictionary<string, object>> FindUncosted(
            object conn, int year, int period, List<IaStageLine> lines, Dictionary<string, object> opts, out HashSet<string> skipKeys)
        {
            skipKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool useRef = string.Equals(CoRows.Col(opts, "cz").Trim(), "参考成本", StringComparison.Ordinal);
            HashSet<string> batchPriced = PricedInbounds(lines);
            List<IaStageLine> candidates = UnpricedCandidates(lines, batchPriced);
            List<Dictionary<string, object>> found = new List<Dictionary<string, object>>();
            foreach (IaStageLine c in candidates)
            {
                if (!HasCostSource(conn, year, period, c, useRef))
                {
                    skipKeys.Add(Key(c.Wh, c.Inv));
                    if (found.Count < 20)
                    {
                        found.Add(UncostedRow(c.Wh, c.Inv, c.Batch));
                    }
                }
            }
            StampTotal(found, skipKeys.Count);
            return found;
        }

        static HashSet<string> PricedInbounds(List<IaStageLine> lines)
        {
            HashSet<string> set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (IaStageLine line in lines)
            {
                if (!line.IsOut && line.HasPrice)
                {
                    set.Add(Key(line.Wh, line.Inv));
                }
            }
            return set;
        }

        static List<IaStageLine> UnpricedCandidates(List<IaStageLine> lines, HashSet<string> batchPriced)
        {
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            List<IaStageLine> list = new List<IaStageLine>();
            foreach (IaStageLine line in lines)
            {
                if (line.HasPrice || line.VouType == "20" || line.VouType == "21" || line.VouType == "26" || line.VouType == "27")
                {
                    continue;
                }
                string k = Key(line.Wh, line.Inv);
                if (batchPriced.Contains(k) || !seen.Add(k))
                {
                    continue;
                }
                list.Add(line);
            }
            return list;
        }

        static bool HasCostSource(object conn, int year, int period, IaStageLine line, bool useRef)
        {
            if (PeriodCloseChecks.Has(conn, CostByWhSql,
                year, period, line.Wh, line.Inv, year, period, line.Wh, line.Inv, line.Wh, line.Inv))
            {
                return true;
            }
            if (useRef && PeriodCloseChecks.Has(conn, RefCostSql, line.Inv))
            {
                return true;
            }
            return PeriodCloseChecks.Has(conn, PlanCostSql, line.Wh, line.Inv);
        }

        static Dictionary<string, object> UncostedRow(string wh, string inv, string batch)
        {
            Dictionary<string, object> row = new Dictionary<string, object>();
            row["cWhDepCode"] = wh;
            row["cInvCode"] = inv;
            row["cBatchia"] = batch ?? "";
            return row;
        }

        static void StampTotal(List<Dictionary<string, object>> rows, int total)
        {
            string text = PeriodGate.N(total);
            foreach (Dictionary<string, object> row in rows)
            {
                row["total"] = text;
            }
        }

        // 按表头 (Id, VouType) 去重，并剔除含需跳过存货的整张单据（IA_AutoAccountVouch 按表头暂存）。纯函数，--selftest 用。
        internal static List<IaStageHeader> SelectHeaders(
            List<IaStageLine> lines, HashSet<string> skipKeys, out int stagedLines)
        {
            HashSet<string> excluded = ExcludedHeaders(lines, skipKeys);
            Dictionary<string, IaStageHeader> byHead = new Dictionary<string, IaStageHeader>(StringComparer.OrdinalIgnoreCase);
            List<IaStageHeader> list = new List<IaStageHeader>();
            stagedLines = 0;
            if (lines == null)
            {
                return list;
            }
            foreach (IaStageLine line in lines)
            {
                string hk = HeadKey(line.Id, line.VouType);
                if (excluded.Contains(hk))
                {
                    continue;
                }
                IaStageHeader head;
                if (!byHead.TryGetValue(hk, out head))
                {
                    head = new IaStageHeader();
                    head.Id = line.Id;
                    head.VouType = line.VouType;
                    byHead[hk] = head;
                    list.Add(head);
                }
                head.Lines++;
                stagedLines++;
            }
            return list;
        }

        static HashSet<string> ExcludedHeaders(List<IaStageLine> lines, HashSet<string> skipKeys)
        {
            HashSet<string> excluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (lines == null || skipKeys == null || skipKeys.Count == 0)
            {
                return excluded;
            }
            foreach (IaStageLine line in lines)
            {
                if (skipKeys.Contains(Key(line.Wh, line.Inv)))
                {
                    excluded.Add(HeadKey(line.Id, line.VouType));
                }
            }
            return excluded;
        }

        internal static string Key(string wh, string inv)
        {
            return (wh ?? "").Trim() + "\0" + (inv ?? "").Trim();
        }

        static string HeadKey(int id, string vouType)
        {
            return PeriodGate.N(id) + "\0" + (vouType ?? "").Trim();
        }

        // IA_AutoAccountVouch 是 U8 共享队列表：暂存前若已有未完成行则 409 拒绝，不删除他人行。
        public static void RequireEmptyQueue(object conn)
        {
            if (GlSql.Int(Rows.One(conn, CountQueueSql, new object[0]), "c") > 0)
            {
                throw new BridgeException(409, "state_mismatch", QueueBusyMsg);
            }
        }

        // 仅插入本次请求的表头键并登记到 staged，供 finally 只删本请求插入的行。
        public static void StageHeaders(object conn, List<IaStageHeader> headers, List<IaStageHeader> staged)
        {
            foreach (IaStageHeader h in headers)
            {
                GlSql.Exec(conn, InsertStageOneSql, new object[] { h.Id, h.VouType });
                staged.Add(h);
            }
        }

        public static void ClearHeaders(object conn, List<IaStageHeader> staged)
        {
            if (conn == null || staged == null)
            {
                return;
            }
            foreach (IaStageHeader h in staged)
            {
                try
                {
                    GlSql.Exec(conn, DeleteStageOneSql, new object[] { h.Id, h.VouType });
                }
                catch (Exception)
                {
                }
            }
        }

        public static int RemainingHeaders(object conn, List<IaStageHeader> headers)
        {
            int left = 0;
            foreach (IaStageHeader h in headers)
            {
                if (GlSql.Int(Rows.One(conn, CountStageOneSql, new object[] { h.Id, h.VouType }), "c") > 0)
                {
                    left++;
                }
            }
            return left;
        }
    }
}
