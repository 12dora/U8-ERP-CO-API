namespace U8Co
{
    // 待检队列各阶段的派生表。列统一为 dt、id、lid、code、cCusCode、cVenCode、cDepCode、cInvCode、cWhCode、qty、done、
    // verified（编码列供过滤和数据权限）；qty > done 才算待办，由调用方过滤。全是常量，不含请求值。
    // 待报检与报检生单同条件（QmInsSrc）：蓝字已审核到货单的 bGsp=1、未报满（bInspect=0）、未关闭行；
    // 生产订单已审核（Status=3）、未关闭、QcFlag=1 的行。待检验：报检单行 BFLAG=0。
    // 待入库：检验单 BPUINFLAG / BPROINFLAG=0，来料的到货行未关闭、产品的生产订单行仍为审核状态（与检验单生入库单同条件）；
    // 合并检验的数量只合计还能入库的来源（与按来源生单同条件，StockGen.LoadQm、MfgGen.MergeLine）。
    internal static class ReportsPuInspectSql
    {
        const string ArrivalLines = "SELECT CONVERT(date, h.dDate) dt, h.ID id, s.Autoid lid, h.cCode code,"
            + " CONVERT(nvarchar(20), NULL) cCusCode, h.cVenCode cVenCode, h.cDepCode cDepCode, s.cInvCode cInvCode,"
            + " s.cWhCode cWhCode, ISNULL(s.iQuantity,0) qty, ISNULL(s.fInspectQuantity,0) done, 1 verified"
            + " FROM PU_ArrivalVouchs s JOIN PU_ArrivalVouch h ON h.ID=s.ID WHERE ISNULL(h.iBillType,0)=0"
            + " AND NULLIF(LTRIM(RTRIM(h.cverifier)), N'') IS NOT NULL AND NULLIF(LTRIM(RTRIM(h.ccloser)), N'') IS NULL"
            + " AND NULLIF(LTRIM(RTRIM(s.cbcloser)), N'') IS NULL AND s.bGsp=1 AND ISNULL(s.bInspect,0)=0";

        const string MoLines = "SELECT CONVERT(date, ISNULL(d.RelsDate, o.CreateDate)) dt, o.MoId id, d.MoDId lid, o.MoCode code,"
            + " CONVERT(nvarchar(20), NULL) cCusCode, CONVERT(nvarchar(20), NULL) cVenCode, d.MDeptCode cDepCode,"
            + " d.InvCode cInvCode, d.WhCode cWhCode, ISNULL(d.Qty,0) qty, ISNULL(d.DeclaredQty,0) done, 1 verified"
            + " FROM mom_orderdetail d JOIN mom_order o ON o.MoId=d.MoId"
            + " WHERE d.QcFlag=1 AND d.Status=3 AND NULLIF(LTRIM(RTRIM(d.CloseUser)), N'') IS NULL";

        // {0} 是报检单类型 QM01 / QM02。
        const string Requests = "SELECT CONVERT(date, h.DDATE) dt, h.ID id, b.AUTOID lid, h.CINSPECTCODE code,"
            + " h.CCUSCODE cCusCode, h.CVENCODE cVenCode, h.CDEPCODE cDepCode, b.CINVCODE cInvCode, b.CWHCODE cWhCode,"
            + " ISNULL(b.FQUANTITY,0) qty, ISNULL(b.FSUMCHECKQTY,0) done,"
            + " CASE WHEN NULLIF(LTRIM(RTRIM(h.CVERIFIER)), N'') IS NULL THEN 0 ELSE 1 END verified"
            + " FROM QMINSPECTVOUCHERS b JOIN QMINSPECTVOUCHER h ON h.ID=b.ID"
            + " WHERE h.CVOUCHTYPE='{0}' AND ISNULL(b.BFLAG,0)=0";

        const string CheckHead = "SELECT CONVERT(date, c.DDATE) dt, c.ID id, c.ID lid, c.CCHECKCODE code, c.CCUSCODE cCusCode,"
            + " c.CVENCODE cVenCode, c.CDEPCODE cDepCode, c.CINVCODE cInvCode, c.CWHCODE cWhCode,"
            + " CASE WHEN NULLIF(LTRIM(RTRIM(c.CVERIFIER)), N'') IS NULL THEN 0 ELSE 1 END verified";
        const string HeadQty = "ISNULL(c.FREGQUANTITY,0)+ISNULL(c.FCONQUANTIY,0)";
        const string HeadDone = "ISNULL(c.FSUMQUANTITY,0)";

        // 检验单待入库的数量列：普通检验单取表头，合并检验取合并明细 m 里还能入库的来源合计 g。
        const string CheckQty = ", CASE WHEN c.BMERGECHECKFLAG=1 THEN g.qty ELSE " + HeadQty + " END qty,"
            + " CASE WHEN c.BMERGECHECKFLAG=1 THEN g.done ELSE " + HeadDone + " END done FROM QMCHECKVOUCHER c"
            + " OUTER APPLY (SELECT SUM(ISNULL(m.FREGQUANTITY,0)+ISNULL(m.FCONQUANTIY,0)) qty,"
            + " SUM(ISNULL(m.FSUMQUANTITY,0)) done FROM QMMergeCheckDetail m";
        const string MergeLeft = " AND ISNULL(m.FREGQUANTITY,0)+ISNULL(m.FCONQUANTIY,0)>ISNULL(m.FSUMQUANTITY,0)) g";

        // 来料检验单须有还能入库的来源：普通检验单的到货行未关闭；合并检验看合并明细，各来源到货行未关闭。
        const string IncomingChecks = CheckHead + CheckQty
            + " JOIN PU_ArrivalVouchs s ON s.Autoid=m.SOURCEAUTOID WHERE m.ID=c.ID"
            + " AND NULLIF(LTRIM(RTRIM(s.cbcloser)), N'') IS NULL AND ISNULL(m.BPUINFLAG,0)=0" + MergeLeft
            + " WHERE c.CVOUCHTYPE='QM03' AND ISNULL(c.BPUINFLAG,0)=0"
            + " AND (ISNULL(c.BMERGECHECKFLAG,0)=0 AND NOT EXISTS (SELECT 1 FROM PU_ArrivalVouchs s"
            + " WHERE s.Autoid=c.SOURCEAUTOID AND NULLIF(LTRIM(RTRIM(s.cbcloser)), N'') IS NOT NULL)"
            + " OR c.BMERGECHECKFLAG=1 AND g.qty IS NOT NULL)";

        // 产品检验单须有还能入库的来源：普通检验单看表头来源行，合并检验看合并明细；生产订单行须为审核状态（3）。
        const string ProductChecks = CheckHead + CheckQty
            + " JOIN mom_orderdetail d ON d.MoDId=m.SOURCEAUTOID WHERE m.ID=c.ID AND d.Status=3 AND d.InvCode=c.CINVCODE"
            + " AND ISNULL(m.BPROINFLAG,0)=0" + MergeLeft
            + " WHERE c.CVOUCHTYPE='QM04' AND ISNULL(c.BPROINFLAG,0)=0"
            + " AND (ISNULL(c.BMERGECHECKFLAG,0)=0 AND EXISTS (SELECT 1 FROM mom_orderdetail d"
            + " WHERE d.MoDId=c.SOURCEAUTOID AND d.Status=3) OR c.BMERGECHECKFLAG=1 AND g.qty IS NOT NULL)";

        internal static string Lines(string kind, string stage)
        {
            bool product = kind == "product";
            if (stage == "declare")
            {
                return product ? MoLines : ArrivalLines;
            }
            if (stage == "check")
            {
                return Requests.Replace("{0}", product ? "QM02" : "QM01");
            }
            return product ? ProductChecks : IncomingChecks;
        }
    }
}
