"""/v1/co/accounts/* 请求与响应模型（测试账套维护：复制、刷新、删除、清理、收编、列表与任务状态）。"""

from __future__ import annotations

import re
from typing import Any

from pydantic import BaseModel, ConfigDict, Field, field_validator, model_validator

_ACC = re.compile(r"^[0-9]{3}\Z")
_OP = re.compile(r"^[^\s';]{1,20}\Z")
JOB_ID_RE = re.compile(r"^[A-Za-z0-9_-]{8,64}\Z")

COPY_SUMMARY = "复制账套为测试账套"
COPY_HELP = (
    "从来源账套复制新建一个带标记的测试账套（COPY_ONLY 备份来源库 + RESTORE WITH MOVE + "
    "UFSystem 单事务行锁/应用锁与 @@ROWCOUNT 强校验）。目标账套名必须以 accountOps.namePrefix 开头，"
    "未传 name 时按模板生成，传入 name 缺少前缀返回 400；提交前回读校验前缀，不符即回滚。"
    "查询参数 dry_run=true 时同步预演并返回计划；正式执行返回异步任务 id，经 accounts/jobs/{id} 查询进度。"
)

REFRESH_SUMMARY = "刷新测试账套"
REFRESH_HELP = (
    "按目标账套内标记记录的来源重新复制刷新目标账套，并保留 keep_operators 与桥配置 keepOperators "
    "在目标账套上的 UA_HoldAuth 权限行。若目标原名称未以 accountOps.namePrefix 开头，"
    "刷新时自动按模板更名并在提交前校验。仅允许已带标记的测试账套。"
)

DELETE_SUMMARY = "删除测试账套"
DELETE_HELP = (
    "删除带标记的测试账套在 UFSystem 的目标行注册（单事务行锁计数与 @@ROWCOUNT 校验）以及对应的两个数据库；"
    "若目标因任务中途失败尚未写入标记，可按该目标最近一次失败/中断任务登记的产物精确清理。"
)

CLEANUP_SUMMARY = "清理失败维护任务残留产物"
CLEANUP_HELP = (
    "按失败或中断的账套维护任务 id，精确清理该任务记录已创建的残留产物（临时备份文件、还原的数据库、"
    "UFSystem 目标行注册）；即使任务未及写入标记也可安全清理，未在任务中登记的数据库与文件绝不触碰。"
)

ADOPT_SUMMARY = "收编已有测试账套"
ADOPT_HELP = (
    "一次性为此前建立的测试账套写入桥标记表（dbo.u8co_test_account），之后方可经 accounts/refresh 与 "
    "accounts/delete 维护。须由 msdb.restorehistory 证明目标库还原自另一来源库的备份且与 source 一致，"
    "收编同时在 UFSystem 事务内将目标账套按 nameTemplate 更名为带 accountOps.namePrefix 前缀的名称并在提交前校验，"
    "随后将来源证明写入标记表；否则返回 409。"
)

LIST_SUMMARY = "列出已标记测试账套"
LIST_HELP = "列出 UFSystem 中登记且携带有效桥标记的测试账套：账套号、名称、来源、复制时间、库名与容量。"

JOB_SUMMARY = "查询账套维护任务状态"
JOB_HELP = "查询异步账套维护任务的当前状态、各步骤耗时、已创建产物、执行计划、结果、错误或中断后的清理状态。"


def _check_acc(value: str, label: str) -> str:
    text = value.strip()
    if _ACC.fullmatch(text) is None:
        raise ValueError(f"{label}必须是 3 位数字账套号")
    return text


def _check_operators(items: list[str] | None) -> list[str] | None:
    if items is None:
        return None
    if len(items) > 100:
        raise ValueError("keep_operators 最多 100 项")
    cleaned: list[str] = []
    for raw in items:
        text = raw.strip()
        if _OP.fullmatch(text) is None:
            raise ValueError("操作员编码长度须为 1 到 20，且不含空白、单引号或分号")
        cleaned.append(text)
    return cleaned


class _StrictModel(BaseModel):
    model_config = ConfigDict(extra="forbid")


