using System;
using System.Runtime.InteropServices;
using ComTypes = System.Runtime.InteropServices.ComTypes;

namespace U8Co
{
    // 直接按接口指针的虚表调用 IDispatch::GetIDsOfNames / Invoke（ComIface 用）。
    // 不能把指针转成 RCW 再转 IDispatch：RCW 按对象身份缓存，转换会查回缺省 IDispatch，调用又落回缺省接口。
    internal sealed class ComIfaceDisp
    {
        const uint Lcid = 0x0409;
        const int SlotGetIds = 5;
        const int SlotInvoke = 6;
        const int ExceptionHr = unchecked((int)0x80020009);
        const int TypeMismatchHr = unchecked((int)0x80020005);
        const int NotOptionalHr = unchecked((int)0x8002000F);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate int IdsFn(IntPtr self, ref Guid riid, ref IntPtr name, uint count, uint lcid, out int id);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate int InvokeFn(IntPtr self, int id, ref Guid riid, uint lcid, ushort flags,
            ref ComTypes.DISPPARAMS pars, IntPtr result, IntPtr excep, out uint argErr);

        readonly IntPtr _self;
        readonly IdsFn _ids;
        readonly InvokeFn _invoke;
        readonly string _iface;

        public ComIfaceDisp(IntPtr self, string iface)
        {
            _self = self;
            _iface = iface;
            IntPtr vtbl = Marshal.ReadIntPtr(self);
            _ids = (IdsFn)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(vtbl, SlotGetIds * IntPtr.Size), typeof(IdsFn));
            _invoke = (InvokeFn)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(vtbl, SlotInvoke * IntPtr.Size), typeof(InvokeFn));
        }

        // 先问接口指针自己；它不认时用接口的类型信息按名字取 DISPID。
        public int Id(string name, ComTypes.ITypeInfo info)
        {
            IntPtr text = Marshal.StringToCoTaskMemUni(name);
            try
            {
                IntPtr slot = text;
                Guid nil = Guid.Empty;
                int id;
                if (_ids(_self, ref nil, ref slot, 1, Lcid, out id) == 0)
                {
                    return id;
                }
            }
            finally
            {
                Marshal.FreeCoTaskMem(text);
            }
            int[] ids = new int[1];
            try
            {
                info.GetIDsOfNames(new string[] { name }, 1, ids);
                return ids[0];
            }
            catch (COMException)
            {
                throw new BridgeException(500, "internal", "接口 " + _iface + " 没有成员 " + name);
            }
        }

        public object Invoke(int id, ushort flags, object[] args)
        {
            bool put = flags == ComIface.PropPut || flags == ComIface.PropPutRef;
            using (ComIfaceArgs pack = ComIfaceArgs.Pack(args, put))
            {
                ComTypes.DISPPARAMS pars = pack.Params();
                IntPtr result = ComIfaceArgs.Alloc(1);
                int size = Marshal.SizeOf(typeof(ComTypes.EXCEPINFO));
                IntPtr excep = Marshal.AllocHGlobal(size);
                ComIfaceArgs.Zero(excep, size);
                try
                {
                    Guid nil = Guid.Empty;
                    uint argErr;
                    int hr = _invoke(_self, id, ref nil, Lcid, flags, ref pars, result, excep, out argErr);
                    if (hr < 0)
                    {
                        throw Fault(hr, excep, argErr, args.Length);
                    }
                    return Marshal.GetObjectForNativeVariant(result);
                }
                finally
                {
                    Marshal.DestroyStructure(excep, typeof(ComTypes.EXCEPINFO));
                    Marshal.FreeHGlobal(excep);
                    ComIfaceArgs.Free(result);
                }
            }
        }

        // 与 CLR 对 DISP_E_EXCEPTION 的处理一致：说明文字取 EXCEPINFO，错误码取 scode。
        static Exception Fault(int hr, IntPtr excep, uint argErr, int count)
        {
            if (hr == ExceptionHr)
            {
                ComTypes.EXCEPINFO info = (ComTypes.EXCEPINFO)Marshal.PtrToStructure(excep, typeof(ComTypes.EXCEPINFO));
                int code = info.scode != 0 ? info.scode : hr;
                string text = info.bstrDescription;
                if (text == null || text.Length == 0)
                {
                    text = Marshal.GetExceptionForHR(code).Message;
                }
                return new COMException(text, code);
            }
            string message = Marshal.GetExceptionForHR(hr).Message;
            if ((hr == TypeMismatchHr || hr == NotOptionalHr) && argErr < (uint)count)
            {
                // argErr 是 rgvarg 里的位置（倒序），换算成调用方参数序号（从 0 起）。
                message += "（参数序号 " + (count - 1 - (int)argErr).ToString() + "）";
            }
            return new COMException(message, hr);
        }
    }

    // 一次调用的 VARIANT 参数数组，全部按值（DISPPARAMS 里按参数倒序排）。属性赋值时带命名参数 DISPID_PROPERTYPUT。
    internal sealed class ComIfaceArgs : IDisposable
    {
        const int PropertyPut = -3;
        internal static readonly int VarSize = 8 + 2 * IntPtr.Size;

        [DllImport("oleaut32.dll", PreserveSig = true)]
        static extern int VariantClear(IntPtr variant);

        readonly int _count;
        readonly IntPtr _vars;
        IntPtr _named;

        ComIfaceArgs(int count)
        {
            _count = count;
            _vars = Alloc(Math.Max(1, count));
        }

        public static ComIfaceArgs Pack(object[] args, bool put)
        {
            ComIfaceArgs pack = new ComIfaceArgs(args.Length);
            try
            {
                for (int i = 0; i < args.Length; i++)
                {
                    Marshal.GetNativeVariantForObject(args[i], pack.Slot(i));
                }
                if (put)
                {
                    pack._named = Marshal.AllocHGlobal(4);
                    Marshal.WriteInt32(pack._named, PropertyPut);
                }
            }
            catch
            {
                pack.Dispose();
                throw;
            }
            return pack;
        }

        public ComTypes.DISPPARAMS Params()
        {
            ComTypes.DISPPARAMS dp = new ComTypes.DISPPARAMS();
            dp.rgvarg = _count == 0 ? IntPtr.Zero : _vars;
            dp.cArgs = _count;
            dp.rgdispidNamedArgs = _named;
            dp.cNamedArgs = _named == IntPtr.Zero ? 0 : 1;
            return dp;
        }

        // 自检用：读回第 index 个参数（按调用方顺序）。
        internal object Read(int index)
        {
            return Marshal.GetObjectForNativeVariant(Slot(index));
        }

        internal short TypeAt(int index)
        {
            return Marshal.ReadInt16(Slot(index));
        }

        public void Dispose()
        {
            for (int i = 0; i < _count; i++)
            {
                VariantClear(Slot(i));
            }
            if (_named != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(_named);
                _named = IntPtr.Zero;
            }
            Marshal.FreeHGlobal(_vars);
        }

        // args[index] 在 rgvarg 里的位置：倒序。
        IntPtr Slot(int index)
        {
            return new IntPtr(_vars.ToInt64() + (long)(_count - 1 - index) * VarSize);
        }

        internal static IntPtr Alloc(int variants)
        {
            int size = variants * VarSize;
            IntPtr mem = Marshal.AllocHGlobal(size);
            Zero(mem, size);
            return mem;
        }

        internal static void Free(IntPtr variant)
        {
            if (variant == IntPtr.Zero)
            {
                return;
            }
            VariantClear(variant);
            Marshal.FreeHGlobal(variant);
        }

        internal static void Zero(IntPtr mem, int size)
        {
            for (int off = 0; off < size; off++)
            {
                Marshal.WriteByte(mem, off, 0);
            }
        }
    }
}
