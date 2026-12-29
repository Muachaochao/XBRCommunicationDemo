# 上游来源与重构边界

[XBR Communication Studio](https://github.com/Muachaochao/XBRCommunicationDemo/tree/avalonia-ui) 的 Avalonia 分支保留了 [dathlin/HslCommunication](https://github.com/dathlin/HslCommunication/tree/f64bfc994787bbe1923723c9ac34ddf74c332043) 的 Git 历史与 WinForms 示例源码。检出的源码版本为 13.0.0。上游署名、版权与通信库使用说明见 [README.upstream.md](../README.upstream.md)。新界面使用 XBR 名称，协议库与原版授权逻辑保持原样。

## 对照版本

| 对照来源 | 本次用途 |
|---|---|
| 官方 13.0.0 源码 | 设备分类、默认参数、地址样例、原图资源、经典窗口的 237 个页面 |
| 初次留档的 13.0.3 安装包 | 初版 Modbus 参数和调用链记录 |
| 当前 13.0.4 DLL 及同目录示例 EXE | 本轮运行、238 个入口的顺序及名称比对、FANUC 0i 模拟服务端 |

目录名称含 v13.0.3。当前从安装包实际读取的通信 DLL 版本是 13.0.4.0，示例 EXE 的 Windows 文件版本字段仍为 1.0.0.0。使用 [文件大小与 SHA-256](baseline/release-reference.json) 标识这两份文件。早期记录与当前文件不同，不能互换作为验收证据。

## 源码映射

| 新实现 | 官方参考源码 |
|---|---|
| 设备分组、XML 导入与导出 | DemoDeviceList.cs、HslFormContent.cs、FormSaveList.cs、PipeSelectControl.cs 及各窗体的 LoadXmlParameter / SaveXmlParameter |
| 虚拟服务器管理 | 各协议 Server 页面和 DemoControl/ServerSettingControl.cs，参考 13.0.4 的同协议多端口实例行为 |
| 连接参数及保存/恢复 | HslCommunicationDemo/Modbus/FormModbus.cs、FormModbus.Designer.cs |
| FC23 特殊功能 | HslCommunicationDemo/Modbus/ModbusControl.cs |
| 站号搜索 | HslCommunicationDemo/Modbus/StationSearchControl.cs |
| 普通读写、编码与数组表达式 | HslCommunicationDemo/DemoControl/UserControlReadWriteOp.cs |
| 批量读写、按字反转与行宽 | HslCommunicationDemo/DemoControl/BatchReadControl.cs |
| 数据表、表达式、曲线与导出 | HslCommunicationDemo/DemoControl/DataTableControl.cs、DataTableItem.cs、FormCurveMonitor.cs |
| Modbus 服务端与模拟写入 | HslCommunicationDemo/Modbus/FormModbusServer.cs、DemoControl/DataSimulateControl.cs |
| MC 3E 客户端/服务端 | HslCommunicationDemo/PLC/Melsec/FormMelsecBinary.cs、FormMcServer.cs |
| S7 客户端/服务端 | HslCommunicationDemo/PLC/Siemens/FormSiemens.cs、FormS7Server.cs |
| FINS TCP 客户端/服务端 | HslCommunicationDemo/PLC/Omron/FormOmron.cs、FormOmronServer.cs |
| 设备树、双击与排序 | HslCommunicationDemo/DemoControl/FormPanelLeft.cs、FormMain.cs |
| 串口与网络通道 | HslCommunicationDemo/DemoControl/PipeSelectControl.cs、PLC 各厂商对应窗体 |
| 地址示例 | Xbr.Communication.csproj 用 Compile Link 链接原工程中的 27 个辅助文件 |
| DL/T 电表 | HslCommunicationDemo/Instrument/DLTHelper.cs、FormDLT645*、FormDLT698* |
| IEC 60870-5-104 | HslCommunicationDemo/Instrument/FormIEC104.cs、FormIEC104Server.cs |
| 机器人与数控 | FormFanucRobot、FormEstunTcp、FormABBWebApi、FormKuka、FormYRC1000、FormYamahaRCX、FormCncFanuc 等对应窗体 |
| 消息通信 | FormMqttClient、FormMqttServer、FormMqttSyncClient、FormWebsocketClient、FormWebsocketServer、FormWebsocketQANet |
| 本地调试 | FormByteTransfer、FormSeqCreate、HslDebug/FormCheck、FormRegexTest |
| TCP、UDP、串口调试 | HslDebug/FormTcpDebug、FormTcpServer、FormSerialDebug、DebugControl 和 PacketMessageItem |
| 自由协议 | PLC/Freedom 下的 FormFreedomTcpNet、FormFreedomUdpNet 与 FormFreedomSerial |
| CJ/T 188 | Instrument 下的 FormCJT188 系列、CJT188Helper、CJT188Control 与 CJT188DataControl |
| 三菱 R 与 LS Cnet | PLC/Melsec/FormMelsecRBinary、PLC/Lsis/FormLsisCnet、FormLsisCnetOverTcp |
| KV 与 CIP | PLC/Keyence/FormKeyenceKvOld、PLC/AllenBrandly/FormAllenBrandlyMicroCip、PLC/kossi/FormkossiCip |
| 图尔克载码体 | PLC/Turck 下的 FormTurckReaderNet、FormTurckReaderServer 与 TurckReaderControl |
| 客户端收发 | HSL LogNetSingle.BeforeSaveToFile、DeviceCommunication.LogNet。调试助手轮发对应 HslDebug/DebugControl.Sendtimer_Tick |
| 已支持的入口、窗口类型和本机验收 | [按设备逐项查阅](baseline/device-matrix.tsv) |

## 组件和本地文件

- Avalonia 12.2.2 使用 [Semi.Avalonia 12.2.0](https://www.nuget.org/packages/Semi.Avalonia/12.2.0) 与同版数据表主题。Avalonia.Controls.DataGrid 为 12.1.2。
- [TKCode.Arc 1.3.5](https://www.nuget.org/packages/TKCode.Arc/1.3.5) 负责操作控件、状态标签、曲线和动效。Dock、Blocks.App、Icons.Lucide 分别提供停靠布局、命令面板和图标。许可与第三方声明位于 [third-party](third-party)。
- 本分支没有新增分发 HSL 通信库、控件 DLL、原版 EXE、激活信息、用户配置或反编译输出。构建时从用户自己提供的本地目录读取所需文件。生成的 Classic 子目录含本地依赖，不能把本机输出当作可公开分发的安装包。
- `Xbr.Classic` 链接原始项目清单和资源，入口由原版 Program 启动。附加的 `OpenPage` 仅将目录中存在的窗体交给原版主窗口打开。
- 当本地 EXE 包含可用的 FANUC 模拟服务端类型时，工作台通过它运行模拟器，客户端使用通信库公开接口。移走 EXE 后仍能使用数控客户端，目录回到 237 个入口。
- 组件许可只覆盖相应组件。工作台保留上游说明，未更改 HSL 库的授权或使用限制。
