# XBR 通信工作台

## XBR 独立版

开发自己的工业通信项目，请从 [Xbr.Sdk 与独立工作台](standalone/README.md) 开始。构建入口为 [standalone/Xbr.slnx](standalone/Xbr.slnx)。该目录可以单独复制和编译。基础 SDK 面向 .NET 8，桌面和命令行面向 .NET 10。

在仓库根目录运行 `dotnet run --project standalone/src/Xbr.Studio -c Release -- --demo modbus-tcp`，可通过本机回环查看点表、趋势和收发报文。运行 `./tools/Test-XbrIndependent.ps1` 独立验收并生成发布包。驱动覆盖、数据证据和未验收项见[独立版验收](docs/INDEPENDENCE.md)。

## 兼容版

下文保留原有工作台的功能、安装和迁移记录。兼容版的原生页面覆盖率仅表示界面迁移进度。

从 [HslCommunication 示例](README.upstream.md) 迁移到 **Avalonia 12 桌面端**。工作台用 TKCode.Arc 的停靠布局、组件和图表，标准控件和数据表使用 Semi.Avalonia 主题。界面状态通过 CommunityToolkit.Mvvm 管理，通信服务调用本机 HSL 库。

![HSL 起始页](docs/baseline/screenshots/hsl-start.png)

默认使用 [HSL 起始页](docs/baseline/screenshots/hsl-wide.png)，点击厂商图标可以筛选设备。右上角可切换到带有常用设备和最近记录的 [联调工作台](docs/baseline/screenshots/workbench.png)。在“视图”菜单中可独立切换 [经典设备栏](docs/baseline/screenshots/explorer-classic.png) 和 [宽松设备栏](docs/baseline/screenshots/explorer-modern.png)。两项偏好在重启后保留。

## 没有 PLC 也可以试

1. 在起始页选择 Modbus TCP、西门子 S7-1200、三菱 MC 3E、欧姆龙 FINS 或其他示例，点“本机联调”。
2. PLC 示例在回环地址启动服务，生成两路示例数据并显示曲线。切到“数据表”可以核对当前值，停止采集后双击当前值可写入并回读。
3. 按 `Ctrl+P` 搜索设备、命令、已打开的文档或已保存的连接。按 `Ctrl+K` 在左侧按名称、型号或正则表达式筛选，输入 `S71200` 也能查找 `S7-S1200`。双击设备开新文档，拖动页签可并排比较。
4. `F5` 新开当前协议的本机示例，不复用正在编辑的目标地址。按 `Ctrl+S` 保存连接与点表，`Ctrl+Shift+S` 另存，`Ctrl+W` 关闭当前文档并释放资源。

在“实时曲线”里点击点位旁的线条更改颜色与虚线，采集中也能调整平滑、线宽和时间窗。时间窗填 0 会显示全部保留数据。按 `F11` [放大或还原曲线](docs/baseline/screenshots/curve-focus-small.png)。

![本机联调的两路曲线](docs/baseline/screenshots/curve-styles.png)

## 按类型读写

在“读写”页选择“按类型”，可以直接点原版的 short、ushort、float 等按钮。结果支持 Dec、Hex、Bit、历史搜索和重复值折叠。Arc 代码块会显示最近一次 HSL 调用。定时写入会先显示目标、值和次数，确认后开始。[查看操作步骤和报文对照](docs/REGISTER-OPS.md)。

![按类型读写](docs/baseline/screenshots/read-by-type.png)

从批量读取、客户端报文或模拟服务端点开[字节查看器](docs/BYTE-INSPECTOR.md)，可以按偏移对照四种字节序、整数、浮点、位和文本。点击[定位数据区](docs/baseline/screenshots/bytes-response-small.png)可跳到 Modbus 有效载荷。

## 用电子表格编辑点表

选择“数据表”，停止采集后打开“电子表格”，可以从 Excel 粘贴点位、向下填充、撤销，再核对变更。应用点表不会向设备发指令。XML 和 HSL CSV 支持从剪贴板追加，初始值单独预览和确认写入。详见[点表操作与报文对照](docs/POINT-TABLE.md)。

![点表批量编辑](docs/baseline/screenshots/point-sheet-small.png)

## 从设备列表找到协议

