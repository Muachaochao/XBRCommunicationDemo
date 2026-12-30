# KUKA 变量代理和 TCP

对照本机 HslCommunicationDemo 13.0.4 的 FormKuka 和 FormKukaTcp 两个窗体。网络测试全部使用本机合成变量，未连接机器人。

![小窗口概览](baseline/screenshots/kuka-overview-small.png)

## 操作

1. 在设备列表搜索 KUKA，双击变量代理或 TCP。按 F5 新开独立回环文档，右上角显示实际的本机端口。
2. 在 [地址示例](baseline/screenshots/kuka-addresses.png) 中按状态、位姿、程序、设备过滤。双击变量会填入读取地址并回到数据页。带下标 n 的时间项填 1，允许继续改地址。选中地址不会发送命令。
3. 选择 `$AXIS_ACT`，读取结果可同时查看原文和 [关节分量](baseline/screenshots/kuka-axes.png)。在回环里把 R1 写为 456，选“写入”只发送一次，再独立读取 R1。选“写入并回读”则额外发送一条读取。非本页模拟环境写入要在界面上二次确认。
4. 手动操作会话最多保留 200 条，选一行可回看当时的值和对应代码。新连接会清空上一会话。代码使用 HSL 同步 API，需由调用方设置地址、连接并检查操作结果。
5. 进入 [运行概览](baseline/screenshots/kuka-overview.png)，单次或连续读取模式、程序倍率、点动倍率、工具号、数字输出 1、六轴、末端。完成 7 次顺序读取并校验后一起刷新。控制器没有提供原子快照保证。倍率要求 0–100，轴和末端分量按名字排序，重复、缺项或类型不匹配会报告错误，避免错误数值覆盖上次显示。XYZ 用 mm，ABC 与关节用角度。
6. [程序演练](baseline/screenshots/kuka-lab.png) 只在 TCP 文档自身的 F5 回环上启用。启动、停止、复位仅改变本机测试变量，不调用机器人程序控制 API。不能用来控制实体机器，未计入原版通信对照。

## 逐项验收

| 原窗体 | 端口 | 读地址 | 写地址 | 写值 | 程序 | 原版和新版都执行 |
| --- | ---: | --- | --- | --- | --- | --- |
| FormKuka | 7000 | `$OV_PRO` | `$OV_PRO` | 10 | 无 | 依原表顺序读取 25 项，写 R1、再读 R1，共 27 对 |
| FormKukaTcp | 9999 | `$MODE_OP` | R1 | 10 | MAIN | 读模式、倍率、六轴、位姿、工具和 R1，写 R1、再读 R1，共 8 对 |

- 界面初值采用示例的 192.168.0.100，打开页面不连接。测试在点连接前改用 127.0.0.1 和临时端口。原版两个窗体从发布包独立运行并触发按钮。新版读取触发界面按钮，单写测试执行其绑定命令。
- [对照记录](baseline/published-kuka.json) 保存两个客户端各自的地址、结果、完整请求及响应。35 对的顺序、方向、变量名与请求响应逐字节一致。显示结果按字符串比较。代理的 25 项按原地址表核对，TCP 的 6 个读地址是选定的对照用例。
- 244 项包括上述比较和新版额外的历史、筛选、局部布局、刷新、演练、关闭及端口重绑检查。[机器人通信](baseline/robots.json) 覆盖多个品牌，单列统计。两组检查存在重叠。
- 复跑前配置本机 HSL 引用并构建 Release 的 ClassicCatalog，然后运行以下命令。省略 `--classic-io` 可以单独运行回环检查。

```powershell
dotnet run -c Release --project probes/RobotIntegration -- --baseline
dotnet run -c Release --project probes/DesktopSmoke -- --kuka --classic-io --baseline
```
