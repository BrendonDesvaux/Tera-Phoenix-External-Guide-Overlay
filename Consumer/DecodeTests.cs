using System.Buffers.Binary;
using System.IO;
using Tera.Game.Messages;

internal static class DecodeTests
{
    internal const ulong GameId = ulong.MaxValue - 9;

    internal static void Run(Decoder decoder)
    {
        Expect(decoder.Decode(Topo()) is S_LOAD_TOPO t && t.AreaId == 9739 &&
            t.Position.X == 500 && t.Position.Y == 400 && t.Position.Z == 5, "topo");
        Expect(decoder.Decode(Npc()) is SpawnNpcServerMessage n && n.Id.Id == GameId &&
            n.NpcArea == 739 && n.NpcId == 1000 && n.Position.X == 500 && n.Heading.Raw == -16384, "npc");
        Expect(decoder.Decode(Action()) is S_ACTION_STAGE a && a.Entity.Id == GameId &&
            a.SkillId == 308 && a.Stage == 0 && a.Model == 1000 &&
            a.Position.Z == 5 && a.Heading.Raw == -16384, "action");
        foreach (var packet in new[] { Topo(), Npc(), Action() })
        {
            Expect(decoder.Decode(packet[..^1]) is null, "truncated typed message");
        }
        Expect(decoder.Decode(new byte[] { 0, 0 }) is null, "unselected opcode");
        var npc = Npc();
        npc[42] = 12;
        npc[73] = 1;
        npc[74] = 7;
        npc[94] = 1;
        var flags = PacketDetails.Npc(npc);
        Expect(flags == new NpcFlags(true, true, 12, 7), "classification definition");
        npc[73] = 2;
        Expect(PacketDetails.Npc(npc) is null && PacketDetails.Npc(npc[..94]) is null, "unverified classification");
        var action = Action();
        BinaryPrimitives.WriteUInt64LittleEndian(action.AsSpan(32), 0x112e3051c);
        var empty = PacketDetails.Action(action);
        Expect(empty.SkillRaw == 0x112e3051c && empty.Animation?.Length == 0, "wire skill and empty animation");
        var extended = new byte[action.Length + 20];
        action.CopyTo(extended, 0);
        BinaryPrimitives.WriteUInt16LittleEndian(extended.AsSpan(2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(extended.AsSpan(4), (ushort)(action.Length + 2));
        BinaryPrimitives.WriteUInt16LittleEndian(extended.AsSpan(action.Length), (ushort)(action.Length + 2));
        BinaryPrimitives.WriteInt32LittleEndian(extended.AsSpan(action.Length + 4), 100);
        BinaryPrimitives.WriteSingleLittleEndian(extended.AsSpan(action.Length + 8), 1);
        BinaryPrimitives.WriteSingleLittleEndian(extended.AsSpan(action.Length + 12), 2);
        BinaryPrimitives.WriteSingleLittleEndian(extended.AsSpan(action.Length + 16), 25);
        Expect(PacketDetails.Action(extended).Animation?.Single() == new AnimationStep(25, 100, 1, 2),
            "linked animation definition");
        Expect(PacketDetails.Action(extended[..^1]).Animation is null, "truncated animation is unknown");
        Expect(PacketDetails.Action(action[..^1]).Animation is null, "truncated fixed part is unknown");
        var fixtureFile = Environment.GetEnvironmentVariable("PHOENIX_TOOLBOX_DEFINITION_FIXTURES");
        if (fixtureFile != null)
        {
            var packets = File.ReadAllLines(fixtureFile).Select(Convert.FromBase64String).ToArray();
            Expect(decoder.Decode(packets[0]) is S_ACTION_STAGE stage && stage.SkillId == 48432412
                && stage.Entity.Id == GameId, "Toolbox action typed by Tera.Core");
            var exportedAction = PacketDetails.Action(packets[0]);
            Expect(exportedAction.SkillRaw == 0x112e3051c &&
                exportedAction.Animation?.Single() == new AnimationStep(25, 100, 1, 2), "Toolbox action layout");
            Expect(decoder.Decode(packets[1]) is SpawnNpcServerMessage spawn && spawn.Id.Id == GameId
                && spawn.NpcId == 1000 && spawn.NpcArea == 739, "Toolbox spawn typed by Tera.Core");
            Expect(PacketDetails.Npc(packets[1]) == new NpcFlags(true, true, 12, 7), "Toolbox NPC layout");
            Console.WriteLine("PASS compiled Toolbox .9 and .11 fixtures decoded by .NET");
        }
        Console.WriteLine("PASS Tera.Core MessageFactory.Create: topo, spawn, action, truncation, opcode filter");
    }

    internal static byte[] Topo() => Packet(59432, w => { w.Write(9739); Position(w); });

    internal static byte[] Npc() => Packet(53112, w =>
    {
        w.Write(new byte[10]); w.Write(GameId); w.Write(0UL);
        Position(w); w.Write((short)-16384); w.Write(0U);
        w.Write(1000U); w.Write((ushort)739); w.Write(new byte[43]); w.Write(0UL);
    });

    internal static byte[] Action() => Packet(46788, w =>
    {
        w.Write(0U); w.Write(GameId); Position(w); w.Write((short)-16384);
        w.Write(1000U); w.Write(308UL); w.Write(0U); w.Write(1f);
        w.Write(0U); w.Write(10U); w.Write(1f); w.Write(false); Position(w); w.Write(0UL);
    });

    private static void Position(BinaryWriter w) { w.Write(500f); w.Write(400f); w.Write(5f); }

    private static byte[] Packet(ushort opcode, Action<BinaryWriter> payload)
    {
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        writer.Write(opcode);
        payload(writer);
        return buffer.ToArray();
    }

    internal static void Expect(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException("Failed: " + name);
    }
}
