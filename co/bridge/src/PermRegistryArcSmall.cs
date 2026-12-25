using System.Collections.Generic;

namespace U8Co
{
    // 发运方式、付款条件、单据类型与收发类别对照、仓库存货对照、存货货位对照的读取和写入权限。
    // 功能 id 见 U8 的档案组件（SrvTrans 的按档案取功能号）和 UFMeta..AA_FormButtonAuths；查询、编辑任一可读，写入用编辑 id。
    // 仓库存货对照按仓库、存货的记录权限过滤；存货货位对照按存货过滤，货位不过滤（同货位档案）。
    internal static partial class PermRegistry
    {
        static PermRule[] ArchiveSmallRules()
        {
            List<PermRule> list = new List<PermRule>();
            PermObj[] none = new PermObj[0];
            AddArchive(list, ArcKindRwMore.Shipping, "发运方式", A("AS006Q", "AS006"), none);
            AddArchive(list, ArcKindRwMore.PayCondition, "付款条件", A("AS003Q", "AS003"), none);
            AddArchive(list, ArcKindRwMore.VoucherRd, "单据类型与收发类别对照", A("AS1205Q", "AS1205E"), none);
            list.Add(Arc(ArcKindRwMore.WhInv, "仓库存货对照", A("AS120202", "AS120201"),
                new PermObj[] { PermObj.H(PermObj.Warehouse, "cWhCode"), PermObj.H(PermObj.Inventory, "cInvCode") }));
            AddArchive(list, ArcKindRwMore.InvPos, "存货货位对照", A("AS120302", "AS120301"),
                new PermObj[] { PermObj.H(PermObj.Inventory, "cInvCode") });
            return list.ToArray();
        }

        // auths 依次是查询、编辑。
        static void AddArchive(List<PermRule> list, string name, string title, string[] auths, PermObj[] objs)
        {
            list.Add(Arc(name, title, auths, objs));
            string[] edit = A(auths[auths.Length - 1]);
            list.Add(WriteRule(name, "create", title + "新增", edit, objs));
            if (!ArcKind.Find(name).NoUpdate)
            {
                list.Add(WriteRule(name, "update", title + "修改", edit, objs));
            }
            list.Add(WriteRule(name, "delete", title + "删除", edit, objs));
        }
    }
}
