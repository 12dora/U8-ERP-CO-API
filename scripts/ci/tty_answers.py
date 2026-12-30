"""安装端到端测试：在伪终端里运行安装脚本，提示输入授权码时依次输入错误的和正确的授权码。

用法：python3 scripts/ci/tty_answers.py <错误的授权码> <正确的授权码> <输出文件> <命令> [参数...]
"""

from __future__ import annotations

import os
import pty
import select
import signal
import sys

PROMPT = "授权码（在 U8 应用服务器上生成）".encode()
WAIT_SECONDS = 300


def drive(answers: list[str], log: str, argv: list[str]) -> int:
    pid, fd = pty.fork()
    if pid == 0:
        os.execvp(argv[0], argv)
    asked, out = 0, b""
    with open(log, "wb") as sink:
        while True:
            if not select.select([fd], [], [], WAIT_SECONDS)[0]:
                os.kill(pid, signal.SIGKILL)
                break
            try:
                chunk = os.read(fd, 4096)
            except OSError:
                break
            if not chunk:
                break
            out += chunk
            sink.write(chunk)
            if asked < len(answers) and out.count(PROMPT) > asked:
                os.write(fd, (answers[asked] + "\r").encode())
                asked += 1
    return os.waitstatus_to_exitcode(os.waitpid(pid, 0)[1])


if __name__ == "__main__":
    sys.exit(drive(sys.argv[1:3], sys.argv[3], sys.argv[4:]))
