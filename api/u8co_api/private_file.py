"""私密文件的权限检查：别的账户拿不拿得到。全仓库的 Windows 权限判定只在这里（events 有一份镜像）。

POSIX 看权限位；Windows 上 st_mode 不反映 ACL，读文件的 DACL，规则同桥端 co/bridge/src/FileAcl.cs：
允许项只能给 SYSTEM、Administrators 和运行本进程的账户；Windows 服务程序以管理员身份离线检查配置时，用 U8CO_SERVICE_SID
给出服务账户，它与运行本进程的账户同等看待。
events/u8co_events/private_file.py 是镜像（两个包分别发布），共用 private_file_vectors.json 核对。
"""

from __future__ import annotations

import os
import re
import stat
import sys
from dataclasses import dataclass

_DOCKER_SECRETS = "/run/secrets/"
_PASSWORD_LIMIT = 4096
_SYSTEM = "S-1-5-18"
_ADMINISTRATORS = "S-1-5-32-544"
# “所有者权限”占位账户：实际给的是文件所有者。
_OWNER_RIGHTS = "S-1-3-4"
_SERVICE_SID = re.compile(r"S-1-5-80(-[0-9]{1,10}){5}")
_DENY_TYPES = frozenset((1, 6, 10, 12))
_PLAIN_ALLOW_TYPES = frozenset((0, 9))


@dataclass(frozen=True)
class Rule:
    """别的账户不许有的权限：POSIX 权限位和 Windows 访问掩码。"""

    posix: int
    windows: int


# 读：FileSystemRights.Read（0x20089）、GENERIC_READ、GENERIC_ALL；改 DACL、改所有者（0xC0000）的账户可以给自己加读权限。
SECRET = Rule(posix=0o077, windows=0x00020089 | 0x000C0000 | 0x80000000 | 0x10000000)
# 写：写数据、追加、删除、改 DACL、改所有者、GENERIC_WRITE、GENERIC_ALL。内容不怕看、只怕改的文件用。
NO_FOREIGN_WRITE = Rule(posix=0o022, windows=0x000D0006 | 0x40000000 | 0x10000000)


def exposed(fd: int, rule: Rule = SECRET) -> bool:
    """打开着的文件是否给了别的账户 rule 不许的权限。Windows 上读不到 DACL 时抛 OSError。"""
    if sys.platform != "win32":
        return os.fstat(fd).st_mode & rule.posix != 0
    owner, aces = _win_security(fd)
    return dacl_exposed(aces, owner, _win_process_sid(), rule.windows, service_sid())


def foreign_owner(fd: int) -> bool:
    """POSIX 上属主既不是 root 也不是当前用户：属主随时能改内容。Windows 不查（见配置参考）。"""
    if sys.platform == "win32":
        return False
    return os.fstat(fd).st_uid not in (0, os.geteuid())


def service_sid() -> str:
    """U8CO_SERVICE_SID 给出的服务账户；不是单个服务 SID 时当作没有。"""
    value = os.environ.get("U8CO_SERVICE_SID", "")
    return value if _SERVICE_SID.fullmatch(value) else ""


def dacl_exposed(
    aces: list[tuple[int, int, str]] | None, owner: str, process: str, mask: int, service: str = ""
) -> bool:
    """DACL 判定。aces 为（ACE 类型, 访问掩码, SID）；None 表示没有 DACL（所有人可访问）。"""
    if aces is None:
        return True
    trusted = {_SYSTEM, _ADMINISTRATORS, process, service or process}
    for kind, bits, sid in aces:
        if kind in _DENY_TYPES or not bits & mask:
            continue
        if (owner if sid == _OWNER_RIGHTS else sid) not in trusted:
            return True
    return False


def private_enough(path: str, fd: int) -> bool:
    """密钥类文件能不能用。/run/secrets/ 是 docker secrets 的 tmpfs，权限由 docker 管，不查。"""
    if os.path.abspath(path).startswith(_DOCKER_SECRETS):
        return True
    if not stat.S_ISREG(os.fstat(fd).st_mode):
        return True
    return not exposed(fd)


def read_password_file(path: str) -> tuple[str, str]:
    """读口令文件，返回（口令, 问题说明）。末尾换行不算口令；问题说明不含内容。"""
    try:
        with open(path, "rb") as handle:
            if not private_enough(path, handle.fileno()):
                return "", "对属组或其他账户开放（应只给运行账户）"
            raw = handle.read(_PASSWORD_LIMIT)
        return raw.decode("utf-8-sig").rstrip("\r\n"), ""
    except (OSError, UnicodeDecodeError):
        return "", "无法读取指向的文件"


