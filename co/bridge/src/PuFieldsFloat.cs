using System.Collections.Generic;

namespace U8Co
{
    internal static partial class PuFields
    {
        // 参照来源的浮动换算（iGroupType=2）行：件数、换算率一致地写进 line。line 上已有件数（调用方给的）时换算率 = 本次数量 ÷ 件数；
        // 没有时件数按来源行的件数与数量之比折算，换算率 = 来源数量 ÷ 来源件数。来源没有件数时不写。之后由 FloatRate / ApplyUnit 取用。
        internal static void FillFloat(Dictionary<string, string> line, decimal qty, decimal sourceQty, decimal sourceNum)
        {
            decimal num = sourceNum;
            decimal per = sourceQty;
            if (Has(line, "inum"))
            {
                num = PuInv.Num(Get(line, "inum"));
                per = qty;
            }
            else if (num > 0m && per > 0m)
            {
                line["inum"] = PuCalc.Qty6(qty * num / per);
            }
            if (num > 0m && per > 0m)
            {
                line["iinvexchrate"] = PuCalc.Qty6(per / num);
            }
        }
    }
}
