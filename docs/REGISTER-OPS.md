# 单点读写与定时器

在“读写”页，选择“常用”可通过下拉框指定类型，选择“按类型”可直接点击一排类型按钮。**读行发送一次读取，写行立即发出写请求**。写入默认沿用读取地址，需要两个地址时勾选“独立写入地址”。进入别的页面或关闭程序不会自动保存定时写入任务。

![按类型读写和十六进制结果](baseline/screenshots/read-by-type.png)

## 无实物时复现

1. 按 `F6` 打开虚拟服务器，启动 Modbus TCP 并打开它的配套客户端。确认主机为本机回环地址，端口与服务一致。
2. 选择“读写”，地址填 `100`，长度填 `4`，写入值填 `[1,-2,256,32767]`。切换到“按类型”，点击写入行的 `short` 一次，再点读取行的 `short`。
3. 选择 Hex，结果应为 `[0x1,0xFFFE,0x100,0x7FFF]`。Bit 和原版一样按低字节在前、每个字节从位 0 到位 7 显示。浮点、布尔和字符串保持原值。
4. 连续读取相同数据三次，切到[读写记录](baseline/screenshots/read-history.png)，勾选“折叠连续相同值”。可按地址、类型或结果筛选，复制当前显示内容。切换进制、查看示例、检索和清空记录均不会发出新请求。

每个文档独立保存最近 500 条读写记录，总字符数超过 256 Ki 时优先移除最早记录，始终保留最后一条。成功、失败与耗时统计单独累计。清空会重置记录和计数。通信驱动需要提供匹配的单字节方法才能启用对应的 byte 快捷按钮。用 S7-1200 回环测试单字节写入时，三个连续字节从 `12,34,56` 变为 `12,255,56`。

## 定时读写

读写默认间隔均为 1,000 ms。定时读取首次立即发送，默认遇错停止，可勾选“读失败继续”。同一文档的定时读、定时写和点表采集互斥，避免请求重叠。间隔为请求开始时间的目标间距，慢响应会延长周期。

定时写入需要明确确认。在本机 Modbus TCP 模拟器上选择 Int16，写入值填 `{1:3}`。点击“定时写入”并核对目标、类型和表达式。将次数设为 5 后确认开始，写入顺序应为 1、2、3、1、2。可在“报文”中事先开启记录。

| 写入值 | 含义 |
|---|---|
| `{1:3}` | 每次写一个数，从 1 到 3 循环 |
| `{-1:-3}` | 每次递减，经过 −3 后从 −1 继续 |
| `[1:3]` | 每次写入整个数组 1、2、3 |
| `12` | 每次写入固定值 12 |

默认 10 次，填 0 才会持续写入。审核后修改值、地址或类型需要重新核对。启动时锁定任务参数，正在执行的任务不会跟随输入框修改。切到其他标签时可用文档底部的[停止写入](baseline/screenshots/repeat-stop-small.png)。出错、断开或关闭文档会停止后续请求。已发送的请求可能在停止后才收到应答，已执行的写入不会回滚。

![定时写入核对区](baseline/screenshots/repeat-confirm.png)

## 代码与验收

普通寄存器页面用 TKCode.Arc 的 `CodeBlock` 和 `Highlighting` 显示[最近一次调用](baseline/screenshots/read-example-small.png)。示例中的 `device` 代表已配置并连接的对应 HSL 客户端。示例仅供复制，界面不会执行生成的代码。超长数据不展开。批量解析子表仍使用原有的变量名占位符。

- [22 项显示对照](baseline/published-register-display.json)调用本机 13.0.4 EXE 的真实读写按钮，十进制比较忽略数组外层括号及空格，Hex 和 Bit 逐字比较。两端网络报文仅排除事务 ID。
- [14 对定时写入报文](baseline/published-timer.json)包含正序、倒序、相同起止值和数组。原版首个值通过按钮触发，后续按次调用原有定时事件，避免系统负载改变计数。新版使用实际计时器。比较数值、顺序、请求和应答，不据此推断系统计时精度。
- [代码示例编译](../probes/MonitoringIntegration/RegisterExampleCases.cs)生成 61 个 HSL 调用，包含整数边界、转义、7 种编码和 S7 字符串，随后通过独立项目编译。此步骤不连接设备。

```powershell
dotnet build probes/ClassicCatalog
dotnet run --project probes/DesktopSmoke -- --register --classic-io
dotnet run --project probes/DesktopSmoke -- --repeat --classic-io
dotnet run --project probes/MonitoringIntegration
dotnet build probes/RegisterExamples
```
