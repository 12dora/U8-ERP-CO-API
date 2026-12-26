"""调用 U8 CO API 的示例（只用标准库，Python 3.9 及以上）：新增销售订单、处理丢失的应答、验证事件推送签名。

用法：python u8co_example.py order.json            预演：不写入，显示结果和当天该客户已有的订单
      python u8co_example.py order.json --commit   用户确认预演之后写入一次，再读回核对

order.json 只含 head 和 lines（编码须先用 archives/resolve 换好），账套、操作员不写在里面：
    {"head": {"ccuscode": "C900001", "cdepcode": "D901", "ddate": "2026-01-15"},
     "lines": [{"cinvcode": "I0001", "iquantity": 10, "itaxunitprice": 1.13}]}
环境变量：U8CO_URL、U8CO_TOKEN、U8CO_ACC、U8CO_OPERATOR、U8CO_PASSWORD，可选 U8CO_YEAR、U8CO_DATE；
密钥和口令也可以放在文件里，改用 U8CO_TOKEN_FILE、U8CO_PASSWORD_FILE。

一个订单文件对应一个状态文件 order.json.state.json，运行期间独占。应答丢失或程序中断后，用同一个调用方密钥
原样再运行一次：程序只查上次的结果，不再发送。判断不了就停下并保留状态文件，由人在 U8 里核对。
退出码：0 完成；1 停下，原因在标准错误；2 用法不对；3 预演不完整（不能写入），或订单已保存但核对没完成、有差异；
4 预演发现已有订单，要人确认。
"""

from __future__ import annotations

import base64
import hashlib
import hmac
import http.client
import json
import os
import sys
import time
import urllib.error
import urllib.request
import uuid
from datetime import date
from decimal import Decimal, InvalidOperation
from pathlib import Path

TYPE = "sale_order"
CREATE = "vouchers/create"
TIMEOUT_SECONDS = 120  # 要大于服务端的 90 秒，否则先断开的是自己
TOTAL_SECONDS = 240  # 预演、写入、核对各自的总时限，含重发和等待
POLICY = {"write_frozen", "write_window", "write_quota", "write_policy_unavailable"}
HEAD_CHECKED = ("ccuscode", "ddate", "cstcode", "cdepcode", "cpersoncode", "cexch_name")
LINE_CHECKED = ("cinvcode", "iquantity", "itaxunitprice", "iunitprice")
NUMBERS = {"iquantity", "itaxunitprice", "iunitprice"}


class ApiError(Exception):
    """服务明确答复、肯定没有执行的错误：按 code、retryable、field 判断，不按 message 的文字。"""

    def __init__(self, status: int, error: dict, retry_after: int) -> None:
        self.code, self.retryable, self.retry_after = error["code"], error["retryable"], retry_after
        self.record = {"status": status, **{name: error.get(name) for name in ("code", "field", "message", "detail")}}
        super().__init__(f"{status} {self.code} {error.get('message')} field={error.get('field')} {error.get('hint') or ''}")


class Unclear(Exception):
    """没有拿到可信的应答：写请求可能已经生效。"""

    def __init__(self, text: str, record: dict | None = None) -> None:
        self.record = record or {"message": text}
        super().__init__(text)


class Stop(Exception):
    """程序不再往下做，文字说明原因和要人做的事。"""


class _NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, *args: object) -> None:
        return None  # 跟随跳转会把密钥和口令发到别的地址


class Client:
    def __init__(self, url: str, token: str, auth: dict) -> None:
        self._base, self._token, self._auth = url + "/v1/co/", token, auth
        # 接口部署在内网，不经系统代理。
        self.start()
        self._opener = urllib.request.build_opener(urllib.request.ProxyHandler({}), _NoRedirect)

    def start(self) -> None:
        """开始新的一段：之后的请求共用一个总时限。"""
        self._deadline = time.monotonic() + TOTAL_SECONDS

    def left(self) -> float:
        return self._deadline - time.monotonic()

    def post(self, route: str, fields: dict, key: str | None = None) -> dict:
        data = json.dumps({**fields, **self._auth}).encode()
        headers = {"Authorization": f"Bearer {self._token}", "Content-Type": "application/json"}
        if key:
            headers["Idempotency-Key"] = key
        request = urllib.request.Request(self._base + route, data=data, headers=headers, method="POST")
        if self.left() <= 0:
            raise Unclear("超过总时限，请求没有发送")
        try:
            with self._opener.open(request, timeout=min(TIMEOUT_SECONDS, self.left())) as reply:
                answer = json.loads(reply.read())
        except urllib.error.HTTPError as exc:
            raise _failure(exc) from exc
        except (OSError, http.client.HTTPException, ValueError) as exc:
            raise Unclear(f"没有收到完整的应答：{exc}") from exc
        if not isinstance(answer, dict) or answer.get("ok") is not True:
            raise Unclear("应答不是本接口的成功应答")
        return answer


