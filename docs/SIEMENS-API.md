# 西门子 Web API 联调

在西门子分组打开 **WebApi**，或按 Ctrl+P 搜索 WebApi。原生页面使用 HSL 13.0.4 的 `SiemensWebApi`，保留默认主机 `127.0.0.1`、端口 `443` 和变量 `"全局DB".Static_14`。上游对照 [窗体](../HslCommunicationDemo/PLC/Siemens/FormSiemensWebApi.cs) 和 [特殊功能](../HslCommunicationDemo/PLC/Siemens/SiemensWebApiControl.cs)。

## 无设备操作

1. 按 F5 打开独立联调页，程序选择空闲端口并启动一台回环模拟器。两路 Int16 表达式开始变化，工作台每 250 ms 读点表。也可以按 F6 选择西门子 Web API，启动后点配套客户端。
2. 在“特殊功能测试”里点“填入模拟示例”和“批量读取”。变量之间使用英文分号，保留数据块名称两侧的双引号。视图可切换变量值、JSON 或 Hex、C# 示例。需要完整原始字节时只保留一个变量，再点“原始读取”。
3. 读时钟，把日期改成 `2024-02-29 23:59:58.678`，点“写入时间”后再次读取。此操作写的是指定的 S7 DATE_AND_TIME 变量。示例中的时钟独立于两路动态数据。
4. 可以边采集边查看 Version、Ping 和 CPU 状态。需用通用读写页改数值时，先停止数据表采集和模拟写入，避免下个周期覆盖。用“模拟服务端 → API 调用”核对同一批次的请求顺序、变量、写入内容和响应。
5. 连接后自动收起参数。点标题右侧箭头展开，断开按钮仍在标题栏。其他原生读写页连接后也能手动折叠。关闭联调文档会停止采集、注销会话并释放端口。

[浅色页面](baseline/screenshots/siemens-api.png) · [1000 × 700 深色页面](baseline/screenshots/siemens-api-small.png) · [模拟调用](baseline/screenshots/siemens-api-server.png) · [代码示例](baseline/screenshots/siemens-api-code.png)

| 初始变量 | 类型 | 模拟器初值 |
|---|---|---|
| `"全局DB".Static_14` | Int16 | 123，F5 后为入口温度 |
| `"全局DB".Static_18` | Int16 | 456，F5 后为出口温度 |
| `"全局DB".温度` | Float | 25.5，原始字节 `41 CC 00 00` |
| `"全局DB".标志` | Bool | true |
| `"全局DB".产品名` | String | 装配线 A |
| `"全局DB".时钟` | DATE_AND_TIME | 2026-01-02 10:20:30.000 |

## 通信与数据边界

- 外部设备使用 HSL 默认 HTTPS。仅当主机为 127.0.0.1 或 localhost，且目标端口正在由当前进程的 Web API 模拟器使用时，才会连接 127.0.0.1 的 HTTP，并强制发送空用户名和空密码。模拟器不校验设备身份、权限、证书或 CPU 固件版本，禁止监听外部网卡。连接失败不会自动切换通信方式。
- 登录信息不随保存、复制、F5、历史、XML 迁移。登录请求结束即清空密码。此驱动不提供手工报文、客户端原始抓取或通用批量页。客户端与模拟服务端都不缓冲原始 HTTP，服务端只展示最近 200 条模拟方法和数据摘要，隐藏登录内容。模拟数据值仍可见，联调请使用合成数据。
- HSL 的 Web 驱动没有二进制通信管道，超时使用 HTTP 请求超时。读写与点表共用服务的串行队列。变量按大小端规则交由 HSL 转换，String 使用协议的符号值接口。批量最多 64 个变量。时钟使用 S7 的 8 字节日期格式，支持 1990–2089 年。
- 回环服务只实现上述客户端实际使用的 JSON-RPC 请求。原始读取按单个变量返回完整字节，未知变量读报错，允许写入时可添加模拟变量。数据池最多 256 个变量，每个最多 8192 B。新建原始变量不能推断真实 CPU 的符号类型，建议按原始字节或指定读写类型核对。只读模式禁远程写，保留本地数据池初始化。

## 可复查的验收

| 范围 | 复现与结果 |
|---|---|
| [通信](baseline/siemens-api.json) | `dotnet run --project probes/SiemensApiIntegration`，72 项。含无效变量、数组、边界值、中文、毫秒、禁止写入、数据池重载、禁原始记录和端口复用。 |
| [原版 EXE 与 Avalonia](baseline/published-siemens-api.json) | 先构建同配置的 ClassicCatalog。运行 `dotnet run --project probes/DesktopSmoke -- --siemens-api --classic-io`，84 项。两边均用空登录字段和同样的回环服务，原版在点击连接前将公开的 UseHttps 设为 false。实际点击连接、原始读取、五变量读取、版本、Ping、时间读写再读、断开。核对 3 个默认值、4 个输出和 13 条方法调用。对比保留批次、顺序、方法、变量、模式、写入内容与响应，排除动态 ID、会话标记和 HTTP 头。原版时间框只显示到秒，另比对毫秒对应的底层字节。 |
| [XML](baseline/published-devices.tsv) | 13.0.4 原窗体加载后另存，IP、端口、点表由工作台重新导入，用户名与密码写为空。 |
| [F6](baseline/server-center.tsv) | 本机客户端和模拟端双向核对，关闭后复用同一端口。 |

本轮没有连接现场 PLC。实际证书、权限、符号表、硬件时序及长时间掉线仍待现场验收。
