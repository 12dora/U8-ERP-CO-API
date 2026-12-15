using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Data.SqlClient;
using System.Globalization;
using System.Net;

namespace U8Co
{
    // GET /u8co/v1/meta/settings_fingerprint 的解析参数。
    internal sealed class FingerprintQuery
    {
        public string Acc;
        public bool Detail;
        public string Part;
        public int Offset;
        public int Limit;
    }

    // GET /u8co/v1/meta/settings_fingerprint：账套 U8 设置指纹（只读，允许只读账套，HMAC 签名覆盖含查询串的 RawUrl）。
    // 默认返回 {ok:true, acc, parts:[{part, label, hash, items}]}；某分块读取失败时该项为 {part, label, error}（无 hash），其余分块照常返回。
    // detail=1&part=<part>[&offset=0&limit=500] 返回单个分块的全列规范行分页（columns、key、rows 为行数组、copyable 等），
    // 供变更比对与测试通道同步；由 API 层限定为运维读取。读取用桥自己的数据库登录（不是操作员），只涉及配置表，不含业务单据。
    internal static class SettingsFingerprintRoute
    {
        internal const string Path = "/u8co/v1/meta/settings_fingerprint";
        internal const string Action = "meta_settings_fingerprint";
        internal const int DefaultLimit = 500;
        internal const int MaxLimit = 1000;
        const int CommandTimeoutSeconds = 30;

        static readonly string[] KnownKeys = new string[] { "acc", "detail", "part", "offset", "limit" };

        public static void ServeGet(BridgeConfig cfg, HttpListenerContext ctx, AuditDraft draft)
        {
            FingerprintQuery query = ParseQuery(ctx.Request.QueryString);
            draft.Acc = query.Acc;
            draft.Action = Action;
            if (!BridgeConfig.AllowsAccount(cfg, query.Acc))
            {
                throw new BridgeException(403, "account_not_allowed", "账套不在允许列表内");
            }
            string sqlConn = AccConnStore.ResolveSqlClient(cfg, query.Acc);
            Dictionary<string, object> body = Execute(sqlConn, query, draft);
            Json.Write(ctx.Response, 200, body);
            draft.Responded = true;
            AuditLog.Write(cfg, draft, "ok", "", null);
        }

        // 纯参数校验（--selftest 直接测）。
        internal static FingerprintQuery ParseQuery(NameValueCollection qs)
        {
            if (qs == null)
            {
                throw BridgeException.BadField("acc", "缺少参数 acc");
            }
            RejectUnknown(qs);
            FingerprintQuery q = new FingerprintQuery();
            q.Acc = ParseAcc(qs["acc"]);
            q.Detail = ParseDetail(qs["detail"]);
            q.Part = (qs["part"] ?? "").Trim();
            q.Offset = ParseNonNegInt(qs["offset"], "offset", 0);
            q.Limit = ParseLimit(qs["limit"]);
            CheckDetailCombo(q, qs["offset"], qs["limit"]);
            return q;
        }

        static void RejectUnknown(NameValueCollection qs)
        {
            for (int i = 0; i < qs.Count; i++)
            {
                string key = qs.GetKey(i);
                if (string.IsNullOrEmpty(key) || Array.IndexOf(KnownKeys, key) < 0)
                {
                    throw BridgeException.BadField(FieldPath.Clean(key ?? ""), "含未知查询参数");
                }
            }
        }

        static string ParseAcc(string raw)
        {
            string acc = (raw ?? "").Trim();
            if (!ConfigRules.AccountDigits(acc))
            {
                throw BridgeException.BadField("acc", "账套号必须是 3 位数字");
            }
            return acc;
        }

