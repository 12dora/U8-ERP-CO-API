using System;
using System.Runtime.InteropServices;
using ComTypes = System.Runtime.InteropServices.ComTypes;

namespace U8Co
{
    // 只用来取对象缺省 IDispatch 的类型信息（GetTypeInfo）；后两个方法占位，保持虚表顺序。
    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("00020400-0000-0000-C000-000000000046")]
    internal interface IDispatchInfo
    {
        [PreserveSig]
        int GetTypeInfoCount(out uint count);

        [PreserveSig]
        int GetTypeInfo(uint index, uint lcid, out ComTypes.ITypeInfo info);

        [PreserveSig]
        int GetIDsOfNames(ref Guid riid, IntPtr names, uint count, uint lcid, IntPtr ids);

        [PreserveSig]
        int Invoke(int id, ref Guid riid, uint lcid, ushort flags, IntPtr pars, IntPtr result, IntPtr excep, IntPtr argErr);
    }

    // 经具名（非缺省）接口调用 COM 对象：VB6 的 Implements 接口在缺省 IDispatch 上看不到（如 U8CashFlow.VoucherProvider
    // 的 _IGlVoucherProvider），要按接口名从对象自己的类型库取 IID、QueryInterface，再走该接口的 IDispatch。
    // 参数一律按值传（按引用传 _Connection 时 U8 报 DISP_E_TYPEMISMATCH，实测）。对象值的属性赋值用 PUTREF（VB 的 Set）。
    // U8 抛出的错误是 COMException，消息取 EXCEPINFO 的说明文字。
    internal static class ComIface
    {
        internal const ushort Method = 1;
        internal const ushort PropGet = 2;
        internal const ushort PropPut = 4;
        internal const ushort PropPutRef = 8;

        public static object Call(object target, string iface, string method, object[] args)
        {
            return Run(target, iface, method, Method, args);
        }

        public static object Get(object target, string iface, string prop)
        {
            return Run(target, iface, prop, PropGet, new object[0]);
        }

        public static void Set(object target, string iface, string prop, object value)
        {
            bool obj = value != null && Marshal.IsComObject(value);
            Run(target, iface, prop, obj ? PropPutRef : PropPut, new object[] { value });
        }

        static object Run(object target, string iface, string name, ushort flags, object[] args)
        {
            if (target == null || !Marshal.IsComObject(target))
            {
                throw new BridgeException(500, "internal", "接口调用的目标不是 COM 对象");
            }
            IntPtr unk = IntPtr.Zero;
            IntPtr face = IntPtr.Zero;
            ComTypes.ITypeInfo info = null;
            try
            {
                Guid iid = ComIfaceFind.Iid(target, iface, out info);
                unk = Marshal.GetIUnknownForObject(target);
                face = Query(unk, iid, iface);
                ComIfaceDisp disp = new ComIfaceDisp(face, iface);
                int id = disp.Id(name, info);
                return disp.Invoke(id, flags, args);
            }
            finally
            {
                Release(face);
                Release(unk);
                ComUtil.ReleaseOne(info);
            }
        }

        static IntPtr Query(IntPtr unk, Guid iid, string name)
        {
            IntPtr face;
            int hr = Marshal.QueryInterface(unk, ref iid, out face);
            if (hr != 0 || face == IntPtr.Zero)
            {
                throw new BridgeException(500, "internal", "COM 对象不支持接口 " + name);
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

    // 目标对象 → 缺省类型信息 → 所在类型库 → 按名字找接口 → IID 与该接口的类型信息（调用方释放）。
    internal static class ComIfaceFind
    {
        public static Guid Iid(object target, string iface, out ComTypes.ITypeInfo info)
        {
            info = null;
            ComTypes.ITypeLib lib = Containing(target);
            if (lib == null)
            {
                throw new BridgeException(500, "internal", "COM 对象没有类型库，无法定位接口 " + iface);
            }
            try
            {
                int count = lib.GetTypeInfoCount();
                for (int i = 0; i < count; i++)
                {
                    string typeName;
                    string doc;
                    int ctx;
                    string help;
                    lib.GetDocumentation(i, out typeName, out doc, out ctx, out help);
                    if (string.Equals(typeName, iface, StringComparison.OrdinalIgnoreCase) && Open(lib, i, out info))
                    {
                        return Attr(info).guid;
                    }
                }
            }
            finally
            {
                ComUtil.ReleaseOne(lib);
            }
            throw new BridgeException(500, "internal", "类型库里没有接口 " + iface);
        }

        static ComTypes.ITypeLib Containing(object target)
        {
            IDispatchInfo disp = target as IDispatchInfo;
            if (disp == null)
            {
                return null;
            }
            ComTypes.ITypeInfo info = null;
            try
            {
                if (disp.GetTypeInfo(0, 0, out info) != 0 || info == null)
                {
                    return null;
                }
                ComTypes.ITypeLib lib;
                int index;
                info.GetContainingTypeLib(out lib, out index);
                return lib;
            }
            catch (COMException)
            {
                return null;
            }
            finally
            {
                ComUtil.ReleaseOne(info);
            }
        }

        // 同名但不是接口（例如 coclass）不算。
        static bool Open(ComTypes.ITypeLib lib, int index, out ComTypes.ITypeInfo info)
        {
            lib.GetTypeInfo(index, out info);
            ComTypes.TYPEKIND kind = Attr(info).typekind;
            if (kind == ComTypes.TYPEKIND.TKIND_INTERFACE || kind == ComTypes.TYPEKIND.TKIND_DISPATCH)
            {
                return true;
            }
            ComUtil.ReleaseOne(info);
            info = null;
            return false;
        }

        static ComTypes.TYPEATTR Attr(ComTypes.ITypeInfo info)
        {
            IntPtr ptr;
            info.GetTypeAttr(out ptr);
            try
            {
                return (ComTypes.TYPEATTR)Marshal.PtrToStructure(ptr, typeof(ComTypes.TYPEATTR));
            }
            finally
            {
                info.ReleaseTypeAttr(ptr);
            }
        }
    }
}