- 连按两次 `F5` 后，在“窗口”中选择“当前文档移到右侧”，可[并排对照两台设备](docs/DOCUMENTS.md)。`Ctrl+M` 还原分屏，`Ctrl+Shift+D` 复制参数，`Ctrl+Shift+T` 重新打开关闭的设备。
- 按 `F7` 打开[活动文档](docs/ACTIVITY.md)，从底栏直接查看连接和采集。按 `Ctrl+L` 看[报文日志](docs/baseline/screenshots/journal.png)，可按文档和收发方向筛选，定位回原页面。
- 用“调试 → [日志记录与分析](docs/LOG-WORKSHOP.md)”写入、筛选和分析 HSL 日志，支持独立示例、三线程并发测试与清空前备份。
- 按 `Ctrl+,` 打开[工作台设置](docs/WORKBENCH-SETTINGS.md)，可设置窗口置顶、退出确认、时间精度、Bool 位串和定时读写失败后的行为。
- 按 `Ctrl+Home` 返回起始页。点击[设备图谱](docs/baseline/screenshots/device-map.png)中的品牌可筛选设备。`F1` 展示本地 HSL 版本和[原版更新摘要](docs/baseline/screenshots/versions.png)，`Ctrl+Shift+K` 查找[快捷键](docs/baseline/screenshots/shortcuts-small.png)。
- 在左侧右键选中协议，选择新建本机联调或定位配套虚拟服务器。定位只会在管理面板选中对应协议。对常用协议按 `Ctrl+D`，用星标按钮在[常用设备](docs/baseline/screenshots/catalog-favorites.png)中筛选。
- 用 `Ctrl+B` 搜索保存列表。设备列表保留协议入口，保存列表可为一个协议存储多组参数。[操作与原版对应关系](docs/DEVICE-LIST.md)

## 分开运行服务器和客户端

1. 按 `F6` 打开[虚拟服务器](docs/baseline/screenshots/server-center.png)，搜索 Modbus。端口留空会分配本机端口，也可手动指定。点“启动服务”，再点“连接客户端”。
2. 在客户端地址 `100` 写入 `173`，点击读取。回到 F6，在同协议下启第二台服务器，打开配套客户端读取相同地址，初始值为 `0`。从实例列表可定位到数据池、报文和日志。
3. 关闭管理面板会保留服务。停止指定服务时，该实例的配套客户端会一起断开。重新启动后可再次配对。[150 项配对的实测操作](docs/baseline/server-center.tsv)

## 保存与导入设备

`Ctrl+S` 输入 `装配车间:一号线:主站` 可建立多级分组。在[保存列表](docs/baseline/screenshots/saved-groups.png)按名称、协议或地址查找。双击定位文档，`Ctrl+Enter` 打开独立副本。原版明文 devices.xml 可从列表右上角导入和导出。导入不自动连接，重复 GUID 跳过，特殊字段兼容范围见[设备列表说明](docs/DEVICE-LIST.md)。

## 查看模拟器通信

打开“模拟服务端”，通过分段控件切换本地数据池、模拟写入、收发报文、在线客户端和服务日志。收发报文显示 HSL 服务端回调记录。暂停刷新可以固定当前表格，关闭记录仅保留收发计数。每个监听器在内存中保留最近 200 帧，单帧最多 4096 字节。详情见 [PLC 与服务端](docs/PLC-MIGRATION.md)。

![模拟器报文](docs/baseline/screenshots/server-frames.png)

## 覆盖范围

当前 13.0.4 对照包有 **47 组、238 个入口**。其中 **211 个原生入口** 完成本机用例，**27 个入口** 在单独的经典窗口打开。设备树沿用原版排序、名称和图标。原生入口表示已有 Avalonia 操作页，仍需逐项核验厂商专用命令。

