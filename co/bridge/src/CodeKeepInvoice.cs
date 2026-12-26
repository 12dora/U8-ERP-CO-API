using System;
using System.Collections.Generic;

namespace U8Co
{
    // 改单号（CodeKeep）的销售发票部分。发票号 cSBVCode 在 SaleBillVouch 上按（cSBVCode, cVouchType）唯一，
    // 专用发票（26，卡片 07）与普通发票（27，卡片 13）各有编号规则，占用只在同一发票类型里查。
    // 带着发票号的别的地方：往来明细 Ar_Detail 按（cVouchType, cVouchID）和对方单据（cCoVouchType, cCoVouchID）认发票，
    // 应收审核才写入；本发票已有这样的行时 409（改号后对不上），新单号已在往来明细里时 409 code_taken。两个单号在事务里都锁住键范围，保存后再查。
    // 总账里引用这两个单号、往来明细却没有回写的凭证（上次制单结果不明留下的，ArapVoucherDoc.NoOrphan）409。
    // 发票本身在事务里带锁重读：单号、类型、复核、应收审核、红字、现结与调用前不同时 409。
    // 发货单行、出库单行与发票用主键关联（SaleBillVouchs.iDLsID、isaleoutid），不带发票号；先开票已生成发货单的在 SaleEditMore.TakeSources 拒绝。
    // 现结单 SalePayVouch 按 SBVID 关联，U8 是否另存发票号未核实，现结发票 409。红字发票 400，被红冲的蓝字发票由
    // SaleEdit.GateEditInvoice 拒绝。数电票号列（taxInvoiceNoFields）是另一个号码，不随单号改。
    internal static partial class CodeKeep
    {
        internal const string InvoiceName = "sale_invoice";
        const string InvoiceCard26 = "07";
        const string InvoiceCard27 = "13";
        // 分两段各走自己的索引（cVouchType, cVouchID）、（cCoVouchType, cCoVouchID）。
        internal const string ArSql = "select top 1 v.id from (select convert(varchar(20), d.Auto_ID) as id from Ar_Detail d"
            + " where d.cVouchType=? and d.cVouchID=? union all select convert(varchar(20), c.Auto_ID) as id from Ar_Detail c"
            + " where c.cCoVouchType=? and c.cCoVouchID=?) v";
        internal const string ArLockSql = "select top 1 v.id from (select convert(varchar(20), d.Auto_ID) as id from Ar_Detail d"
            + " with (updlock, holdlock) where d.cVouchType=? and d.cVouchID=? union all"
            + " select convert(varchar(20), c.Auto_ID) as id from Ar_Detail c with (updlock, holdlock)"
            + " where c.cCoVouchType=? and c.cCoVouchID=?) v";
        const string InvoiceCols = "select h.cSBVCode as code, isnull(h.csysbarcode,N'') as bar, h.cVouchType as vt,"
            + " isnull(h.cChecker,N'') as checker, isnull(h.cVerifier,N'') as arby,"
            + " convert(varchar(5), isnull(h.bReturnFlag,0)) as red, convert(varchar(5), case when isnull(h.bcashsale,0)<>0"
            + " or exists(select 1 from SalePayVouch p where p.SBVID=h.SBVID) then 1 else 0 end) as paid from SaleBillVouch h";
        internal const string InvoiceHoldSql = InvoiceCols + " with (updlock, holdlock) where h.SBVID=?";
        // 占用按发票类型查：另一张发票 h 与本发票 m 同类型；参数顺序同别的类型（单号、本单主键）。
        static readonly string[] InvoiceSql = new string[]
        {
            InvoiceCols + " where h.SBVID=?",
            "select top 1 convert(varchar(20), h.SBVID) from SaleBillVouch h where h.cSBVCode=?"
                + " and exists(select 1 from SaleBillVouch m where m.SBVID=? and m.SBVID<>h.SBVID and m.cVouchType=h.cVouchType)",
            "select top 1 convert(varchar(20), h.SBVID) from SaleBillVouch h with (updlock, holdlock) where h.cSBVCode=?"
                + " and exists(select 1 from SaleBillVouch m where m.SBVID=? and m.SBVID<>h.SBVID and m.cVouchType=h.cVouchType)",
            "select convert(varchar(20), AutoID) as k, isnull(cbsysbarcode,N'') as bar from SaleBillVouchs where SBVID=?",
            "select convert(varchar(20), b.AutoID) as k, isnull(convert(varchar(40), b.iQuantity),N'') + N'|'"
                + " + isnull(convert(varchar(40), b.iNum),N'') + N'|' + isnull(convert(varchar(40), b.iMoney),N'') + N'|'"
                + " + isnull(convert(varchar(40), b.iTax),N'') + N'|' + isnull(convert(varchar(40), b.iSum),N'') + N'|'"
                + " + isnull(convert(varchar(40), b.iNatMoney),N'') + N'|' + isnull(convert(varchar(40), b.iNatSum),N'') + N'|'"
                + " + isnull(convert(varchar(40), b.iTaxUnitPrice),N'') + N'|' + isnull(b.cWhCode,N'') + N'|'"
                + " + isnull(b.cBatch,N'') + N'|' + isnull(convert(varchar(20), b.iDLsID),N'') + N'|'"
                + " + isnull(convert(varchar(20), b.isaleoutid),N'') as v from SaleBillVouchs b where b.SBVID=?"
        };