        static bool ParseDetail(string raw)
        {
            if (string.IsNullOrEmpty(raw))
            {
                return false;
            }
            string text = raw.Trim();
            if (text == "1" || string.Equals(text, "true", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            if (text == "0" || string.Equals(text, "false", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            throw BridgeException.BadField("detail", "detail 只能是 0、1、true 或 false");
        }

        static int ParseNonNegInt(string raw, string field, int fallback)
        {
            if (string.IsNullOrEmpty(raw))
            {
                return fallback;
            }
            int value;
            if (!int.TryParse(raw.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out value) || value < 0)
            {
                throw BridgeException.BadField(field, field + " 必须是非负整数");
            }
            return value;
        }

        static int ParseLimit(string raw)
        {
            if (string.IsNullOrEmpty(raw))
            {
                return DefaultLimit;
            }
            int value;
            if (!int.TryParse(raw.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out value)
                || value < 1 || value > MaxLimit)
            {
                throw BridgeException.BadField("limit", "limit 必须是 1 到 " + MaxLimit + " 的整数");
            }
            return value;
        }

        static void CheckDetailCombo(FingerprintQuery q, string rawOffset, string rawLimit)
        {
            if (q.Detail)
            {
                if (q.Part.Length == 0)
                {
                    throw BridgeException.BadField("part", "detail=1 时必须指定 part");
                }
                if (SettingsFingerprintParts.Find(q.Part) == null)
                {
                    throw BridgeException.BadField("part", "未知的指纹分块：" + q.Part);
                }
                return;
            }
            if (q.Part.Length > 0)
            {
                throw BridgeException.BadField("part", "未指定 detail=1 时不能传 part");
            }
            if (!string.IsNullOrEmpty(rawOffset))
            {
                throw BridgeException.BadField("offset", "未指定 detail=1 时不能传 offset");
            }
            if (!string.IsNullOrEmpty(rawLimit))
            {
                throw BridgeException.BadField("limit", "未指定 detail=1 时不能传 limit");
            }
        }

        static Dictionary<string, object> Execute(string sqlConn, FingerprintQuery q, AuditDraft draft)
        {
            StaWorker.BeginBgSql();
            try
            {
                using (SqlConnection conn = new SqlConnection(sqlConn))
                {
                    conn.Open();
                    if (q.Detail)
                    {
                        return ExecuteDetail(conn, q, draft);
                    }
                    FingerprintPartSpec[] specs = SettingsFingerprintParts.Specs();
                    List<FingerprintPartData> parts = new List<FingerprintPartData>(specs.Length);
                    for (int i = 0; i < specs.Length; i++)
                    {
                        FingerprintPartData one = SettingsFingerprintRead.ReadSafe(conn, specs[i], CommandTimeoutSeconds);
                        NoteFailure(draft, one);
                        parts.Add(one);
                    }
                    return SummaryBody(q.Acc, parts);
                }
            }
            catch (BridgeException)
            {
                throw;
            }
            catch (SqlException ex)
            {
                draft.Detail = "sql_error " + ex.Number.ToString(CultureInfo.InvariantCulture);
                throw new BridgeException(503, "unavailable", "读取账套设置指纹失败");
            }
            catch (Exception)
            {
                throw new BridgeException(503, "unavailable", "读取账套设置指纹失败");
            }
            finally
            {
                StaWorker.EndBgSql();
            }
        }

        static Dictionary<string, object> ExecuteDetail(SqlConnection conn, FingerprintQuery q, AuditDraft draft)
        {
            FingerprintPartData data = SettingsFingerprintRead.ReadSafe(
                conn, SettingsFingerprintParts.Find(q.Part), CommandTimeoutSeconds);
            if (data.Error != null)
            {
                NoteFailure(draft, data);
                throw new BridgeException(503, "unavailable", "读取分块失败：" + data.Error);
            }
            return DetailBody(q.Acc, data, q.Offset, q.Limit);
        }

        // 失败原因只记错误号和分块标识进审计（响应里只有简短中文原因）。
        static void NoteFailure(AuditDraft draft, FingerprintPartData data)
        {
            if (data.Error == null || draft == null)
            {
                return;
            }
            string note = data.Id + " sql_error " + data.ErrorNumber.ToString(CultureInfo.InvariantCulture);
            draft.Detail = string.IsNullOrEmpty(draft.Detail) ? note : draft.Detail + "; " + note;
        }

        internal static Dictionary<string, object> SummaryBody(string acc, List<FingerprintPartData> parts)
        {
            List<object> list = new List<object>(parts.Count);
            for (int i = 0; i < parts.Count; i++)
            {
                Dictionary<string, object> item = new Dictionary<string, object>();
                item["part"] = parts[i].Id;
                item["label"] = parts[i].Label;
                if (parts[i].Error != null)
                {
                    item["error"] = parts[i].Error;
                }
                else
                {
                    item["hash"] = parts[i].Hash;
                    item["items"] = parts[i].Rows.Count;
                }
                list.Add(item);
            }
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["ok"] = true;
            body["acc"] = acc;
            body["parts"] = list;
            return body;
        }

        // 明细分页：{acc, part, label, hash, table, db, copyable, replace, columns, key, identity, scope, rows:[[…]],
        // offset, limit, total, has_more}。rows 与 columns 同序；结构分块 copyable 为 false，key、scope 为空。
        internal static Dictionary<string, object> DetailBody(string acc, FingerprintPartData data, int offset, int limit)
        {
            int total = data.Rows.Count;
            List<object> page = SliceRows(data.Rows, offset, limit);
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["ok"] = true;
            body["acc"] = acc;
            body["part"] = data.Id;
            body["label"] = data.Label;
            body["hash"] = data.Hash;
            body["items"] = total;
            body["table"] = data.Table;
            body["db"] = "data";
            body["copyable"] = data.Copyable;
            body["replace"] = data.Replace;
            body["columns"] = new List<string>(data.Columns);
            body["key"] = new List<string>(data.Key);
            body["identity"] = data.Identity;
            body["scope"] = ScopeList(data.Scopes);
            body["rows"] = page;
            body["offset"] = offset;
            body["limit"] = limit;
            body["total"] = total;
            body["has_more"] = offset + page.Count < total;
            return body;
        }

        static List<object> ScopeList(List<FingerprintScopeValue> scopes)
        {
            List<object> list = new List<object>();
            for (int i = 0; i < scopes.Count; i++)
            {
                Dictionary<string, object> map = new Dictionary<string, object>();
                map["column"] = scopes[i].Column;
                map["values"] = new List<object>(scopes[i].Values);
                list.Add(map);
            }
            return list;
        }

        // 纯分页切片（--selftest 直接测）：每行是与 columns 同序的数组，NULL 为 null。
        internal static List<object> SliceRows(List<string[]> rows, int offset, int limit)
        {
            List<object> page = new List<object>();
            if (rows == null || offset >= rows.Count || limit <= 0)
            {
                return page;
            }
            int end = Math.Min(rows.Count, offset + limit);
            for (int i = offset; i < end; i++)
            {
                page.Add(new List<object>(rows[i]));
            }
            return page;
        }
    }
}
