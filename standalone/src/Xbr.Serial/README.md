# Xbr.Serial

可选的 .NET 8 串口适配器。仅在连接实体串口时需要安装。使用前请按设备资料确认串口号、波特率、校验位、数据位、停止位和站号。

```csharp
using Xbr.Communication;
using Xbr.Serial;

var driver = XbrDrivers.Get("modbus-rtu");
await using var client = driver.CreateStream(driver.Defaults, new SerialLink("COM3", 9600).OpenAsync);
await client.ConnectAsync();
Console.WriteLine(await client.ReadInt16Async("100"));
```

每次连接都新建串口，断开或超时会关闭端口。回环测试覆盖协议帧和流生命周期。实际设备兼容性需另行验证。