def _failure(exc: urllib.error.HTTPError) -> Exception:
    try:
        error = json.loads(exc.read())["error"]
        valid = isinstance(error["code"], str) and isinstance(error["retryable"], bool)
    except (OSError, http.client.HTTPException, ValueError, KeyError, TypeError):
        valid = False
    if not valid:  # 代理、网关的页面：请求可能已经转发
        return Unclear(f"HTTP {exc.code}，不是本接口的错误体")
    after = exc.headers.get("Retry-After") or ""
    failure = ApiError(exc.code, error, max(1, int(after)) if after.isdigit() else 5)
    # idempotency_mismatch 说明这个键已有记录，要查那次的结果。
    refused = 400 <= exc.code < 500 and failure.code != "idempotency_mismatch"
    return failure if refused or failure.retryable or failure.code == "not_simulated" else Unclear(str(failure), failure.record)


class State:
    """状态文件：打开即加独占锁，直到 close。写在原文件上，写到一半中断时读不出来，按「停下」处理。"""

    def __init__(self, path: Path) -> None:
        self.path = path
        path.touch(mode=0o600)
        self._file = open(path, "r+b")
        try:
            _lock(self._file)
        except OSError:
            self._file.close()
            raise Stop(f"{path} 正被另一个程序使用：同一个订单已在处理（is already running）") from None
        text = self._file.read()
        try:
            self.data = json.loads(text) if text else None
            known = self.data is None or self.data["format"] == 1
        except (ValueError, KeyError, TypeError):
            known = False
        if not known:
            self.close()
            raise Stop(f"{path} 读不出来或版本不同：先在 U8 里核对这个订单是否已写入")

    def save(self, **changes: object) -> None:
        self.data = {**(self.data or {}), **changes}
        self._file.seek(0)
        self._file.write(json.dumps(self.data, ensure_ascii=False, indent=1).encode())
        self._file.truncate()
        self._file.flush()
        os.fsync(self._file.fileno())

    def close(self) -> None:
        self._file.close()


def _lock(file) -> None:
    if os.name == "nt":
        import msvcrt

        file.seek(1 << 30)  # 锁内容以外的一个字节，不妨碍别的程序查看
        msvcrt.locking(file.fileno(), msvcrt.LK_NBLCK, 1)
        file.seek(0)
    else:
        import fcntl

        fcntl.flock(file, fcntl.LOCK_EX | fcntl.LOCK_NB)


def read_order(path: Path) -> dict:
    """小数按原文转成字符串发送，不经浮点。"""
    order = json.loads(path.read_text(encoding="utf-8"), parse_float=lambda text: format(Decimal(text), "f"))
    extra = sorted(set(order) - {"head", "lines"})
    if extra:
        raise Stop(f"订单文件只能有 head 和 lines，多出：{'、'.join(extra)}")
    if not order.get("head") or not order.get("lines"):
        raise Stop("订单文件要有 head 和 lines")
    upper = [name for part in (order["head"], *order["lines"]) for name in part if name != name.lower()]
    if upper:
        raise Stop(f"字段名用小写：{'、'.join(upper)}")
    if not order["head"].get("ccuscode"):
        raise Stop("head 里要有 ccuscode")
    try:
        date.fromisoformat(order["head"].get("ddate") or "")
    except (TypeError, ValueError):
        raise Stop("head.ddate 要写成 yyyy-MM-dd") from None
    return {"type": TYPE, **order}


