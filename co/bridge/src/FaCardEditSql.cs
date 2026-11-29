using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace U8Co
{
    // archives/update fa_card 的 SQL：一个事务里先锁后判再写，写后在同一事务里回读，提交后在新连接上再回读。
    // 写的是卡片的全部版本行（fa_Cards 每个变动、减少新增一行，U8 自己的批量修改也是按卡片编号 sCardNum 写全部版本，
    // 实测各版本的这四列从不相同），所以写之前要求各版本这几列一致，不一致 409，不在历史版本上造出新的分歧。
    // 只写 SET 里的列；其余列用校验和（FpCols）在事务里写前写后比较，变了就回滚。
    // 锁：卡片编号的键范围 UPDLOCK, HOLDLOCK（fa_Cards 没有行版本，乐观检查靠这把锁加事务内重读和 expect）。
    // 变动单、盘点、年终备份里的名称、地点、保管人是历史快照，一律不改；设备台账 EQ_EQData 有自己的一份，U8 不同步，也不改。
    // 表名列名都是常量，调用方的值只进 ? 参数。
    internal static class FaCardEditSql
    {
        const int MaxVersions = 200;
        const string Lock = " WITH (UPDLOCK, HOLDLOCK)";
        // 其余列的校验和：不含 sAssetName、sStyle、sSite、sKeeper。
        const string FpCols = "lOptID, iOptType, sTypeNum, sStatusID, sDeprMethodID, sDeptNum, sCurrency, dblValue, dblDecDeprT,"
            + " lLife, dStartdate, dInputDate, dTransDate, dDisposeDate";
        const string Cols = "SELECT sCardID AS id, sAssetName AS name, sStyle AS spec, sSite AS location, sKeeper AS keeper,"
            + " CONVERT(varchar(10), dDisposeDate, 23) AS disposed, ISNULL(sLockedBy, N'') AS locked,"
            + " CONVERT(varchar(20), BINARY_CHECKSUM(" + FpCols + ")) AS fp FROM fa_Cards";
        const string ByCard = " WHERE sCardNum=? ORDER BY sCardID";
        const string EditLockSql = "SELECT COUNT(*) FROM fa_Control WHERE sID=?";
        const string PersonSql = "SELECT TOP 1 cPsn_Num AS c FROM HR_HI_Person WHERE cPsn_Num=?";
        const string PersonNameSql = "SELECT TOP 1 cPsn_Num AS c FROM HR_HI_Person WHERE cPsn_Name=?";

        internal static ApiResult Apply(WorkContext ctx, ArcReq req, FaEditPlan plan)
        {
            object conn = ctx.Conn;
            List<Dictionary<string, object>> rows = Load(conn, req.Code, Lock);
            if (rows.Count == 0)
            {
                throw new BridgeException(404, "not_found", "档案不存在");
            }
            plan.Versions = rows.Count;
            FaCardSql.Dept(ctx, req.Code);
            Gate(ctx, req.Code, rows);
            Dictionary<string, string> before = Current(req.Code, rows, plan);
            CheckExpect(plan, before);
            CheckKeeper(conn, plan);
            if (Differs(plan, before))
            {
                Write(conn, req.Code, rows, plan);
                Verify(conn, req.Code, rows, plan);
            }
            Dictionary<string, object> body = ArcRead.Head(req);
            body["fields"] = Texts(plan.Want, plan);
            body["previous"] = Texts(before, plan);
            ArcDryRun.Set(req.Kind.Name, req.Code, "update", body["fields"]);
            return ApiResult.Ok(body);
        }

        static List<Dictionary<string, object>> Load(object conn, string code, string hint)
        {
            return Rows.Query(conn, Cols + hint + ByCard, new object[] { code }, MaxVersions + 1);
        }

        // 已减少 409；固定资产当前期间已结账 409 period_closed；U8 里有人正在编辑（fa_Control、sLockedBy）409。
        static void Gate(WorkContext ctx, string code, List<Dictionary<string, object>> rows)
        {
            if (rows.Count > MaxVersions)
            {
                throw ArcGuard.State("卡片 " + code + " 的版本太多，请在 U8 客户端修改");
            }
            for (int i = 0; i < rows.Count; i++)
            {
                if (GlSql.Col(rows[i], "disposed").Length > 0)
                {
                    throw ArcGuard.State("卡片 " + code + " 已减少，不能修改");
                }
            }
            bool closed;
            FaPeriod period = FaPeriod.Current(ctx, out closed);
            if (closed)
            {
                throw new BridgeException(409, "period_closed", "固定资产 " + period.Label() + "已结账");
            }
            bool locked = (Rows.Scalar(ctx.Conn, EditLockSql, new object[] { code }) ?? "0").Trim() != "0";
            for (int i = 0; i < rows.Count && !locked; i++)
            {
                locked = GlSql.Col(rows[i], "locked").Length > 0;
            }
            if (locked)
            {
                throw ArcGuard.State("卡片 " + code + " 正被 U8 里的其他用户编辑，请稍后再试");
            }
        }

        // 修改前各字段的当前值（去首尾空白，空为空串）；各版本不一致 409。
        internal static Dictionary<string, string> Current(string code, List<Dictionary<string, object>> rows, FaEditPlan plan)
        {
            Dictionary<string, string> now = new Dictionary<string, string>(StringComparer.Ordinal);
            for (int f = 0; f < plan.Fields.Count; f++)
            {
                string tag = plan.Fields[f].Tag;
                string value = GlSql.Col(rows[0], tag);
                for (int i = 1; i < rows.Count; i++)
                {
                    if (!string.Equals(GlSql.Col(rows[i], tag), value, StringComparison.Ordinal))
                    {
                        throw ArcGuard.State("卡片 " + code + " 各版本的 " + tag + " 不一致，请在 U8 客户端处理");
                    }
                }
                now[tag] = value;
            }
            return now;
        }

        // expect 与当前值不符：409，detail.current 给当前值（空串表示空）。
        internal static void CheckExpect(FaEditPlan plan, Dictionary<string, string> now)
        {
            if (plan.Expect == null)
            {
                return;
            }
            Dictionary<string, object> current = new Dictionary<string, object>();
            string diff = null;
            foreach (KeyValuePair<string, string> pair in plan.Expect)
            {
                current[pair.Key] = now[pair.Key];
                if (!string.Equals(pair.Value, now[pair.Key], StringComparison.Ordinal) && diff == null)
                {
                    diff = pair.Key;
                }
            }
            if (diff != null)
            {
                throw ArcCustomerRow.Mismatch("卡片的 " + diff + " 已不是 expect 给的值（被他人修改过？）", current);
            }
        }

        // 保管人不为空时必须是人员档案里的人员编码或姓名（U8 卡片按编码或姓名查人员）。
        static void CheckKeeper(object conn, FaEditPlan plan)
        {
            string keeper;
            if (!plan.Want.TryGetValue("keeper", out keeper) || keeper.Length == 0)
            {
                return;
            }
            if (Rows.Scalar(conn, PersonSql, new object[] { keeper }) == null
                && Rows.Scalar(conn, PersonNameSql, new object[] { keeper }) == null)
            {
                throw ArcReq.Bad("保管人 " + keeper + " 不在人员档案里（填人员编码或姓名）", "fields.keeper");
            }
        }

        internal static bool Differs(FaEditPlan plan, Dictionary<string, string> now)
        {
            for (int i = 0; i < plan.Fields.Count; i++)
            {
                if (!string.Equals(plan.Want[plan.Fields[i].Tag], now[plan.Fields[i].Tag], StringComparison.Ordinal))
                {
                    return true;
                }
            }
            return false;
        }

        // UPDATE fa_Cards SET <列>=?… WHERE sCardID=? AND sCardNum=?：每个版本行一条。
        internal static string UpdateSql(FaEditPlan plan)
        {
            StringBuilder sql = new StringBuilder("UPDATE fa_Cards SET ");
            for (int i = 0; i < plan.Fields.Count; i++)
            {
                sql.Append(i == 0 ? "" : ", ").Append(plan.Fields[i].Column);
                sql.Append(plan.Fields[i].NullWhenBlank ? "=NULLIF(?, N'')" : "=?");
            }
            return sql.Append(" WHERE sCardID=? AND sCardNum=?").ToString();
        }

        static void Write(object conn, string code, List<Dictionary<string, object>> rows, FaEditPlan plan)
        {
            string sql = UpdateSql(plan);
            for (int i = 0; i < rows.Count; i++)
            {
                List<object> args = new List<object>();
                for (int f = 0; f < plan.Fields.Count; f++)
                {
                    args.Add(plan.Want[plan.Fields[f].Tag]);
                }
                args.Add(GlSql.Int(rows[i], "id"));
                args.Add(code);
                GlSql.Exec(conn, sql, args.ToArray());
            }
        }

        // 事务内重读：行数不变、每个版本的这几列都是新值、其余列的校验和没变。
        static void Verify(object conn, string code, List<Dictionary<string, object>> before, FaEditPlan plan)
        {
            List<Dictionary<string, object>> after = Load(conn, code, Lock);
            if (!Landed(after, plan) || after.Count != before.Count)
            {
                throw new BridgeException(500, "internal", "固定资产卡片 " + code + " 修改后核对不一致，已回滚");
            }
            for (int i = 0; i < after.Count; i++)
            {
                if (GlSql.Col(after[i], "id") != GlSql.Col(before[i], "id") || GlSql.Col(after[i], "fp") != GlSql.Col(before[i], "fp"))
                {
                    throw new BridgeException(500, "internal", "固定资产卡片 " + code + " 修改后其他列有变化，已回滚");
                }
            }
        }

        // 每个版本行的这几列都等于新值。
        internal static bool Landed(List<Dictionary<string, object>> rows, FaEditPlan plan)
        {
            if (rows.Count == 0 || rows.Count != plan.Versions)
            {
                return false;
            }
            for (int i = 0; i < rows.Count; i++)
            {
                for (int f = 0; f < plan.Fields.Count; f++)
                {
                    string tag = plan.Fields[f].Tag;
                    if (!string.Equals(GlSql.Col(rows[i], tag), plan.Want[tag], StringComparison.Ordinal))
                    {
                        return false;
                    }
                }
            }
            return true;
        }

        // 响应里的 fields、previous：字段名 → 值（空值是空串，previous 可以原样作为下一次 update 的 fields 撤销）。
        static Dictionary<string, object> Texts(Dictionary<string, string> values, FaEditPlan plan)
        {
            Dictionary<string, object> map = new Dictionary<string, object>();
            for (int i = 0; i < plan.Fields.Count; i++)
            {
                map[plan.Fields[i].Tag] = values[plan.Fields[i].Tag];
            }
            return map;
        }

        // 提交后在新连接上回读；读失败或与请求不符都是 504 outcome_unknown（事务已提交，先 get 核对再决定是否重发）。
        internal static void Confirm(WorkContext ctx, ArcReq req, FaEditPlan plan)
        {
            bool ok = ArcPartnerRun.Fresh(ctx, req, delegate(object fresh)
            {
                return Landed(Load(fresh, req.Code, ""), plan);
            });
            if (!ok)
            {
                throw new BridgeException(504, "outcome_unknown",
                    "卡片 " + req.Code + " 的修改已提交，但回读与写入不一致，结果未知，请先 get 核对，不要直接重发");
            }
        }
    }
}
