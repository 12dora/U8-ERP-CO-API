using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using ComTypes = System.Runtime.InteropServices.ComTypes;

namespace U8Co
{
    // 只用来取对象缺省 IDispatch 的类型信息（GetTypeInfo）；后两个方法占位，保持虚表顺序。
    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("00020400-0000-0000-C000-000000000046")]
    internal interface IDispatchRaw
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

    // 步骤里的 iface（接口名）和 typelib（类型库路径，仅在对象自己给不出类型库时用）。
    internal sealed class IfaceSpec
    {
        public string Name;
        public string TypeLib;

        // 没有 iface 返回 null；有 typelib 没有 iface、名字或路径形式不对都按 400 拒绝。
        public static IfaceSpec From(Dictionary<string, object> step)
        {
            string name = StepIo.Opt(step, "iface");
            string lib = StepIo.Opt(step, "typelib");
            if (name == null)
            {
                if (lib != null)
                {
                    throw new BridgeException(400, "bad_request", "typelib 需要 iface");
                }
                return null;
            }
            if (!ProbeRun.Ident(name))
            {
                throw new BridgeException(400, "bad_request", "接口名无效");
            }
            if (lib != null && !LibPath(lib))
            {
                throw new BridgeException(400, "bad_request", "typelib 路径无效");
            }
            IfaceSpec spec = new IfaceSpec();
            spec.Name = name;
            spec.TypeLib = lib;
            return spec;
        }

        // 盘符绝对路径，不含 ..，扩展名只收类型库常见的几种。
        static bool LibPath(string path)
        {
            if (path.Length < 4 || path.Length > 260 || path.IndexOf("..", StringComparison.Ordinal) >= 0)
            {
                return false;
            }
            return CleanChars(path) && Drive(path) && LibExt(Path.GetExtension(path));
        }

        static bool CleanChars(string path)
        {
            return path.IndexOfAny(Path.GetInvalidPathChars()) < 0
                && path.IndexOfAny(new char[] { '*', '?', '<', '>', '|', '"' }) < 0;
        }

        static bool Drive(string path)
        {
            return char.IsLetter(path[0]) && path[1] == ':' && (path[2] == '\\' || path[2] == '/');
        }

        static bool LibExt(string ext)
        {
            string[] allowed = new string[] { ".dll", ".tlb", ".ocx", ".olb", ".exe" };
            return Array.IndexOf(allowed, ext.ToLowerInvariant()) >= 0;
        }
    }

    // 找到的接口：IID 和它的类型信息（缺名字时回退用）。
    internal sealed class IfaceInfo : IDisposable
    {
        public Guid Iid;
        public ComTypes.ITypeInfo Info;

        public void Dispose()
        {
            ComTypes.ITypeInfo info = Info;
            Info = null;
            ComUtil.ReleaseOne(info);
        }
    }

    // 目标对象 → 缺省类型信息 → 所在类型库 → 按名字找接口 → IID。拿不到时用步骤给的 typelib 路径。
    internal static class IfaceFind
    {
        const int RegKindNone = 2;

        [DllImport("oleaut32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
        static extern int LoadTypeLibEx(string file, int regKind, out ComTypes.ITypeLib lib);

        public static IfaceInfo Find(object target, IfaceSpec spec)
        {
            ComTypes.ITypeLib own = Containing(target);
            IfaceInfo found = null;
            try
            {
                if (own != null)
                {
                    found = In(own, spec.Name);
                }
                if (found == null && spec.TypeLib != null)
                {
                    found = FromFile(spec);
                }
            }
            finally
            {
                ComUtil.ReleaseOne(own);
            }
            if (found == null)
            {
                throw new BridgeException(400, "bad_request", "找不到接口 " + spec.Name);
            }
            return found;
        }

        static IfaceInfo FromFile(IfaceSpec spec)
        {
            ComTypes.ITypeLib lib;
            int hr = LoadTypeLibEx(spec.TypeLib, RegKindNone, out lib);
            if (hr != 0 || lib == null)
            {
                throw new COMException("无法载入类型库", hr);
            }
            try
            {
                return In(lib, spec.Name);
            }
            finally
            {
                ComUtil.ReleaseOne(lib);
            }
        }

        static ComTypes.ITypeLib Containing(object target)
        {
            IDispatchRaw disp = target as IDispatchRaw;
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

        static IfaceInfo In(ComTypes.ITypeLib lib, string name)
        {
            int count = lib.GetTypeInfoCount();
            for (int i = 0; i < count; i++)
            {
                string typeName;
                string doc;
                int ctx;
                string help;
                lib.GetDocumentation(i, out typeName, out doc, out ctx, out help);
                if (string.Equals(typeName, name, StringComparison.OrdinalIgnoreCase))
                {
                    return Open(lib, i);
                }
            }
            return null;
        }

        // 同名但不是接口（例如 coclass）按没找到处理。
        static IfaceInfo Open(ComTypes.ITypeLib lib, int index)
        {
            ComTypes.ITypeInfo info;
            lib.GetTypeInfo(index, out info);
            ComTypes.TYPEATTR attr = Attr(info);
            bool face = attr.typekind == ComTypes.TYPEKIND.TKIND_INTERFACE || attr.typekind == ComTypes.TYPEKIND.TKIND_DISPATCH;
            if (!face)
            {
                ComUtil.ReleaseOne(info);
                return null;
            }
            IfaceInfo result = new IfaceInfo();
            result.Iid = attr.guid;
            result.Info = info;
            return result;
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
