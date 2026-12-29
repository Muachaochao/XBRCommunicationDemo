# Modbus TCP 迁移基线与调用链

## 已确认默认参数

| 参数 | 原版界面默认值 | 生效值/来源 |
|---|---|---|
| PipeSetting | TcpPipe | PipeSelectControl.cs:25 |
| IP / Port | 127.0.0.1 / 502 | PipeSelectControl.cs:1233。FormModbus.cs:420 |
| ConnectTimeOut / ReceiveTimeOut | 5000 / 10000 ms | PipeSelectControl.cs:1207 / 1185 |
| Station | 1 | FormModbus.cs:458 |
| AddressStartWithZero | true | FormModbus.cs:446 |
| DataFormat | index 2 = CDAB | FormModbus.cs:98、134 |
| IsStringReverse | false | 默认未勾选。DLL 探针确认 |
| IsCheckMessageId | true | FormModbus.cs:423 |
| StationCheckMatch | true | FormModbus.cs:382 |
| DisableFunctionCode06 | false | 默认未勾选。DLL 探针确认 |
| BroadcastStation | 文本空白 | 不赋值，DLL 默认 -1 |
| WordReadBatchLength | 文本空白 | 不赋值，DLL 默认 120 |
| 读/写地址 | 连接成功后设 100 | FormModbus.cs:208。UserControlReadWriteOp.cs:470 |
| 字符串长度 | 10 | SetReadWriteNet 的可选参数 |
| 异步模式 | true | FormModbus.cs:208 |

行号相对于最初的本地恢复目录，部署与开发使用原版 DLL。默认值同时受载入配置及全局设置影响，表中是新建页面基线。

## 连接与释放

FormModbus 构造 → InitializeComponent → 注册复选框事件。
FormSiemens_Load（原版命名如此）→ 字节序 CDAB → 添加 ModbusControl、AddressExampleControl、StationSearchControl、CodeExampleControl → 禁用读写区。

button1_Click → byte.TryParse(Station) → 关闭旧连接 → new ModbusTcpNet → 复制站号、地址基准、消息号/站号校验、06 开关、日志、广播站号、分批长度 → ComboBox1_SelectedIndexChanged 设置字节序 → 字符串反转。

PipeSelectControl.IniPipe → TcpPipe 分支 → CreatePipeTcpNet → 设置 IP/Port、连接及接收超时 → SetPipeTcpSetting 应用高级参数 → CommunicationPipe 赋值。
其他分支包括 Debug、UDP、Serial、MoxaCom、SSL、MQTT、DTU，不能因为页面名含 TCP 就漏掉。

HslFormContent.DeviceConnectPLC → 普通管道调用 ConnectServer。DTU 管道跳过主动连接 → 成功后绑定数据表、模拟及代码生成上下文 → FormModbus 启用读写，绑定 IReadWriteNet、批量读、原始报文、特殊功能、搜索与代码示例。

button2_Click → 按钮/读写区禁用状态切换 → ExtraCloseAction → ConnectClose。
FormClosing → CheckTableDataChanged（可取消关闭）→ 未取消且已连接时调用断开流程。

## 读写链（UInt16 示例）

UserControlReadWriteOp.button_read_ushort_Click → GetReadAddress → 根据数组/标量及同步/异步选择 ReadUInt16[Async] → HSL 类型转换与字节序 → ModbusTcpNet.Read[Async] → ModbusHelper.Read[Async] → 地址解析和分批构帧 → ReadFromCoreServer → PackCommandWithHeader（MBAP/事务 ID）→ PipeTcpNet 发送/接收 → 报文校验 → UnpackResponseContent/ExtractActualData → 类型转换 → RenderReadResult/ReadResultRender → 耗时统计、结果及代码示例。

button_write_ushort_Click → GetWriteValueText → 方括号数组走 GetArrayFromString，普通输入走 try_get_ushort_value → Write[Async](address, ushort[]/ushort) → HSL Modbus 构帧 → TCP 请求/响应 → RenderWriteResult → 日志、结果、耗时和代码示例。标量默认用 06，数组用 16。DisableFunctionCode06 会影响标量路径。

轮询由 UserControlReadWriteOp 的读/写计时控制驱动。失败是否继续受 Program.Settings.TimerReadWriteFailedContinue 影响。曲线通过独立监控窗体。不等同于单纯轮询文本显示。

原始报文的完整帧委托使用 usePackAndUnpack=false。Modbus Core 使用库默认封装/解包。Core 读取响应只返回提取后的数据载荷，例如 10E1，不含站号/功能码。

## 配置链与兼容边界

FormModbus.SaveXmlParameter → PipeSelectControl.SaveXmlParameter → Station、AddressStartWithZero、DataFormat、StringReverse、BroadcastStation、StationCheckMatch、WordReadBatchLength、DisableFunctionCode06 → GetDataTable。
LoadXmlParameter 反向恢复。旧配置缺失的广播/批次字段保持空值，站号校验默认 true，禁用 06 默认 false。数据表非空时切换数据表标签。
IsCheckMessageId 原版没有写入/恢复，迁移版也不添加此属性。
HslFormContent 外层还负责 GUID、名称、类型、密码加密和文件管理，这一层尚未迁移，当前只支持单设备明文元素。拒绝加密和非 TCP 配置，不能称为完整旧配置兼容。