def connect(body: dict) -> tuple[Client, dict]:
    """客户端，以及要和状态文件逐项比较的环境（不含密钥和口令）。"""
    day = _env("U8CO_DATE", required=False) or body["head"]["ddate"]  # 登录日期与单据同月，否则 409 cross_month
    login = {"acc": _env("U8CO_ACC"), "operator": _env("U8CO_OPERATOR"), "date": day,
             "year": _env("U8CO_YEAR", required=False) or day[:4]}
    url = _env("U8CO_URL").rstrip("/")
    client = Client(url, _env("U8CO_TOKEN"), {**login, "password": _env("U8CO_PASSWORD")})
    return client, {"url": url, **login, "route": CREATE}


def _env(name: str, required: bool = True) -> str:
    path = os.environ.get(name + "_FILE")
    value = Path(path).expanduser().read_text(encoding="utf-8").strip() if path else os.environ.get(name, "")
    if required and not value:
        raise Stop(f"缺少环境变量 {name}")
    return value


def same_day_orders(client: Client, body: dict) -> list[int]:
    """当天该客户的全部订单，逐页读完。"""
    day, found, page = body["head"]["ddate"], [], {}
    while True:
        reply = client.post("vouchers/search", {"type": TYPE, "partner": body["head"]["ccuscode"],
                                                "date_from": day, "date_to": day, "limit": 200, **page})
        found += [item["id"] for item in reply["items"]]
        if not reply.get("next"):
            return found
        page = {"after": reply["next"]}


def preview(client: Client, context: dict, body: dict, state: State) -> int:
    """预演并记下给用户看过的内容。先记下「预演中」：预演的应答不清楚时也可能已经写入。"""
    stage = state.data["stage"] if state.data else "new"
    if stage in ("sending", "saved"):
        raise Stop(f"{state.path} 存在：这个订单已经发送过，加 --commit 查看结果")
    _stop_if_closed(state, stage)
    candidates = same_day_orders(client, body)
    state.save(format=1, stage="previewing", context=context, body=body, key=str(uuid.uuid4()), candidates=candidates,
               first_sent=None, error=None, lookup=None, result=None)
    try:
        reply = client.post(CREATE, {**body, "dry_run": True})
    except ApiError as exc:
        state.save(stage="new", error=exc.record)
        raise
    except Unclear as exc:
        state.save(error=exc.record)
        raise _in_doubt(state, "预演没有拿到可信的应答") from exc
    print(json.dumps(reply, ensure_ascii=False, indent=1))
    if reply.get("dry_run") is not True:
        raise _in_doubt(state, "应答不是预演结果，可能已经写入")
    complete = _complete(reply, len(body["lines"]))
    state.save(stage="ready" if complete else "new")
    if not complete:
        print("预演不完整（单据、明细行数不对，或内容被省略），没有写入，也不能写入", file=sys.stderr)
        return 3
    print("只做了预演，没有写入。用户确认后加 --commit。")
    if candidates:
        print(f"当天该客户已有订单 id={candidates}，请用户确认不是重复下单")
    return 4 if candidates else 0


def _complete(reply: dict, count: int) -> bool:
    docs = reply.get("docs") or []
    if reply.get("type") != TYPE or (reply.get("detail") or {}).get("truncated") or len(docs) != 1:
        return False
    doc = docs[0]
    return doc.get("type") == TYPE and doc.get("lines_total") == count == len(doc.get("lines") or []) and bool(doc.get("head"))


def check_state(state: State, context: dict, body: dict) -> None:
    """已经写入的也要比较：换了账套，同一个 id 是别的单据。"""
    data = state.data
    if not data or data["stage"] == "new":
        raise Stop("还没有完整的预演：先不带 --commit 运行，给用户看过结果再写入")
    now = {**context, "head": body["head"], "lines": body["lines"]}
    then = {**data["context"], "head": data["body"]["head"], "lines": data["body"]["lines"]}
    changed = [f"{name}：记录的是 {then.get(name)}，现在是 {now[name]}" for name in now if then.get(name) != now[name]]
    if changed:
        how = "重新预演" if data["stage"] == "ready" else "先按原样处理完；改过的订单另存为新文件名，从预演开始"
        raise Stop(f"与 {state.path} 记录的不同，{how}。\n" + "\n".join(changed))
    _stop_if_closed(state, data["stage"])


