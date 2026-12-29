# SECS/GEM 主机与 HSMS 虚拟设备

在设备树搜索 `Secs`，双击主机，按 **F5**。程序在本机启动独立设备，连接后发送 S1F1。响应区应出现 `MDLN` 和 `SOFTRev`。也可以按 **F6** 新建多个 HSMS 实例，为每个设备打开配套主机。模拟器仅监听 127.0.0.1。

[消息与 XML 编辑器](baseline/screenshots/secs-messages.png) · [GEM 状态变量](baseline/screenshots/secs-gem.png) · [收发记录](baseline/screenshots/secs-log.png) · [小窗口虚拟设备](baseline/screenshots/secs-small.png)

## 和原版对照

| 项目 | 对照结果 |
| --- | --- |
| 默认参数 | 两端端口 5000，设备 ID 1，编码 Default。主机关闭 S0F0 初始化、开启自动应答。设备的最大连接数留空。 |
| 消息树 | 默认 71 条主机模板、56 条设备模板，保留 S/F、W、描述、数据和反向数据。上游构造了 S7F1、S7F3 但未把节点挂到主机树。点「补入 S7」可添加缺少的定义。 |
| 版本差异 | 本机 13.0.4 的 S2F37 使用布尔开关及 UInt16 事件 ID 列表。公开 13.0.0 示例沿用了 S2F35 的嵌套结构。新版以本机 13.0.4 的实际模板为准。 |
| 数据查看 | XML、C#、精简 C#、SML、Hex。预览只做本地解析。设备的「查询主机」使用第一个在线会话，「广播」发给全部在线主机。 |
| 保存 | Ctrl+S 保存连接和修改过的消息树。原版配置中的主机端口写在 `BaudRate`，设备使用 `Port`。导入时不会自动连接或启动服务。 |
| 控制 | 主机提供 Select、Linktest、Separate 及自定义 PType/SType。对本页模拟器以外的会话，请求在线、离线、分离或发送可能改变状态的消息，需要核对目标并在 8 秒内再按一次。 |

## 两套应答

默认使用原版设备的示例值。S1F11 包含字符串占位符，数值型 SVID 解析会失败。S1F13 返回拒绝，S1F15 和 S1F17 返回 1。可从「收发记录」选择对应应答，切换到 Hex 查看内容。

在「虚拟设备」中打开 **练习应答**，回到 GEM，输入 `1,2` 并点击 S1F11，能看到 Temperature 和 Pressure。S1F13 返回 gemsim，S1F15 和 S1F17 返回 0。关闭开关后恢复原来的应答树。练习选项不会改写保存的设备模板。

## 验收范围

- `SecsIntegration` 通过 411 项检查。验证 127 条默认消息和 2 条可选模板的 XML 与数据体往返、56 条设备应答的 S/F 和消息号、拒绝应答、设备反向查询、UTF-8、控制消息、无效 XML 和断开重连。
- [原版与新版 HSMS 记录](baseline/published-secs.json)对比了本机 HSL 13.0.4 EXE 的主机按钮和 Avalonia 按钮。两者分别连接新建的回环 HSL 设备，使用练习应答。依次操作 S1F1、S1F11、S1F13、S1F15、S1F17、S2F13、Select、Linktest、Separate。9 个请求和 9 个应答逐字节匹配，包含消息号。JSON 按字段内容比对，在线和离线操作比较数值返回码。
- 两端的默认树均来自原版实际控件。S2F31 及设备的 S5F9、S5F11、S6F1 时钟先验证 14 位本地时间格式和值，再替换成统一标记。原版服务端按钮会监听所有网卡，只读取预设和通过原版窗体加载、保存合成 XML。
- 1000×700 的深色窗口验证 6 个标签无整页横向滚动。检查主机和设备各自保留结果、模板添加删除、S7 补入去重、暂停和恢复显示、断开连接及端口释放。使用本机模拟应答，未连接晶圆产线设备。

```powershell
dotnet run --project probes/SecsIntegration -c Release
dotnet build probes/ClassicCatalog -c Release
dotnet run --project probes/DesktopSmoke -c Release -- --secs --classic-io
```
