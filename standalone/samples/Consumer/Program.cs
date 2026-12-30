using Xbr.Protocols.Modbus;
using Xbr.Simulation;

// External application. This sample has only a NuGet reference and never connects to a real PLC.
await using var simulator = await ModbusSimulator.StartTcpAsync();
await using var device = new ModbusTcpClient("127.0.0.1", simulator.Port);
await device.ConnectAsync();
await device.WriteInt16Async("100", -123);
short value = await device.ReadInt16Async("100");
await device.WriteAsync("104", 22.75f);
float temperature = await device.ReadAsync<float>("104");
await device.WriteBoolAsync("20", true);
bool coil = await device.ReadBoolAsync("20");
await device.DisconnectAsync();
if (value != -123 || temperature != 22.75f || !coil || device.IsConnected || simulator.RequestCount != 6)
    throw new InvalidOperationException("SDK round trip failed.");
Console.WriteLine($"XBR SDK OK | Int16={value} | Single={temperature} | Coil={coil} | {simulator.RequestCount} frames");
