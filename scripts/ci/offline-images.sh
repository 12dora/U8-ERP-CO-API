#!/usr/bin/env bash
# 把本机已有的两个镜像打成离线安装包，并写一份导入说明。
# 用法: scripts/ci/offline-images.sh <版本> <架构 amd64|arm64> <输出目录> <接口镜像> <事件服务镜像>
# 产出: u8-erp-co-images-<版本>-linux-<架构>.tar.gz（docker load 可直接导入）和同名 .txt。
# Redis 镜像不随包分发（它有自己的许可证），事件服务需要时由使用者自行拉取。
set -euo pipefail

if (($# != 5)); then
  sed -n '2,5p' "${BASH_SOURCE[0]}" >&2
  exit 2
fi
version=$1 arch=$2 out=$3 api=$4 events=$5
case "$arch" in
  amd64 | arm64) ;;
  *)
    echo "架构只能是 amd64 或 arm64: $arch" >&2
    exit 2
    ;;
esac

for image in "$api" "$events"; do
  found=$(docker image inspect --format '{{.Architecture}}' "$image")
  if [[ $found != "$arch" ]]; then
    echo "$image 的架构是 $found，不是 $arch" >&2
    exit 1
  fi
done

mkdir -p "$out"
name="u8-erp-co-images-$version-linux-$arch"
docker save "$api" "$events" | gzip -n > "$out/$name.tar.gz"
cat > "$out/$name.txt" <<TEXT
离线安装（Linux $arch，须已安装 Docker 与 Docker Compose 2.20.2 及以上版本）

1. 将发布附件中的 install.sh 与本压缩包（$name.tar.gz）置于同一目录。
2. 在该目录运行安装脚本（自动识别并导入同目录离线镜像包，导入完成后提示输入授权码）：
   - 授权码安装：
     sudo sh ./install.sh
     授权码在 U8 应用服务器上生成，也可使用 --auth-code <授权码> 传入。
   - 连接文件安装：
     sudo sh ./install.sh --connect <连接文件.u8co-connect>
   - 升级已有部署目录（缺省 /opt/u8co）：
     sudo sh ./install.sh --dir /opt/u8co

安装完成后可使用 u8co status、u8co check 管理服务。

事件推送服务使用 Redis 时另需 redis:7-alpine：在可联网计算机执行
docker pull --platform linux/$arch redis:7-alpine && docker save redis:7-alpine | gzip > redis.tar.gz
传至目标计算机后执行 docker load -i redis.tar.gz。

完整说明见项目文档 docs/linux.md。
TEXT
echo "$out/$name.tar.gz"
