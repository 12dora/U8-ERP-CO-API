namespace U8Co
{
    // U8 EAI 分发表（EAI\XML\Operation\Distribute.xml）按根标签转给的组件。桥不直接创建它们，只要求已注册，
    // 组件清单（兼容性自检 components 一节）随之记下它们的文件。
    internal static class SigTableEai
    {
        public static SigNeed[] Rows()
        {
            const string Archives = "/u8co/v1/archives/create,/u8co/v1/archives/delete";
            const string Create = "/u8co/v1/archives/create";
            return new SigNeed[]
            {
                SigTable.NeedRow("eai-target", "/u8co/v1/vouchers/create", "EaiStoreInOut.clsInOut", "", "create 0"),
                SigTable.NeedRow("eai-target", Archives, "EAIFaCards.clsFaCards", "", "create 0"),
                SigTable.NeedRow("eai-target", Create, "U8EQEAI.clsEQEAI", "", "create 0"),
                SigTable.NeedRow("eai-target", Create, "VencontactSrvEAI.clsCRMEAI", "", "create 0"),
                SigTable.NeedRow("eai-target", Create, "U8PzInsert.ICurrencyRate", "", "create 0"),
            };
        }
    }
}
