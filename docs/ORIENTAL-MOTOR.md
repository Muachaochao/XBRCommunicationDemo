# 东方马达 MRC01 / MRCU

在左侧搜索 `MRC01` 或 `东方马达`。选择“本机联调”或按 F5，工作台会在独立文档中启动回环控制器，建立 TCP 会话，交换周期 UDP 数据，采集两项输入值。也可以按 F6 启动多个实例，分别打开配套客户端。模拟器不执行机械运动。

![周期 I/O 和字节检查](baseline/screenshots/motor-input.png)

## 操作

- 在 Motor Data 选择输入区或输出区。输入反映控制器上报的内容，输出是随下一周期发回的缓存。地址按字节计数，两区各 172 字节。点击字节或用方向键移动，右边按小端格式解析。偏移 171 只剩一个字节，较长类型显示为“—”。
- 按 F11 或点“放大”，可在小窗检查最后一行。暂停只冻结字节表、序号和显示条数，通信、接收速率与数据表采集继续。选“复制 HEX”复制当前显示区域。收发原帧在报文页和 Ctrl+L 里查看。
- 首读和批量默认 `input[48]`，另设独立写入地址 `output[0]`。在“模拟服务端”中写入 `input[48]`，等待一次周期后从客户端读该位置。在客户端写 `output[0]`，再从模拟端读 `output[0]`。本页填入地址的按钮不会自动写入。
- 使用读写按钮前先停止点表采集。两页可分别管理，停止表格不会断开周期通信。中断后超时提示会标明最后一帧，断开连接会清空该会话显示。
- 原版地址表来自 [FormOrientalMotorCip.cs](../HslCommunicationDemo/PLC/OrientalMotor/FormOrientalMotorCip.cs)。77 行保留原文。三项输入区间的终点名称写作 output，填入时采用输入起始偏移和真实字节数。

![1000×700 F11 全览](baseline/screenshots/motor-focus.png)

## 参数和边界

| 参数 | 新建默认值 | 说明 |
|---|---|---|
| TCP | 44818 | 连接超时 5000 ms。F5、F6 使用空闲端口 |
| RunIdleHeader | 1 | 支持十进制和 0x 前缀。原版旧 XML 没有此项时使用 0 |
| RPITime | 100 ms | 周期参数。界面单独按 100 ms 刷新 |
| ActualTimeout | 2 | 建立连接时用于计算超时参数 |
| UDP | 连接后显示 | 实际端口由握手结果决定 |

本机模式在 127.0.0.1 使用 HSL 设备接口和本项目的回环适配器，覆盖 RegisterSession、Forward Open 和两区读写。模拟器仅处理指定控制器的测试参数，不实现任意 CIP 路由和运动学。多客户端共用同一控制器时，最后到达的有效输出覆盖前一份，建议使用独立实例。

**外部控制器仅供现场核验**。需要在当前连接明确勾选。该选项不会写入保存列表或 XML。外部模式调用现有 HSL `OrientalMotorEipNet`，会监听 UDP 并持续回复整个输出区，初值为零。请先确认控制器和现场隔离条件。无实物的回归只启用本机模式。

## 验收

[通信测试](baseline/motor.json)覆盖端口冲突、双实例、多客户端、字节边界、点表、数组、批读、收发统计、超时、关闭后端口重用和只读控制器。

[原版对照](baseline/published-motor.json)从原版 EXE 获取参数和地址表，向原版 HSL 的 UDP 接收循环提供只绑定本机的套接字，调用真实窗体的刷新逻辑。对照连接请求体时仅统一每次生成的目标到发起端连接 ID。向两端送入相同的三组数据并比较完整输出帧。第二帧暂停显示，核对界面和底层读数。没有触发原版的全网卡连接按钮或访问现场设备。

```powershell
dotnet run --project probes/MotorIntegration -c Release
dotnet run --project probes/DesktopSmoke -c Release -- --motor --classic-io
```

在仓库根目录执行，完整对照需要配置原版依赖并先构建 ClassicCatalog。