def _win_security(fd: int) -> tuple[str, list[tuple[int, int, str]] | None]:
    # 返回（所有者 SID, DACL 各项）。按打开的句柄查，查到的就是随后读的那个文件。
    import ctypes
    import msvcrt
    from ctypes import wintypes

    advapi = ctypes.WinDLL("advapi32", use_last_error=True)
    advapi.GetSecurityInfo.restype = wintypes.DWORD
    advapi.GetSecurityInfo.argtypes = [wintypes.HANDLE, ctypes.c_int, wintypes.DWORD] + [ctypes.c_void_p] * 5
    owner, dacl, descriptor = ctypes.c_void_p(), ctypes.c_void_p(), ctypes.c_void_p()
    # SE_FILE_OBJECT=1；OWNER_SECURITY_INFORMATION | DACL_SECURITY_INFORMATION = 5
    code = advapi.GetSecurityInfo(
        wintypes.HANDLE(msvcrt.get_osfhandle(fd)),
        1,
        5,
        ctypes.byref(owner),
        None,
        ctypes.byref(dacl),
        None,
        ctypes.byref(descriptor),
    )
    if code != 0:
        raise ctypes.WinError(code)
    try:
        return _win_sid_text(owner.value), _win_aces(dacl.value)
    finally:
        _win_free(descriptor)


def _win_aces(dacl: int | None) -> list[tuple[int, int, str]] | None:
    import ctypes

    if not dacl:
        return None
    advapi = ctypes.WinDLL("advapi32", use_last_error=True)
    # ACL 头：BYTE 版本, BYTE, WORD 大小, WORD 项数, WORD。
    count = ctypes.c_uint16.from_address(dacl + 4).value
    found = []
    for index in range(count):
        ace = ctypes.c_void_p()
        if not advapi.GetAce(ctypes.c_void_p(dacl), index, ctypes.byref(ace)):
            raise ctypes.WinError(ctypes.get_last_error())
        # ACE：BYTE 类型, BYTE 标志, WORD 大小, DWORD 掩码, 之后是 SID（对象类 ACE 除外，SID 记空串，按别的账户算）。
        kind = ctypes.c_uint8.from_address(ace.value).value
        mask = ctypes.c_uint32.from_address(ace.value + 4).value
        sid = _win_sid_text(ace.value + 8) if kind in _PLAIN_ALLOW_TYPES else ""
        found.append((kind, mask, sid))
    return found


def _win_sid_text(sid: int | None) -> str:
    import ctypes

    advapi = ctypes.WinDLL("advapi32", use_last_error=True)
    text = ctypes.c_void_p()
    if not advapi.ConvertSidToStringSidW(ctypes.c_void_p(sid), ctypes.byref(text)):
        raise ctypes.WinError(ctypes.get_last_error())
    try:
        return ctypes.wstring_at(text.value)
    finally:
        _win_free(text)


def _win_free(pointer) -> None:
    import ctypes

    kernel = ctypes.WinDLL("kernel32")
    kernel.LocalFree.argtypes = [ctypes.c_void_p]
    kernel.LocalFree(pointer)


def _win_process_sid() -> str:
    import ctypes
    from ctypes import wintypes

    kernel = ctypes.WinDLL("kernel32", use_last_error=True)
    advapi = ctypes.WinDLL("advapi32", use_last_error=True)
    kernel.GetCurrentProcess.restype = wintypes.HANDLE
    advapi.OpenProcessToken.argtypes = [wintypes.HANDLE, wintypes.DWORD, ctypes.c_void_p]
    kernel.CloseHandle.argtypes = [wintypes.HANDLE]
    token = wintypes.HANDLE()
    # TOKEN_QUERY=8；TokenUser=1，返回结构的开头是 SID 指针。
    if not advapi.OpenProcessToken(kernel.GetCurrentProcess(), 8, ctypes.byref(token)):
        raise ctypes.WinError(ctypes.get_last_error())
    try:
        buffer = ctypes.create_string_buffer(512)
        size = wintypes.DWORD()
        if not advapi.GetTokenInformation(token, 1, buffer, len(buffer), ctypes.byref(size)):
            raise ctypes.WinError(ctypes.get_last_error())
        return _win_sid_text(ctypes.c_void_p.from_buffer(buffer).value)
    finally:
        kernel.CloseHandle(token)
