# 工作台设置

在“设置”菜单中选择“工作台设置”，也可以按 `Ctrl+,`。八项开关在本机自动保存，恢复默认仅影响这一组，不会删除连接、点表或最近记录。

![设置抽屉](baseline/screenshots/preferences.png)

| 选项 | 行为 |
|---|---|
| 窗体置顶 | 即时更新 Avalonia 窗口的 Topmost 属性 |
| 记住窗体位置及大小 | 关闭时记录常规大小、屏幕位置和最大化状态。屏幕位置按物理像素记录，大小用 Avalonia 逻辑单位。显示器移除则恢复居中，工作区缩小时约束在可用范围内 |
| 测试界面大小固定 | 原版取消右、下锚点。工作台把普通设备页限制在 960 宽，窄窗口仍自适应，F11 放大曲线不受限 |
| 退出软件显示确认 | [退出面板](baseline/screenshots/exit-confirmation.png)给出当前文档、连接、服务端与采集数量。点取消或按 Esc 保持当前状态，确认后等待关闭。系统关机不拦截 |
| 读写时间显示毫秒 | 运行日志和寄存器历史使用 `[HH:mm:ss.fff]`。默认 `[HH:mm:ss]`。耗时统计和收发报文仍保留原精度 |
| Bool 读取显示 0 或 1 | 用 0、1 连续位串 表示布尔数组。改变显示选项即时重绘寄存器结果和历史，不重发请求 |
| 写入成功不弹窗 | 默认手动寄存器写入成功后显示[非阻塞提示](baseline/screenshots/write-feedback.png)。关闭提示仍保留运行日志、结果和失败信息。批量和定时操作不逐项弹窗 |
| 定时读写失败继续 | 关闭时首次失败即停止。开启后，失败也占用一次定时写入次数，动态序列继续到下一项。调节选项会撤销尚未确认的定时写入预览。正在执行的写入不会因开启选项而改变原来的停止条件 |

## 验收

原版 [FormMain](../HslCommunicationDemo/FormMain.cs) 和 [DemoSettings](../HslCommunicationDemo/DemoSettings.cs) 中七项布尔设置默认均关闭，另一个“记住位置”由窗口坐标决定。新版初始均关闭。对照使用新建的原版设置对象，不读取用户偏好或账号。

```powershell
dotnet build probes/ClassicCatalog -c Release
dotnet run --project probes/DesktopSmoke -c Release -- --preferences --classic-io --baseline
```

[原始对照数据](baseline/published-preferences.json)包含 7 个原版默认值、2 种时间格式和 1、5、9 个线圈的两组读数及 6 对完整请求和应答。校验实际时间戳的格式，忽略不同进程的时刻。新版另测读写反馈、定时连续失败 3 次、跨文档选项、[小窗口](baseline/screenshots/preferences-small.png)、不同缩放比例下的负坐标屏幕边界、确认退出和位置恢复。所有读写只连接本机测试服务，窗口测试运行在 Avalonia Headless + Skia。
