using System;
using System.Runtime.InteropServices;

namespace U8Co
{
    // 经具名（非缺省）接口调用：VB6 的 Implements 接口在缺省 IDispatch 上看不到，只能查询该接口再走它的 IDispatch。
    internal static class ProbeIface
    {
        const ushort DispatchMethod = 1;
        const ushort DispatchGet = 2;
        const ushort DispatchPut = 4;
        const ushort DispatchPutRef = 8;

        public static object Call(object target, IfaceSpec spec, string method, object[] args, int[] refs)
        {
            return Run(target, spec, method, DispatchMethod, args, refs);
        }

        public static object Get(object target, IfaceSpec spec, string prop)
        {
            return Run(target, spec, prop, DispatchGet, new object[0], null);
        }

        // 对象值用 PROPERTYPUTREF（VB 的 Set 语句），其余用 PROPERTYPUT。
        public static void Set(object target, IfaceSpec spec, string prop, object value)
        {
            bool obj = value != null && Marshal.IsComObject(value);
            Run(target, spec, prop, obj ? DispatchPutRef : DispatchPut, new object[] { value }, null);
        }

        static object Run(object target, IfaceSpec spec, string name, ushort flags, object[] args, int[] refs)
        {
            if (target == null || !Marshal.IsComObject(target))
            {
                throw new BridgeException(400, "bad_request", "目标不是 COM 对象");
            }
            bool put = flags == DispatchPut || flags == DispatchPutRef;
            IntPtr unk = IntPtr.Zero;
            IntPtr face = IntPtr.Zero;
            using (IfaceInfo info = IfaceFind.Find(target, spec))
            {
                try
                {
                    unk = Marshal.GetIUnknownForObject(target);
                    face = Query(unk, info.Iid, spec.Name);
                    IfaceDisp disp = new IfaceDisp(face, spec.Name);
                    int id = disp.Id(name, info.Info);
                    return disp.Invoke(id, flags, args, refs, put);
                }
                finally
                {
                    Release(face);
                    Release(unk);
                }
            }
        }

        static IntPtr Query(IntPtr unk, Guid iid, string name)
        {
            IntPtr face;
            int hr = Marshal.QueryInterface(unk, ref iid, out face);
            if (hr != 0 || face == IntPtr.Zero)
            {
                throw new COMException("对象不支持接口 " + name + "（QueryInterface 失败）", hr);
            }
            return face;
        }

        static void Release(IntPtr ptr)
        {
            if (ptr != IntPtr.Zero)
            {
                Marshal.Release(ptr);
            }
        }
    }
}
