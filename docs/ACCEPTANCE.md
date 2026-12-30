# 桌面工作台验收标准

## 底层通信自主化单独验收

平台交付要求 XBR 能在没有 HSL 安装目录、DLL、示例 EXE、源码、资源和授权配置的环境中独立构建、启动、通信，并让外部项目只安装 XBR SDK 就能使用已支持的协议。验收步骤、逐协议能力和证据见[独立版验收](INDEPENDENCE.md)。

| 维度 | 通过条件 |
|---|---|
| 独立构建 | 仅复制独立版源码与明示的公开依赖元数据，全新输出目录可还原、编译、发布。禁止链接兼容版工程、代码或资源。 |
| 独立运行 | 发布目录、依赖清单、已加载程序集均无 HSL 和经典窗口依赖。实启桌面，验证本机联调、断开及端口释放。 |
| 独立通信 | 以驱动和操作为单位核验真实网络收发、返回值、错误、超时、取消与恢复，保留逐帧证据。仅构造页面不计入。 |
| SDK 复用 | XBR 公共类型与签名独立。无项目引用的外部程序仅从本地包源安装 SDK，能连接、读写、断开并释放资源。 |
| 品牌和兼容 | 独立版产品、文档、代码示例使用 XBR 身份。兼容版显式标注第三方来源，保留上游署名、授权、协议字段和旧配置兼容。 |

**原生页面数、独立驱动数、现场实测结果分别记录。** 兼容版已有用例、长测和截图不能代替独立版的证据。任何仍由兼容版提供的功能都不能计为独立实现。完整替代还须逐项达到下述功能、稳定性和现场验收门槛。

## 兼容版行为基线

以 [发布包文件记录](baseline/release-reference.json) 中的 HSL 13.0.4.0 和同目录示例 EXE 为本轮行为基线。源码对照使用上游 13.0.0。目录与早期 13.0.3 记录之间的版本差异见 [来源说明](UPSTREAM.md)。

应用按 Avalonia → MVVM → 通信服务 → HSL 协议适配分层。“一致”指同一参数与初始设备状态下，可观察的行为、通信数据和结果相符。桌面视觉重新设计。按目录、操作、通信、可用性分别判定，不能用入口数替代功能完成率。

## 最新验证

