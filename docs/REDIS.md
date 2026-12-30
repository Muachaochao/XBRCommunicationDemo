# Redis 客户端、浏览器、订阅和复制

原版「Redis」组的四个入口分别打开对应的原生页签。每个文档独立管理连接和内存。按 `F5` 会另开本机练习，按 `F6` 可将服务端和配套客户端分成两个文档。练习仅监听 `127.0.0.1`，关闭服务后丢弃数据。

![本机浏览器](baseline/screenshots/redis-workshop.png)

## 在本机复核

| 入口 | 操作 | 通过标准 |
|---|---|---|
| [Redis Client](baseline/screenshots/redis-client.png) | 写入键和读取键默认都是 A，次数 1，命令框为 `GET A`。填入 123 写入再读，依次试 INCR、DECR 和 STRLEN。 | 返回 123、124、123、3。切换 RESP2 原文能看到长度头。分别显示读写耗时。 |
| [Redis Browser](baseline/screenshots/redis-browser.png) | 展开「产线」，选择仪表。选字段或新增一行，修改值后点 HSET。输入 `产线:*` 筛选，切到 DB 3 再切回。从客户端首次进入空白浏览器时自动加载。 | 字段更新，数据库隔离。选择带冒号的键能逐级展开。支持设置有效期、永久、重命名和确认删除。 |
| [Redis Subscribe](baseline/screenshots/redis-subscribe.png) | 订阅频道 A 并发布中文消息。再订阅另一个频道，退订 A 后再次发布。 | A 只收到退订前的消息，其他频道仍可用。关页后释放订阅连接。 |
| [Redis Copy](baseline/screenshots/redis-copy.png) | F5 创建两个独立实例。核对源和目标端口，输入匹配条件和间隔，确认后启动定时同步。 | 样本中的字符串、哈希、列表、集合和有序集合都可回读。停止同步后不增加轮次。停止或关闭实例可重新绑定两个端口。 |

手动连接默认 `127.0.0.1` 和 TCP `6379`，库号 0。复制页的目标地址默认为空，端口 6379、库号 0、间隔 1000 ms。写入值和认证密码初始为空。密码仅供当前会话建连，工作台书签和代码示例不保存密码。原版 Redis 窗口不提供通用 HSL 设备列表 XML 字段。本页不会打开原工具保存的连接配置。

### 客户端和浏览器

- 客户端的「随机追加 B」和「保留 B 前 3 项」固定作用在 B。「列表长度」使用写入键。其余快捷键遵循原版的读写键分工。界面分别保留最近 300 条操作结果、500 条订阅消息和 256 条本机命令。报文预览最长 1024 字节。
- 短连接逐次连入指定库。长连接在切库失败并重启服务后，首个操作可能报断线，再次操作会恢复已选库。本机验证每条实际送达的写入都在原库，程序不会自动重试失败的写命令。订阅使用单独的持续连接。客户端、浏览器和复制通过 HSL RedisClient 发送请求，订阅使用 HSL 命令编码并独立管理套接字、确认和关闭。原版 RedisSubscribe 的本机试验中，调用 ConnectClose 后等 12.5 秒发现一条重连。新版主动关闭后等 12 秒，服务端没有新连接。
- 命令输入支持引号、空值和转义。可以试 `SET "工位 A" "运行中"`、`HSET 产线:仪表 压力 0.72` 或 `ZRANGE 产线:节拍 0 -1 WITHSCORES`。普通命令框仅接受已实现的操作，清库需单独确认。写入和删除对手动连接的库同样生效。
- 原版通过 KEYS 取得列表。新版以 [SCAN 游标](https://redis.io/docs/latest/commands/scan/) 分段读取，去重后按名称排序。每轮最多显示 4096 个键，集合预览上限 512 项。可输入匹配模式缩小范围。扫描期间如有并发写入，请手动刷新。
- 类型编辑支持 string、hash、list、set、zset。列表索引从 0 开始，留空追加到尾部。移除指定位置使用临时值配合 LREM，适用于包含重复值的列表。多人同时改动列表时无法保证跨命令原子性。字符串更新使用 KEEPTTL，需目标服务支持。

### 复制边界

- 先核对源库、目标库和匹配范围。只替换匹配的同名键，无关目标键保留。每个键写入独立临时键，写完后设置剩余有效期并改名。复制过程中源库的其他写入不会被冻结，没有跨键事务或持久化恢复。只适用于 UTF-8 文本、单机 Redis 兼容端点和有限数据量。
- 单次复制最多 4096 个键和每键 4096 项。超过范围时要求缩小匹配或报告跳过。遇到单键错误保留错误信息，达到 10 个错误停止。定时任务默认关闭，重新打开书签不恢复同步。清库执行 FLUSHDB，操作前会显示主机、端口、源或目标和库号。
- 原版 [FormRedisCopy.cs](../HslCommunicationDemo/Redis/FormRedisCopy.cs) 在有序集合的内层循环中使用外层键索引。混合五类键时本机原版停在 ZRANGE 和目标 DEL 之后，未发出 ZADD，未收到完成提示。原版对照分为四类键和单成员有序集合两组。新版另测五类混合、同名异类型、保留有效期、取消与定时停止。[混合样本复现记录](baseline/redis-copy-observation.json)
- 本机服务实现 [RESP2](https://redis.io/docs/latest/develop/reference/protocol-spec/) 常用指令子集，支持 16 个 DB、32 个本机 TCP 连接，每库最多 4096 个键，数据和对象估算合计 2 MiB。单个文本参数最多 64 KiB。未覆盖生产环境、集群、TLS、持久化、脚本、全部命令、任意二进制值或压力测试。

## 验收证据

[通信检查](baseline/redis.json)比较 12 条原版 HSL 请求，包含中文、空值、错误恢复、分段和连续 TCP 请求、游标、复制、订阅及端口重绑。[窗口对照](baseline/published-redis.json)比较 13 条客户端和 3 条订阅请求及应答。随机追加的数值取自原版报文，新版命令框重放该值，随机按钮独立检查。浏览器对比数据库数量和键集合，复制对比目标键的类型、字段、列表顺序和分数。画面另测[深色浏览器](baseline/screenshots/redis-browser-small.png)和[本机双实例报文](baseline/screenshots/redis-server.png)。

```powershell
dotnet run --project probes/RedisIntegration -c Release -- --lifetime --baseline
dotnet build probes/ClassicCatalog -c Release
dotnet run --project probes/DesktopSmoke -c Release -- --redis --classic-io --baseline
```
