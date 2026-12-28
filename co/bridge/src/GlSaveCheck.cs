using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 保存之后回读到的事实（GlSaveSvc.Look 填，GlSaveCheck.Verdict 定性）。
    internal sealed class GlSaveFacts
    {
        // U8 回应里有合法的凭证号（200 {"id"}，与年度期间、类别相符；键已知时与请求的号相同）。
        public bool IdValid;
        // 回读到了能证明是本次请求写的凭证（内容也相符）。
        public bool Ours;
        // 新增时：带本次外部业务号的新凭证张数（0、1，2 表示重号）。不为 0 就是已经保存了，不论内容是否相符。
        public int Sent;
        // 新增按外部业务号查到唯一一张时的实际凭证号与外部业务号（已知号不符时供 504 指出实际保存的凭证）。
        public int FoundNo;
        public string OutNo = "";
        // Ours 那一张的每行都有凭证线索号 cpzchcode。
        public bool OursCode;
        // 修改时：该键下有行。
        public bool KeyRows;
        // 修改时：该键下的第 1 行已不是保存前读到的那一行（被替换过）。
        public bool KeyChanged;
    }

    // 发送前取的高水位：数据库时间 since（121 格式）和 GL_accvouch 当时最大的 i_id（自增，本次写的行都大于它）。
    internal sealed class GlSaveStart
    {
        public string Since = "";
        public long BeforeId;
    }

    // 回读核对与结果定性，都是纯函数（--selftest 覆盖）。原则：库里的行能证明是本次请求写的才算成功；
    // 能证明 U8 没有提交才报 409 / 502（未保存）；其余一律 504 outcome_unknown（GlSave 的「可能已保存…请先查询」措辞）。
    internal static class GlSaveCheck
    {
        // U8 写的 tvouchtime（应用服务所在机器的时钟）与保存前取的数据库时间比较时的容差：两台机器可能有时钟差；
        // 是否本次请求写的靠外部业务号（新增）、i_id 高水位和分录内容、制单人核对，时间只是辅助。
        internal const int ToleranceSeconds = 60;
        const string TimeFormat = "yyyy-MM-dd HH:mm:ss.fff";

        // rows：一张凭证按 inid 排序的行（列 id = i_id、inid、ccode、md、mc、cdigest、cbill、t = tvouchtime 的 121 格式、mark）。
        // 是本次请求写的：行数与草稿相同，每行 i_id 大于发送前的高水位，分录号、科目、借贷金额（同 DTO 的舍入）、摘要、制单人相同，
        // tvouchtime 不早于发送前的数据库时间（减容差）；修改时第 1 行（mark）另须不是保存前的 before。
        internal static bool Ours(GlSaveAsk ask, List<Dictionary<string, object>> rows, GlSaveStart start, string before)
        {
            List<GlLine> lines = ask.Draft.Lines;
            if (rows.Count == 0 || rows.Count != lines.Count || !AfterStart(rows, start))
            {
                return false;
            }
            if (before != null && GlSql.Col(rows[0], "mark") == before)
            {
                return false;
            }
            return MatchRows(ask, rows, lines);
        }

        static bool MatchRows(GlSaveAsk ask, List<Dictionary<string, object>> rows, List<GlLine> lines)
        {
            string maker = (ask.Maker ?? "").Trim();
            bool checkSource = ask.Carry != null && ask.Carry.FromModule;
            for (int i = 0; i < rows.Count; i++)
            {
                if (!SameLine(rows[i], lines[i], i + 1) || GlSql.Col(rows[i], "cbill") != maker)
                {
                    return false;
                }
                if (checkSource && !SameSource(rows[i], ask, i))
                {
                    return false;
                }
            }
            return true;
        }

        // 模块凭证回读：每行的 coutsysname、coutno_id 与编辑锁标志，避免退化成总账凭证或丢锁。
        static bool SameSource(Dictionary<string, object> row, GlSaveAsk ask, int index)
        {
            if (!GlSql.Col(row, "outsys").Equals(ask.Carry.OutSys ?? "", StringComparison.OrdinalIgnoreCase)
                || GlSql.Col(row, "outno") != (ask.OutNo ?? ""))
            {
                return false;
            }
            return SameSourceLocks(row, ask, index);
        }

        static bool SameSourceLocks(Dictionary<string, object> row, GlSaveAsk ask, int index)
        {
            if (!row.ContainsKey("ve") || !row.ContainsKey("ce") || !row.ContainsKey("cc"))
            {
                return true;
            }
            string role = ask.Roles != null && index < ask.Roles.Count ? ask.Roles[index] : "";
            GlCarryLine det = ask.Carry.DetailAt(index + 1, ask.Draft.Lines[index].Account, role);
            if (det == null)
            {
                return true;
            }
            return (GlSql.Int(row, "ve") != 0) == det.ValueEdit
                && (GlSql.Int(row, "ce") != 0) == det.CodeEdit
                && GlSql.Col(row, "cc").Equals(det.CodeControl ?? "", StringComparison.OrdinalIgnoreCase);
        }

        static bool SameLine(Dictionary<string, object> row, GlLine line, int inid)
        {
            decimal[] sides = GlSaveDto.Sides(line);
            return GlSql.Int(row, "inid") == inid
                && GlSql.Col(row, "ccode").Equals((line.Account ?? "").Trim(), StringComparison.OrdinalIgnoreCase)
                && GlSql.Money(row, "md") == sides[0] && GlSql.Money(row, "mc") == sides[1]
                && GlSql.Col(row, "cdigest") == (line.Digest ?? "").Trim();
        }

        // 每行的 i_id 都大于高水位、tvouchtime 都不早于 since 减容差；读不出的不算。
        static bool AfterStart(List<Dictionary<string, object>> rows, GlSaveStart start)
        {
            DateTime since;
            if (start == null || !Parse(start.Since, out since))
            {
                return false;
            }
            foreach (Dictionary<string, object> row in rows)
            {
                DateTime at;
                long id;
                bool newRow = long.TryParse(GlSql.Col(row, "id"), NumberStyles.None, CultureInfo.InvariantCulture, out id)
                    && id > start.BeforeId;
                if (!newRow || !Parse(GlSql.Col(row, "t"), out at) || at < since.AddSeconds(-ToleranceSeconds))
                {
                    return false;
                }
            }
            return true;
        }

        static bool Parse(string text, out DateTime value)
        {
            return DateTime.TryParseExact(text ?? "", TimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out value);
        }

        // 每行都有凭证线索号。
        internal static bool HasCode(List<Dictionary<string, object>> rows)
        {
            foreach (Dictionary<string, object> row in rows)
            {
                if (GlSql.Col(row, "code").Length == 0)
                {
                    return false;
                }
            }
            return rows.Count > 0;
        }

        // 定性：返回 null 表示已保存且核对通过；否则是要抛出的错误。update：本次是修改。
        // 登录失效、404 一定没有执行，先于回读结果判断（GlSaveSvc 在回读前就按它返回）。
        internal static BridgeException Verdict(GlKey key, GlFxReply reply, GlSaveFacts f, bool update)
        {
            BridgeException idle = NotRun(reply);
            if (idle != null)
            {
                return idle;
            }
            if (f.Ours)
            {
                return Found(key, reply, f);
            }
            if (f.Sent > 1)
            {
                return Unknown(key, "回读到多张凭证使用本次的外部业务号");
            }
            if (WrongNo(key, f))
            {
                return MismatchedNo(key, f);
            }
            if (f.IdValid || f.Sent == 1)
            {
                return Saved(key, "回读到的凭证与请求不符");
            }
            return NotOurs(key, reply, f, update);
        }

        static bool WrongNo(GlKey key, GlSaveFacts f)
        {
            return f.Sent == 1 && f.FoundNo > 0 && key.No > 0 && f.FoundNo != key.No;
        }

        static BridgeException MismatchedNo(GlKey key, GlSaveFacts f)
        {
            GlKey found = new GlKey { Year = key.Year, Period = key.Period, Sign = key.Sign, No = f.FoundNo };
            string ext = string.IsNullOrEmpty(f.OutNo) ? "" : "外部业务号 " + f.OutNo + " ";
            return Saved(found, ext + "与请求的 " + key.Text() + " 不符");
        }

        // 找到了本次写的凭证：每行都有线索号且 U8 没有报错才算成功；U8 报了错（提交后才出的异常）一律 504。
        static BridgeException Found(GlKey key, GlFxReply reply, GlSaveFacts f)
        {
            if (!f.OursCode)
            {
                return Saved(key, "有分录没有凭证线索号（U8 应用服务未完成保存）");
            }
            string rejected = GlFxHttp.WebApiError(reply.Body);
            return rejected == null ? null : Saved(key, "U8 却回应了错误（" + rejected + "）");
        }

        // 没有找到本次请求写的凭证：按回应定性。
        static BridgeException NotOurs(GlKey key, GlFxReply reply, GlSaveFacts f, bool update)
        {
            string rejected = GlFxHttp.WebApiError(reply.Body);
            // 修改：发送前还在的凭证已被替换或已不在这个号上（别人改的，或 U8 提交之后才报错），不知道 U8 对本次请求做了什么。
            if (update && (!f.KeyRows || f.KeyChanged))
            {
                return Unknown(key, "凭证已有改动");
            }
            if (rejected != null)
            {
                return new BridgeException(409, "u8_rejected", rejected);
            }
            if (OldIntact(reply, update))
            {
                return new BridgeException(502, "u8_service_error", "U8 应用服务返回 HTTP " + Int(reply.Status)
                    + "：" + Clip(GlPostTx.FirstLine(reply.Body)) + "，原凭证未改动，未保存");
            }
            return Unknown(key, Why(reply));
        }

        // 其他 HTTP 错误：只有修改时原凭证原样还在（有行、第 1 行没换），才能说没有保存。
        static bool OldIntact(GlFxReply reply, bool update)
        {
            return reply.Status != 0 && reply.Status != 200 && update;
        }

        // 登录失效、404：服务没有执行保存。
        internal static BridgeException NotRun(GlFxReply reply)
        {
            string body = reply.Body ?? "";
            if (body.IndexOf("token失效", StringComparison.Ordinal) >= 0)
            {
                return new BridgeException(502, "u8_service_error", "U8 应用服务的登录已失效（" + Clip(GlPostTx.FirstLine(body.Trim('"')))
                    + "），未保存");
            }
            if (reply.Status == 404)
            {
                return new BridgeException(502, "u8_service_error", "U8 应用服务没有 " + GlFxHttp.SavePath
                    + "（HTTP 404）：请确认本机 U8FAGHttpPool 服务已启动、u8AppServiceUrl 正确，未保存");
            }
            return null;
        }

        static string Why(GlFxReply reply)
        {
            if (reply.Status == 0)
            {
                return "U8 应用服务未按时应答（" + reply.Error + "），尚未查到凭证";
            }
            if (reply.Status == 200)
            {
                return "U8 应用服务回应成功但没有返回凭证号，尚未查到凭证";
            }
            return "U8 应用服务返回 HTTP " + Int(reply.Status) + "：" + Clip(GlPostTx.FirstLine(reply.Body)) + "，尚未查到凭证";
        }

        internal static BridgeException Unknown(GlKey key, string why)
        {
            return new BridgeException(504, "outcome_unknown", GlSave.Unknown(key, why));
        }

        static BridgeException Saved(GlKey key, string why)
        {
            return new BridgeException(504, "outcome_unknown", GlSave.Saved(key, why));
        }

        static string Clip(string text)
        {
            string t = text ?? "";
            return t.Length > 200 ? t.Substring(0, 200) : t;
        }

        static string Int(int value)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }
    }
}
