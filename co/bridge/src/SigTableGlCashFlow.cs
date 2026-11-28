namespace U8Co
{
    // 现金流量录入（GlCashFlow）调用的 U8 组件。方法在 VoucherProvider 的非缺省接口 _IGlVoucherProvider 上，经 ComIface
    // 按接口调用，参数全按值（类型库写的是按引用，按引用传连接时 U8 报类型不匹配，以实测为准）。签名检查收集该类全部非事件接口的成员。
    // 集合的 _IXmlSerializable.Save 不登记：集合由 GetCashFlowColFromDB 返回，没有可创建的 ProgID，签名检查查不到它。
    internal static class SigTableGlCashFlow
    {
        public static SigNeed[] Rows()
        {
            const string Route = "/u8co/v1/gl/vouchers/cash_flow";
            return new SigNeed[]
            {
                SigTable.NeedRow("gl-cash-flow", Route, GlCashFlow.ProgId, "objLogin", "set 1 measured"),
                SigTable.NeedRow("gl-cash-flow", Route, GlCashFlow.ProgId, "GetCashFlowColFromDB", "call 6 tail=0 measured"),
                SigTable.NeedRow("gl-cash-flow", Route, GlCashFlow.ProgId, "SaveCashFlowColFromXml", "call 7 tail=0 measured"),
            };
        }
    }
}
