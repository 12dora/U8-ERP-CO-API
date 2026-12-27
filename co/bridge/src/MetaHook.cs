using System;
using System.Collections.Generic;

namespace U8Co
{
    // meta 路由的 features 扩展点：由签名自检等模块填充；此处只返回当前可公开的摘要。
    // signatures：COM 签名自检报告（按功能分组，见 SigReport）；自检未完成时只有 {"summary":"pending"}。
    // compat：兼容性自检的 {"summary":…}（CompatState）。
    internal static class MetaHook
    {
        internal static Dictionary<string, object> MetaFeatures()
        {
            Dictionary<string, object> features = new Dictionary<string, object>();
            try
            {
                features["signatures"] = SigCheck.MetaView();
            }
            catch (Exception)
            {
                Dictionary<string, object> fallback = new Dictionary<string, object>();
                fallback["summary"] = "unknown";
                features["signatures"] = fallback;
            }
            // compat：兼容性自检的 summary（明细见 compat/status）。
            features["compat"] = CompatState.MetaView();
            // mobile_push：config.json 的 mobilePush 实际生效值（审批时是否推送 U8 移动审批）。
            features["mobile_push"] = U8Resolve.MobilePush;
            // clean_orphan_tasks：config.json 的 cleanOrphanTasks（审批流操作后清理 QM 终审插件留下的孤儿任务）。
            features["clean_orphan_tasks"] = TaskOrphans.Enabled;
            // replicated_writes：config.json 的 enableReplicatedWrites（第二级写入总开关，缺省关闭）。
            features["replicated_writes"] = TestAccountGate.Enabled;
            // compose：组合写入上限、自阻塞阈值与登记 / 排除清单（ComposeRegistry）。
            features["compose"] = ComposeRegistry.MetaView(
                ComposeConfig.MaxSteps, ComposeConfig.MaxMs, ComposeConfig.SelfBlockMs);
            // 销售发票能力：由 config.json 的 allowMixedReturnInvoices 控制（缺省 false）。
            features["sale_invoice_mixed_return"] = SaleGen.MixedReturnEnabled;
            features["sale_invoice_red_sources"] = SaleGen.MixedReturnEnabled;
            // 发货单可用 sources 参照多张销售订单（GenSourceTargets），供调用方判断桥是否支持。
            features["dispatch_multi_source"] = GenSources.Find("dispatch") != null;
            // 单据表体行数上限：config.json 的 maxLines 实际生效值（缺省 500，LineCap）。
            features["max_lines"] = LineCap.MaxLines;
            return features;
        }
    }
}
