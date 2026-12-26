"""调用方密钥文件的读取和修改。加锁、原子替换和权限规则在 file_store。"""

from __future__ import annotations

import os
from contextlib import AbstractContextManager

from u8co_api.caller_keys_file import VERSION, KeyFileError, parse_document, parse_entries, read_key_file
from u8co_api.file_store import ManagedFile, edit_file


def load_document(path: str, create: bool = False) -> dict:
    """读出校验过的文件内容。create 为真且文件不存在时返回空名单。"""
    if create and not os.path.exists(path):
        return {"version": VERSION, "keys": []}
    return parse_document(read_key_file(path, check_owner=False))


_KEY_FILE = ManagedFile(
    label="密钥文件",
    error=KeyFileError,
    load=load_document,
    check=parse_entries,
    remedy="先删除不用的密钥",
    verify="keys list",
)


def edit_document(path: str, create: bool = False, warnings: list[str] | None = None) -> AbstractContextManager[dict]:
    """加锁读出内容，正常离开时校验并写回，见 file_store.edit_file。"""
    return edit_file(_KEY_FILE, path, create, warnings)