def _stop_if_closed(state: State, stage: str) -> None:
    if stage == "refused":
        raise Stop(f"没有写入，接口拒绝了：{json.dumps(state.data['error'], ensure_ascii=False)}\n"
                   f"处理好原因后，把改过的订单另存为新文件名（订单没改就删除 {state.path}），再从预演开始")
    if stage == "previewing":
        raise _in_doubt(state, "上次预演没有拿到可信的应答")


def _in_doubt(state: State, reason: str) -> Stop:
    known = {name: state.data[name] for name in ("error", "lookup") if state.data[name]}
    return Stop(f"{reason}。接口的答复：{json.dumps(known, ensure_ascii=False) if known else '无'}\n"
                f"在 U8 里按客户、日期、存货核对（答复里有单号就先查单号）：已有这张就不用再写；"
                f"由人确认没有之后，才可以删除 {state.path}，再从预演开始")


def created(answer: object) -> dict:
    """新增成功的应答要有单据类型和主键，否则不算成功。"""
    good = isinstance(answer, dict) and answer.get("ok") is True and answer.get("type") == TYPE
    if not good or type(answer.get("id")) is not int or answer["id"] <= 0:
        raise Unclear(f"不是新增成功的应答：{answer}")
    return answer


def check_candidates(client: Client, state: State) -> None:
    added = sorted(set(same_day_orders(client, state.data["body"])) - set(state.data["candidates"]))
    if added:
        raise _in_doubt(state, f"预演之后当天该客户多出订单 id={added}")


def send(client: Client, state: State) -> dict:
    """写入。只在这一次运行之内用原键原文重发，每次发送前都确认没有多出订单。"""
    unclear = False
    while True:
        check_candidates(client, state)
        state.save(stage="sending", first_sent=state.data["first_sent"] or time.time())  # 先落盘再发送
        try:
            return created(client.post(CREATE, state.data["body"], state.data["key"]))
        except Unclear as exc:
            state.save(error=exc.record)
            print(f"结果未知，查第一次的结果：{exc}", file=sys.stderr)
            result = first_result(client, state)
            if result:
                return result
            if unclear:
                raise _in_doubt(state, "两次发送都没有拿到结果") from exc
            unclear = True
        except ApiError as exc:
            # 前面有一次不清楚时，这次被拒绝不能说明那次没有写入。
            state.save(stage="sending" if unclear else "ready" if exc.retryable else "refused", error=exc.record)
            if not exc.retryable:
                _stop_if_closed(state, state.data["stage"])
                raise _in_doubt(state, "前一次发送的结果不清楚") from exc
            if exc.code in POLICY or exc.retry_after > client.left() - TIMEOUT_SECONDS:
                when = time.strftime("%Y-%m-%d %H:%M:%S", time.localtime(time.time() + exc.retry_after))
                raise Stop(f"这次没有执行：{exc}\n{when} 之后原样再运行") from exc
            time.sleep(exc.retry_after)


def first_result(client: Client, state: State) -> dict | None:
    """用原键查第一次的结果；None 是接口没有记录。"""
    last: object = "第一次请求一直在执行"
    for attempt in range(6):
        time.sleep(5 if attempt else 0)
        try:
            record = client.post("idempotency/get", {"path": "/v1/co/" + CREATE, "key": state.data["key"]})
            state.save(lookup=record)
            if record.get("found") is False:
                return None
            if record.get("state") == "ok":
                return created(record.get("response"))
        except (ApiError, Unclear) as exc:
            last = exc
            continue
        if record.get("state") != "in_flight":
            raise _in_doubt(state, "接口也不知道第一次的结果")
    raise Stop(f"查不到第一次的结果，稍后原样再运行。状态保留在 {state.path}：{last}")


def submit(client: Client, state: State) -> dict:
    """写入一次并记下结果。上次运行发送过的只查结果，不再发送。"""
    if state.data["stage"] == "saved":
        return state.data["result"]
    result = first_result(client, state) if state.data["stage"] == "sending" else send(client, state)
    if not result:
        raise _in_doubt(state, "接口没有上次写入的记录，这不能说明没有写入")
    state.save(stage="saved", result=result)
    return result


