meta.json 是桥服务 meta 路由的静态快照（单据类型、档案、总账、路由、第二级写入的调用点），labels.json 是标准字段的中文名称，二者由生成器读取，请勿手动修改。
重新生成 meta.json：`u8co-bridge.exe --dump-meta --out docs/ref/_data/meta.json`（档案字段表读 U8 安装目录的 RsXml，必要时加 `--u8-home <目录>`）。
重新生成 labels.json：使用从空白建立的种子账套，获取 meta/fields 返回的标准名称，不含用户自定义项（cdefine*、chdefine*、cfree*）。
