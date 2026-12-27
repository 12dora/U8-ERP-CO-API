using System;
using System.Data.SqlClient;
using System.Globalization;

namespace U8Co
{
    // U8 拒绝登录后（422 login_failed），按 UFSYSTEM..UA_Period 判断是否因登录日期对应年度不存在所致。
    // 只在登录失败并释放全部登录占用之后以 2 秒总时限单次探测；无法判定时不写 detail.reason，原样返回原拒绝。
    internal static class LoginYearCheck
    {
        internal const int ConnectTimeoutSeconds = 1;
        internal const int CommandTimeoutSeconds = 1;
        internal const int DeadlineMs = 2000;

        // 单次查询账套有效会计期间数、覆盖登录日期的期间数及与登录年份相同的期间数。
        internal const string PeriodCheckSql =
            "SELECT"
            + " COUNT(*) AS period_rows,"
            + " SUM(CASE WHEN dBegin <= CAST(CONVERT(date, @date, 23) AS datetime)"
            + " AND dEnd >= CAST(CONVERT(date, @date, 23) AS datetime) THEN 1 ELSE 0 END) AS date_hits,"
            + " SUM(CASE WHEN iYear = @year THEN 1 ELSE 0 END) AS year_hits"
            + " FROM UFSYSTEM..UA_Period"
            + " WHERE cAcc_Id = @acc AND (bIsDelete = 0 OR bIsDelete IS NULL)";

        // 自检用：代替查库，返回 true 确认缺年度，false 不标原因。用完设回 null。
        internal static Func<BridgeConfig, U8Open, bool> ProbeHook;

        public static void Attach(BridgeConfig cfg, U8Open ask, BridgeException ex)
        {
            if (ex == null || ex.Code != "login_failed" || ask == null)
            {
                return;
            }
            int loginYear;
            if (!TryValidInput(ask, out loginYear))
            {
                return;
            }
            if (Probe(cfg, ask, loginYear))
            {
                Reasons.WithReason(ex, Reasons.YearMissing);
            }
        }

        static bool TryValidInput(U8Open ask, out int loginYear)
        {
            loginYear = 0;
            if (!ConfigRules.AccountDigits(ask.Acc) || string.IsNullOrEmpty(ask.Date))
            {
                return false;
            }
            DateTime day;
            if (!DateTime.TryParseExact(ask.Date.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out day))
            {
                return false;
            }
            loginYear = day.Year;
            return true;
        }

        static bool Probe(BridgeConfig cfg, U8Open ask, int loginYear)
        {
            Func<BridgeConfig, U8Open, bool> hook = ProbeHook;
            if (hook != null)
            {
                return SafeHook(hook, cfg, ask);
            }
            string seed = SelectSeed(AccConnStore.Cached(ask.Acc), AccConnStore.SqlFallbackSeed(cfg));
            if (string.IsNullOrEmpty(seed))
            {
                return false;
            }
            return Query(seed, ask.Acc, ask.Date.Trim(), loginYear);
        }

        static bool SafeHook(Func<BridgeConfig, U8Open, bool> hook, BridgeConfig cfg, U8Open ask)
        {
            try
            {
                return hook(cfg, ask);
            }
            catch (Exception)
            {
                return false;
            }
        }

        // 连接来源（纯函数）：本账套自身已缓存的成功登录连接，无则用 sql.json 专用登录，绝不使用 AnyCached。
        internal static string SelectSeed(string ownCached, string sqlFallback)
        {
            if (!string.IsNullOrEmpty(ownCached))
            {
                return ownCached;
            }
            return string.IsNullOrEmpty(sqlFallback) ? null : sqlFallback;
        }

        static bool Query(string seedOledb, string acc, string date, int loginYear)
        {
            long start = DateTime.UtcNow.Ticks;
            try
            {
                using (SqlConnection conn = new SqlConnection(ShortSqlClient(seedOledb)))
                {
                    conn.Open();
                    int cmdTimeout = RemainingTimeoutSeconds(ElapsedMs(start));
                    if (cmdTimeout <= 0)
                    {
                        return false;
                    }
                    using (SqlCommand cmd = new SqlCommand(PeriodCheckSql, conn))
                    {
                        cmd.CommandTimeout = cmdTimeout;
                        cmd.Parameters.AddWithValue("@acc", acc);
                        cmd.Parameters.AddWithValue("@date", date);
                        cmd.Parameters.AddWithValue("@year", loginYear);
                        using (SqlDataReader reader = cmd.ExecuteReader())
                        {
                            if (!reader.Read())
                            {
                                return false;
                            }
                            return Decide(ReadInt(reader, 0), ReadInt(reader, 1), ReadInt(reader, 2));
                        }
                    }
                }
            }
            catch (Exception)
            {
                return false;
            }
        }

        static int ReadInt(SqlDataReader reader, int ordinal)
        {
            return reader.IsDBNull(ordinal) ? 0 : Convert.ToInt32(reader.GetValue(ordinal), CultureInfo.InvariantCulture);
        }

        // 纯判断（--selftest 直接测）：仅当账套存在有效期间行、无期间覆盖登录日期且无 iYear 等于登录年份时返回 true。
        internal static bool Decide(int periodRows, int dateHits, int yearHits)
        {
            return periodRows > 0 && dateHits == 0 && yearHits == 0;
        }

        // 连接耗时后可用于命令的剩余超时秒数（总时限 2 秒，命令超时 1 秒；不足 1 秒时放弃查询）。
        internal static int RemainingTimeoutSeconds(long elapsedMs)
        {
            long leftMs = DeadlineMs - elapsedMs;
            int secs = (int)(leftMs / 1000);
            if (secs <= 0)
            {
                return 0;
            }
            return secs < CommandTimeoutSeconds ? secs : CommandTimeoutSeconds;
        }

        // 指向 UFSystem、连接超时 1 秒的 SqlClient 连接串（纯函数，--selftest 可测）。
        internal static string ShortSqlClient(string seedOledb)
        {
            string ufs = AccConnStore.WithDatabase(seedOledb, "UFSystem");
            SqlConnectionStringBuilder builder = new SqlConnectionStringBuilder(GlPostSql.Text(ufs));
            builder.Enlist = false;
            builder.ConnectTimeout = ConnectTimeoutSeconds;
            builder.ApplicationName = "u8co-login-check";
            return builder.ConnectionString;
        }

        static long ElapsedMs(long startTicks)
        {
            long ms = (DateTime.UtcNow.Ticks - startTicks) / TimeSpan.TicksPerMillisecond;
            return ms < 0 ? 0 : ms;
        }
    }
}
