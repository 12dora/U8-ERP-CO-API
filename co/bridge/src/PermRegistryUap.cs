namespace U8Co
{
    // 通用报表 reports/uap/*（只读）。路由闸门只要求登录成功：目录、说明是 U8 元数据；
    // 每张报表的查询功能号与视图功能号由处理函数按 U8 报表引擎的规则逐张检查（UapAuth.Require，缺了 403 no_permission）。
    internal static partial class PermRegistry
    {
        static PermRule[] UapRules()
        {
            return new PermRule[]
            {
                new PermRule("report:" + UapReq.CatalogName, "通用报表目录", A(), null),
                new PermRule("report:" + UapReq.DescribeName, "通用报表说明", A(), null),
                new PermRule("report:" + UapReq.RunName, "通用报表", A(), null)
            };
        }
    }
}
