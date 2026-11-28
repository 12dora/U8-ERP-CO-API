using System;
using System.Runtime.InteropServices;
using ComTypes = System.Runtime.InteropServices.ComTypes;

namespace U8Co
{
    // 一次调用的 VARIANT 参数数组（DISPPARAMS 里按参数倒序排）。
    // 按引用的参数与 CLR 的 InvokeMember 一致：外层是 VT_BYREF|VT_VARIANT，指向装着值的内层 VARIANT。
    internal sealed class IfaceArgs : IDisposable
    {
        const short VtByRefVariant = 0x400C;
        const int PropertyPut = -3;
        static readonly int VarSize = 8 + 2 * IntPtr.Size;

        [DllImport("oleaut32.dll", PreserveSig = true)]
        static extern int VariantClear(IntPtr variant);

        readonly int _count;
        readonly IntPtr _vars;
        readonly IntPtr[] _inner;
        IntPtr _named;

        IfaceArgs(int count)
        {
            _count = count;
            _inner = new IntPtr[count];
            _vars = Alloc(Math.Max(1, count));
        }

        public static IntPtr NewVariant()
        {
            return Alloc(1);
        }

        public static void Free(IntPtr variant)
        {
            if (variant == IntPtr.Zero)
            {
                return;
            }
            VariantClear(variant);
            Marshal.FreeHGlobal(variant);
        }

        // put 时最后一个（倒序里的第 0 个）是命名参数 DISPID_PROPERTYPUT。
        public static IfaceArgs Pack(object[] args, int[] refs, bool put)
        {
            IfaceArgs pack = new IfaceArgs(args.Length);
            try
            {
                for (int i = 0; i < args.Length; i++)
                {
                    pack.Fill(i, args[i], Contains(refs, i));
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

        // 按引用的参数：把被调用方写回的值读出来放回 args。
        public void ReadBack(object[] args)
        {
            for (int i = 0; i < _count; i++)
            {
                if (_inner[i] != IntPtr.Zero)
                {
                    args[i] = Marshal.GetObjectForNativeVariant(_inner[i]);
                }
            }
        }

        public void Dispose()
        {
            for (int i = 0; i < _count; i++)
            {
                if (_inner[i] != IntPtr.Zero)
                {
                    Free(_inner[i]);
                    _inner[i] = IntPtr.Zero;
                }
                else
                {
                    VariantClear(Slot(i));
                }
            }
            if (_named != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(_named);
                _named = IntPtr.Zero;
            }
            Marshal.FreeHGlobal(_vars);
        }

        void Fill(int index, object value, bool byRef)
        {
            IntPtr slot = Slot(index);
            if (!byRef)
            {
                Marshal.GetNativeVariantForObject(value, slot);
                return;
            }
            IntPtr inner = Alloc(1);
            _inner[index] = inner;
            Marshal.GetNativeVariantForObject(value, inner);
            Marshal.WriteInt16(slot, 0, VtByRefVariant);
            Marshal.WriteIntPtr(slot, 8, inner);
        }

        // args[index] 在 rgvarg 里的位置：倒序。
        IntPtr Slot(int index)
        {
            return new IntPtr(_vars.ToInt64() + (long)(_count - 1 - index) * VarSize);
        }

        static bool Contains(int[] refs, int index)
        {
            if (refs == null)
            {
                return false;
            }
            for (int i = 0; i < refs.Length; i++)
            {
                if (refs[i] == index)
                {
                    return true;
                }
            }
            return false;
        }

        static IntPtr Alloc(int variants)
        {
            int size = variants * VarSize;
            IntPtr mem = Marshal.AllocHGlobal(size);
            for (int off = 0; off < size; off += 8)
            {
                Marshal.WriteInt64(mem, off, 0L);
            }
            return mem;
        }
    }
}
