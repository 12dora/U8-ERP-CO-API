using System;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;

namespace U8Co
{
    // 读取 ADODB.Connection.Errors 里的 SQL Server 原生错误号（NativeError），不依赖受语言设置影响的异常消息文本。
    // 受保护的 ADO 调用前须先调用 Clear 清空连接上的旧 Errors，失败时立即读取，避免误读旧错误或在回滚后丢失。
    internal static class SqlNativeError
    {
        // SQL Server 唯一键冲突：2601 唯一索引、2627 主键或唯一约束。
        public const int UniqueIndex = 2601;
        public const int PrimaryOrUnique = 2627;
        // SQL Server 对象不存在（表、视图等）。
        public const int InvalidObject = 208;
        // 读系统库失败：229 无权限、208 对象不存在、916 无权访问该库、4060 打不开该库。
        internal static readonly int[] SysUnreadableCodes = new int[] { 229, InvalidObject, 916, 4060 };
        static readonly int[] DuplicateKeyCodes = new int[] { UniqueIndex, PrimaryOrUnique };
        static readonly int[] MissingObjectCodes = new int[] { InvalidObject };

        // 在受保护的 ADO 调用前清空连接上的 Errors，避免把历史错误误判到本次失败。
        public static void Clear(object conn)
        {
            if (conn == null)
            {
                return;
            }
            object errors = null;
            try
            {
                errors = ComUtil.Get(conn, "Errors");
                if (errors != null)
                {
                    ComUtil.Call(errors, "Clear", new object[0]);
                }
            }
            catch (Exception)
            {
            }
            finally
            {
                ComUtil.ReleaseOne(errors);
            }
        }

        // 在单次 ADO 调用边界清空旧 Errors，并在抛出提供程序异常时按本次错误号转换为 BridgeException。
        public static T Guard<T>(object conn, Func<T> call, Func<object, Exception, bool> match, Func<BridgeException> translate)
        {
            Clear(conn);
            try
            {
                return call();
            }
            catch (Exception ex)
            {
                if (match(conn, ex))
                {
                    throw translate();
                }
                throw;
            }
        }

        public static void Guard(object conn, Action call, Func<object, Exception, bool> match, Func<BridgeException> translate)
        {
            Guard<int>(conn, delegate
            {
                call();
                return 0;
            }, match, translate);
        }

        // 仅认提供程序异常（COMException 及其反射包装 TargetInvocationException）。
        public static bool IsProviderError(Exception ex)
        {
            Exception cur = ex;
            while (cur is TargetInvocationException)
            {
                cur = cur.InnerException;
            }
            return cur is COMException;
        }

        // 检查连接上的 ADO Errors 是否含任一指定错误号（读不到 Errors 时返回 false，不掩盖原异常）。
        public static bool Has(object conn, params int[] codes)
        {
            if (conn == null || codes == null || codes.Length == 0)
            {
                return false;
            }
            object errors = null;
            try
            {
                errors = ComUtil.Get(conn, "Errors");
                if (errors == null)
                {
                    return false;
                }
                int count = Convert.ToInt32(ComUtil.Get(errors, "Count"), CultureInfo.InvariantCulture);
                for (int i = 0; i < count; i++)
                {
                    if (Array.IndexOf(codes, NativeAt(errors, i)) >= 0)
                    {
                        return true;
                    }
                }
                return false;
            }
            catch (Exception)
            {
                return false;
            }
            finally
            {
                ComUtil.ReleaseOne(errors);
            }
        }

        // 唯一键冲突（2601 / 2627）；仅在提供程序异常时查连接上的 Errors。
        public static bool IsDuplicateKey(object conn, Exception ex)
        {
            return IsProviderError(ex) && Has(conn, DuplicateKeyCodes);
        }

        // 对象不存在（208）；仅在提供程序异常时查连接上的 Errors。
        public static bool IsMissingObject(object conn, Exception ex)
        {
            return IsProviderError(ex) && Has(conn, MissingObjectCodes);
        }

        static int NativeAt(object errors, int index)
        {
            object item = ComUtil.Call(errors, "Item", new object[] { index });
            try
            {
                object raw = ComUtil.Get(item, "NativeError");
                if (raw == null || raw is DBNull)
                {
                    return 0;
                }
                return Convert.ToInt32(raw, CultureInfo.InvariantCulture);
            }
            finally
            {
                ComUtil.ReleaseOne(item);
            }
        }
    }
}