## 桌面实现

Avalonia 12.2.2、CommunityToolkit.Mvvm 8.4.2、net10.0-windows 在同一进程中调用 HSL 13.0.4。经典窗口另用 .NET Framework 4.8.1。页签之间的客户端、点表和日志相互独立。

- `DeviceView` 提供连接参数、地址、数据类型、轮询、点表、曲线、模拟器、原始报文、FC23、站号搜索、XML 和地址示例。
- [按类型读写](REGISTER-OPS.md)支持计时、历史、显示进制、重复值折叠、示例和定时写入。
- `MainViewModel.ReadWrite` 分别记录读写成功、失败和最近 12 个地址。普通读写默认复用读地址，勾选“独立写入地址”可分开编辑。
- `ModbusService` 通过连接锁串行执行请求。PLC 与 Modbus 共用 `DeviceValues`。支持标量、数组、`[1:5]`、`[3:-2]`、`[-7*4]` 和整数十六进制输入。展开前校验元素数量，避免超大表达式耗尽内存。
- 布尔单值支持 1、0、True、False。数组元素还能使用 On、Off。原版会拒绝没有方括号的 On 或 Off，拒绝时不能产生写请求。
- 普通 String 的初始长度为 10，默认 ASCII。读写编码可分别选择 ASCII、Unicode、Unicode-big、UTF8、UTF32、ANSI 或 GB2312。ASCII 写入采用原版默认重载。字符串中的空字符在普通结果中显示为 `\\0`。
- `MonitoredDevice` 处理批量、点表、写后回读及解析。批量支持 Hex、ASCII、Byte、Int16、UInt16、Int32、UInt32、Float、Double、Int64、UInt64 和 Bits。Bits 只读。支持缓存重解析、按字反转、行宽、正则定位、固定与动态子表长度、编码及 C# 示例。
- [点表](POINT-TABLE.md)可用 Arc 表格编辑并预览，追加原版 XML 和制表符 CSV。安装版的初始值保存在 XML 中，只有主动确认写入才会发出命令。
- 点表单轮使用同一个时间戳，失败行保留错误并继续后续点。历史保留 4000 轮。曲线显示成功的完整轮次，可调颜色、虚线、线宽、平滑和时间窗。CSV 保留错误行。
- 保存的明文 XML 保留原版 DataTableItem 语义。工作台保存列表是独立 JSON，不接管原版加密配置。

## 同一组操作的三类证据

| 探针 | 已验证范围 |
|---|---|
| [原版按钮对照](baseline/published-modbus.json) | 58 项界面操作及 58 对线上请求、响应。覆盖四种字节序、读写、线圈、数组表达式、浮点、十六进制、7 种字符串编码、分包、FC23 和无效输入 |
| [通信分支矩阵](baseline/modbus-matrix.json) | 21 项 Framework 与现代服务双方 API 对照，另有 2 项站号搜索停止、取消和恢复。含异常 83/02、接收超时、禁用 06 与分批边界 |
| [监控与解析](baseline/monitoring-integration.json) | 17 项批量和点表用例，含错误隔离、字符串长度、官方 XML、写后回读、缓存、取消释放、4000 轮截断及 CSV |

按钮对照在独立 STA 进程中加载本机未修改的示例 EXE，实例化原版 FormModbus 并运行 WinForms 消息循环。两侧使用状态相同的独立回环服务。原版通过按钮 PerformClick，新版使用 Avalonia 离屏指针点击。地址和取值从同一测试计划提供。设置临时默认配置并关闭本测试进程内的连接提示框，未加载用户保存的设备。

每组都核对请求和响应数量、顺序、站号、功能码、地址、长度、载荷及页面读值。仅去除 MBAP 前两个事务编号字节。显示值去掉时间和地址前缀，数字数组去掉展示括号及空格。写入检查成功计数，拒绝输入检查原版提示与新版报错，并要求请求总数及后续每帧完全一致。

## 复测命令

```powershell
dotnet build XBRCommunicationDemo.slnx
dotnet build probes/ClassicCatalog
dotnet run --project probes/DesktopSmoke --no-build -- --published
dotnet run --project probes/ModbusMatrix --no-build
dotnet run --project probes/MonitoringIntegration --no-build
```

普通复测将按钮对照记录写入 artifacts。显式加 `--baseline` 并全部通过后才更新已归档的界面对照文件。

## 差异

连接期间锁定网络与字节序参数。读写页保留下拉框，也可切换到原版的分类型按钮。定时写入增加核对和次数，遇错停止。原版允许独立读写计时器，新版同一文档串行执行。独立压力测试窗体、远程调试、完整高级管道和厂商专用动作仍需按原版逐项核对。实物设备验收未执行。
