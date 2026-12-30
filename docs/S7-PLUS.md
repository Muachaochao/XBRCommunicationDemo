# 西门子 S7-PLUS 与符号浏览器

在「Siemens Plc [西门子]」选择「S7-PLUS」。默认显示[连接和读写](baseline/screenshots/s7-plus-settings.png)。本页以同仓库的 `FormSiemensS7Plus.cs`、`PLC/Siemens/SiemensS7PlusControl.cs` 以及本机 13.0.4 的同名窗体为参考。

| 使用方式 | 通信和数据来源 | 可核对范围 |
| --- | --- | --- |
| 手动连接 PLC | HSL 的 `SiemensS7Plus`，TCP 102，默认读写和批量地址均为 `8A0E0001.A` | 握手成功后显示 PDU、会话和订货号。挂接了 `BrowseDB`、`BrowseTags`、`ReadTags` 和 `GetLIDFromTagName`。尚无实际设备验收 |
| 按 F5 | 另开独立文档，使用 HSL S7-1200 客户端与服务端经回环 TCP 读写 | 切到 Browser，练习 2 个示例数据块、13 个变量、数组、结构、点表和曲线 |
| 按 F6 | 在「联调模拟」中选择 S7-PLUS，启动服务后连接配套客户端 | 客户端与服务端可分别核对数据池。停止服务断开配套客户端并释放端口 |

只有本应用启动的练习服务及其本机端口使用 S7-1200。练习模式在连接摘要和 Browser 顶部都有标识，未模拟 S7-PLUS 会话。机架号、槽号均为 0，本地 TSAP 留空。按原版的逻辑，这三项随配置保存，不作为 S7-PLUS 握手参数。[原版 XML 往返结果](baseline/published-devices.tsv)包含该窗体的管道、IP、端口、两项超时以及这三项设置。[默认端口对照](baseline/published-defaults.tsv)另列。

## 无实物验收

![S7 数据块与变量](baseline/screenshots/s7-plus-browser.png)

1. 在未连接的 S7-PLUS 页面按 F5。原文档维持断开，新文档出现两个每 250 ms 采集的温度点。单击「读本页」刷新本页标量。模拟写入与点表采集可分别停止。
2. 在 Browser 点「浏览 DB」。展开「过程数据」和「采样」，点击「读本页」，应看到 200、201、202、203。选择第三项并点「转 LID」，应得到 `8A0E0001.18.2`。[数组示例](baseline/screenshots/s7-plus-array.png)
3. 停止点表采集后点「填入读写」，确认已填入 LID 和 Int16，写入 914。回到 Browser 双击该行核对 914。点「用符号名」后再读，结果仍为 914。填入操作本身不发出请求。
4. 回到「过程数据」展开「工位」，筛选「工装」，应读到 UInt16 的 50001。点「加入点表」会选中对应行，重复添加同地址同类型不会增加行。通用点表暂只接入 Bool、Int16、UInt16、Int32、UInt32 和 Float。
5. 展开「能耗」读取功率，初值 8.25。输入未知路径时，清除旧的解析结果并提示错误。断开重连后需重新浏览数据块，不能复用旧会话的符号。
6. 默认每 1000 ms 自动读取表格可见的标量。切换页面、隐藏文档、断开或关闭时停止浏览器刷新，点表的采集任务独立管理。手动读本页最多 64 项。数组和结构按层展开，每页 64 项。在[最小暗色窗口](baseline/screenshots/s7-plus-small.png)保留名称、LID、类型和当前值，类型码与符号名可在下方查看。

## 自动复核

```powershell
dotnet run --project probes/S7PlusIntegration -c Release -- --baseline
dotnet run --project probes/DesktopSmoke -c Release -- --s7-plus --baseline
```

- [通信层 103 项](baseline/s7-plus.json)包含 HSL 符号路径拼接、结构体数组追加层、分页和边界、所有 13 个变量的类型读写、只读服务、两会话隔离、重连和端口重绑。普通读写限制为对应的单个示例变量，批量按其字节宽度读取。
- 界面 125 项覆盖离屏鼠标、键盘、F5、双击、筛选、点表、回写、停止刷新、断线及关闭。F6 另做[联调核对](baseline/server-center.tsv)，普通读写页、Browser 和本机数据池使用同一份值。
- 地址示例复用原版 `PLC/Siemens/Helper.cs`。示例中的实际工程地址不一定存在于练习工程。没有把练习通信计入 S7-PLUS 原版报文比对。还需用可用的实际工程核对握手、工程元数据、结构类型、字符串、权限和设备返回的错误。
