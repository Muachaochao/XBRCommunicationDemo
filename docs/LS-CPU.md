# LSIS CPU 串口透传

在 LSis Plc 分组打开 LSis Cpu，按 F5 创建一个本机模拟服务和一个已连接的客户端。使用两个独立点做点表采集和趋势显示。要手动写入固定值，先停止点表采集，再在模拟服务端停止表达式，避免模拟值覆盖刚写入的数据。也可以按 F6，在 LSIS CPU 上启动静态服务后连接客户端。

![LSIS CPU 单字读写](baseline/screenshots/ls-cpu-small.png)

### 原版对照

[初始界面](baseline/screenshots/ls-cpu-settings.png)沿用站号 1、9600 8N1、TCP 透传端口 6000，读写及批量地址 MB100。保留官方示例的 Cnet 地址表供查阅。F5 自动选择 TCP 透传和临时端口，首个手动地址切到 D100。工作台仅读写进程内注册的回环服务，未打开实体 COM 口，也没有做实机协议验证。

| 步骤 | 在两边执行的操作 | 预期 |
| --- | --- | --- |
| 1–3 | Int16 读 D100，写 456，再读 D100 | 0、成功、456 |
| 4–6 | Int16 读 T100，写 789，再读 T100 | 0、成功、789 |
| 7 | Int16 读 MB100 | 初始值 0 |
| 新版补测 | 再读 D100，显示十六进制，再恢复十进制 | 456、0x1C8、456 |
| 新版补测 | 按 2 字节批量读取 D100，切换 Int16 显示 | 456 |

原版 HslCommunicationDemo.exe 13.0.4 与新版分别使用新建的服务数据池。两边都走 HSL 的 LSCpu 编码、解码和 TCP 透传。测试触发原版 WinForms 按钮和 Avalonia 按钮，对照地址、显示值和 7 对请求响应。服务端应答由本机模拟器提供。两端匹配说明客户端行为一致，不可据此推定实体 CPU 能处理这些帧。

### 范围与边界

- HSL 13.0.4 对 MB100、MB104、MB108、M100 的单字读取产生相同请求，对 D100 的站号 1 和 7 也产生相同请求。不能由这些字节判断实际地址或站号。模拟仅接受 3 个可区分的示例区，每区一个小端 Int16。其他地址在客户端先行拒绝。
- 原库生成 MB100 单字写入帧时抛出 `ArgumentOutOfRangeException`。MB100 的客户端写入禁用，服务端可预置读数。D100、T100 的单字写入开放 0–32767，原库负数写入会产生额外字符。没有为其他地址、位、数组、多字或站号隔离构造假成功。
- 服务按请求头分帧，写入前用驱动重新组帧，逐字节核对整条请求。以 6 字节文件保存三个单字。非法长度、错误校验、只读服务、分段到达、粘连、数据池恢复、关闭再启、点表失败行隔离均单独检查。
- [通信记录](baseline/ls-cpu.json)包括 58 项检查和原驱动地址别名、写帧样例。界面 52 项覆盖 F5、两个动态点、独立写地址、代码、进制、[常规窗口](baseline/screenshots/ls-cpu-read.png)、1000×700 暗色布局、暂停和释放。原窗体帧见 [PLC 按钮总表](baseline/published-plc.json) 中的 FormLsisCpu。

### 在仓库根目录复跑

```powershell
dotnet build probes/ClassicCatalog -c Release
dotnet run --project probes/SerialPlcIntegration -c Release -- --ls-cpu --baseline
dotnet run --project probes/DesktopSmoke -c Release -- --ls-cpu --baseline
dotnet run --project probes/DesktopSmoke -c Release -- --plc FormLsisCpu
```

单窗体报告保存在 `artifacts/published-plc.json`。只有不指定窗体的完整 `--plc --baseline` 对照通过后才更新仓库总表。
