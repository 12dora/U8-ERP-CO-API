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
离线安装（Linux $arch，需要 Docker 和 Docker Compose）

1. 导入镜像:
   docker load -i $name.tar.gz
2. 生成部署目录（连接文件先放进 ./u8co）:
   docker run --rm -it --user 0 -v "\$PWD/u8co:/setup" $api setup --image-prefix ${api%/*} --image-version $version
3. 启动:
   cd u8co && docker compose up -d

单据事件服务另需 redis:7-alpine：在能联网的计算机上执行
docker pull --platform linux/$arch redis:7-alpine && docker save redis:7-alpine | gzip > redis.tar.gz
传过来后 docker load -i redis.tar.gz。

全部说明见项目文档 docs/linux.md。
TEXT
echo "$out/$name.tar.gz"
