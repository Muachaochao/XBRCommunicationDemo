# 日志记录与分析

打开“调试 → 日志记录与分析”，也可在设备列表搜索“Log Net”。按 F5 在独立页运行内存示例，示例不会修改日志文件。调试设备实时收发用 [Ctrl+L 报文日志](ACTIVITY.md)。

![日志录入](baseline/screenshots/log-workshop.png)

## 写入

- 使用当前 HSL 的 `LogNetSingle`。日志级别与保存级别默认 DEBUG，UTF-8 BOM 开启，时间偏移 0 小时，取消存储关闭。关键字 `123` 被过滤。
- 选择写入、换行、注释或写入异常。写入异常记录除零异常。“模拟故障”在当前页捕获空引用异常，工作台和其他会话继续运行。C# 页同步显示最近一次写入的调用示例。
- 同一用户的日志页共享 `%LOCALAPPDATA%\XbrCommunicationDemo\FormLogNet\log.txt`。操作串行执行，清空前需要确认并将原文件完整备份到同目录。原程序目录的 `log.txt` 保持原状。
- 日志正文可能含设备数据。写入目标、原文和代码示例都在本机显示，请自行决定能否复制或转交。

## 分析

![日志分析](baseline/screenshots/log-analyzer.png)

“加载日志”读取本页的写入目标。“打开外部文件”只读浏览其他 UTF-8 文件。切换文件不会改变写入目标。可按级别、普通文本或非回溯正则筛选。选择一条记录可复制多行原文。

识别中英文级别、记录分隔符、线程号和毫秒时间。内存示例和磁盘文件的线程标记略有差异，均按实际格式拆分。无 HSL 标记的普通文件按行读取。大文件只加载末尾 2 MiB，表格最多显示最近 5,000 条。表中序号从本次加载的记录起算。

![深色窄窗](baseline/screenshots/log-analyzer-small.png)

## 验收边界

| 检查 | 方法与结果 |
|---|---|
| 13.0.4 EXE | 原版 `FormLogNet` 在独立 STA 进程里加载，工作目录与日志器均指向专用测试目录。实际操作写入、过滤、注释、换行、异常、时间偏移、加载、清空和 BOM，逐项比较 [7 个默认项与 15 个结果](baseline/published-log-net.json)。异常按类型比较，线程号和时间按格式及偏移比较。 |
| 99 万条写入 | 三条生产线程分别提交 330,000 条 INFO。HSL 回调、丢弃计数、文件字节数和实际行数分开核对。[磁盘复核](baseline/log-throughput.json)记录了完整结果。页面确认后才会运行，停止会等待已提交日志写完。队列有背压，测试耗时不能直接代表原版吞吐量。 |
| 界面 | 实际点击 Arc 控件，复核 3,000 条写入、只读外部文件、备份和取消、正则错误恢复、小窗列宽及深色界面。测试未触发原版未处理异常或原版压力按钮。 |

在仓库根目录执行以下命令。原版界面对照需要已配置完整对照包并构建 ClassicCatalog。追加 `--baseline` 会更新截图和对照记录。

```powershell
dotnet run -c Release --project probes/LogIntegration -- --large
dotnet run -c Release --project probes/DesktopSmoke -- --log-net --classic-io
```
