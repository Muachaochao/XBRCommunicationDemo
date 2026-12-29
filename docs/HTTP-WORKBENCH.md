# HTTP 客户端与本机服务

在设备列表搜索 `HTTP`，打开 **Http Web Client**，按 F5。应用在 127.0.0.1 上启动 HSL HttpServer，用系统分配的端口配套客户端，读取 RPC 注册表，再调用 `GET /GetHslCommunication?id=41`，响应应为 `42`。F6 支持再建独立的 Http Web Server。

[请求与响应](baseline/screenshots/http-request.png) · [小窗口](baseline/screenshots/http-small.png) · [虚拟服务](baseline/screenshots/http-server.png) · [RPC 注册表](baseline/screenshots/http-registry.png) · [调用日志](baseline/screenshots/http-calls.png)

## 不接 PLC 的读写演练

1. 从 F5 打开的文档进入「虚拟服务 → 注册设备」。填入 `PLC1`，点击「注册虚拟 PLC」。
2. 进入「RPC 注册表」，搜索 `PLC1/`。双击 `PLC1/WriteInt16`，把请求体改成 `{"address":10,"value":824}`，点击「发起请求」。
3. 再从注册表选 `PLC1/ReadInt16`，请求体填 `{"address":10}`。地址预览应以 `?address=10` 结尾，响应的 `Content` 应为 `824`。[读回界面](baseline/screenshots/http-plc.png)
4. 选 `WriteBool` 和 `ReadBool` 可测试线圈。每个注册名称对应一个独立的 HSL Modbus 内存数据池。移除设备或停止服务后清空。这里没有连接到现场 PLC。
5. 到「调用日志」按路径或方法筛选，在「RPC 注册表」观察次数、总耗时和平均耗时。暂停显示不停止服务。F6 的 HTTP 计数统计已完成的 RPC 和自定义请求，排除注册表读取和框架内部操作。

## 与原版的对照口径

| 项目 | 工作台行为 |
| --- | --- |
| 启用 | 默认 127.0.0.1、端口 80、GET、路径 A、raw、application/json。发送一次 `HSL /Apis`，等待上限 10 秒。普通 HTTP 接口没有注册表仍可请求。 |
| 方法 | GET、POST、PUT、DELETE、OPTIONS、HEAD、TRACE。GET 的 raw JSON 对象可生成查询参数，数组用分号连接。已有查询字符串优先。 |
| 请求体 | 无、form-data 文本字段、raw、x-www-form-urlencoded 和二进制。无请求体时非 GET 会沿用切换前的 Content-Type。文件由用户选择，最大 8 MiB。 |
| 请求头 | 逐行启用和编辑，重名时后项覆盖前项。认证支持 Basic、Bearer 和 API Key，认证字段只在当前页使用。 |
| 响应 | 文本、JSON、XML、Hex、响应头、状态码、字节和耗时。预览有长度限制，另存响应保留原始字节。XML 禁用 DTD。响应上限 8 MiB。 |
| 历史 | 每个工作台保留最近 200 条，单条上限 96 KiB。支持回填、重发、搜索、删除、无痕请求。重发需要相同的主机和端口。F5 初始示例不进入历史。 |
| 缓存 | 每个连接最多缓存 100 条，按 Ctrl+S 随连接保存。原版 XML 支持 Headers、BodyTables、UserSaveApi 及其 HttpExtraParameter、UserWebApis。 |
| 服务端 | 预设端口 12345、自定义路径 /GetA、text/html、启用跨域。支持 11 个本地样例 RPC、动态注册虚拟 PLC、GET/POST 自定义应答和 500 条调用记录。 |

历史位于工作台配置旁的 `workbench.http-history.json`。不保存响应、认证面板的凭据或文件。保存前去掉已知的敏感字段，例如 Authorization、Cookie、API Key、token 和 password。自定义正文和路径可能含业务数据，敏感请求请使用无痕模式，避免缓存或保存连接。

## 验收与差异

- [13.0.4 原版按钮对照](baseline/published-http.json)使用两个客户端向独立回环记录器发送 `HSL /Apis` 以及 10 条请求。核对方法、路径与参数、业务请求的 Content-Type 与自定义启停请求头、请求体和响应字节、页面结果。框架生成的连接、浏览器标识、日期等传输头不计入。原版服务端仅核对默认控件和 XML，避免启动全网卡监听。
- `HttpIntegration` 的 67 项检查覆盖 HSL RPC、异步调用、表单、二进制、跨域开关、并发、超时、主动取消、虚拟 PLC 隔离和停止后重用端口。`DesktopSmoke --http --classic-io` 另测 1000×700 深色界面、历史上限、无痕请求、缓存、回填、注销和读写。
- 客户端采用独立的 .NET HttpClient，保留系统证书校验，禁用自动跳转和跨目标请求。除本机外，可能改变状态的请求需要在 8 秒内再次点击确认。自定义服务只在本机运行，不接收外部网卡连接。文件上传只统计大小。原版的账号示例、HTTPS 服务端、映射外部运行设备和直接保存上传文件仍需经典窗体。
