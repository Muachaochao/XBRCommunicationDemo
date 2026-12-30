# XBR Studio 与 Xbr.Sdk

XBR 是一套可单独构建的工业通信工具。用桌面工作台调试协议和点表，用命令行复现操作，用相同的 .NET SDK 接入自己的应用。

## 试用 Windows 版本

1. 解压 `XBR-win-x64.zip` 到空目录，保留所有文件。自包含版带有对应的 .NET 运行时。双击 `Xbr.Studio.exe`。
2. 保持默认的 Modbus TCP，按 `F5` 开始本机联调。这里使用 `127.0.0.1` 和动态端口，独立创建客户端和模拟器，不会使用编辑框中的设备地址。
3. 保持地址 `100`、类型 `Int16`、数量 `1`。写入 `1260`，核对写后回读、实际转速和目标转速曲线。打开“收发报文”核对 TX 和 RX。点“SDK 示例”复制当前示例。
4. 暂停采集后可以增删点位。`Ctrl+S` 另存连接与点表，`Ctrl+O` 打开，`Ctrl+K` 搜索驱动。导出 CSV 保存当前快照。断开后释放本机端口，恢复联调前的目标。

工作台启动时不会自动访问现场设备。使用“连接设备”前请核对设备手册、地址、字节序、站号和权限。点表名称是演示用的标签，现场含义由设备定义。现场写入前需要确认。通信中断时，请核查实际设备状态再决定下一步。模拟器仅监听本机，不可充当生产服务。

## 从独立源码构建

在解压后的 `XBR-Source.zip` 根目录，或仓库的 `standalone` 目录运行。开发环境需 .NET 10 SDK 和 .NET 8 引用包。运行独立消费示例还需 .NET 8 运行时。SDK 本身面向 `net8.0`，可在 .NET 8 及以上项目中引用。仅桌面、串口适配器和界面测试需要额外的公开组件。

```powershell
dotnet restore Xbr.slnx --locked-mode
dotnet build Xbr.slnx -c Release --no-restore
dotnet run --project src/Xbr.Studio -c Release --no-build -- --demo modbus-tcp
dotnet run --project src/Xbr.Cli -c Release --no-build -- demo all
dotnet run --project tests/Xbr.Checks -c Release --no-build -- --report sdk.json
dotnet run --project tests/Xbr.Studio.Checks -c Release --no-build -- ./artifacts/ui
```

在 Windows 上用 PowerShell 7.2 及以上执行 `./eng/Verify.ps1`，默认在新的临时目录生成 SDK 包、源码包、Windows 自包含包和 `reports` 证据。用 `-Destination E:\XBR\build-001` 指定尚未创建的目标目录。可用 `-PackageSource` 指定自己的公开依赖镜像或离线包目录。`-FrameworkDependent` 生成依赖已安装运行时的版本。`-UseDevelopmentCache` 仅适用于快速排查，正式验收必须使用新的包缓存。

## 把 SDK 用在另一个项目中

交付目录的 `packages` 是本地 NuGet 包源。若从源码开始，先运行下列打包命令。

```powershell
dotnet pack src/Xbr.Sdk -c Release -o ./artifacts/packages
dotnet restore samples/Consumer --source ./artifacts/packages
dotnet run --project samples/Consumer -c Release --no-restore
```

在已有的 .NET 项目内运行 `dotnet add package Xbr.Sdk --version 0.1.0-preview.1 --source E:\XBR\build-001\packages`。以下程序自建回环服务器，不会向外部设备发送命令。

```csharp
using System;
using Xbr.Communication;

var driver = XbrDrivers.Get("s7");
await using var lab = driver.StartLab();
lab.SetWords(0, 1200, 1188);
await using var client = driver.Create(driver.Defaults with { Port = lab.Port });
await client.ConnectAsync();
await client.WriteInt16Async("M100", 1260);
Console.WriteLine(await client.ReadInt16Async("M100"));
await client.DisconnectAsync();
```

`Xbr.Sdk` 不含第三方 NuGet 依赖。`samples/Consumer` 另有直接使用 Modbus TCP、浮点数和线圈的完整示例。若要使用实体串口，可以安装可选的 `Xbr.Serial` 包，或为 `CreateStream` 提供自己的可取消双向流。每次连接需要新建一个流，所有权交给客户端。参见 [Xbr.Serial 用法](src/Xbr.Serial/README.md)。

### 轮询与扩展

```csharp
using System;
using Xbr.Communication;

var driver = XbrDrivers.Get("mc-3e");
await using var lab = driver.StartLab();
lab.SetWords(0, 1200, 1188);
await using var client = driver.Create(driver.Defaults with { Port = lab.Port });
client.Frame += frame => Console.WriteLine($"{frame.Direction} {frame.Hex}");
await client.ConnectAsync();
PlcPoint[] points = [new("目标转速", "D100"), new("实际转速", "D101")];
await foreach (var scan in client.WatchAsync(points, TimeSpan.FromMilliseconds(500)))
{
    foreach (var item in scan.Readings)
        Console.WriteLine($"{item.Point.Name} = {item.Value ?? item.Error}");
    if (scan.Sequence == 3) break;
}
```

