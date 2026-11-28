namespace U8Co
{
    // 通用报表（UapEngine、UapAuth）调用的 U8 组件。报表组件的 GetSql 类型库写的是按引用，实测必须按值传（按引用传会坏），以实测为准。
    // 报表组件只登记本仓库点名的几族（只读账套已验证的四族与 W1 对账用到的几族）；其余 ClassName 由调用方按目录选，不逐个核对。
    internal static class SigTableUap
    {
        const string Run = UapReq.RunPath;

        static readonly string[] Families = new string[]
        {
            "IARep.ClsWtInfo", "SaleReport.ClsReportDaoConsignment", "U8CAReport.clsRptMxFin", "U8CAReport.clsRptMxOnp",
            "U8MReportShow.clsDataAccess", "USCASCReport.clsIaSubsidiaryRpt", "IARep.clsFCSumInfo", "U8CAReport.clsRptSumFin",
            "GLReportService.ClsKMMX", "gl_report.ClsRptDailyFund", "gl_report.ClsRptCashFlow", "gl_report.ClsRptCashFlowOn"
        };

        public static SigNeed[] Rows()
        {
            SigNeed[] head = new SigNeed[]
            {
                SigTable.NeedRow("uap", Run, UapEngine.FilterProgId, "FilterArgs", "get 0"),
                SigTable.NeedRow("uap", Run, UapEngine.FilterProgId, "OpenFilter", "callref 6 ref=4,5 measured"),
                SigTable.NeedRow("uap", Run, UapEngine.FilterProgId, "FilterList", "get 0"),
                SigTable.NeedRow("uap", Run, UapEngine.FilterProgId, "GetSQLWhere", "call 0"),
                SigTable.NeedRow("uap", Run, UapAuth.ColAuthProgId, "Init", "call 2 measured"),
                SigTable.NeedRow("uap", Run, UapAuth.ColAuthProgId, "GetAuthString", "call 1 measured")
            };
            SigNeed[] all = new SigNeed[head.Length + Families.Length];
            head.CopyTo(all, 0);
            for (int i = 0; i < Families.Length; i++)
            {
                all[head.Length + i] = SigTable.NeedRow("uap", Run, Families[i], "GetSql", "call 1 measured");
            }
            return all;
        }
    }
}
