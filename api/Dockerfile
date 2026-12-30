# u8co-api 镜像。构建：docker build -t u8co-api .
# 需要代理时用 --build-arg HTTP_PROXY=... 临时传入（Docker 预定义参数，不会留在镜像里）。
# 基础镜像按摘要固定（多架构索引摘要）。升级时用 docker buildx imagetools inspect <镜像> 查新摘要。
FROM python:3.12-slim@sha256:f77ac9e44ae96ef2c90b8053ea08c31f8be030f824196b0ae4db6d462c84e51f AS build

ENV PYTHONDONTWRITEBYTECODE=1 \
    PYTHONUNBUFFERED=1 \
    UV_COMPILE_BYTECODE=1 \
    UV_LINK_MODE=copy

COPY --from=ghcr.io/astral-sh/uv:0.12.9@sha256:8b940d3a9d65bed080436972241af2e21c84b5e8c9193f7014ed71479ee795ff /uv /uvx /bin/

WORKDIR /app

COPY pyproject.toml uv.lock ./
COPY u8co_api ./u8co_api

RUN uv sync --frozen --no-dev --no-editable

FROM python:3.12-slim@sha256:f77ac9e44ae96ef2c90b8053ea08c31f8be030f824196b0ae4db6d462c84e51f

ENV PYTHONDONTWRITEBYTECODE=1 \
    PYTHONUNBUFFERED=1 \
    PATH="/app/.venv/bin:$PATH"

WORKDIR /app

RUN useradd --uid 10001 --create-home --shell /usr/sbin/nologin u8co

COPY --from=build /app/.venv /app/.venv
# 本项目和第三方组件的许可证。
COPY THIRD-PARTY-NOTICES.txt /app/
# Linux 部署管理命令（install.sh 从镜像中提取至部署目录）。
COPY linux/u8co /app/linux/u8co
RUN chmod 0755 /app/linux/u8co

# 版本、提交和仓库地址由发布流水线传入。
ARG VERSION=dev
ARG REVISION=unknown
ARG SOURCE=
LABEL org.opencontainers.image.title="u8-erp-co-api" \
      org.opencontainers.image.description="用友 U8+ CO 桥的 HTTP 接口服务" \
      org.opencontainers.image.licenses="Apache-2.0" \
      org.opencontainers.image.version="${VERSION}" \
      org.opencontainers.image.revision="${REVISION}" \
      org.opencontainers.image.source="${SOURCE}"

USER 10001

EXPOSE 8080

HEALTHCHECK --interval=30s --timeout=5s --start-period=20s --retries=3 \
    CMD ["python", "-m", "u8co_api.healthcheck"]

# 监听地址和端口见 U8CO_API_HOST / U8CO_API_PORT；停机宽限 100 秒，给在途的桥调用留时间。
# docker run <镜像> setup|status|keys|oidc|policy|stats|backup|restore|tls … 直接作为 u8co-api 的子命令；其他命令（含缺省的 u8co-api）原样执行。
# 发布流水线传入本镜像的仓库前缀（ghcr.io/所有者），u8co-api setup 写进部署目录。
ARG IMAGE_PREFIX=
ENV U8CO_IMAGE_PREFIX="${IMAGE_PREFIX}"

ENTRYPOINT ["/bin/sh", "-c", "case \"$1\" in setup|status|keys|oidc|policy|stats|backup|restore|tls) exec u8co-api \"$@\";; *) exec \"$@\";; esac", "entrypoint"]
CMD ["u8co-api"]