        static bool IsInvoice(CodeKeepAsk ask)
        {
            return ask.Kind.Name == InvoiceName;
        }

        // Peek 读出的发票类型决定编号规则卡片。
        static void ReadInvoice(CodeKeepAsk ask, Dictionary<string, object> now)
        {
            if (!IsInvoice(ask))
            {
                return;
            }
            ask.InvoiceType = CoRows.Col(now, "vt").Trim();
            ask.Card = InvoiceCard(ask.InvoiceType);
            ask.Red = Values.Flag(CoRows.Col(now, "red"));
            ask.Paid = Values.Flag(CoRows.Col(now, "paid"));
        }

        internal static string InvoiceCard(string type)
        {
            return type == "27" ? InvoiceCard27 : InvoiceCard26;
        }

        // 事务里带锁重读发票（锁到提交）：调用前看到的单号、类型变了，或已被复核、应收审核时 409；红字、现结按重读的值再判断。
        static void HoldInvoice(object conn, CodeKeepAsk ask)
        {
            if (!IsInvoice(ask))
            {
                return;
            }
            Dictionary<string, object> now = Rows.One(conn, InvoiceHoldSql, new object[] { ask.Id });
            if (now == null)
            {
                throw new BridgeException(404, "not_found", "单据不存在");
            }
            RefuseMoved(ask, now);
            ReadInvoice(ask, now);
        }

        internal static void RefuseMoved(CodeKeepAsk ask, Dictionary<string, object> now)
        {
            if (!string.Equals(CoRows.Col(now, "code"), ask.Old, StringComparison.Ordinal)
                || CoRows.Col(now, "vt").Trim() != ask.InvoiceType || CoRows.Col(now, "checker").Trim().Length > 0
                || CoRows.Col(now, "arby").Trim().Length > 0)
            {
                throw new BridgeException(409, "state_mismatch", "销售发票已被其他会话修改或复核，请重新读取后再修改单号");
            }
        }

        // 总账里引用原单号或新单号、往来明细没有回写的凭证：改号后会被当成本发票的凭证（或本发票的凭证认不出来）。
        static void RefuseOrphans(object conn, CodeKeepAsk ask)
        {
            if (!IsInvoice(ask))
            {
                return;
            }
            foreach (string code in new string[] { ask.Old, ask.Code })
            {
                try
                {
                    ArapVoucherDoc.NoOrphan(conn, new VoucherDoc { Flag = "AR", VType = ask.InvoiceType, Code = code });
                }
                catch (BridgeException ex)
                {
                    throw new BridgeException(ex.Status, ex.Code, "单号 " + code + "：" + ex.Message)
                        .WithField(FieldPath.Join(FieldPath.Side(true), ask.Spec[1]));
                }
            }
        }

        // 调用 U8 之前查一次；事务里带锁查一次（locked，锁住原单号的键范围到提交）；保存后再查一次。
        static void RefuseInvoice(object conn, CodeKeepAsk ask, bool locked)
        {
            if (!IsInvoice(ask))
            {
                return;
            }
            RefuseShape(ask);
            if (InReceivable(conn, ask, ask.Old, locked))
            {
                throw new BridgeException(409, "state_mismatch", "销售发票在应收往来明细里已有记录，不能改单号");
            }
        }

        internal static void RefuseShape(CodeKeepAsk ask)
        {
            if (ask.Red)
            {
                throw BridgeException.BadField(FieldPath.Join(FieldPath.Side(true), ask.Spec[1]), "红字销售发票不能改单号");
            }
            if (ask.Paid)
            {
                throw new BridgeException(409, "state_mismatch", "现结的销售发票不能改单号");
            }
        }

        // 新单号在往来明细里已是同类型发票的单号（如只在应收登记的发票）：改成它以后应收审核会混在一起。
        static void RefuseArTaken(object conn, CodeKeepAsk ask, bool locked)
        {
            if (IsInvoice(ask) && InReceivable(conn, ask, ask.Code, locked))
            {
                throw Taken(ask, "单号已在应收往来明细里使用：");
            }
        }

        static bool InReceivable(object conn, CodeKeepAsk ask, string code, bool locked)
        {
            return Rows.Scalar(conn, locked ? ArLockSql : ArSql, new object[] { ask.InvoiceType, code, ask.InvoiceType, code }) != null;
        }
    }
}
