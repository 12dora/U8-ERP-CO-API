namespace U8Co
{
    // 非五项核算设置的存货核算前向组件（IaU8Engine、IaU8Close）：
    // U8IAAutoAcc.clsCostCalculate（记账）、U8IARollup.clsCostCalculate（期末处理）、
    // U8IARPASrv.clsProductFacade（月末结账）。实参个数与按引用下标对照类型库（U8IAAutoAcc / U8IARollup / U8IARPASrv）。
    internal static class SigTableIa
    {
        public static SigNeed[] Rows()
        {
            string post = IaReq.PostPath;
            string pe = IaReq.PeriodEndPath;
            string close = PeriodCloseReq.Path;
            return new SigNeed[]
            {
                SigTable.NeedRow("ia-u8-engine", post, IaU8Engine.AutoAccProgId, "Initialize", "callref 8 ref=0,1,2,3,4,5 tail=0"),
                SigTable.NeedRow("ia-u8-engine", post, IaU8Engine.AutoAccProgId, "Calculate", "callref 6 ref=3 tail=0"),
                SigTable.NeedRow("ia-u8-engine", pe, IaU8Engine.RollupProgId, "Initialize", "callref 9 ref=0,1,3,4,5 tail=1"),
                SigTable.NeedRow("ia-u8-engine", pe, IaU8Engine.RollupProgId, "Calculate", "callref 4 ref=3 tail=0"),
                SigTable.NeedRow("ia-u8-close", close, IaU8Close.RpaProgId, "RPAExecute", "callref 3 ref=0,1,2 tail=0"),
                SigTable.NeedRow("ia-u8-close", close, IaU8Close.RpaProgId, "DoActionT10", "callref 4 ref=0 tail=0"),
            };
        }
    }
}