class AccountCopyIn(_StrictModel):
    source: str = Field(..., description="来源账套号（3 位数字；只读账套可作来源，仅以 COPY_ONLY 备份读取）")
    target: str = Field(..., description="新建的目标测试账套号（3 位数字；必须不存在且在桥允许范围内）")
    name: str | None = Field(
        None,
        min_length=1,
        max_length=120,
        description=(
            "目标账套名称（必须以桥配置 accountOps.namePrefix 开头且不超过目录列长度，否则 400；"
            "省略时按 nameTemplate 生成）"
        ),
    )
    keep_operators: list[str] | None = Field(
        None,
        description="附加从桥配置 referenceAccount 复制权限的操作员编码列表（未配 referenceAccount 时传非空会 400）",
    )

    @field_validator("source")
    @classmethod
    def _val_source(cls, v: str) -> str:
        return _check_acc(v, "source")

    @field_validator("target")
    @classmethod
    def _val_target(cls, v: str) -> str:
        return _check_acc(v, "target")

    @field_validator("keep_operators")
    @classmethod
    def _val_keep(cls, v: list[str] | None) -> list[str] | None:
        return _check_operators(v)

    @model_validator(mode="after")
    def _diff_source_target(self) -> AccountCopyIn:
        if self.source == self.target:
            raise ValueError("source 与 target 不能相同")
        return self


class AccountRefreshIn(_StrictModel):
    target: str = Field(..., description="待刷新的测试账套号（3 位数字；必须携带有效标记，来源自动取自标记）")
    keep_operators: list[str] | None = Field(None, description="本次刷新额外保留目标账套 UA_HoldAuth 的操作员列表")

    @field_validator("target")
    @classmethod
    def _val_target(cls, v: str) -> str:
        return _check_acc(v, "target")

    @field_validator("keep_operators")
    @classmethod
    def _val_keep(cls, v: list[str] | None) -> list[str] | None:
        return _check_operators(v)


class AccountDeleteIn(_StrictModel):
    target: str = Field(..., description="待删除的测试账套号（3 位数字；须携带有效标记，或存在待清理的失败/中断任务产物记录）")

    @field_validator("target")
    @classmethod
    def _val_target(cls, v: str) -> str:
        return _check_acc(v, "target")


class AccountCleanupIn(_StrictModel):
    job_id: str = Field(..., description="待清理的失败或中断维护任务标识（只删除该任务登记创建的产物）")

    @field_validator("job_id")
    @classmethod
    def _val_job_id(cls, v: str) -> str:
        text = v.strip()
        if JOB_ID_RE.fullmatch(text) is None:
            raise ValueError("job_id 格式无效")
        return text


class AccountAdoptIn(_StrictModel):
    target: str = Field(..., description="待收编的已有测试账套号（3 位数字）")
    source: str = Field(..., description="该测试账套对应的来源账套号（3 位数字；须与 msdb.restorehistory 匹配）")
    confirm: str = Field(..., description="二次确认：必须与 target 完全一致")

    @field_validator("target")
    @classmethod
    def _val_target(cls, v: str) -> str:
        return _check_acc(v, "target")

    @field_validator("source")
    @classmethod
    def _val_source(cls, v: str) -> str:
        return _check_acc(v, "source")

    @model_validator(mode="after")
    def _check_pair(self) -> AccountAdoptIn:
        if self.source == self.target:
            raise ValueError("source 与 target 不能相同")
        if self.confirm.strip() != self.target:
            raise ValueError("confirm 必须与 target 完全一致")
        return self


class AccountStepOut(BaseModel):
    name: str
    status: str
    started_at: str | None = None
    finished_at: str | None = None
    duration_ms: int = 0
    detail: str | None = None


class AccountOpOut(BaseModel):
    """copy / refresh / delete / cleanup 响应：正式执行返回 job_id 与 status=running；dry_run 返回 plan 与 steps。"""

    ok: bool = True
    action: str
    target: str
    source: str | None = None
    source_job_id: str | None = None
    job_id: str | None = None
    status: str | None = None
    dry_run: bool | None = None
    rowcount_ok: bool | None = None
    plan: dict[str, Any] | None = None
    steps: list[AccountStepOut] | None = None


class AccountAdoptOut(BaseModel):
    ok: bool = True
    target: str
    source: str
    name: str
    data_db: str
    meta_db: str
    marker_table: str
    adopted_at: str
    provenance: dict[str, Any] | None = None


class AccountMarkedItemOut(BaseModel):
    number: str
    name: str
    source: str
    begin_year: int
    copied_at: str
    updated_at: str | None = None
    created_by: str | None = None
    provenance_kind: str | None = None
    data_db: str
    meta_db: str
    size_mb: int


class AccountListOut(BaseModel):
    ok: bool = True
    items: list[AccountMarkedItemOut]


class AccountJobErrorOut(BaseModel):
    code: str
    message: str


class AccountJobOut(BaseModel):
    ok: bool = True
    id: str
    action: str
    status: str
    target: str
    source: str | None = None
    caller: str | None = None
    created_at: str
    updated_at: str
    finished_at: str | None = None
    last_completed_step: str | None = None
    steps: list[AccountStepOut]
    artifacts: dict[str, Any] | None = None
    plan: dict[str, Any] | None = None
    result: dict[str, Any] | None = None
    error: AccountJobErrorOut | None = None
    cleanup: dict[str, Any] | None = None
