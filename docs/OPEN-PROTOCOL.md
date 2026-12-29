# Open Protocol 拧紧控制器

## 无设备试用

1. 从“特殊协议”找到 Open Protocol，或按 Ctrl+P 输入 `OpenProtocol`。F5 新建本机联调。默认 TCP 地址为 127.0.0.1，端口 4545。联调时自动改为空闲回环端口。
2. 在 [MID 读写](baseline/screenshots/open-protocol.png) 选择 0010，发送后应看到 0011、数量 002 和编号 001002。也可选 0012，数据域填 001。切换字段、ASCII 和 Hex 核对报文。输入数据域时每行是一个字符串参数，保留空格和前导零。
3. [订阅消息](baseline/screenshots/open-subscriptions.png) 中的 0061 是拧紧结果。按 MID 筛选，核对接收次数和时间。暂停显示时通信仍在运行，恢复后显示最新报文。最多保留 200 种 MID。
4. 在 [报警记录](baseline/screenshots/open-alarms.png) 按“订阅报警”，等待 0071。当前报警按错误码与控制器时间去重，最新 1000 条保留在内存中。0074 是确认消息，0076 是报警状态。发送远程确认需要复核当前报警，取消时不发 0078。停止后可再次订阅。
5. [虚拟服务器](baseline/screenshots/open-server.png) 可以手工发布 0074、0076 等示例。F6 能单独启动服务和配套客户端，再定位到收发记录。此页服务仅监听本机。关闭服务时释放端口及 HSL 13.0.4 构造时创建的定时推送资源。
6. [数据解析](baseline/screenshots/open-rule-editor.png) 选择“填入示例”，更改名称、范围、说明及索引设置，点“应用规则”。按 Ctrl+S 将自定义规则随连接保存。支持原版明文 XML 中的 `OpenParseRules` 和 `OpenParseRuleItem`。导入不会连接或发送。

## 对照规格

- 依据上游 [客户端](../HslCommunicationDemo/OpenProtocol/FormOpenProtocol.cs)、[服务端](../HslCommunicationDemo/OpenProtocol/FormOpenProtocolServer.cs) 和本地 13.0.4 发布包。使用 HSL `OpenProtocolNet` 和 `OpenProtocolServer`。初次连接与自动重连沿用原版 OnConnected 回调订阅 0060。连接版本 1，保活开，强制自动应答关，默认读取 10 / 1 / -1 / -1，默认发布 10 / 10 / 0 / 0。
- 客户端 37 个模板，服务端 31 个。原版服务端标签为 0045 的预设实际填 0044，界面明确显示此差异。0082 的数据按本地时间格式校验。内置 21 套应答与推送字段定义，按 MID 和版本匹配自定义规则优先。范围从第 1 字节开始，包含首尾，N 表示到报文末尾。
- [原版 EXE 与 Avalonia 对照](baseline/published-open-protocol.json) 分别向本机 HSL 服务器发起连接，比较初始参数、逐项选择的模板、两组列表结果、订阅与取消、关闭。记录的 7 个请求、7 个应答完整包含终止字节。独立定时的推送、相应自动应答和心跳不参与逐字节比较。原版服务端只读取预设，其原按钮会绑定所有网卡。
- `dotnet run --project probes/OpenProtocolIntegration` 覆盖 123 项检查，包括重复订阅、重连、额外订阅、解析范围、缓存边界和释放。桌面探针使用 `--open-protocol --classic-io`，还验证[小窗](baseline/screenshots/open-small.png)、暂停、确认取消、确认后状态和保存恢复。
- 已核对 TCP 本机模拟。没有驱动真实拧紧工具。非本页回环目标的工具启停、校准、任务切换和自定义写入等需再次确认，只有再次发送相同参数才提交。设备支持的功能和允许操作以现场控制器为准。
