using System.Collections.Generic;

namespace U8Co
{
    // 红字采购发票：参照红字采购入库单（RdRecord01.bredvouch=1）生成，同 PurBillVouch / PurBillVouchs，表头 bNegative=1，
    // 行数量、金额为负。与蓝字同一 CO 单据类型（vt 4，purbill / ppurbill），只是 Init 的 bPositive 不同（见下面的开关）。
    // U8 回写入库行 iSumBillQuantity（账套数据里红字入库行开票后为负，与发票行数量相等），提交前核对它按本次负数量移动。
    // 删除、复核、取消复核、修改沿用蓝字路径（PuInvDel / PuInvReview / PuEditMoreInv），只把 Init 的 bPositive 按 bNegative 换掉，修改另按符号 −1 写数量。
    internal static partial class PuInv
    {
        // ===== 可调整：红字采购发票 Init，只改这一块 =====
        // 生单 Init(4, login, conn, info, bPositive, purbill|ppurbill, "普通采购", 0, "", pt) 的 bPositive。
        internal const bool RedGenPositive = false;
        // 红字发票（bNegative=1）删除、复核、取消复核的 Init bPositive。
        internal const bool RedOpPositive = false;
        // ===== 可调整块结束 =====

        const string RedBillSql = "select convert(varchar(5), isnull(bNegative,0)) from PurBillVouch where PBVID=?";

        // 删除、复核用的 Init bPositive：红字发票（bNegative=1）用 RedOpPositive，其余 true。
        // 表头 bNegative=0 而行数量为负的混合发票仍按蓝字打开。
        internal static bool PositiveOf(object conn, int pbvid)
        {
            string flag = Rows.Scalar(conn, RedBillSql, new object[] { pbvid });
            if (flag != null && flag.Trim() == "1")
            {
                return RedOpPositive;
            }
            return true;
        }

        // 红字发票表头：bNegative=True（布尔按 U8 格式）。其余表头同蓝字 StampHead。
        static void MarkRedHead(object dom)
        {
            StockDom.SetHeadValue(dom, "bnegative", "True");
        }
    }
}