| 范围 | 本轮可用内容 |
|---|---|
| [PLC 与仪表](docs/PLC-MIGRATION.md) | TCP、UDP、串口通道、协议参数、地址示例、标量与数组、采集、虚拟服务端、数据池及表达式 |
| [F6 联调模拟](docs/LOCAL-PEERS.md) | 51 个独立服务端与 99 个配套模拟器，支持 SLC、DF1、南京自动化 DCS、宇电 AIBUS、[德力西三相电参数](docs/baseline/screenshots/delixi-power.png) |
| [光源、EC 风机与振动](docs/FIELD-DEVICES.md) | 四色六模式、风机状态与换站、三轴振动曲线和状态间隔，支持[小窗口查看](docs/baseline/screenshots/field-vibration-small.png) |
| [DAM3601 温度采集](docs/DAM3601.md) | 128 路温度、数值表、单路趋势，按 F11 进入[全览](docs/baseline/screenshots/dam-overview.png) |
| [傅立叶变换、滤波与 PID](docs/SIGNALS.md) | 对照原版 4,480 个输出点。点击实时曲线的 FFT 可[分析采样快照](docs/baseline/screenshots/signal-plc.png)，原页继续采集 |
| [HTTP 与 Web API](docs/HTTP-WORKBENCH.md) | 7 种方法、5 种请求体、自定义请求头、200 条历史、[本机虚拟 PLC](docs/baseline/screenshots/http-plc.png)、[RPC 注册表和调用统计](docs/baseline/screenshots/http-registry.png) |
| [SECS/GEM 与 HSMS](docs/SECS-GEM.md) | 71 条主机模板、56 条设备应答、2 条可选 S7 示例、[双向消息](docs/baseline/screenshots/secs-messages.png)、GEM 操作、控制帧和 XML 交换 |
| [Open Protocol](docs/OPEN-PROTOCOL.md) | 37 个客户端预设、31 个发布模板、[报警订阅与确认](docs/baseline/screenshots/open-alarms.png)、拧紧结果和自定义字段解析 |
| [读码和称重](docs/READERS.md) | SR2000 读码及状态、DL-EN1 传感器、SICK 条码 TCP/UDP 接收、托利多称重与[实时曲线](docs/baseline/screenshots/toledo-weight.png) |
| [Modbus TCP](docs/MODBUS-TCP.md) | FC23、站号搜索、批量读写、解析子表、点表 XML、历史 CSV、曲线、普通及原始报文 |
| [DL/T 电表](docs/baseline/screenshots/dlt698.png) | 645-1997、645-2007、698，含串口、网络与虚拟电表，按数据标识读值及写后校验 |
| [IEC 60870-5-104](docs/baseline/screenshots/iec104.png) | 总召、变位、模拟站、点值与品质、写入反馈、ASDU 记录 |
| [西门子 Web API](docs/SIEMENS-API.md) | 多变量读取、原始字节、时间与 CPU 状态、[小窗口联调](docs/baseline/screenshots/siemens-api-small.png)，回环测试不使用现场登录信息 |
| [Redis](docs/REDIS.md) | [客户端、键树、订阅与数据复制](docs/baseline/screenshots/redis-workshop.png)，支持五种类型、16 个本机数据库、两实例定时同步及报文查看 |
| [KNX UDP](docs/KNX.md) | [组值读写、地址转换和 Modbus 映射](docs/baseline/screenshots/knx.png)，F5 与 F6 提供本机 UDP 网关，支持多通道通知和双向报文查看 |
| [西门子 S7-PLUS](docs/S7-PLUS.md) | [Browser 数据块、数组和结构](docs/baseline/screenshots/s7-plus-browser.png)、符号转 LID、可见行刷新、点表和写后回读。F5/F6 用本机 S7-1200 练习，尚无 S7-PLUS 实机报文对照 |
| [LS CPU](docs/LS-CPU.md) | 仅本机 TCP 透传，[D100、T100 单字读写](docs/baseline/screenshots/ls-cpu-small.png)、MB100 只读、点表和曲线 |
| [西门子 MPI](docs/SIEMENS-MPI.md) | 实验性回环、握手、块号与位读、拆包和确认帧、[双实例报文](docs/baseline/screenshots/mpi-frames.png) |
| [东方马达 MRC01 / MRCU](docs/ORIENTAL-MOTOR.md) | 本机 TCP 和 UDP 周期通信、两区读写、77 条地址示例、[F11 字节检查](docs/baseline/screenshots/motor-focus.png) |
| [KUKA](docs/KUKA.md) | [七项运行概览](docs/baseline/screenshots/kuka-overview-small.png)、25 项可检索地址、坐标解析、单写与写后回读、会话、代码和本机演练 |
| [机器人](docs/baseline/screenshots/efort.png) | 原版机器人分组 13 个入口，含 ABB、FANUC、KUKA、安川、雅马哈、埃斯顿、EFORT 新旧版与现代 UDP |
| [FANUC 0i 数控](docs/baseline/screenshots/cnc-editor.png) | 查询、45 个示例节点、编辑、XML 导入导出、20 项自检 |
| [消息通信](docs/baseline/screenshots/mqtt-client.png) | MQTT 发布订阅、保留消息、同步通信，WebSocket 文本、二进制、广播与问答 |
| [本地调试](docs/baseline/screenshots/byte-transform.png) | 字节、字节序、编码、校验码、正则表达式及流水号 |
| [TCP、UDP 与串口调试](docs/baseline/screenshots/terminal-tcp.png) | 自定义收发、分段延时、单播及广播、握手、数据包 XML、暂停与筛选 |
| [自由协议](docs/baseline/screenshots/freedom.png) | TCP、UDP 与串口完整帧收发，按 stx 偏移取数据，提供示例和写后回读 |
| [CJ/T 188 水气表](docs/baseline/screenshots/cjt188-list.png) | 网络和串口、表地址、累计流量、历史用量、价格与金额，本机模拟表 |
| [三菱 iQ-R](docs/baseline/screenshots/melsec-r.png) 与 [LS Cnet](docs/baseline/screenshots/lsis-cnet.png) | R 系列扩展地址、Cnet 透传与串口，支持本机模拟、数组和监控 |
| [图尔克 RFID](docs/baseline/screenshots/turck-rfid.png) | 载码体 UID、块明细、ASCII、跨块读写与虚拟读写器 |
| [客户端收发](docs/baseline/screenshots/client-frames.png) | TX/RX、时间与内容筛选，Modbus 功能码、异常和地址解读，选中发送帧可填入编辑器 |

