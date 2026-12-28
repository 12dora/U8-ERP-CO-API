using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace U8Co
{
    internal sealed class EqNew
    {
        public string Code;
        public string Maker;
        public string Date;
        public string LbCode;
        public string AssetName;
        public string CardNum;
        public int? VtId;
    }

    // 设备台账（EQ_EQData）新增（受控 SQL；U8 客户端 EQBO.cBillEQData 独立建连，不加入桥的事务）。
    // 一个事务：UPDLOCK, HOLDLOCK 查编码唯一、核对设备类别（已审核、带出 cLBCode）、设备状态、部门、供应商、
    // 固定资产编号（带出 cAssetName / cCardNum）、ABC 分类、上级设备、安装位置，补默认列（VT_ID、intAudit=0、
    // iNumEQ=1、EQScheduleFlag=0、cSysBarCode='||EQ02|'+cEQCode），插一行并在事务内回读核对，提交后在新连接上回读。
    internal static class ArcEqSql
    {
        const int MakerMax = 40;
        const string ExistsSql = "SELECT TOP 1 cEQCode AS c FROM EQ_EQData WITH (UPDLOCK, HOLDLOCK) WHERE cEQCode=?";
        const string NameSql = "SELECT TOP 1 cEQName AS n FROM EQ_EQData WHERE cEQCode=?";
        internal const string TypeSql = "SELECT TOP 1 cLBCode, cChecker FROM EQ_EQType WITH (HOLDLOCK) WHERE cEQTypeCode=?";
        internal const string StaSql = "SELECT TOP 1 cStaCode AS c FROM EQ_Status WITH (HOLDLOCK) WHERE cStaCode=?";
        internal const string AssetCardsSql = "SELECT DISTINCT TOP 2 sCardNum AS c FROM fa_Cards WITH (HOLDLOCK) WHERE sAssetNum=?";
        internal const string AssetSql = "SELECT TOP 1 sAssetName, sCardNum FROM fa_Cards WITH (HOLDLOCK) WHERE sCardNum=? ORDER BY sCardID DESC";
        const string VtSql = "SELECT TOP 1 CONVERT(varchar(20), cGrpCode) AS g FROM EQ_VoucherGrp WITH (HOLDLOCK) WHERE cGrpCode='11'";
        // 可选外键校验：{ 标签, 名称, SQL }。
        internal static readonly string[] OptionalRefs = new string[]
        {
            "cdepcode", "部门", "SELECT TOP 1 cDepCode AS c FROM Department WITH (HOLDLOCK) WHERE cDepCode=?",
            "cvencode", "供应商", "SELECT TOP 1 cVenCode AS c FROM Vendor WITH (HOLDLOCK) WHERE cVenCode=?",
            "cabccode", "ABC 分类", "SELECT TOP 1 cABCCode AS c FROM EQ_ABCType WITH (HOLDLOCK) WHERE cABCCode=?",
            "csupeqcode", "上级设备", "SELECT TOP 1 cEQCode AS c FROM EQ_EQData WITH (HOLDLOCK) WHERE cEQCode=?",
            "cpcode", "安装位置", "SELECT TOP 1 cPCode AS c FROM EQ_Position WITH (HOLDLOCK) WHERE cPCode=?"
        };

        public static ApiResult Create(WorkContext ctx, ArcReq req)
        {
            object conn = ctx.Conn;
            string name = (req.Fields.Get("name") ?? "").Trim();
            bool open = false;
            try
            {
                CoTrans.Begin(conn);
                open = true;
                ctx.Item.TranBefore = CoTrans.Count(conn);
                InsertRow(ctx, req, name);
                ArcDryRun.Set(req.Kind.Name, req.Code, req.Op, ArcDryRun.Row(conn, req.Kind, req.Code));
                ctx.Item.TranAfter = CoTrans.Count(conn);
                CoTrans.Commit(conn);
                open = false;
            }
            catch (Exception)
            {
                CoRows.CatchTran(conn, ctx.Item, open);
                throw;
            }
            CoRows.Note(ctx.Item, "EQ_EQData create " + req.Code);
            return Readback(ctx, req, name);
        }

        static void InsertRow(WorkContext ctx, ArcReq req, string name)
        {
            object conn = ctx.Conn;
            if (Rows.Scalar(conn, ExistsSql, new object[] { req.Code }) != null)
            {
                throw ArcGuard.State("设备编码 " + req.Code + " 已存在");
            }
            EqNew info = Prepare(ctx, req);
            List<object> args = new List<object>();
            GlSql.Exec(conn, BuildInsert(req, info, args), args.ToArray());
            string now = Rows.Scalar(conn, NameSql, new object[] { req.Code });
            if (now == null || !string.Equals(now.Trim(), name, StringComparison.Ordinal))
            {
                throw new BridgeException(500, "internal", "设备台账新增后核对不一致，已回滚");
            }
        }

        static EqNew Prepare(WorkContext ctx, ArcReq req)
        {
            object conn = ctx.Conn;
            EqNew info = new EqNew();
            info.Code = req.Code;
            info.Maker = ctx.OperatorName;
            info.Date = ctx.Item.Date.Trim();
            CheckType(conn, req, info);
            CheckStatus(conn, req);
            CheckOptional(conn, req);
            CheckAsset(conn, req, info);
            info.VtId = DefaultVt(conn);
            return info;
        }

        static void CheckType(object conn, ArcReq req, EqNew info)
        {
            string code = TrimNull(req.Fields.Get("ceqtypecode"));
            if (code == null)
            {
                throw ArcGuard.State("新增设备台账必须提供设备类别 ceqtypecode");
            }
            Dictionary<string, object> row = Rows.One(conn, TypeSql, new object[] { code });
            if (row == null)
            {
                throw ArcGuard.State("设备类别 " + code + " 不存在");
            }
            if (TrimNull(ArcRead.Cell(row, "cChecker")) == null)
            {
                throw ArcGuard.State("设备类别 " + code + " 未审核");
            }
            info.LbCode = TrimNull(ArcRead.Cell(row, "cLBCode"));
        }

        static void CheckStatus(object conn, ArcReq req)
        {
            string code = TrimNull(req.Fields.Get("cstacode"));
            if (code == null)
            {
                throw ArcGuard.State("新增设备台账必须提供设备状态 cstacode");
            }
            if (Rows.Scalar(conn, StaSql, new object[] { code }) == null)
            {
                throw ArcGuard.State("设备状态 " + code + " 不存在");
            }
        }

        static void CheckOptional(object conn, ArcReq req)
        {
            for (int i = 0; i + 2 < OptionalRefs.Length; i += 3)
            {
                string val = TrimNull(req.Fields.Get(OptionalRefs[i]));
                if (val != null && Rows.Scalar(conn, OptionalRefs[i + 2], new object[] { val }) == null)
                {
                    throw ArcGuard.State(OptionalRefs[i + 1] + " " + val + " 不存在");
                }
            }
        }

        static void CheckAsset(object conn, ArcReq req, EqNew info)
        {
            string num = TrimNull(req.Fields.Get("cassetnum"));
            if (num == null)
            {
                return;
            }
            string card = PickCard(Rows.Query(conn, AssetCardsSql, new object[] { num }, 2), num);
            Dictionary<string, object> row = Rows.One(conn, AssetSql, new object[] { card });
            if (row == null)
            {
                throw ArcGuard.State("固定资产编号 " + num + " 不存在");
            }
            info.AssetName = TrimNull(ArcRead.Cell(row, "sAssetName"));
            info.CardNum = TrimNull(ArcRead.Cell(row, "sCardNum"));
        }

        // 资产编号必须唯一对应一张固定资产卡片，多于一张 409。
        internal static string PickCard(List<Dictionary<string, object>> rows, string num)
        {
            if (rows == null || rows.Count == 0)
            {
                throw ArcGuard.State("固定资产编号 " + num + " 不存在");
            }
            if (rows.Count > 1)
            {
                throw ArcGuard.State("固定资产编号 " + num + " 对应多张固定资产卡片，无法关联");
            }
            string card = TrimNull(ArcRead.Cell(rows[0], "c"));
            if (card == null)
            {
                throw ArcGuard.State("固定资产编号 " + num + " 不存在");
            }
            return card;
        }

        static int? DefaultVt(object conn)
        {
            string raw = TrimNull(Rows.Scalar(conn, VtSql, null));
            int n;
            return raw != null && int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out n) ? (int?)n : null;
        }

        // INSERT INTO EQ_EQData (cEQCode, cMaker, dtDate, intAudit, iNumEQ, EQScheduleFlag, cSysBarCode, …) VALUES (…)
        internal static string BuildInsert(ArcReq req, EqNew info, List<object> args)
        {
            StringBuilder cols = new StringBuilder("cEQCode, cMaker, dtDate, intAudit, iNumEQ, EQScheduleFlag, cSysBarCode");
            StringBuilder vals = new StringBuilder("?, ?, CONVERT(datetime, CONVERT(date, ?, 23)), ?, ?, ?, ?");
            string maker = (info.Maker ?? "").Trim();
            args.Add(info.Code);
            args.Add(maker.Length > MakerMax ? maker.Substring(0, MakerMax) : maker);
            args.Add(info.Date);
            args.Add(0);
            args.Add(1);
            args.Add(0);
            args.Add("||EQ02|" + info.Code);
            AppendExtra(cols, vals, info, args);
            AppendFields(cols, vals, req, args);
            return "INSERT INTO EQ_EQData (" + cols.ToString() + ") VALUES (" + vals.ToString() + ")";
        }

        static void AppendExtra(StringBuilder cols, StringBuilder vals, EqNew info, List<object> args)
        {
            if (info.VtId.HasValue)
            {
                AddCol(cols, vals, "VT_ID", "?", info.VtId.Value, args);
            }
            if (info.LbCode != null)
            {
                AddCol(cols, vals, "cLBCode", "?", info.LbCode, args);
            }
            if (info.AssetName != null)
            {
                AddCol(cols, vals, "cAssetName", "?", info.AssetName, args);
            }
            if (info.CardNum != null)
            {
                AddCol(cols, vals, "cCardNum", "?", info.CardNum, args);
            }
        }

        static void AppendFields(StringBuilder cols, StringBuilder vals, ArcReq req, List<object> args)
        {
            IList<string> tags = req.Fields.Tags;
            for (int i = 0; i < tags.Count; i++)
            {
                string tag = tags[i];
                string val = TrimNull(req.Fields.Get(tag));
                if (val == null)
                {
                    continue;
                }
                string col = req.Map.Column(tag);
                if (ArcEq.IsDate(tag))
                {
                    AddCol(cols, vals, col, "CONVERT(datetime, CONVERT(date, ?, 23))", val, args);
                }
                else if (ArcEq.IsInt(tag))
                {
                    decimal n = ArcEq.ParseNumber(val, tag, true, FieldPath.Join("fields", tag));
                    AddCol(cols, vals, col, "?", (int)decimal.Truncate(n), args);
                }
                else if (ArcEq.IsNumber(tag))
                {
                    decimal n = ArcEq.ParseNumber(val, tag, false, FieldPath.Join("fields", tag));
                    bool fixedPoint = tag == "dblzdsj";
                    // float 列送原文（已校验），极小的数不会被定点格式写成 0。
                    AddCol(cols, vals, col, fixedPoint ? "CONVERT(decimal(18, 6), ?)" : "CONVERT(float, ?)", fixedPoint ? ArcEq.PlainNumber(n) : val, args);
                }
                else
                {
                    AddCol(cols, vals, col, "?", val, args);
                }
            }
        }

        static void AddCol(StringBuilder cols, StringBuilder vals, string col, string expr, object arg, List<object> args)
        {
            cols.Append(", ").Append(col);
            vals.Append(", ").Append(expr);
            args.Add(arg);
        }

        static ApiResult Readback(WorkContext ctx, ArcReq req, string name)
        {
            bool ok = ArcPartnerRun.Fresh(ctx, req, delegate(object fresh)
            {
                string now = Rows.Scalar(fresh, NameSql, new object[] { req.Code });
                return now != null && string.Equals(now.Trim(), name, StringComparison.Ordinal);
            });
            if (!ok)
            {
                throw new BridgeException(504, "outcome_unknown", ArcPartnerRun.Unknown(req));
            }
            return ArcPartnerRun.Done(req);
        }

        static string TrimNull(string text)
        {
            if (text == null)
            {
                return null;
            }
            string s = text.Trim();
            return s.Length == 0 ? null : s;
        }
    }
}
