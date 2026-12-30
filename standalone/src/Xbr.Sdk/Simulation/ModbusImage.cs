using static Xbr.Protocols.Modbus.ModbusFrames;

namespace Xbr.Simulation;

/// <summary>Four isolated, zero-based Modbus tables. FC22 and FC23 execute atomically.</summary>
public sealed class ModbusImage
{
    private readonly object sync = new();
    private readonly ushort[] holding = new ushort[65536], inputs = new ushort[65536];
    private readonly bool[] coils = new bool[65536], discrete = new bool[65536];
    private volatile bool readOnly;
    public bool ReadOnly { get => readOnly; set => readOnly = value; }

    public ushort Holding(int index) { lock (sync) return holding[index]; }
    public bool Coil(int index) { lock (sync) return coils[index]; }
    public void SetHolding(int index, params ushort[] data) { lock (sync) data.CopyTo(holding, index); }
    public void SetInputs(int index, params ushort[] data) { lock (sync) data.CopyTo(inputs, index); }
    public void SetCoils(int index, params bool[] data) { lock (sync) data.CopyTo(coils, index); }
    public void SetDiscrete(int index, params bool[] data) { lock (sync) data.CopyTo(discrete, index); }

    private static byte[] Registers(byte fn, ushort[] source, int offset, int count)
    {
        var result = new byte[2 + count * 2];
        result[0] = fn;
        result[1] = (byte)(count * 2);
        for (int i = 0; i < count; i++) Put(result, 2 + 2 * i, source[offset + i]);
        return result;
    }

    public byte[] Process(ReadOnlySpan<byte> request)
    {
        if (request.Length is < 1 or > 253) throw new ArgumentException("Invalid PDU length.", nameof(request));
        byte fn = request[0];
        byte[] Error(byte code) => [(byte)(fn | 128), code];
        if (fn is not (1 or 2 or 3 or 4 or 5 or 6 or 15 or 16 or 22 or 23)) return Error(1);
        if (request.Length < 5) return Error(3);
        var address = Word(request, 1);
        var n = Word(request, 3);
        lock (sync)
        {
            if (readOnly && fn is 5 or 6 or 15 or 16 or 22 or 23) return Error(1);
            switch (fn)
            {
                case 1 or 2:
                    if (request.Length != 5 || n is 0 or > 2000) return Error(3);
                    if (address + n > 65536) return Error(2);
                    var bits = new byte[2 + (n + 7) / 8];
                    bits[0] = fn; bits[1] = (byte)(bits.Length - 2);
                    Pack((fn == 1 ? coils : discrete).AsSpan(address, n), bits.AsSpan(2));
                    return bits;
                case 3 or 4:
                    if (request.Length != 5 || n is 0 or > 125) return Error(3);
                    if (address + n > 65536) return Error(2);
                    return Registers(fn, fn == 3 ? holding : inputs, address, n);
                case 5:
                    if (request.Length != 5 || n is not (0 or 0xff00)) return Error(3);
                    coils[address] = n != 0;
                    return request.ToArray();
                case 6:
                    if (request.Length != 5) return Error(3);
                    holding[address] = n;
                    return request.ToArray();
                case 15 or 16:
                    int bytes = fn == 15 ? (n + 7) / 8 : n * 2;
                    if (n < 1 || n > (fn == 15 ? 1968 : 123) || request.Length != bytes + 6 || request[5] != bytes)
                        return Error(3);
                    if (address + n > 65536) return Error(2);
                    if (fn == 15) Bits(request[6..], n).CopyTo(coils, address);
                    else for (int i = 0; i < n; i++) holding[address + i] = Word(request, 6 + i * 2);
                    return request[..5].ToArray();
                case 22:
                    if (request.Length != 7) return Error(3);
                    holding[address] = (ushort)((holding[address] & n) | (Word(request, 5) & ~n));
                    return request.ToArray();
                case 23:
                    if (request.Length < 10 || n is 0 or > 125) return Error(3);
                    int start = Word(request, 5), count = Word(request, 7);
                    if (count is 0 or > 121 || request.Length != count * 2 + 10 || request[9] != count * 2) return Error(3);
                    if (address + n > 65536 || start + count > 65536) return Error(2);
                    for (int i = 0; i < count; i++) holding[start + i] = Word(request, 10 + i * 2);
                    return Registers(fn, holding, address, n);
                default: return Error(1);
            }
        }
    }
}