[逐项设备清单](docs/baseline/device-matrix.tsv) · [PLC 报文对照](docs/baseline/published-plc.json) · [Modbus 报文对照](docs/baseline/published-modbus.json) · [验收标准与证据](docs/ACCEPTANCE.md) · [8 小时回环与界面长测](docs/SOAK.md) · [组件与源码来源](docs/UPSTREAM.md)

本机模拟通过的范围以记录为准。未进行实物 PLC、物理串口、现场机器人或整套原版全部操作的验收。界面上的经典窗口标志可用于打开原版示例中保留的功能。

## 在 Windows 上运行

安装 .NET 10 SDK 和 Windows Desktop 运行时。经典窗口及原版对照需 .NET Framework 4.8.1。依赖由使用者从自己的原版安装包提供。当前使用 HslCommunication.dll 13.0.4.0。

```powershell
.\tools\Set-HslReferences.ps1 -SourceDirectory '你的 HSL 示例发布目录'
dotnet run --project src/Xbr.Desktop
```

脚本按白名单把依赖放入 Git 忽略的 `lib/hsl`。也可直接使用 `-p:HslReferenceDirectory=本机目录`。仅构建基础桌面端时，可使用 `-NativeOnly`，所需文件为 HslCommunication.dll 和 Newtonsoft.Json.dll。完整示例的依赖支持经典窗口，13.0.4 示例程序可为 FANUC 0i 提供模拟服务。

```powershell
dotnet publish src/Xbr.Desktop -c Release -r win-x64 --no-self-contained -o artifacts/XBRCommunicationStudio
.\tools\Test-Workbench.ps1
```

连接、点表样式、布局及最近记录保存在 `%LOCALAPPDATA%\XbrCommunicationDemo\workbench.json`。恢复连接需要手动点击，口令、实时数据和报文不写入保存列表。XML 点表可包含计算表达式，请只打开可信来源的文件。

## 项目目录

| 目录 | 内容 |
|---|---|
| src/Xbr.Desktop | Avalonia、Arc、Semi.Avalonia 与 MVVM |
| src/Xbr.Communication | 通信队列、协议适配、点表、模拟器与数据转换 |
| src/Xbr.Classic | 可选的经典 WinForms 入口，直接链接官方项目文件 |
| HslCommunicationDemo | 保留的官方源码 |
| probes、docs | 可复现的测试、截图、报文及差异说明 |

保留上游作者署名、授权机制和原版使用条件。本分支不随源码新增分发 HSL 依赖、原版程序、个人配置、授权文件或反编译目录。第三方 UI 组件的许可见 [third-party](docs/third-party)。
