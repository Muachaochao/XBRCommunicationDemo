# 光源、风机与振动传感器

在左侧搜索“光源”“风机”或“振动”。双击打开后按 F5，新文档会连接自己的回环模拟器。若需要保留多台实例，按 F6 搜索同一设备并启动两次，分别打开配套客户端。模拟器仅监听 127.0.0.1，光源和风机用 TCP 透传，联调不会占用串口。

| 窗体 | 默认设置 | 无设备验收 |
|---|---|---|
| [光源控制器](baseline/screenshots/field-light.png) | 57600，8 位，1 停止位，Even，TCP 6000，通道 1 | 读出红色、亮度 64。改为蓝色、亮度 187、普通常亮，设置等级 3、地址位 5、脉宽 12，确认写入再读。换通道可验证每个通道独立 |
| [EC 风机](baseline/screenshots/field-fan.png) | 9600，8 位，1 停止位，None，TCP 2000，站号 1 | 读取应急、最低、最高转速，分别为 1200、300、3000 rpm。模拟运行 930 rpm，核对状态与实际转速，将站号改为 2 后再次读取 |
| [振动传感器](baseline/screenshots/field-vibration.png) | TCP 3001，地址 1，间隔 2 秒 | 读三轴加速度、速度、位移、温度、电压和间隔。改为 7 秒后需再读状态确认。实时请求返回 4,096 点，曲线显示末尾 1,024 点，暂停显示时继续收包 |

写入、风机控制、换站及设置时间会先显示目标和参数，取消或切换操作页时不发送指令。示例值只用于本机联调。风机仪表盘以 0 至 4095 rpm 量程显示，回执文本以实际应答为准。保存参数后再次打开不会自动连接、启动服务或重放指令。

## 验收方法

```powershell
dotnet run --project probes/FieldIntegration -c Release
dotnet build probes/ClassicCatalog -c Release
dotnet run --project probes/DesktopSmoke -c Release -- --field --classic-io --baseline
```

- [原版与 Avalonia 逐项记录](baseline/published-field.json)含 26 个默认项、33 个结果、12 次请求和对应的应答或无应答。两个界面分别连接独立的同构模拟器。原版和新版都执行实际控件事件，数值按 .NET Framework 的 G7 显示精度比较。振动实时数据一次 36,864 字节，核对整段长度、前 96 字节及完整 SHA-256。
- 原版风机和振动传感器使用原版连接按钮。光源基类的 Open 会打开串口，光源对照为 WinForms 注入已连接的本机 TCP 通道后使用原读写按钮。新版 TCP 路径直接打开 PipeTcpNet，保留原驱动读写。COM 只在手动选择串口连接时使用。
- HSL 13.0.4 的振动回调在 .NET 10 连续收到大量缓存数据时会同步递归。新版保留 HSL 长帧组包与校验，改用单个异步循环收取 9 字节短帧和可变长状态帧。短帧按原版判定起始字节，状态帧另核对地址、长度、校验和尾标。普通连接断开等待 10 秒再试，可取消。主动断开、关闭文档和停止配套服务不会重新连接。
- 服务探针 128 项涵盖 4 色 × 6 模式、风机状态和换站、连续两批 4,096 点、混合长短帧、拆包、前置杂字节、异常长度、坏校验、地址错误、接收中断、主动取消和端口释放。离屏界面另测断线重连及取消。尚未使用物理串口、光源、风机或传感器。

[小窗口光源](baseline/screenshots/field-light-small.png) · [小窗口风机](baseline/screenshots/field-fan-small.png) · [小窗口振动](baseline/screenshots/field-vibration-small.png)
