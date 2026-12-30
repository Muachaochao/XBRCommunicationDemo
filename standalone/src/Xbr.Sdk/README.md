# Xbr.Sdk

XBR 工业通信 SDK，适用于 .NET 8 及以上版本。以下示例只连接进程内启动的 TCP 回环服务器。

```csharp
using Xbr.Protocols.Modbus;
using Xbr.Simulation;

await using var server = await ModbusSimulator.StartTcpAsync();
await using var plc = new ModbusTcpClient("127.0.0.1", server.Port);
await plc.ConnectAsync();
await plc.WriteInt16Async("100", -123);
Console.WriteLine(await plc.ReadInt16Async("100"));
await plc.DisconnectAsync();
```

地址默认从 0 开始。每个连接按顺序发送请求，超时、连接中断或发送后取消时需重新连接。写入结果不确定时请先核实远端值，SDK 不会自动重发写操作。
