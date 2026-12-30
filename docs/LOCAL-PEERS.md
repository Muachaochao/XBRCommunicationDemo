# 本机虚拟服务器和仪表联调

打开设备树后右键选择「定位配套虚拟服务器」。工作台跳到 F6 并选中对应的型号，保留相容的分类，清除旧的搜索条件。此时没有监听端口。按 F5 可以另开一个已连接的本机示例。

## 选择服务

![F6 联调模拟](baseline/screenshots/server-adapters.png)

- **独立服务端**对应设备树的原生服务器页面，如 S7、Modbus TCP、ABB Web API。原版入口的名字和顺序不变。
- **联调模拟**为客户端提供本机数据对端，如 S7-1500、KUKA、[东方马达 MRC01 / MRCU](ORIENTAL-MOTOR.md)、DF1、[LS CPU](LS-CPU.md)、宇电仪表。只覆盖已验证的读写或应答，串口使用 TCP 透传，不需要 COM 口。机械手模拟器不会执行运动。
- [Redis](REDIS.md) 使用临时内存库，支持字符串、哈希、列表、集合和有序集合，带订阅消息。复制入口会同时启动第二个本机端口，停服时释放两个实例并清空数据。
- [KNX](KNX.md) 在本机 UDP 网关读写开关量。服务端发送 0，客户端会更新组值和对应的 Modbus 映射。两个文档可分别查看收发帧。
- [S7-PLUS 的 Browser](S7-PLUS.md) 可用合成工程和 S7-1200 回环练习符号读写，无法替代 S7-PLUS 硬件或协议模拟器。
- 端口留空时自动分配。点「启动服务」再点「连接客户端」。在配套客户端操作，在服务文档核对数据池或日志。可以启动同协议的第二台服务，数据彼此独立。
- 仅关闭 F6 面板会保留服务。停止服务会断开其配套客户端并释放端口。手动改连到其他目标的文档独立管理。F6 新建实例限定本机回环。

[逐项配对记录](baseline/server-center.tsv)覆盖启动、连接、协议数据交换、停止和端口重绑。打开成功不计为已完成读写。

## 五种协议的对照步骤

| 设备树 | 原版预填值 | 本机步骤和通过条件 |
|---|---|---|
| AllenBrandly / SLC Net | 44818，A9:0 | 将 B7:4 写入 UInt16 的 5。将 B7:4/1 写为 True，字值应为 7。再将 B7:4/0 写为 False，字值应为 6。N7:4 的值保持不变。 |
| AllenBrandly / DF1 | N7:0，站号 1，源 1、目标 2，9600 8N1 | 两端用相同站号和节点。站号和目标取 16、源取 19，向 N300:300 写入 UInt16 数组 [4112,784,16]，整段和第 301 项读值一致。 |
| 南京自动化 DCS | 502，站号 1，100，ABCD | 连接时完成状态握手，地址 0 可以单独存取。断开后重连核对寄存器。使用站号 14、首地址从 1 开始时另验映射。 |
| 宇电 AIBUS | 地址 10，站号 1，9600 8N1 | 单次写一个参数。分别读取一个字和四个字，核对 PV、SV、状态与参数顺序。在模拟数据池调整 PV、SV，再读四个字。 |
| 德力西 DTSU6606 | 地址 100，站号 1，2400 8E1，ABCD | 按 F5 后进入「电参数」。读取 A/B/C 相电压、电流、三类功率、功率因数和频率。在数据池修改频率并开启定时读取，停止后计数不再增加。 |

![德力西电参数](baseline/screenshots/delixi-small.png)

电参数使用 HSL 的 `ReadElectricalParameters()`，读取从 768 开始的 23 个字。[原版单击与回环数据](baseline/published-delixi.json)对照全部字段和完整 RTU 请求、应答。离屏测试还将频率从 49.98 Hz 改为 50.02 Hz，核对界面是否更新。

SLC 和 DF1 用本地文件式内存实现已测试的 PCCC 子集。最多 128 个逻辑文件，浮点文件按四字节定位。数据池保存、恢复和错误文件处理单独测试。[服务测试](baseline/server-simulation.json)包含扩展地址、数据透明传输和位掩码。物理串口时序、实际传感器精度和控制器专用命令需要设备后再验。

## 重跑

在仓库根目录按 [构建说明](../README.md) 配置本地 HSL 引用。完整回归运行 `tools/Test-Workbench.ps1`。单项可执行以下命令。

```powershell
dotnet build probes/ClassicCatalog
dotnet run --project probes/ServerSimulationIntegration
dotnet run --project probes/DesktopSmoke -- --servers
dotnet run --project probes/DesktopSmoke -- --server-matrix
dotnet run --project probes/DesktopSmoke -- --explorer
dotnet run --project probes/DesktopSmoke -- --power --classic-io
dotnet run --project probes/DesktopSmoke -- --plc FormAllenBrandlySLC FormAllenBradleyDF1Serial FormDTSU6606 FormYuDianAIBus FormDcsNanJingAuto
```
