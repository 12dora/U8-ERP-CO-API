"""修改、参照生单请求体（co_models_edit）的字段说明。各单据类型的细则在各自的接口页。"""

from __future__ import annotations

from u8co_api.co_gen_sources import GEN_SOURCE_TARGETS
from u8co_api.co_line_cap import SOURCES_MAX, VOUCHER_LINES_MAX

UPDATE_TYPE_HELP = (
    "要修改的单据类型，取值见枚举；生单来的类型不能新增行"
    "（发货单、退货单、销售发票、到货单、采购退货单、采购发票、订单/到货来源采购入库单、材料出库单、产成品入库单、来源为库存的销售出库单除外）"
)
UPDATE_HEAD_HELP = (
    "要改的表头，只改列出的字段。值为字符串、数字或布尔，不能填主键、单号、审核人；"
    "检验单的 items 是检验项目列表；扩展自定义项 chdefineN、改单号（销售出库单 ccode、发货单 cdlcode、销售发票 csbvcode）见接口页"
)
UPDATE_LINES_HELP = (
    f"明细变更，0 到 {VOUCHER_LINES_MAX} 行。op 为 add、update 或 delete；add 不带 line_id，update、delete 要有不重复的 line_id。"
    "各类型的行字段见接口页"
)

GENERATE_TYPE_HELP = "参照生单的目标类型，取值见枚举；各目标的来源和可填字段见接口页"
GENERATE_ID_HELP = "来源单据主键，随目标和 source_type 而定（如发货单取销售订单 ID）；多来源用 sources 或 source_ids"
GENERATE_SOURCE_HELP = "来源单据类型，省略时取该目标的缺省来源；各目标可选的来源见接口页"
GENERATE_HEAD_HELP = (
    "目标表头覆盖。值为字符串、数字或布尔，不能填主键、单号、审核人（参照发货单生成销售出库单可用 ccode 指定单号）；"
    "检验单的 items 是检验项目列表；各目标可填字段见接口页"
)
GENERATE_LINES_HELP = f"来源明细，1 到 {VOUCHER_LINES_MAX} 行；每行要有 source_line_id 和大于 0 的 quantity（参照限额领料单时负数是退料），其余键随目标类型，见接口页"
GENERATE_SOURCES_HELP = (
    f"参照多张来源单据，每项 {{id, lines}}，1 到 {SOURCES_MAX} 项；与 id、lines 互斥。"
    f"用于{'、'.join(target.title for target in GEN_SOURCE_TARGETS.values())}，各张须能合成一张单据，可用的来源和条件见接口页"
)
GENERATE_SOURCE_IDS_HELP = "来料、产品检验单合并检验：2 到 20 个报检单表体行 AUTOID，不重复；代替 id，lines 可省略"
GENERATE_MERGE_RULES_HELP = "合并检验的合并规则编码，一项，只与 source_ids 一起给，缺省 [\"0\"]；各来源这一项须相同"
GENERATE_CODE_TO_HEAD_HELP = (
    "只用于销售出库单：接收最终单号的表头扩展自定义项（chdefine1–chdefine99，1 到 99 个，不重复，不能同时在 head 里）；"
    "生成多张时各写自己的单号。列须是账套里有的文本列，放不下单号 409"
)
GENERATE_ALLOW_OVER_HELP = (
    "只用于参照发货单按行（lines）生成销售出库单：缺省 false，出库数量不能超过发货数量；"
    "true 时上限按库存选项 bOverDispOut 和存货的 fOutExcess 计算，超过上限 409"
)

# 销售报价单与调拨申请单只能整单关闭或打开；其余可关闭类型支持整单或按行。
CLOSE_TYPE_HELP = (
    "可关闭或打开的单据类型：销售订单、发货单、退货单、退货申请单、销售报价单（仅整单）、"
    "采购订单、到货单、采购退货单、请购单、领料申请单、调拨申请单（仅整单）、"
    "生产订单（id 为 MoId，line_ids 为 MoDId）"
)
