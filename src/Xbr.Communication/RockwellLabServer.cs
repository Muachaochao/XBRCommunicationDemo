using System.Buffers.Binary;
using System.Text;
using HslCommunication.Core.Net;
using HslCommunication.Profinet.AllenBradley;

namespace Xbr.Communication;

/// <summary>Local, fixed Logix project for the 20 symbols enumerated by the 13.0.4 demo server.
/// Only the XBR loopback driver creates it. The client discovers this schema over CIP.</summary>
internal sealed class RockwellLabServer : AllenBradleyServer
{
    private sealed record Field(string Name, ushort Type, ushort Info, int Offset, object? Initial = null);
    private sealed class Layout
    {
        public ushort Id { get; }
        public int Size { get; }
        public Field[] Fields { get; }
        public byte[] Attributes { get; }
        public byte[] Definition { get; }

        // Rockwell 1756-PM020, Template Object (0x6C). The definition size includes
        // 23 bytes of controller metadata not sent by the Template Read service.
        public Layout(ushort id, string name, int size, params Field[] fields)
        {
            Id = id;
            Fields = fields;
            Size = size;
            using var memory = new MemoryStream();
            using var writer = new BinaryWriter(memory, Encoding.ASCII);
            foreach (var field in fields)
            {
                writer.Write(field.Info);
                writer.Write(field.Type);
                writer.Write(field.Offset);
            }
            writer.Write(Encoding.ASCII.GetBytes(name + ";01\0"));
            foreach (var field in fields) writer.Write(Encoding.ASCII.GetBytes(field.Name + "\0"));
            int words = checked((int)(memory.Length + 26) / 4);
            memory.SetLength(words * 4 - 23);
            Definition = memory.ToArray();

            memory.SetLength(0);
            writer.Write(new byte[] { 0x83, 0, 0, 0 });
            writer.Write((ushort)4);
            writer.Write(4); writer.Write(words);
            writer.Write(5); writer.Write(size);
            writer.Write(2); writer.Write((ushort)fields.Length);
            writer.Write(1); writer.Write(id);
            Attributes = memory.ToArray();
        }

        public byte[] Reply(ReadOnlySpan<byte> service)
        {
            if (service[0] == 3)
                return service[8..].SequenceEqual(new byte[] { 4, 0, 4, 0, 5, 0, 2, 0, 1, 0 })
                    ? Attributes : [0x83, 0, 0x0A, 0];
            if (service.Length != 14) return [0xCC, 0, 0x13, 0];
            int offset = BinaryPrimitives.ReadInt32LittleEndian(service[8..]);
            int length = BinaryPrimitives.ReadUInt16LittleEndian(service[12..]);
            if (offset < 0 || offset >= Definition.Length || length == 0) return [0xCC, 0, 0x03, 0];
            int count = Math.Min(length, Definition.Length - offset);
            return [0xCC, 0, 0, 0, .. Definition.AsSpan(offset, count)];
        }
    }

    private static readonly Layout Timers = new(0xF83, "XBR_TIMER", 12,
        new("EN", 0xC1, 31, 0, true), new("TT", 0xC1, 30, 0, true), new("DN", 0xC1, 29, 0, false),
        new("PRE", 0xC4, 0, 4, 1500), new("ACC", 0xC4, 0, 8, 725));
    private static readonly Layout Counters = new(0xF82, "XBR_COUNTER", 12,
        new("CU", 0xC1, 31, 0, true), new("CD", 0xC1, 30, 0, false), new("DN", 0xC1, 29, 0, false),
        new("OV", 0xC1, 28, 0, false), new("UN", 0xC1, 27, 0, false),
        new("PRE", 0xC4, 0, 4, 500), new("ACC", 0xC4, 0, 8, 219));
    private static readonly Layout Sample = new(0xFCE, "XBR_STATION", 28,
        new("Temperature", 0xCA, 0, 0, 23.5f), new("Batch", 0xC4, 0, 4, 230),
        new("Ready", 0xC1, 0, 8, true), new("Alarm", 0xC1, 1, 8, false),
        new("RPM", 0x20C3, 3, 12, new short[] { 750, 820, 940 }),
        new("Flow", 0x20CA, 2, 20, new float[] { 1.25f, 1.75f }));
    private static readonly Layout Recipe = new(0xD97, "XBR_RECIPE", 32,
        new("Code", 0xC4, 0, 0, 301), new("Target", 0xCA, 0, 4, 42.5f),
        new("Stages", 0xAF83, 2, 8));
    private static readonly Layout Scaling = new(0xF8A, "XBR_SCALE", 20,
        new("Raw", 0xC4, 0, 0, 150), new("Output", 0xCA, 0, 4, 30f),
        new("Range", 0x20CA, 2, 8, new float[] { 0, 100 }), new("Enable", 0xC1, 0, 16, true));
    private static readonly Dictionary<ushort, Layout> Types =
        new[] { Timers, Counters, Sample, Recipe, Scaling }.ToDictionary(t => t.Id);

    private readonly object sync = new();
    private readonly List<(Layout Shape, AllenBradleyItemValue Tag, string[] Paths)> composites = [];

