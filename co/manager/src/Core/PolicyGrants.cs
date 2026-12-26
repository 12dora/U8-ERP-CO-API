using System.Collections.Generic;

namespace U8CoManager
{
    /// <summary>放行规则与放行表勾选之间的换算，纯函数。</summary>
    public static class PolicyGrants
    {
        public static bool Everything(ICollection<Grant> granted)
        {
            return granted.Contains(new Grant(Grant.Any, Grant.Any));
        }

        public static bool Allows(ICollection<Grant> granted, string type, string op)
        {
            return granted.Contains(new Grant(type, op)) || granted.Contains(new Grant(type, Grant.Any))
                || granted.Contains(new Grant(Grant.Any, op)) || Everything(granted);
        }

        /// <summary>
        /// 把勾选写成规则。原来就有的通配（某种单据的全部操作、全部单据的某项操作）在所含内容仍然全部勾选时保留，
        /// 否则逐项写明；不增加新的通配，以后新增的单据和操作不会自动放行。
        /// </summary>
        public static List<Grant> Collect(ICollection<Grant> before, IEnumerable<PolicyType> types, ICollection<Grant> chosen)
        {
            List<PolicyType> all = new List<PolicyType>(types);
            List<Grant> kept = new List<Grant>();
            foreach (Grant grant in before)
            {
                bool wide = (grant.Type == Grant.Any) != (grant.Op == Grant.Any);
                if (wide && Covers(grant, all, chosen))
                {
                    kept.Add(grant);
                }
            }
            HashSet<Grant> wildcards = new HashSet<Grant>(kept);
            foreach (PolicyType type in all)
            {
                foreach (string op in type.Ops)
                {
                    if (chosen.Contains(new Grant(type.Code, op)) && !Allows(wildcards, type.Code, op))
                    {
                        kept.Add(new Grant(type.Code, op));
                    }
                }
            }
            return kept;
        }

        static bool Covers(Grant wide, List<PolicyType> types, ICollection<Grant> chosen)
        {
            foreach (PolicyType type in types)
            {
                if (wide.Type != Grant.Any && wide.Type != type.Code)
                {
                    continue;
                }
                foreach (string op in type.Ops)
                {
                    if ((wide.Op == Grant.Any || wide.Op == op) && !chosen.Contains(new Grant(type.Code, op)))
                    {
                        return false;
                    }
                }
            }
            return true;
        }

        /// <summary>表格里的一句话：放行了哪些单据。</summary>
        public static string Summary(PolicyView view, PolicyAccount account)
        {
            const int Shown = 3;
            if (Everything(account.Allow))
            {
                return "全部写入";
            }
            List<string> names = new List<string>();
            foreach (PolicyGroup group in PolicyCatalog.Build(view, account.Allow))
            {
                foreach (PolicyType type in group.Types)
                {
                    if (System.Array.Exists(type.Ops, delegate(string op) { return Allows(account.Allow, type.Code, op); }))
                    {
                        names.Add(type.Label);
                    }
                }
            }
            if (names.Count == 0)
            {
                return "不允许写入";
            }
            string text = string.Join(Texts.Separator, names.GetRange(0, System.Math.Min(Shown, names.Count)).ToArray());
            return names.Count > Shown ? text + "等 " + names.Count + " 种" : text;
        }
    }
}
