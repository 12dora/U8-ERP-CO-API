using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 制单前的单据读取和闸门（在事务里，带锁）。拒绝一律 409 state_mismatch，文案尽量用 U8 的。
    // 表头：发票、应收应付单沿用核销的 WriteoffKind（id、code、vtype、vdate、cur、rate、auditor、cDwCode、cDeptCode、cPerson），
    // 收付款单沿用 WriteoffSql.Receipt。原始往来明细是审核时登记的 cProcStyle = cVouchType 行。
    internal static class ArapVoucherDoc
    {
        const string RowSql = "select convert(varchar(20), d.Auto_ID) as aid, convert(varchar(10), isnull(d.iFlag,0)) as iflag, "
            + "d.cCode, {dm} as dm, {cm} as cm, {dmf} as dmf, {cmf} as cmf, d.cexch_name as cur, {rate} as rate, convert(varchar(10), isnull(d.iPeriod,0)) as per, "
            + "convert(varchar(4), year(d.dRegDate)) as ry, isnull(d.cPZid,N'') as pz, d.cDwCode, d.cDeptCode, d.cPerson, "
            + "d.cItem_Class, d.cItemCode, d.cSSCode, d.cDigest, convert(varchar(20), isnull(d.iBVid,0)) as bvid, "
            + "convert(varchar(20), isnull(d.iCoClosesID,0)) as cid, d.cInvCode, "
            + "convert(varchar(12), isnull(d.ino_id,0)) as ino, isnull(d.cCancelNo,N'') as cno "
            + "from {detail} d{lock} where d.cFlag=? and d.cVouchType=? and d.cVouchID=? "
            + "and {proc} order by d.Auto_ID";

        const string XjFindSql = "select top 1 isnull(cCancelNo,N'') as cno "
            + "from {detail} where cFlag=? and cProcStyle=N'XJ' and cVouchType=? and cVouchID=?";

        const string XjRowsSql = "select convert(varchar(20), d.Auto_ID) as aid, convert(varchar(10), isnull(d.iFlag,0)) as iflag, "
            + "isnull(d.cVouchType,N'') as vt, isnull(d.cVouchID,N'') as vid, "
            + "d.cCode, {dm} as dm, {cm} as cm, {dmf} as dmf, {cmf} as cmf, d.cexch_name as cur, {rate} as rate, convert(varchar(10), isnull(d.iPeriod,0)) as per, "
            + "convert(varchar(4), year(d.dRegDate)) as ry, isnull(d.cPZid,N'') as pz, d.cDwCode, d.cDeptCode, d.cPerson, "
            + "d.cItem_Class, d.cItemCode, d.cSSCode, d.cDigest, convert(varchar(20), isnull(d.iBVid,0)) as bvid, "
            + "convert(varchar(20), isnull(d.iCoClosesID,0)) as cid, d.cInvCode, "
            + "convert(varchar(12), isnull(d.ino_id,0)) as ino, isnull(d.cCancelNo,N'') as cno "
            + "from {detail} d where d.cFlag=? and d.cProcStyle=N'XJ' and d.cCancelNo=? order by d.Auto_ID";

        // id：要制单的单据主键（单张时就是 ask.Id，合并制单时 ask.Refs 逐个）。读取（Read）之后过制单的单据闸门。
        public static VoucherDoc Load(object conn, VoucherAsk ask, int id)
        {
            return Load(conn, ask, ask.Kind, id);
        }

        public static VoucherDoc Load(object conn, VoucherAsk ask, string kind, int id)
        {
            VoucherDoc doc = Read(conn, ask, kind, id);
            CheckHead(doc);
            CheckRows(conn, doc);
            NotCashSettled(conn, doc);
            NotBadRecovered(conn, doc);
            return doc;
        }

        // U8 制单引擎入口（无锁读，避免与引擎内部 UfDatabase 连接互锁）：支持现结发票（cProcStyle='XJ'）与常规单据。
        // 现结发票若同时存在发票自身原始行（cProcStyle=cVouchType），先按原始行校验未制单与登记期间未结账（409）。
        public static VoucherDoc LoadForEngine(object conn, VoucherAsk ask, string kind, int id)
        {
            VoucherDoc doc = Read(conn, ask, kind, id, false);
            CheckHead(doc);
            if (kind == "sale_invoice" || kind == "purchase_invoice")
            {
                TryLoadXj(conn, doc);
            }
            CheckRows(conn, doc);
            NotBadRecovered(conn, doc);
            return doc;
        }

        // 只读预检：按原口径（发票自身的 cVouchType / cVouchID + cProcStyle='XJ'）判断是否为现结发票。
        public static bool HasCashSettled(object conn, string flag, string kind, int id)
        {
            Dictionary<string, object> head = WriteoffSql.Head(conn, WriteoffKind.Of(kind), id);
            if (head == null)
            {
                return false;
            }
            string vtype = CoRows.Col(head, "vtype");
            string code = CoRows.Col(head, "code");
            string sql = XjFindSql.Replace("{detail}", WriteoffSql.Detail(flag));
            return Rows.One(conn, sql, new object[] { flag, vtype, code }) != null;
        }

        static void TryLoadXj(object conn, VoucherDoc doc)
        {
            string sql = XjFindSql.Replace("{detail}", doc.Detail);
            Dictionary<string, object> hit = Rows.One(conn, sql, new object[] { doc.Flag, doc.VType, doc.Code });
            if (hit == null)
            {
                return;
            }
            if (doc.Rows.Count > 0)
            {
                CheckRows(conn, doc);
                doc.Currency = "";
                doc.Rate = 1m;
            }
            doc.IsXj = true;
            doc.XjCancelNo = CoRows.Col(hit, "cno").Trim();
            string rowsSql = XjRowsSql.Replace("{dm}", WriteoffSql.Dec("d.iDAmount", 2)).Replace("{cm}", WriteoffSql.Dec("d.iCAmount", 2))
                .Replace("{dmf}", WriteoffSql.Dec("d.iDAmount_f", 2)).Replace("{cmf}", WriteoffSql.Dec("d.iCAmount_f", 2))
                .Replace("{rate}", WriteoffSql.Dec("d.iExchRate", 10)).Replace("{detail}", doc.Detail);
            doc.Rows = LineCap.QueryAll(conn, rowsSql, new object[] { doc.Flag, doc.XjCancelNo });
            doc.XjRowCount = doc.Rows.Count;
            PickXjCloseBill(doc);
        }

        // 从同一现结批次（cCancelNo）的 XJ 行中找出关联的收付款单（48 / 49），供引擎 CVouchId 与 Ap_CloseBill 回写使用。
        static void PickXjCloseBill(VoucherDoc doc)
        {
            for (int i = 0; i < doc.Rows.Count; i++)
            {
                string vt = CoRows.Col(doc.Rows[i], "vt").Trim();
                string vid = CoRows.Col(doc.Rows[i], "vid").Trim();
                if ((vt == "48" || vt == "49") && vid.Length > 0)
                {
                    doc.XjVouchType = vt;
                    doc.XjVouchId = vid;
                    return;
                }
            }
            doc.XjVouchType = doc.VType;
            doc.XjVouchId = doc.Code;
        }

        // 只读表头和原始往来明细（带锁），不过制单闸门：凭证重做的补回和只读视图（ArapVoucherRedoView）用。单据不存在 404。
        public static VoucherDoc Read(object conn, VoucherAsk ask, int id)
        {
            return Read(conn, ask, ask.Kind, id);
        }

        public static VoucherDoc Read(object conn, VoucherAsk ask, string kind, int id)
        {
            return Read(conn, ask, kind, id, true);
        }

        static VoucherDoc Read(object conn, VoucherAsk ask, string kind, int id, bool locked)
        {
            VoucherDoc doc = new VoucherDoc();
            doc.Ask = ask;
            doc.Kind = kind;
            doc.Flag = ask.Flag;
            doc.Detail = WriteoffSql.Detail(ask.Flag);
            doc.Id = id;
            doc.Head = Head(conn, kind, id);
            doc.Code = CoRows.Col(doc.Head, "code");
            doc.VType = CoRows.Col(doc.Head, "vtype");
            doc.VDate = CoRows.Col(doc.Head, "vdate");
            if (IsReceipt(kind))
            {
                doc.NoteNo = Rows.Scalar(conn, "select isnull(cNoteNo,N'') from Ap_CloseBill where iID=?", new object[] { id }) ?? "";
            }
            doc.Rows = QueryRows(conn, doc, "d.cProcStyle=d.cVouchType", locked);
            if (doc.Rows.Count > 0)
            {
                doc.CancelNo = CoRows.Col(doc.Rows[0], "cno").Trim();
            }
            return doc;
        }

        static List<Dictionary<string, object>> QueryRows(object conn, VoucherDoc doc, string procCond, bool locked)
        {
            string sql = RowSql.Replace("{dm}", WriteoffSql.Dec("d.iDAmount", 2)).Replace("{cm}", WriteoffSql.Dec("d.iCAmount", 2))
                .Replace("{dmf}", WriteoffSql.Dec("d.iDAmount_f", 2)).Replace("{cmf}", WriteoffSql.Dec("d.iCAmount_f", 2))
                .Replace("{rate}", WriteoffSql.Dec("d.iExchRate", 10)).Replace("{detail}", doc.Detail)
                .Replace("{lock}", locked ? " with (UPDLOCK, HOLDLOCK)" : "").Replace("{proc}", procCond);
            return LineCap.QueryLines(conn, sql, new object[] { doc.Flag, doc.VType, doc.Code });
        }

        internal const string CashSettledText = "现结发票请在 U8 客户端制单";

        // 现结 / 现付发票（往来明细有 cProcStyle='XJ' 行）：非测试账套及非引擎路径（常规制单、with_arap_verify 预演、凭证重做）一律 409。
        static void NotCashSettled(object conn, VoucherDoc doc)
        {
            if (doc.Kind != "sale_invoice" && doc.Kind != "purchase_invoice")
            {
                return;
            }
            string sql = "select top 1 'x' from " + doc.Detail + " where cFlag=? and cVouchType=? and cVouchID=? and cProcStyle=N'XJ'";
            if (Rows.Scalar(conn, sql, new object[] { doc.Flag, doc.VType, doc.Code }) != null)
            {
                throw Refuse(CashSettledText);
            }
        }

        // 坏账收回用过的收款单（往来明细有 cVouchType 48、cVouchID 为该单号的 9H 处理行）：钱由坏账收回的处理制单
        // （arap/process/voucher，借银行、贷坏账准备）入账，不能再按收款单单独制单，409。
        internal const string BadRecoveredSql = "select top 1 isnull(cCancelNo,N'') from Ar_Detail "
            + "where cFlag=N'AR' and cVouchType=N'48' and cVouchID=? and cProcStyle=N'9H'";

        static void NotBadRecovered(object conn, VoucherDoc doc)
        {
            if (doc.Kind != "ar_receipt")
            {
                return;
            }
            string no = Rows.Scalar(conn, BadRecoveredSql, new object[] { doc.Code });
            if (no != null)
            {
                throw Refuse(BadRecoveredText(doc.Code, no));
            }
        }

        internal static string BadRecoveredText(string code, string no)
        {
            return "收款单 " + code + " 已用于坏账收回" + (no.Length > 0 ? "（处理号 " + no + "）" : "") + "，请对坏账收回制单";
        }

        // 防重复制单：总账里已有本单（coutbillsign = 单据类型、coutid = 单号，制单系统本系统或 GL，不论是否记账）的凭证，
        // 其外部业务号却没有本单的任何往来明细引用——上次制单 504（凭证已导入、单据没回写）留下的。拒绝并点名该凭证。
        // 存货核算（IA）结转成本的凭证也带发票的 coutbillsign / coutid，制单系统不同，不算。
        // coutid 按 GlOutId（U8 客户端改过的凭证是「单号 分录号」）；是否回写看往来明细 cPZid（按本单单号，不按 coutid）。
        internal static readonly string OrphanSql = "select top 1 isnull(g.coutno_id,N'') as pz, convert(varchar(6), g.iyear) as y, "
            + "convert(varchar(4), g.iperiod) as p, g.csign as s, convert(varchar(12), g.ino_id) as n from GL_accvouch g "
            + "where (g.coutsysname=? or g.coutsysname=N'GL') and g.coutbillsign=? and " + GlOutId.Cond("g") + " and isnull(g.coutno_id,N'')<>N'' "
            + "and not exists (select 1 from Ar_Detail d where d.cPZid=g.coutno_id and d.cVouchType=g.coutbillsign and d.cVouchID=?) "
            + "and not exists (select 1 from Ap_Detail d where d.cPZid=g.coutno_id and d.cVouchType=g.coutbillsign and d.cVouchID=?)";

        internal static object[] OrphanArgs(VoucherDoc doc)
        {
            return GlSql.With(GlSql.With(new object[] { doc.Flag, doc.VType }, GlOutId.Args(doc.Code)), new object[] { doc.Code, doc.Code });
        }

        public static void NoOrphan(object conn, VoucherDoc doc)
        {
            Dictionary<string, object> row = Rows.One(conn, OrphanSql, OrphanArgs(doc));
            if (row == null)
            {
                return;
            }
            string at = CoRows.Col(row, "y") + "年" + CoRows.Col(row, "p") + "期 " + CoRows.Col(row, "s") + "-" + CoRows.Col(row, "n");
            string pz = CoRows.Col(row, "pz");
            throw Refuse("单据已有一张未回写的凭证 " + at + (pz.Length > 0 ? "（外部业务号 " + pz + "）" : "")
                + "，可能是上次制单结果不明时留下的；请先核对，确认后用 arap/voucher/delete 或在 U8 客户端删除该凭证再制单");
        }

        // 收付款单（Ap_CloseBill）：收款单、付款单，含退款单（供应商退款 AP48、客户退款 AR49），读取、结算行、合并选项相同。
        public static bool IsReceipt(string kind)
        {
            return kind == "ar_receipt" || kind == "ap_payment" || ArapVoucherRule.IsRefund(kind);
        }

        internal static Dictionary<string, object> Head(object conn, string kind, int id)
        {
            Dictionary<string, object> head = IsReceipt(kind)
                ? WriteoffSql.Receipt(conn, id)
                : WriteoffSql.Head(conn, WriteoffKind.Of(kind), id);
            if (head == null)
            {
                throw new BridgeException(404, "not_found", "单据不存在");
            }
            return head;
        }

        // 制单类型 → 往来明细上的单据类型（待制单清单反查用同一份）。
        internal static string[] Types(string kind)
        {
            if (kind == "ar_receipt" || kind == "ap_refund")
            {
                return new string[] { "48" };
            }
            return kind == "ap_payment" || kind == "ar_refund" ? new string[] { "49" } : WriteoffKind.Of(kind).Types;
        }

        // 表头确实是请求的单据类型：cVouchType 属于该类型，收付款单、应收应付单的 cFlag 等于 flag（同一张表按 id 读得到别类单据）。
        // 制单（CheckHead）与按 ids 取消制单（ArapVoucherDropSet）共用。
        internal static void CheckKind(string kind, string flag, Dictionary<string, object> head)
        {
            if (Array.IndexOf(Types(kind), CoRows.Col(head, "vtype")) < 0)
            {
                throw new BridgeException(400, "bad_request", "只支持销售发票 26 / 27、采购发票 01 / 02 / 03、收款单 48、付款单 49、应收单 R0、应付单 P0、"
                    + "供应商退款 48、客户退款 49");
            }
            if (Flagged(kind) && CoRows.Col(head, "flag") != flag)
            {
                throw new BridgeException(404, "not_found", "单据不存在");
            }
        }

        static bool Flagged(string kind)
        {
            return IsReceipt(kind) || kind == "ar_bill" || kind == "ap_bill";
        }

        static void CheckHead(VoucherDoc doc)
        {
            CheckKind(doc.Kind, doc.Flag, doc.Head);
            if (CoRows.Col(doc.Head, "auditor").Length == 0)
            {
                string side = doc.Flag == "AP" ? "应付" : "应收";
                throw Refuse(Flagged(doc.Kind) ? "单据未审核" : "发票未" + side + "审核");
            }
        }

        internal const string NoRowsText = "单据没有审核登记的往来明细（未审核）";

        // U8 制单列表的条件：审核登记过（iPeriod > 0）、cPZid 为空；外币单据要求有效汇率，登记期间未结账；蓝字与红字（负数）都支持。
        static void CheckRows(object conn, VoucherDoc doc)
        {
            CheckRowCount(doc.Rows.Count);
            doc.Local = WriteoffSql.LocalCurrency(conn);
            foreach (Dictionary<string, object> row in doc.Rows)
            {
                CheckRow(conn, doc, row, doc.Local);
            }
        }

        internal static void CheckRowCount(int count)
        {
            if (count == 0 || count > 1000)
            {
                throw Refuse(count == 0 ? NoRowsText : "单据往来明细超过 1000 行");
            }
        }

        // 单行往来明细的纯条件判断（arap/voucher 与待制单清单 ReportsArapPendGate 共用单一口径）。
        internal static string RowRefusal(int period, string pz, string redo, string cur, decimal rate, string local)
        {
            if (period <= 0)
            {
                return "单据没有审核登记的往来明细（未审核）";
            }
            if (!string.IsNullOrEmpty(pz) && pz != (redo ?? ""))
            {
                return "凭证已生成，不能重复制单。";
            }
            if (!string.IsNullOrEmpty(cur) && cur != local && rate <= 0)
            {
                return "外币单据缺少有效汇率";
            }
            return null;
        }

        static void CheckRow(object conn, VoucherDoc doc, Dictionary<string, object> row, string local)
        {
            int period = CoRows.AsId(CoRows.Col(row, "per"));
            string pz = CoRows.Col(row, "pz");
            string cur = CoRows.Col(row, "cur");
            decimal rate = WriteoffSql.Num(CoRows.Col(row, "rate"));
            string why = RowRefusal(period, pz, doc.Ask.Redo, cur, rate, local);
            if (why != null)
            {
                throw Refuse(why);
            }
            if (doc.Currency.Length == 0)
            {
                doc.Currency = cur.Length > 0 ? cur : local;
                doc.Rate = rate > 0 ? rate : 1m;
            }
            int year = CoRows.AsId(CoRows.Col(row, "ry"));
            if (WriteoffSql.Closed(conn, doc.Flag, year, period))
            {
                throw Reasons.State((doc.Flag == "AP" ? "应付" : "应收") + "已结账（单据登记期间）", Reasons.PeriodClosed);
            }
        }

        // 制单日期：不早于单据日期，在登录年度内，总账该期间未结账，应收（应付）该月未结账。
        public static void CheckDate(object conn, VoucherDoc doc, string date, int loginYear)
        {
            if (string.CompareOrdinal(date, doc.VDate) < 0)
            {
                throw Refuse("制单日期 " + date + " 不能早于单据日期 " + doc.VDate);
            }
            DateTime day = DateTime.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (day.Year != loginYear)
            {
                throw Refuse("制单日期必须在登录年度 " + loginYear.ToString(CultureInfo.InvariantCulture)
                    + " 内（请求的 date 是登录日期，制单日期用 voucher_date）");
            }
            GlState.PeriodOpen(conn, day.Year, day.Month);
            if (WriteoffSql.Closed(conn, doc.Flag, day.Year, day.Month))
            {
                throw Reasons.State((doc.Flag == "AP" ? "应付" : "应收") + "已结账（制单日期所在月份）", Reasons.PeriodClosed);
            }
        }

        // 没给 voucher_date 时的制单日期：单张是单据日期，合并制单取各单据日期中最晚的（不早于任何一张）。
        public static string LastDate(List<VoucherDoc> docs)
        {
            string last = docs[0].VDate;
            foreach (VoucherDoc doc in docs)
            {
                if (string.CompareOrdinal(doc.VDate, last) > 0)
                {
                    last = doc.VDate;
                }
            }
            return last;
        }

        public static BridgeException Refuse(string message)
        {
            return new BridgeException(409, "state_mismatch", message);
        }
    }
}