同一客户端会串行执行完整事务。读请求可按协议限制分包。写请求超出单帧范围时拒绝发送，避免部分成功。超时、取消正在传输的操作、错帧或连接中断后需要重新连接。不会自动重试写操作。合法的设备拒绝由 `DeviceReplyException` 表达，保留连接。事件回调同步触发，应快速入队后返回。点表中的地址错误和设备拒绝分别记录，传输层故障中断该轮扫描。

- 新设备沿用既有协议时，可创建自己的 `PlcDriver` 并通过 `XbrDrivers.Default.With(driver)` 注册到私有目录。注册不会修改其他项目正在使用的配置。
- 新的连续寄存器协议可以继承 `BlockPlcClient`，实现地址范围校验、报文上限和帧交换。也可直接继承 `PlcClient`，分别实现字与位操作。协议代码和客户端不依赖桌面。
- 实现 `ILocalSimulator` 时保持服务器仅监听本机。将模拟器包入 `DeviceLab` 供无设备测试使用。为新驱动增加独立期望字节、故障和释放用例。

## 命令行

```powershell
.\Xbr.Cli.exe list
.\Xbr.Cli.exe demo fins-tcp --trace
.\Xbr.Cli.exe demo all --json
.\Xbr.Cli.exe serve modbus-tcp --port 1502 --readonly --seconds 60
```

服务运行时，可从第二个终端执行 `.\Xbr.Cli.exe watch modbus-tcp 127.0.0.1 1502 100 Int16 4 --ms 500 --rounds 4 --json`。预期每轮得到 `[1200,240,85,42]`。`read` 和 `watch` 只读。`demo` 只写入进程内新建的服务。

## 协议范围

本预览版包含 27 种可选配置。同一协议的传输选项和地址映射共用实现。各地址均为联调示例，端口和站号需按实际设备配置。串口配置同时支持本机串口和透明 TCP 网关。自动化验收仅覆盖回环与流适配，不证明现场设备或实际串口兼容。

| 系列 | 驱动 ID | 当前范围 |
|---|---|---|
| Modbus | `modbus-tcp`、`modbus-udp`、`modbus-rtu`、`modbus-ascii` | 线圈、离散输入、保持和输入寄存器。功能码 1、2、3、4、5、6、15、16、22、23。默认从零寻址。UDP 使用带 MBAP 头的报文。 |
| 西门子 | `s7`、`s5-fw` | S7 绝对地址 M、I、Q、V、DB，按字节定位，如 `DB1.DBW0`、`M10.0`。S5 兼容 Fetch/Write 当前只开放 M 区字读写。 |
| 三菱 | `mc-3e`、`mc-3e-ascii`、`mc-3e-udp`、`mc-3e-ascii-udp`、`mc-1e`、`mc-1e-ascii`、`mc-r` | D、R、W 字，M、B、X、Y、L、F 位。X 只读。W、B、X、Y 使用十六进制偏移。 |
| 欧姆龙 | `fins-tcp`、`fins-udp`、`host-link`、`host-link-c` | FINS 含 D、CIO、W、H、A 字及位，如 `D100.15`。C-mode 仅 D 字。 |
| 基恩士、松下、永宏、富士 | `keyence-kv`、`keyence-kv-legacy`、`mewtocol`、`fatek`、`fuji-spb` | 分别使用 DM、DM、DT、D、D 区。旧 KV 仅单字写。 |
| Modbus 字映射 | `inovance-rtu`、`xinje-rtu`、`d-rtu`、`dvp-rtu`、`dvp-ascii` | 示例别名索引限定在 0 到 255。MW 与 D 前缀，DVP 示例起始偏移为 4096。完整设备地址表需另行核验。 |

## 证据与边界

测试夹具只在测试工程中。预览版 SDK 和程序不读取对照记录。`reports/verification.json` 为本次构建摘要，`reports/managed-assemblies.json` 为实际引用，`reports/sdk.json` 保存操作与字节证据，`reports/studio` 包含渲染、点击和生成代码的证据。工厂投用前需单独记录机型、固件、布线、参数、权限和故障恢复结果。

复现 8 小时通信测试可运行 `dotnet run --project tests/Xbr.Checks -c Release -- --soak 28800 ./artifacts/communication-8h.json`。桌面测试命令为 `dotnet run --project tests/Xbr.Studio.Checks -c Release -- ./artifacts/desktop-8h --soak 28800`。进度文件按分钟刷新，只有最终报告可判定通过。