def compare(body: dict, saved: dict) -> tuple[list[str], list[str]]:
    """（已比对的字段，差异和没能核对的字段）。"""
    masked = {name.lower() for name in saved.get("masked_fields") or []}
    pairs = [("head", HEAD_CHECKED, body["head"], saved["head"])]
    pairs += [(f"lines.{at}", LINE_CHECKED, *rows) for at, rows in enumerate(zip(body["lines"], saved["lines"]))]
    checked, problems = [], []
    if len(body["lines"]) != len(saved["lines"]):
        problems.append(f"明细行数：订单 {len(body['lines'])}，U8 {len(saved['lines'])}")
    for place, names, want, got in pairs:
        for name in (name for name in names if want.get(name) not in (None, "")):
            checked.append(name)
            if name in masked or got.get(name) is None:
                problems.append(f"{place}.{name}：没有核对，{'操作员无权查看' if name in masked else '读回的单据没有这个值'}")
            elif not _same(name, want[name], got[name]):
                problems.append(f"{place}.{name}：订单 {want[name]}，U8 {got[name]}")
    return list(dict.fromkeys(checked)), problems


def _same(name: str, want: object, got: object) -> bool:
    if name in NUMBERS:
        try:
            return Decimal(str(want)) == Decimal(str(got))
        except InvalidOperation:
            return False
    size = 10 if name == "ddate" else None
    return str(want).strip()[:size].lower() == str(got).strip()[:size].lower()


def verify(client: Client, body: dict, result: dict) -> int:
    """先报告已保存，再读回核对：读不回来不影响订单已经保存。"""
    print(f"订单已保存：id={result['id']} 单号={result.get('code')}")
    for warning in result.get("parity_warnings") or []:
        print(f"U8 写后提醒：{json.dumps(warning, ensure_ascii=False)}")
    try:
        checked, problems = compare(body, client.post("vouchers/load", {"type": TYPE, "id": result["id"]}))
    except (ApiError, Unclear, KeyError, TypeError) as exc:
        print(f"只差读回核对没有完成，不要重新下单：{exc}", file=sys.stderr)
        return 3
    if problems:
        print("订单已保存，下面几项不一致或没能核对，在 U8 里核对，不要重新下单：\n" + "\n".join(problems), file=sys.stderr)
        return 3
    print(f"已核对一致：{'、'.join(checked)}")
    return 0


def run(order_file: Path, commit: bool) -> int:
    body = read_order(order_file)
    client, context = connect(body)
    state = State(order_file.with_name(order_file.name + ".state.json"))
    try:
        if not commit:
            return preview(client, context, body, state)
        check_state(state, context, body)
        result = submit(client, state)
        client.start()
        return verify(client, body, result)
    finally:
        state.close()


def push_key(secret: str) -> bytes:
    """推送密钥（whsec_ 开头）的字节。接收程序启动时调用：不合格就抛 ValueError，不要启动。"""
    prefix, _, text = secret.strip().partition("_")
    key = base64.b64decode(text, validate=True) if prefix == "whsec" else b""
    if not 24 <= len(key) <= 64:
        raise ValueError("推送密钥必须是 whsec_ 加 24 到 64 个字节的 base64")
    return key


def verify_push(key: bytes, headers, body: bytes, now: float | None = None) -> bool:
    """事件推送（Standard Webhooks v1）验签。key 来自 push_key，headers 按小写名取值，body 是原始字节。"""
    message_id = headers.get("webhook-id", "")
    timestamp = headers.get("webhook-timestamp", "")
    try:
        if abs((time.time() if now is None else now) - int(timestamp)) > 300:
            return False
    except ValueError:
        return False
    content = f"{message_id}.{timestamp}.".encode() + body
    expected = b"v1," + base64.b64encode(hmac.new(key, content, hashlib.sha256).digest())
    signatures = headers.get("webhook-signature", "").split()
    return any(hmac.compare_digest(item.encode(), expected) for item in signatures)


def main(argv: list[str]) -> int:
    if len(argv) not in (1, 2) or argv[1:] not in ([], ["--commit"]):
        print("用法：u8co_example.py order.json [--commit]", file=sys.stderr)
        return 2
    try:
        return run(Path(argv[0]), commit=bool(argv[1:]))
    except ApiError as exc:
        print(f"接口拒绝了请求，处理好原因后原样再运行：{exc}", file=sys.stderr)
    except Unclear as exc:
        print(f"没有拿到可信的应答，稍后原样再运行：{exc}", file=sys.stderr)
    except Stop as exc:
        print(f"停止：{exc}", file=sys.stderr)
    return 1


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