| 项目 | 通过条件 | 结果和证据 |
|---|---|---|
| 原版设备树 | 分组、窗体类型、标题、顺序逐行相同 | 源码 47 组 237 页，安装包 47 组 238 页，ClassicCatalog 严格比对通过 |
| 经典窗口 | 在不连接设备的条件下能够构造官方源码中的全部页面 | 237/237，含资源装载。没有逐项点击经典页面的全部命令 |
| 原生入口 | 203 项通信示例核对本机交互，8 项本地工具核对转换、算法和日志结果。关闭后无连接或采集 | [211/211，另有 27 项走经典窗口](baseline/device-matrix.tsv) |
| 虚拟服务器面板 | 同协议多实例在不同端口独立读写，配套客户端、停止、重启和释放端口 | [150/150 配对和数据交换](baseline/server-center.tsv)，[小窗口](baseline/screenshots/server-center-small.png)及[51 个服务端和 99 个联调模拟的分类](baseline/screenshots/server-adapters.png) |
| 原版默认参数 | 原版构造后对照端口、站号或帧号、串口格式 | [109 个客户端、298 项](baseline/published-defaults.tsv) |
| PLC 窗体操作 | 两端各自操作同类模拟器，对照预填地址、结果与服务端应用帧 | [96 个窗体、644 次按钮操作、743 个请求和 736 个应答](baseline/published-plc.json) |
| 设备列表 | 原版窗体加载后另存，再由新版解析。独立检验嵌套分组、重复导入和删除 | [180 个窗体、1,361 个共同字段、104 张点表](baseline/published-devices.tsv)，[范围说明](DEVICE-LIST.md) |
| Modbus 按钮 | 原版 EXE 中的真实窗体与 Avalonia 逐步操作，比较结果和帧 | [58/58](baseline/published-modbus.json)，含拒绝输入的零报文检查 |
| 按类型读写 | 原版单点操作与新版类型按钮，整数数组与 16 至 64 位进制显示 | [22/22](baseline/published-register-display.json)，另验 S7 单字节相邻值和 [61 个 C# 示例编译](REGISTER-OPS.md) |
| 定时读写 | 原版按钮和定时事件逐帧比对，核对区间、写入次数、错误和中止 | [14/14](baseline/published-timer.json)，另验跨页停止、断开、读失败继续与零请求取消 |
| 读码和传感器 | SR2000 和 DL-EN1 的预填值、按钮、状态、请求和应答 | [12+4 次操作一致](baseline/published-readers.json)，[小窗口](baseline/screenshots/sr2000-small.png) |
| 光源、风机、振动 | [26 个默认项、33 个结果、12 次收发对照](baseline/published-field.json)，包含完整 4,096 点响应 | [128 项服务检查和离屏操作](FIELD-DEVICES.md)，原光源按钮使用预连 TCP 通道 |
| DAM3601 | [原版首段报文一致，补齐 8 路](baseline/published-dam3601.json)，0 基和 1 基温度、断线、定时和全览 | [两组共 256 个读数，原版弹错单列](DAM3601.md) |
| 傅立叶与 PID | 三组变换和逆变操作、相同噪声输入、两档滤波、两组目标、曲线快照、时钟关闭 | [4,480 点原版对照](baseline/published-signals.json)，[117 项算法和数据检查](SIGNALS.md) |
| HTTP | HSL /Apis 与 10 组请求和响应、200 条历史、原版配置、RPC 注册、独立寄存器、取消和超时 | [原版操作对照](baseline/published-http.json)，[67 项通信检查和界面](HTTP-WORKBENCH.md) |
| SECS/GEM 与 HSMS | 71/56 条预设、2 条可选示例、6 个 GEM 操作、3 个控制消息、反向请求和拒绝应答 | [9 对完整帧](baseline/published-secs.json)，[411 项通信检查和界面](SECS-GEM.md) |
| Open Protocol | 37/31 项模板、7 对帧、0061 拧紧结果、报警确认与去重、规则编辑和暂停恢复 | [原版对照](baseline/published-open-protocol.json)，[123 项通信检查和界面](OPEN-PROTOCOL.md) |
| 接收服务 | SICK 的原版接收回调核对 TCP 和 UDP，托利多启动停止、12 项 JSON、读数及报文 | [对照记录](baseline/published-receivers.json)，[范围和步骤](READERS.md) |
| 德力西电参数 | 原版单次读取的 RTU 报文和 23 个值一致，定时读取后可停止 | [23/23](baseline/published-delixi.json)，[专页](LOCAL-PEERS.md) |
| 协议分支 | .NET Framework 4.8.1 的 HSL 调用与新服务结果和报文可比 | [23/23](baseline/modbus-matrix.json)，含异常响应、超时、站号恢复与取消 |
| Arc 电子表格 | Excel 区域粘贴、添加行、两步撤销与重做、校验、取消和重新核对。未主动读取时没有 I/O | [编辑和预览截图](POINT-TABLE.md)，历史仅清除受影响的行 |
| 原版点表交换 | 11 种类型和追加一行，原版控件载入、保存 XML，核对 8 个 CSV 列和初始值 | [12/12](baseline/published-point-table.json)，CSV 按原版列名和字段重组 |
| 初始值写入 | 原版逐行写入方法与 Avalonia 在独立回环模拟器上执行，首错停止 | [14 个请求和 14 个应答](baseline/published-initial-write.json) 匹配，额外 6 组拒写比较。初始值写入依赖用户主动确认 |
| 点表与趋势 | 批量解析、写后回读、错误隔离、历史上限、配置往返 | [17/17](baseline/monitoring-integration.json) |
| PLC 模拟器 | 协议握手、远端和本地读写、禁写、重连、收发报文、数组、载码体及范围校验。LS CPU 拒绝负值后无新增收帧，原值不变 | [214/214](baseline/server-simulation.json) |
| DL/T 电表 | 三种电表的网络、串口管道、模拟值、非法精度、类型与写后回读 | [54/54](baseline/meters.json) |
| IEC 104 | 总召、变化上送、六类点值、控制反馈、报文与端口释放 | [19/19](baseline/iec104.json) |
| [西门子 Web API](SIEMENS-API.md) | 3 项预设、4 组显示和 13 条 JSON-RPC 调用比较，回环 HTTP、空登录字段。84 项界面检查 | [72 项通信](baseline/siemens-api.json)，[原版对照](baseline/published-siemens-api.json)，[小窗口](baseline/screenshots/siemens-api-small.png) |
| [Redis](REDIS.md) | 四个入口、切库与断线重连、五类数据、订阅与关闭、双实例定时复制、受控清库 | [151 项通信检查](baseline/redis.json)和 [281 项界面检查](baseline/published-redis.json)。原版客户端 13 条、订阅 3 条请求与应答一致。浏览器比键集合，复制比目标数据。[原版混合复制差异](baseline/redis-copy-observation.json) |
| [KNX](KNX.md) | 六组地址转换、开关量读写、镜像与转发、保活、通道中断释放 | [通信与回环](baseline/knx.json)和 [117 项界面验收](baseline/published-knx.json)。原版按钮与新版 4 条组请求和 4 条通知一致，原版固定端口的服务未启动 |
| [西门子 S7-PLUS](S7-PLUS.md) | 数据块、结构和数组地址、路径、读写、点表、轮询、会话隔离 | [103 项通信](baseline/s7-plus.json)、[125 项界面](baseline/screenshots/s7-plus-small.png)。本机使用 S7-1200 练习，没有 S7-PLUS 实机报文对照 |
| [LS CPU](LS-CPU.md) | 本机 D100 和 T100 单字读写、MB100 只读。7 对原版请求响应一致 | [58 项通信](baseline/ls-cpu.json)、[52 项界面](baseline/screenshots/ls-cpu-small.png)，未打开物理串口 |
| [西门子 MPI](SIEMENS-MPI.md) | HSL 驱动标为实验性。原版预置回环管道，两端 7 次操作、16 个请求、9 个应答。仅联调，未开物理串口 | [46 项通信](baseline/serial-plc.json)，[双实例界面](baseline/screenshots/mpi-frames.png) |
| [东方马达 MRC01 / MRCU](ORIENTAL-MOTOR.md) | [77 个地址、3 对完整 UDP 数据与暂停行为](baseline/published-motor.json)、[双实例、越界与断流](baseline/motor.json) | [单字节检查和 F11 全览](baseline/screenshots/motor-focus.png) |
| [KUKA](KUKA.md) | 两个原版窗体默认参数、地址、显示值、读写报文和新版概览 | [244 项](baseline/published-kuka.json)，35 对完整请求响应一致，程序演练仅限本机 |
| 机器人 | 变量读写、状态和坐标解析、UDP 接收、只读限制 | [142/142](baseline/robots.json)，未发送运动指令 |
| FANUC 0i | 节点表、程序号、参数读取、XML 加载和自检 | [20/20 自检，45 个节点](baseline/fanuc-cnc.json) |
| 消息工具 | 订阅、保留消息、取消订阅、问答、广播与二进制帧 | [14/14](baseline/messaging.json) |
| 纯本地工具 | 四种字节序、字宽边界、文本、正则、文件格式、流水号和四种校验码 | [71/71](baseline/utilities.json)，另测离屏二进制文件往返 |
| 调试助手 | 单播、广播、串口参数、超时、握手、会话隔离、分段、记录上限与端口释放 | [15/15](baseline/terminal.json) |
| 自由协议 | 三种传输、偏移、整帧写入、类型转换、数组、点表和异常 | [24/24](baseline/freedom.json) |
| 水气表 | 网络与串口管道、前导码、错站、地址改写、抄表、累计流量与点表 | [21/21](baseline/cjt188.json) |
| 客户端报文 | TCP 与 UDP 和独立接收端对照，异常响应、中文含义、文本协议、容量与口令隔离 | [28/28](baseline/client-traffic.json) |
| [字节查看器](BYTE-INSPECTOR.md) | 三个入口、四种字节序、200 字节写回、报文数据区、跨页查找及解析子表 | DesktopSmoke `--bytes` 77 项通过，[1000 × 680 服务端](baseline/screenshots/bytes-server-small.png) |
| HSL 布局 | 26 处图谱热区、版本筛选、联调与管理、采集中切换并保留两项布局。1000、1180、1420、1864 宽度及 100/125/150/200% 离屏抽测，核对统计收起和首屏按钮位置 | [大窗](baseline/screenshots/hsl-wide.png)、[深色小窗](baseline/screenshots/hsl-small-dark.png)、[经典设备栏](baseline/screenshots/explorer-classic.png)、[宽松设备栏](baseline/screenshots/explorer-modern.png) |
| 设备树与起始页 | 右键定位、原版分组排序、正则平铺、恢复展开状态、常用设备跨工作台恢复、配套服务选中但保持停止 | [小窗筛选](baseline/screenshots/catalog-search-small.png)，[品牌图](baseline/screenshots/device-map-small.png) 26 个入口逐一点击，核对 14 项更新摘要 |
| 曲线交互 | 双通道保持采集，两条曲线分别设置颜色、虚线、平滑、3.5 像素线宽、分钟窗、恢复设置，切离曲线自动还原 | [样式编辑](baseline/screenshots/curve-styles.png)，[1000×700 放大](baseline/screenshots/curve-focus-small.png) 可见横轴和失败计数 |
| 日志记录与分析 | [原版 7 项默认值和 15 项结果](baseline/published-log-net.json)、[990,000 条逐行复核](baseline/log-throughput.json) | [操作、筛选和备份](LOG-WORKSHOP.md) |
| [窗口和分屏](DOCUMENTS.md) | 同名设备切换、标题自适应、移动停靠组、独立停采和恢复、克隆与关闭后重开 | DesktopSmoke `--documents` 66 项通过，`--recent` 验证最近使用列表和延迟写盘，[小窗口双趋势](baseline/screenshots/documents-pair-small.png) |
| 通信监视 | [多设备切换、两端四帧配对](baseline/activity.json)、[12 组原版日志输出](baseline/published-journal.json) | [F7、Ctrl+L 及操作说明](ACTIVITY.md) |
| 工作台设置 | [7 个原版默认项、2 种时间格式、6 次 Bool 读数和报文](baseline/published-preferences.json) | [8 个开关、定时失败、跨页生效、退出与窗口恢复](WORKBENCH-SETTINGS.md) |
| UI 自动检查 | 菜单、快捷键、停靠、独立连接、搜索、保存、主题及缩放 | DesktopSmoke 通过，[Skia 渲染截图](baseline/screenshots)。100%、125%、150%、200% 由离屏窗口设置渲染比例 |
| 交互计时 | Release 下滚动列表筛选、开页、关页、切标签和文档切换，热态 P95 目标 200 ms | r29 [热态单项](baseline/ui-timings.json)五项通过，开页 P95 117.49 ms。首次打开 Modbus 为 417.28 ms，单列。[分组对照](baseline/ui-runtime-trials.json)及[连续采集时的测试](SOAK.md) |
| 端口释放 | 本机 UDP 客户端启动、回读、关闭，立即重新绑定相同端口 | 五个 UDP 协议各六轮，30/30。现代机器人 UDP 单独验证关页重绑 |
| 限制线程池并发 | 设置 `DOTNET_PROCESSOR_COUNT=2`，10 条连接各 20 点，20 秒内各至少 32 轮，0 失败 | [每条 40 轮、8,000 个请求](baseline/monitoring-dual-core.json)，验证 Modbus 异步采集。限制的是 .NET 可见处理器数量 |
| [8 小时通信](SOAK.md) | 10 路各 20 点，检查点值和服务端请求总数 | [567,810 轮、11,356,200 次请求、0 失败](baseline/monitoring-soak-8h.json)，20 点扫描 P95 为 4.33 ms |
| [8 小时离屏桌面](SOAK.md) | 三个独立模拟服务、四档缩放、点值与关闭状态。此项使用较早的独立界面构建 | [480 轮切换、581,396 个点值、0 错误](baseline/ui-simulation-soak8h.json) |
| 30 分钟界面复测 | 三个文档、六点连续采集，记录每次切换分段时间和后台图表通知 | [36,500 个点值，0 错误，隐藏图表更新 0 次](baseline/ui-soak-30m.json)，[计时说明](SOAK.md) |
| 30 分钟压力 | 10 条连接，每条 20 个点，目标间隔 500 ms，0 失败 | [35,521 轮、710,420 个请求](baseline/monitoring-soak.json)，单连接一轮扫描 P50 2.72 ms、P95 5.37 ms |

各套用例存在交集，不能将总数相加作为协议覆盖率。验收在独立回环端口执行。EFORT、ABB、KUKA 等场景使用协议应答样本，串口协议通过网络管道联调，未使用实体串口或现场设备。

## 复测

在仓库根目录执行下列命令。完整复测需要本地原版 EXE 和完整依赖，准备步骤见 [README](../README.md)。测试脚本会更新服务测试 JSON，加 `-Baseline` 时还会更新界面截图、入口表和成功的发布版对照记录。使用 `-SkipPublished` 可跳过 EXE 的默认值、XML 和按钮对照。

```powershell
.\tools\Test-Workbench.ps1
dotnet run --project probes/DesktopSmoke -- --servers
dotnet run --project probes/DesktopSmoke -- --server-matrix
dotnet run --project probes/DesktopSmoke -- --bookmarks
dotnet run --project probes/DesktopSmoke -- --explorer
dotnet run --project probes/DesktopSmoke -- --help-ui
dotnet run --project probes/DesktopSmoke -- --curve-ui
dotnet run --project probes/DesktopSmoke -- --sheet
dotnet run --project probes/DesktopSmoke -- --point-io --classic-points
dotnet run --project probes/DesktopSmoke -- --initial --classic-points
dotnet run --project probes/DesktopSmoke -- --device-xml --classic-xml
dotnet run --project probes/DesktopSmoke -- --defaults
dotnet run --project probes/DesktopSmoke -- --published
dotnet run --project probes/DesktopSmoke -- --plc
dotnet run --project probes/DesktopSmoke -- --matrix
dotnet run --project probes/DesktopSmoke -- --meters
dotnet run --project probes/DesktopSmoke -- --iec
dotnet run --project probes/DesktopSmoke -- --utilities
dotnet run --project probes/DesktopSmoke -- --terminal
dotnet run --project probes/DesktopSmoke -- --trace
dotnet run --project probes/DesktopSmoke -- --freedom
dotnet run --project probes/DesktopSmoke -- --cjt
dotnet run --project probes/DesktopSmoke -- --plc-options
dotnet run -c Release --project probes/DesktopSmoke -- --timings
dotnet run -c Release --project probes/DesktopSmoke -- --desktop-soak 28800 artifacts/ui-simulation-soak8h.json
dotnet run --project probes/MonitoringSoak -- 28800 10 20 500 artifacts/monitoring-soak-8h.json
```

交互计时以应用主线程执行操作到下一次渲染为边界，强制绘制一次后读取最近的帧。不能用自动截屏 API 的耗时替代首帧，因为它会额外推进多次渲染。测试覆盖 6 类页面各 6 轮，首轮按页面单独记录。其余样本按最近秩法计算 P95。离屏结果受机器负载影响，实际系统输入和物理屏幕延迟需在用户桌面复核。

长测运行期间每分钟更新同名 `.progress` 文件，记录请求、失败、CPU、私有内存、上次 GC 堆大小、句柄和线程。结束后校验全部点值和请求计数并输出完整报告。扫描耗时不等于 UI 操作响应时间。

## 总体验收门槛

| 维度 | 需要满足的条件 |
|---|---|
| 源码与组件 | 上游历史和授权逻辑保留，版本及输入文件可复核，不发布本地授权、依赖和用户配置 |
| 构建 | Windows 上可以从干净检出生成可启动程序，最小依赖和完整依赖的差异有说明 |
| 功能 | 每个菜单、页面、子标签和操作都有映射及测试。原生页尚未提供的专用功能应标明经典窗口入口 |
| 通信 | 报文、返回值和错误码按下列规则对照，错误不能跨设备影响其他会话 |
| 稳定性 | 8 小时连续采集无请求失败、无未处理异常、无持续资源增长，关闭后不残留服务或采集 |
| 界面 | 目标 Windows 不同 DPI 下关键操作可用，交互 P95 目标不超过 200 ms，设备网络等待单列 |

## 每个协议必须覆盖

1. 连接参数、默认值、合法/非法输入、连接成功、失败、超时、重复连接、断开再连接。
2. 原版支持的数据类型及标量/数组读写，最小/最大值、符号、浮点、字符串编码/长度、字节序。
3. 原版支持的地址表达式、站号、批量长度及分包边界。
4. 普通读写、批量读、原始报文、数据表、曲线、导出、模拟及协议特有功能，按原版实际存在的项目逐项验收。
5. 轮询启停、读写并发、网络中断恢复、关闭页面/程序的连接释放。不得向其他连接串发数据。
6. 原版配置加载、保存、重新打开后语义一致。升级前后都保留原文件备份，不用新格式覆盖唯一旧配置。
7. 成功结果、错误码、关键提示及按钮可用状态一致。UI 文案或流程改善必须记录为显式差异。

报文对比只允许归一化事先列明的事务 ID、时间戳等动态字段。地址、站号、功能码、数据载荷不能忽略。
[PLC 对照规则](PLC-MIGRATION.md#原版-exe-对照)记录了 EtherNet/IP 仅允许归一化的两个字段。写入对比必须在模拟器或明确的测试设备执行，新旧程序各自恢复相同初始状态后测试。

## 未完成的整体验收

- 经典窗口完成构造验证，尚未核对每个专用操作和所有菜单。原生页与经典页的差异见 [PLC 迁移范围](PLC-MIGRATION.md)。
- 无实物阶段以本机模拟作为持续开发条件。物理串口、真实 PLC、数控与机械手的现场行为均待验证。
- 离屏缩放检查不能代表实际多显示器切换、输入法或操作系统 DPI 实测。
- 保留早期静态恢复和短测的历史于 Git。当前对照基线的源文件哈希和实测报告分别归档。
