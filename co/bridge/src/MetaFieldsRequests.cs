using System.Collections.Generic;

namespace U8Co
{
    // 不带单据类型的两条读路由在 Requests.ApplyExtra 里的登录前校验：幂等结果查询（IdemGet）、字段说明（MetaFieldsReq）；
    // 另定显示模板结构（MetaView）、兼容性自检的登录子系统。
    // 字段表在 RequestsSpecs 的 ExtraSpecs。
    internal static partial class Requests
    {
        // 处理了返回 true。
        static bool ApplyMetaRead(Dictionary<string, object> body, WorkItem item, string path)
        {
            // 幂等结果查询：校验 route、幂等键、caller，登录子系统按原请求。
            if (path == IdemGet.Path)
            {
                item.SubId = IdemGet.SubOf(IdemGet.Parse(body).Route);
                return true;
            }
            // 幂等台账查询：校验键、caller、必填的 route，登录子系统 AS。
            if (IdemStatus.Apply(body, item, path))
            {
                return true;
            }
            // 字段说明：校验 type / archive / gl、op、source，登录子系统 AS。
            if (path == MetaFieldsReq.Path)
            {
                MetaFieldsReq.Parse(body);
                item.SubId = MetaFieldsReq.Sub;
                return true;
            }
            // 显示模板结构（MetaView）：type 已按单据类型校验，登录子系统同字段说明 AS。
            if (path == MetaView.Path)
            {
                item.SubId = MetaFieldsReq.Sub;
                return true;
            }
            // 单据画像：校验 route、date_from、date_to、exclude_ids，登录子系统 SA。
            if (path == SaleParityProfileRoute.Path)
            {
                SaleParityProfileRoute.Parse(body);
                item.SubId = SaleParityProfileRoute.Sub;
                return true;
            }
            // 兼容性自检：没有额外字段，登录子系统 AS。
            if (path == CompatRoute.CheckPath)
            {
                item.SubId = CompatRoute.Sub;
                return true;
            }
            return false;
        }
    }
}
