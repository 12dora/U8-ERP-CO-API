using System.Collections.Generic;

namespace U8Co
{
    // 显示模板的两条读路由：按显示模板读取单据（VoucherView）、显示模板结构（MetaView，不需要单据）。
    // 另有幂等台账查询（IdemStatus），也是读路由（放在这里免得 Dispatch.cs 超过 500 行）。
    internal static partial class Dispatch
    {
        static void AddViews(Dictionary<string, Handler> map)
        {
            map.Add(VoucherView.Path, VoucherView.Handle);
            map.Add(MetaView.Path, MetaView.Handle);
            map.Add(IdemStatus.Path, IdemStatus.Run);
        }
    }
}
