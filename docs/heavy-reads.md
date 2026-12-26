# 大量查询与只读副本

本服务的读取经 U8 的正式数据库完成，适合业务系统按单据、按档案读取和增量同步。数据仓库、全量导出、跨年统计这类大量查询，应安排在空闲时间，或改为查询自己搭建的只读副本。

只读副本由使用者自行搭建和维护，本服务不提供副本功能，也不连接副本。

## 先减少读取量

| 需要 | 做法 |
| --- | --- |
| 跟踪单据变化 | 用[事件服务](events.md)接收变化，再读取变化的单据，不要定时全量重读 |
| 列表和明细 | 用日期、状态等条件缩小范围，按页读取；用 `fields` 只取需要的列（[响应裁剪](guide/conventions.md#fields-compact)） |
| 档案 | 在调用方缓存，按变化事件更新 |
| 报表 | 同一条件的结果在调用方缓存，不要由每次页面访问触发 |

## 安排在空闲时间

- 避开开单高峰、月末结账、存货核算记账和数据库备份的时间。
- 依次执行，不要并发。读取与写入共用桥的处理能力，见[配置参考](configuration.md)中的限流和并发设置。
- 按账套、按月分批，记录已完成的批次，中断后从断点继续。
- 首次全量同步先在测试账套上测出每页耗时，再估算总时间。

## 只读副本

副本适合直接用 SQL 做统计。数据的新旧取决于同步方式：

| 方式 | 数据延迟 | 条件 |
| --- | --- | --- |
| 每日备份后还原 | 一天 | 任何版本的 SQL Server；还原期间副本不可用 |
| 日志传送 | 数分钟到数小时 | 源库为完整或大容量日志恢复模式，两端 SQL Server 主版本相同；副本以 `STANDBY` 方式还原。还原日志时要断开正在执行的查询，否则还原要等查询结束，由还原作业的设置决定 |
| Always On 可读辅助副本 | 数秒 | 企业版；要改动正式数据库的部署，由数据库管理员评估 |

多数统计用每日还原即可。

### 每日还原的步骤

1. 在正式数据库上做仅复制的完整备份，不影响已有的备份计划：

   ```sql
   BACKUP DATABASE [UFDATA_801_2026] TO DISK = N'E:\replica\UFDATA_801_2026.bak'
       WITH COPY_ONLY, INIT, CHECKSUM;
   ```

2. 把备份文件传到副本服务器。副本服务器的 SQL Server 版本不能低于正式服务器。
3. 断开副本上的连接，还原并设为只读。第一次还原时还没有这个库，跳过 `ALTER … SET SINGLE_USER` 一句：

   ```sql
   USE master;
   ALTER DATABASE [UFDATA_801_2026] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
   RESTORE DATABASE [UFDATA_801_2026] FROM DISK = N'E:\replica\UFDATA_801_2026.bak'
       WITH REPLACE, CHECKSUM,
            MOVE N'<数据文件逻辑名>' TO N'D:\data\UFDATA_801_2026.mdf',
            MOVE N'<日志文件逻辑名>' TO N'D:\data\UFDATA_801_2026.ldf';
   ALTER DATABASE [UFDATA_801_2026] SET READ_ONLY WITH ROLLBACK IMMEDIATE;
   ALTER DATABASE [UFDATA_801_2026] SET MULTI_USER;
   ```

   逻辑名用 `RESTORE FILELISTONLY FROM DISK = N'…'` 查看。
4. 需要操作员、账套名称或会计期间时，同样还原 `UFSystem`。
5. 统计程序显示的数据截止时间取备份的时间（`RESTORE HEADERONLY` 的 `BackupFinishDate`），不是还原完成的时间。还原失败时告警。

### 注意

- **权限：** 副本不经过 U8 登录，U8 的功能权限和数据权限都不起作用。为统计程序建立只读登录，只授予需要的表或视图。
- **安全：** 副本与正式数据库含有同样的数据，按同样的要求限制访问、保存备份文件。
- **不要写回：** 副本上的修改会在下次还原时丢失。写入一律经本服务或 U8 客户端。
- **不要把副本登记到 U8，也不要让桥连接它：** 桥的数据库地址取自 U8 登录。
- **表结构：** U8 打补丁或升级后列可能变化，统计用的 SQL 需要重新核对。
- **许可：** 副本服务器的 SQL Server 需要相应的许可；开发版不能用于正式用途，Express 版限制单库大小（SQL Server 2022 及以前为 10 GB）。
