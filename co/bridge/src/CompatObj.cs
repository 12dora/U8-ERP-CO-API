using System.Collections.Generic;

namespace U8Co
{
    // 探测中库里的一个对象：被监控的（Parts 有值），或它们逐层依赖的视图、过程、函数。
    internal sealed class CompatObj
    {
        public string Name;
        public string Kind;
        // 被监控的对象的内容；只是被依赖的为 null。
        public CompatParts Parts;
        // 定义的摘要（CompatDbProbe.BodyText），表没有；还没读到为 null。
        public string Hash;
        // 直接引用的视图、过程、函数。
        public readonly List<CompatObj> Uses = new List<CompatObj>();

        public bool IsModule
        {
            get { return Kind != "table"; }
        }

        // 逐层依赖的视图、过程、函数（不含自己）：dbo.<对象名> → 定义的摘要。自己的定义没变，底下的变了，结果一样会变。
        // 表不列：U8 的过程会删建工作表。
        public Dictionary<string, object> Closure()
        {
            Dictionary<string, object> map = new Dictionary<string, object>(CompatNames.Comparer);
            Stack<CompatObj> open = new Stack<CompatObj>();
            open.Push(this);
            while (open.Count > 0)
            {
                foreach (CompatObj use in open.Pop().Uses)
                {
                    string key = "dbo." + use.Name;
                    if (use != this && !map.ContainsKey(key))
                    {
                        map[key] = use.Hash;
                        open.Push(use);
                    }
                }
            }
            return map;
        }
    }
}
