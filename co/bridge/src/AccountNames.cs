using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.IO;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace U8Co
{
    // 账套名称缓存（account-names.json）与 --accounts 管理命令的唯一属主。
    // 桥在真实登录后后台读一次 UFSYSTEM..UA_Account（每进程每 24 小时至多成功一次、每 10 分钟至多尝试一次），
    // --login-check 退出前等这次读取结束（Finish）。文件缺失或损坏视为空，下次读取覆盖。
    internal static class AccountNames
    {
        public const string Mode = "--accounts";
        internal const string EmptyText = "暂无账套名称，U8 连接服务登录 U8 后自动读取";
        internal const int RefreshHours = 24;
        internal const int AttemptMinutes = 10;
        const int ConnectTimeoutSeconds = 5;
        const int CommandTimeoutSeconds = 5;
        const string AppName = "u8co-account-names";
        const string SelectSql = "SELECT cAcc_Id, cAcc_Name FROM UFSYSTEM..UA_Account ORDER BY cAcc_Id";

        static readonly object Gate = new object();
        static bool _inFlight;
        static DateTime _lastSuccessUtc = DateTime.MinValue;
        static DateTime _lastAttemptUtc = DateTime.MinValue;

        public static AdminResult Run(BridgeArgs opts)
        {
            AdminRoot.Require(opts);
            return BuildResult(ReadFile(Paths.AccountNamesFile));
        }

        // 写线程真实登录成功后调用：只往线程池排一次后台读取，不抛异常、不等待、不记录连接串。
        public static void NoteLogin(string oledbConn)
        {
            try
            {
                if (string.IsNullOrEmpty(oledbConn) || !TryClaimAttempt(DateTime.UtcNow))
                {
                    return;
                }
                if (!ThreadPool.QueueUserWorkItem(BackgroundRead, oledbConn))
                {
                    EndAttempt(false, DateTime.UtcNow);
                }
            }
            catch (Exception)
            {
            }
        }

        // 等进行中的读取结束，至多 seconds 秒。登录后随即退出的进程用。
        public static void Finish(int seconds)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(seconds);
            lock (Gate)
            {
                while (_inFlight && DateTime.UtcNow < deadline)
                {
                    Monitor.Wait(Gate, 200);
                }
            }
        }

        // 节流判定（纯函数）：进行中不重复排；24 小时内成功过不再读；10 分钟内尝试过不再试。
        internal static bool ShouldAttempt(bool inFlight, DateTime lastSuccessUtc, DateTime lastAttemptUtc, DateTime nowUtc)
        {
            if (inFlight)
            {
                return false;
            }
            if (lastSuccessUtc != DateTime.MinValue && Within(lastSuccessUtc, nowUtc, TimeSpan.FromHours(RefreshHours)))
            {
                return false;
            }
            if (lastAttemptUtc != DateTime.MinValue && Within(lastAttemptUtc, nowUtc, TimeSpan.FromMinutes(AttemptMinutes)))
            {
                return false;
            }
            return true;
        }

        static bool Within(DateTime since, DateTime now, TimeSpan limit)
        {
            TimeSpan elapsed = now - since;
            return elapsed >= TimeSpan.Zero && elapsed < limit;
        }

        static bool TryClaimAttempt(DateTime nowUtc)
        {
            lock (Gate)
            {
                if (!ShouldAttempt(_inFlight, _lastSuccessUtc, _lastAttemptUtc, nowUtc))
                {
                    return false;
                }
                _inFlight = true;
                _lastAttemptUtc = nowUtc;
                return true;
            }
        }

        static void EndAttempt(bool ok, DateTime nowUtc)
        {
            lock (Gate)
            {
                _inFlight = false;
                if (ok)
                {
                    _lastSuccessUtc = nowUtc;
                }
                Monitor.PulseAll(Gate);
            }
        }

        static void BackgroundRead(object state)
        {
            bool ok = false;
            try
            {
                ok = ReadAndSave(state as string);
            }
            catch (Exception)
            {
            }
            finally
            {
                EndAttempt(ok, DateTime.UtcNow);
            }
        }

        static bool ReadAndSave(string oledbConn)
        {
            if (string.IsNullOrEmpty(oledbConn) || !Paths.RootWritable())
            {
                return false;
            }
            SortedDictionary<string, string> names = Query(oledbConn);
            SaveToFile(Paths.AccountNamesFile, names);
            return true;
        }

        internal static string BuildSqlConn(string oledbConn)
        {
            SqlConnectionStringBuilder builder = new SqlConnectionStringBuilder(AccConnStore.ToSqlClient(oledbConn, null));
            builder.ConnectTimeout = ConnectTimeoutSeconds;
            builder.ApplicationName = AppName;
            return builder.ConnectionString;
        }

        static SortedDictionary<string, string> Query(string oledbConn)
        {
            string sqlConn = BuildSqlConn(oledbConn);
            SortedDictionary<string, string> names = new SortedDictionary<string, string>(StringComparer.Ordinal);
            StaWorker.BeginBgSql();
            try
            {
                using (SqlConnection conn = new SqlConnection(sqlConn))
                {
                    conn.Open();
                    using (SqlCommand cmd = new SqlCommand(SelectSql, conn))
                    {
                        cmd.CommandTimeout = CommandTimeoutSeconds;
                        using (SqlDataReader reader = cmd.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                string acc = reader.IsDBNull(0) ? null : Convert.ToString(reader.GetValue(0));
                                string name = reader.IsDBNull(1) ? null : Convert.ToString(reader.GetValue(1));
                                TryAdd(names, acc, name);
                            }
                        }
                    }
                }
            }
            finally
            {
                StaWorker.EndBgSql();
            }
            return names;
        }

        internal static SortedDictionary<string, string> Collect(IEnumerable<KeyValuePair<string, string>> rows)
        {
            SortedDictionary<string, string> names = new SortedDictionary<string, string>(StringComparer.Ordinal);
            if (rows == null)
            {
                return names;
            }
            foreach (KeyValuePair<string, string> row in rows)
            {
                TryAdd(names, row.Key, row.Value);
            }
            return names;
        }

        static void TryAdd(SortedDictionary<string, string> names, string rawAcc, string rawName)
        {
            string acc = rawAcc == null ? "" : rawAcc.Trim();
            string name = rawName == null ? "" : rawName.Trim();
            if (ConfigRules.AccountDigits(acc) && name.Length > 0)
            {
                names[acc] = name;
            }
        }

        internal static SortedDictionary<string, string> Parse(string text)
        {
            SortedDictionary<string, string> names = new SortedDictionary<string, string>(StringComparer.Ordinal);
            if (string.IsNullOrEmpty(text))
            {
                return names;
            }
            Dictionary<string, object> map = null;
            try
            {
                map = new JavaScriptSerializer().DeserializeObject(text) as Dictionary<string, object>;
            }
            catch (Exception)
            {
                return names;
            }
            if (map == null)
            {
                return names;
            }
            foreach (KeyValuePair<string, object> pair in map)
            {
                string value = pair.Value as string;
                if (value != null)
                {
                    TryAdd(names, pair.Key, value);
                }
            }
            return names;
        }

        internal static SortedDictionary<string, string> ReadFile(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                return new SortedDictionary<string, string>(StringComparer.Ordinal);
            }
            try
            {
                return Parse(File.ReadAllText(path, Encoding.UTF8));
            }
            catch (IOException)
            {
                return new SortedDictionary<string, string>(StringComparer.Ordinal);
            }
        }

        internal static string Serialize(SortedDictionary<string, string> names)
        {
            return new JavaScriptSerializer().Serialize(names);
        }

        // 仅在内容变化或原文件缺失/损坏时原子替换；返回是否实际写入。
        internal static bool SaveToFile(string path, SortedDictionary<string, string> names)
        {
            return SaveToFile(path, names, ReplaceFile);
        }

        internal static bool SaveToFile(string path, SortedDictionary<string, string> names, Action<string, string> replace)
        {
            string text = Serialize(names);
            using (AdminFile.Lock(path))
            {
                AdminFile.RemoveAbandoned(path);
                if (SameContent(path, text))
                {
                    return false;
                }
                replace(path, text);
                return true;
            }
        }

        static void ReplaceFile(string path, string text)
        {
            AdminFile.ReplacePrivate(path, text);
        }

        static bool SameContent(string path, string text)
        {
            if (!File.Exists(path))
            {
                return false;
            }
            try
            {
                return string.Equals(File.ReadAllText(path, Encoding.UTF8), text, StringComparison.Ordinal);
            }
            catch (Exception)
            {
                return false;
            }
        }

        internal static AdminResult BuildResult(SortedDictionary<string, string> names)
        {
            List<object> list = new List<object>();
            StringBuilder text = new StringBuilder();
            foreach (KeyValuePair<string, string> pair in names)
            {
                Dictionary<string, object> item = new Dictionary<string, object>();
                item["acc"] = pair.Key;
                item["name"] = pair.Value;
                list.Add(item);
                if (text.Length > 0)
                {
                    text.Append("\r\n");
                }
                text.Append(pair.Key).Append(' ').Append(pair.Value);
            }
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["ok"] = true;
            body["accounts"] = list;
            return AdminResult.Done(body, text.Length > 0 ? text.ToString() : EmptyText);
        }
    }
}
