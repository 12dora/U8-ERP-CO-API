using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace U8Co
{
    internal sealed class VenContactNew
    {
        public string Vendor;
        public string Code;
        public string Oid;
        public string Creator;
    }

    // 供应商联系人的新增、修改、删除（受控 SQL；U8 客户端组件独立建连，不加入桥的事务）。一个事务：UPDLOCK, HOLDLOCK
    // 读联系人行（新增时锁同供应商编码段取最大流水加 1）、过闸门、写、事务内再读一遍核对、提交，再在新连接上回读核对，不符 504。
    // 新增、修改只写调用方给的标签（列名来自固定标签表 ArcPartnerContactMap.VendorPairs）：性别、婚姻状况按 U8 基础编码换成编号
    // （Crm_BaseCode_Base.ID，同客户联系人）；生日按日期写；空串写成 NULL；新增补 OID、cContactCode、cVenCode、bMajor（缺省 0）、
    // cCreator、dCreateDate，不改供应商档案的主要联系人（Vendor.cVenContactCode）；修改补 cRevisor、dModifyDate。
    // 主要联系人：设为主要时不能已有其他主要联系人；供应商档案上登记的主要联系人（Vendor.cVenContactCode，存联系人 OID）不能取消主要。
    // 删除照客户联系人的规则：被供应商档案（及对照）的主要联系人、采购和委外单据、进项发票登记、资格审批或合同引用的不能删除。
    internal static class ArcVenContactSql
    {
        const string LockSql = "SELECT OID, CONVERT(varchar(4), CONVERT(int, bMajor)) AS m FROM Ven_Contact WITH (UPDLOCK, HOLDLOCK)"
            + " WHERE cVenCode=? AND cContactCode=?";
        const string MaxSeqSql = "SELECT MAX(RIGHT(cContactCode, 8)) AS m FROM Ven_Contact WITH (UPDLOCK, HOLDLOCK)"
            + " WHERE cVenCode=? AND LEFT(cContactCode, LEN(?))=? AND LEN(cContactCode)=LEN(?)+8"
            + " AND RIGHT(cContactCode, 8) LIKE '[0-9][0-9][0-9][0-9][0-9][0-9][0-9][0-9]'";
        const string IdSql = "SELECT TOP 1 b.ID AS i FROM Crm_BaseCode_Base b JOIN Crm_BaseCode_Lang l ON l.BaseCodeOID=b.OID"
            + " AND l.LocaleID='zh-CN' WHERE b.cType=? AND l.cName=? ORDER BY b.ID";
        const string DelSql = "DELETE FROM Ven_Contact WHERE cVenCode=? AND cContactCode=?";
        const int RevisorMax = 20;
        const int CodeMax = 30;
        const int MaxSeq = 99999999;
        const string VendorMainSql = "SELECT TOP 1 1 AS x FROM Vendor v JOIN Ven_Contact k ON CONVERT(nvarchar(80), v.cVenContactCode)=k.OID"
            + " WHERE k.cVenCode=? AND k.cContactCode=?";
        // 每条两个参数（供应商编码, 联系人编码），查到就 409。供应商档案（及对照）上的主要联系人是 uniqueidentifier，存的是
        // Ven_Contact.OID，经 Ven_Contact 按 OID 连；合同联系人表没有供应商列，只按联系人编码查（第一个参数只占位）。
        static readonly string[] Refs = new string[]
        {
            "供应商档案的主要联系人", VendorMainSql,
            "供应商对照的联系人", "SELECT TOP 1 1 AS x FROM Vendor_ContraRef v JOIN Ven_Contact k ON CONVERT(nvarchar(80), v.cVenContactCode)=k.OID"
                + " WHERE k.cVenCode=? AND k.cContactCode=?",
            "采购订单", "SELECT TOP 1 1 AS x FROM PO_Pomain WHERE cVenCode=? AND cContactCode=?",
            "采购发票", "SELECT TOP 1 1 AS x FROM PurBillVouch WHERE cVenCode=? AND cContactCode=?",
            "委外订单", "SELECT TOP 1 1 AS x FROM OM_MOMain WHERE cVenCode=? AND cContactCode=?",
            "进项发票登记", "SELECT TOP 1 1 AS x FROM TI_InVatInvoiceReg WHERE cVenCode=? AND cContactCode=?",
            "供应商资格审批", "SELECT TOP 1 1 AS x FROM pu_vendorverify WHERE cvencode=? AND cVenPersonCode=?",
            "合同", "SELECT TOP 1 1 AS x FROM CM_Contract_B WHERE ? IS NOT NULL AND cContactCode=?",
            "合同", "SELECT TOP 1 1 AS x FROM CM_Contract_C WHERE ? IS NOT NULL AND cContactCode=?"
        };

        public static ApiResult Write(WorkContext ctx, ArcReq req, string[] parts)
        {
            object conn = ctx.Conn;
            Dictionary<string, string> coded = null;
            bool open = false;
            try
            {
                CoTrans.Begin(conn);
                open = true;
                ctx.Item.TranBefore = CoTrans.Count(conn);
                coded = RunOp(ctx, req, parts);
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
            CoRows.Note(ctx.Item, "Ven_Contact " + req.Op + " " + req.Code);
            return Readback(ctx, req, coded);
        }

        static Dictionary<string, string> RunOp(WorkContext ctx, ArcReq req, string[] parts)
        {
            if (req.Op == "create")
            {
                Dictionary<string, string> coded = Coded(ctx.Conn, req);
                Create(ctx, req, parts[0], coded);
                return coded;
            }
            object[] key = new object[] { parts[0], parts[1] };
            Dictionary<string, object> row = Rows.One(ctx.Conn, LockSql, key);
            if (row == null)
            {
                throw Reasons.ArchiveNotFound();
            }
            if (req.Op == "delete")
            {
                Delete(ctx.Conn, key);
                return null;
            }
            MainGate(ctx.Conn, req, parts, row);
            Dictionary<string, string> map = Coded(ctx.Conn, req);
            Update(ctx, req, key, map);
            return map;
        }

        static void Create(WorkContext ctx, ArcReq req, string vendor, Dictionary<string, string> coded)
        {
            object conn = ctx.Conn;
            ArcPartnerRun.Partner(conn, PartnerSide.Vendor, vendor);
            if (req.Fields.Get(ArcPartnerContactMap.Major) == "1")
            {
                ArcVenContact.OtherMain(conn, vendor, "");
            }
            string maxSeq = Rows.Scalar(conn, MaxSeqSql, new object[] { vendor, vendor, vendor, vendor });
            VenContactNew info = new VenContactNew();
            info.Vendor = vendor;
            info.Code = NextCode(vendor, maxSeq);
            info.Oid = NewOid();
            info.Creator = ctx.OperatorName;
            List<object> args = new List<object>();
            GlSql.Exec(conn, BuildInsert(req, info, coded, args), args.ToArray());
            req.Code = vendor + ":" + info.Code;
            Dictionary<string, string> after = ArcRead.Row(conn, req.Kind, req.Code);
            if (after == null || !CallerMatches(req, after, coded))
            {
                throw new BridgeException(500, "internal", "供应商联系人新增后核对不一致，已回滚");
            }
        }

        // 供应商编码 + 8 位零填充流水号（最大已有流水加 1，从 00000001 起）。
        internal static string NextCode(string vendor, string maxSuffix)
        {
            int seq = 0;
            if (!string.IsNullOrEmpty(maxSuffix))
            {
                int.TryParse(maxSuffix.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out seq);
            }
            if (seq >= MaxSeq)
            {
                throw ArcGuard.State("供应商 " + vendor + " 的联系人流水号已达上限");
            }
            string code = vendor + (seq + 1).ToString("00000000", CultureInfo.InvariantCulture);
            if (code.Length > CodeMax)
            {
                throw ArcGuard.State("生成的供应商联系人编码超过 30 个字符，请在 U8 客户端处理");
            }
            return code;
        }

        // 36 位大写无花括号 GUID（与 U8 表里 OID / CONVERT(nvarchar(80), uniqueidentifier) 一致）。
        internal static string NewOid()
        {
            return Guid.NewGuid().ToString("D").ToUpperInvariant();
        }

        // INSERT INTO Ven_Contact (OID, cContactCode, cVenCode, cCreator, dCreateDate[, bMajor], <调用方列>) VALUES (…)
        internal static string BuildInsert(ArcReq req, VenContactNew info, Dictionary<string, string> coded, List<object> args)
        {
            StringBuilder cols = new StringBuilder("OID, cContactCode, cVenCode, cCreator, dCreateDate");
            StringBuilder vals = new StringBuilder("?, ?, ?, ?, GETDATE()");
            string creator = (info.Creator ?? "").Trim();
            args.Add(info.Oid);
            args.Add(info.Code);
            args.Add(info.Vendor);
            args.Add(creator.Length > RevisorMax ? creator.Substring(0, RevisorMax) : creator);
            if (!req.Fields.Has(ArcPartnerContactMap.Major))
            {
                cols.Append(", bMajor");
                vals.Append(", ?");
                args.Add(0);
            }
            IList<string> tags = req.Fields.Tags;
            for (int i = 0; i < tags.Count; i++)
            {
                string col = req.Map.Column(tags[i]);
                cols.Append(", ").Append(col);
                vals.Append(tags[i] == ArcPartnerContactMap.Birthday ? ", CONVERT(datetime, CONVERT(date, ?, 23))" : ", ?");
                args.Add(Value(req, tags[i], col, coded));
            }
            return "INSERT INTO Ven_Contact (" + cols.ToString() + ") VALUES (" + vals.ToString() + ")";
        }

        // 设为主要：不能已有其他主要联系人；取消主要：不能是供应商档案上登记的主要联系人。
        static void MainGate(object conn, ArcReq req, string[] parts, Dictionary<string, object> row)
        {
            string major = req.Fields.Get(ArcPartnerContactMap.Major);
            if (major == "1")
            {
                ArcVenContact.OtherMain(conn, parts[0], parts[1]);
            }
            else if (major == "0" && (ArcRead.Cell(row, "m") ?? "").Trim() == "1" && Rows.One(conn, VendorMainSql, parts) != null)
            {
                throw ArcGuard.State("联系人是供应商档案上登记的主要联系人，不能取消主要联系人，请在 U8 供应商档案里处理");
            }
        }

        static void Delete(object conn, object[] key)
        {
            for (int i = 0; i + 1 < Refs.Length; i += 2)
            {
                if (Rows.One(conn, Refs[i + 1], key) != null)
                {
                    throw ArcGuard.State("联系人已被" + Refs[i] + "引用，不能删除");
                }
            }
            GlSql.Exec(conn, DelSql, key);
            if (Rows.One(conn, LockSql, key) != null)
            {
                throw new BridgeException(500, "internal", "供应商联系人删除后仍能读到，已回滚");
            }
        }

        // 性别、婚姻状况的文字换成 U8 基础编码的编号（列名 → 编号文本）。换不出 409。
        static Dictionary<string, string> Coded(object conn, ArcReq req)
        {
            Dictionary<string, string> coded = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string[] tags = new string[] { ArcPartnerContactMap.Sex, ArcPartnerContactMap.Marriage };
            for (int i = 0; i < tags.Length; i++)
            {
                string text = req.Fields.Get(tags[i]);
                if (text == null)
                {
                    continue;
                }
                string id = Rows.Scalar(conn, IdSql, new object[] { ArcPartnerContactMap.BaseType(tags[i]), text });
                if (string.IsNullOrEmpty(id))
                {
                    throw ArcGuard.State("U8 基础编码里没有 " + tags[i] + "「" + text + "」");
                }
                coded[req.Map.Column(tags[i])] = id.Trim();
            }
            return coded;
        }

        // UPDATE Ven_Contact SET <列>=?, …, cRevisor=?, dModifyDate=GETDATE() WHERE cVenCode=? AND cContactCode=?；
        // 列名只来自固定标签表。写完在事务内读回核对。
        static void Update(WorkContext ctx, ArcReq req, object[] key, Dictionary<string, string> coded)
        {
            StringBuilder sql = new StringBuilder("UPDATE Ven_Contact SET ");
            List<object> args = new List<object>();
            IList<string> tags = req.Fields.Tags;
            for (int i = 0; i < tags.Count; i++)
            {
                string col = req.Map.Column(tags[i]);
                sql.Append(col).Append(tags[i] == ArcPartnerContactMap.Birthday ? "=CONVERT(datetime, CONVERT(date, ?, 23)), " : "=?, ");
                args.Add(Value(req, tags[i], col, coded));
            }
            string revisor = ctx.OperatorName.Trim();
            sql.Append("cRevisor=?, dModifyDate=GETDATE() WHERE cVenCode=? AND cContactCode=?");
            args.Add(revisor.Length > RevisorMax ? revisor.Substring(0, RevisorMax) : revisor);
            args.AddRange(key);
            GlSql.Exec(ctx.Conn, sql.ToString(), args.ToArray());
            Dictionary<string, string> after = ArcRead.Row(ctx.Conn, req.Kind, req.Code);
            if (after == null || !CallerMatches(req, after, coded))
            {
                throw new BridgeException(500, "internal", "供应商联系人修改后核对不一致，已回滚");
            }
        }

        // 参数值：性别、婚姻状况是编号，主要联系人 0 / 1，其余文字（空串写 NULL）。
        static object Value(ArcReq req, string tag, string col, Dictionary<string, string> coded)
        {
            string text = req.Fields.Get(tag) ?? "";
            string id;
            if (coded.TryGetValue(col, out id))
            {
                return int.Parse(id, NumberStyles.Integer, CultureInfo.InvariantCulture);
            }
            if (tag == ArcPartnerContactMap.Major)
            {
                return text == "1" ? 1 : 0;
            }
            return text.Length == 0 ? null : text;
        }

        // 新连接上回读：删除后读不到；修改后调用方给的字段一致。
        static ApiResult Readback(WorkContext ctx, ArcReq req, Dictionary<string, string> coded)
        {
            bool ok = ArcPartnerRun.Fresh(ctx, req, delegate(object fresh)
            {
                Dictionary<string, string> row = ArcRead.Row(fresh, req.Kind, req.Code);
                return req.Op == "delete" ? row == null : row != null && CallerMatches(req, row, coded);
            });
            if (!ok)
            {
                throw new BridgeException(504, "outcome_unknown", ArcPartnerRun.Unknown(req));
            }
            return ArcPartnerRun.Done(req);
        }

        // 调用方给的标签与表里一致（文字去掉首尾空白、不分大小写；生日按 yyyy-mm-dd、主要联系人按 0 / 1 读出）。
        // 性别、婚姻状况：coded 给了编号就比编号，否则不比（EAI 新增时由 U8 换编号）。
        internal static bool CallerMatches(ArcReq req, Dictionary<string, string> row, Dictionary<string, string> coded)
        {
            IList<string> tags = req.Fields.Tags;
            for (int i = 0; i < tags.Count; i++)
            {
                string col = req.Map.Column(tags[i]);
                string want = (req.Fields.Get(tags[i]) ?? "").Trim();
                bool code = tags[i] == ArcPartnerContactMap.Sex || tags[i] == ArcPartnerContactMap.Marriage;
                if (code && (coded == null || !coded.TryGetValue(col, out want)))
                {
                    continue;
                }
                if (!string.Equals(Cell(row, col), want, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }
            return true;
        }

        static string Cell(Dictionary<string, string> row, string col)
        {
            string value;
            row.TryGetValue(col ?? "", out value);
            return (value ?? "").Trim();
        }
    }
}