    internal RockwellLabServer()
    {
        AddTagValue("OUT", 100);
        AddTagValue("Timing_Active", true);
        AddTagValue("ZXC", false);
        Register("TEST", Sample);
        AddTagValue("IN", 125);
        Register("TIMER1", Timers);
        AddTagValue("InRawMax", 4095);
        AddTagValue("Selector_Switch", true);
        AddTagValue("INTTEST", new int[] { 640 });
        AddTagValue("InEuMax", 100);
        Register("COUNT", Counters);
        Register("peifangs", Recipe);
        AddTagValue("RTO_Reset", false);
        AddTagValue("InEuMin", 0);
        AddTagValue("InRawMin", 0);
        AddTagValue("ABC", false);
        AddTagValue("SelectorSwitch", true);
        AddTagValue("Program:MainProgram.BA", true);
        Register("Program:MainProgram.SCL_01", Scaling);
        AddTagValue("Program:MainProgram.AB", false);
        PackStructures();
    }

    private void Register(string name, Layout layout, int count = 1)
    {
        int itemSize = layout.Size + 2;
        var group = new AllenBradleyItemValue
        {
            Name = name, TypeLength = itemSize, TypeCode = 0x02A0,
            Buffer = new byte[count * itemSize], IsArray = count > 1
        };
        var paths = new string[count];
        for (int i = 0; i < count; i++)
        {
            string path = paths[i] = count == 1 ? name : $"{name}[{i}]";
            foreach (var field in layout.Fields)
            {
                string key = path + "." + field.Name;
                switch (field.Initial)
                {
                    case bool b: AddTagValue(key, b); break;
                    case int n: AddTagValue(key, n); break;
                    case float f: AddTagValue(key, f); break;
                    case short[] values: AddTagValue(key, values.ToArray()); break;
                    case float[] values: AddTagValue(key, values.ToArray()); break;
                    default: Register(key, Types[(ushort)(field.Type & 0xFFF)], field.Info); break;
                }
            }
        }
        AddTagValue(name, group);
        composites.Add((layout, group, paths));
    }

    // Children are registered first. Rebuild the aggregate from its live fields before
    // each CIP read so a member written through the normal PLC page is visible here.
    private void PackStructures()
    {
        foreach (var (layout, group, paths) in composites)
        {
            for (int i = 0; i < paths.Length; i++)
            {
                var item = group.Buffer.AsSpan(i * (layout.Size + 2), layout.Size + 2);
                item.Clear();
                BinaryPrimitives.WriteUInt16LittleEndian(item, layout.Id);
                foreach (var field in layout.Fields)
                {
                    var dest = item[(2 + field.Offset)..];
                    byte[] value = TagValueDict[paths[i] + "." + field.Name].Buffer;
                    if (field.Type == 0xC1)
                    {
                        if (value[0] != 0) dest[field.Info / 8] |= (byte)(1 << (field.Info % 8));
                    }
                    else if ((field.Type & 0x8000) != 0)
                    {
                        int size = Types[(ushort)(field.Type & 0xFFF)].Size;
                        for (int j = 0; j < field.Info; j++)
                            value.AsSpan(j * (size + 2) + 2, size).CopyTo(dest[(j * size)..]);
                    }
                    else value.AsSpan().CopyTo(dest);
                }
            }
        }
    }

    protected override byte[] ReadFromCipCore(PipeSession session, byte[] message)
    {
        lock (sync)
        {
            if (TryTemplateRequest(message, out var request))
            {
                ushort id = BinaryPrimitives.ReadUInt16LittleEndian(request[6..]);
                byte[] response = Types.TryGetValue(id, out var layout) ? layout.Reply(request) :
                    [(byte)(request[0] | 0x80), 0, 5, 0];
                var item = AllenBradleyHelper.PackCommandSingleService(response, 0xB2, false, 0);
                uint handle = BinaryPrimitives.ReadUInt32LittleEndian(message.AsSpan(4));
                var packet = AllenBradleyHelper.PackRequestHeader(0x6F, handle,
                    AllenBradleyHelper.PackCommandSpecificData(new byte[4], item));
                message.AsSpan(12, 8).CopyTo(packet.AsSpan(12));
                return packet;
            }
            return base.ReadFromCipCore(session, message);
        }
    }

    private static bool TryTemplateRequest(ReadOnlySpan<byte> frame, out ReadOnlySpan<byte> service)
    {
        service = default;
        if (frame.Length < 58 || frame[0] != 0x6F || frame[36] != 0xB2 ||
            BinaryPrimitives.ReadUInt16LittleEndian(frame[38..]) != frame.Length - 40 ||
            frame[40] != 0x52 || frame[41] != 2 || frame[42] != 0x20 || frame[43] != 6)
            return false;
        int bytes = BinaryPrimitives.ReadUInt16LittleEndian(frame[48..]);
        if (bytes < 8 || bytes > frame.Length - 50) return false;
        service = frame.Slice(50, bytes);
        return service[0] is 3 or 0x4C && service[1] == 3 && service[2] == 0x20 && service[3] == 0x6C &&
            service[4] == 0x25 && service[5] == 0;
    }

    protected override byte[] ReadByCommand(PipeSession session, byte[] data)
    {
        if (data.Length > 0 && data[0] is 0x4C or 0x52) PackStructures();
        return base.ReadByCommand(session, data);
    }
}
