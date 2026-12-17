using System.Buffers.Binary;

// Projections of the pinned Toolbox S_SPAWN_NPC.11 and S_ACTION_STAGE.9
// definitions. Tera.Message.Data includes the opcode but omits the length word.
internal sealed record NpcFlags(bool aggressive, bool villager, int relation, int spawnType);
internal sealed record AnimationStep(float distance, int duration, float xyRate, float zRate);
internal sealed record ActionDetails(ulong? SkillRaw, AnimationStep[]? Animation);

internal static class PacketDetails
{
    internal static NpcFlags? Npc(ReadOnlySpan<byte> packet)
    {
        const int villager = 73, aggressive = 94;
        if (packet.Length <= aggressive || packet[villager] > 1 || packet[aggressive] > 1) return null;
        return new(packet[aggressive] != 0, packet[villager] != 0,
            BinaryPrimitives.ReadInt32LittleEndian(packet[42..]),
            BinaryPrimitives.ReadInt32LittleEndian(packet[74..]));
    }

    private static int Offset(ReadOnlySpan<byte> packet, int at) =>
        BinaryPrimitives.ReadUInt16LittleEndian(packet[at..]);

    internal static ActionDetails Action(ReadOnlySpan<byte> packet)
    {
        ulong? skill = packet.Length >= 40 ? BinaryPrimitives.ReadUInt64LittleEndian(packet[32..]) : null;
        return new(skill, Animation(packet));
    }

    private static AnimationStep[]? Animation(ReadOnlySpan<byte> packet)
    {
        const int fixedLength = 81, entryLength = 20;
        if (packet.Length < fixedLength) return null;
        int count = Offset(packet, 2), address = Offset(packet, 4);
        if (count == 0) return address == 0 ? [] : null;
        if (count > 64) return null;
        var entries = new AnimationStep[count];
        int previousEnd = fixedLength;
        for (int i = 0; i < count; i++)
        {
            int start = address - 2;
            if (start < previousEnd || start > packet.Length - entryLength || Offset(packet, start) != address)
                return null;
            address = Offset(packet, start + 2);
            int duration = BinaryPrimitives.ReadInt32LittleEndian(packet[(start + 4)..]);
            float xy = BinaryPrimitives.ReadSingleLittleEndian(packet[(start + 8)..]);
            float z = BinaryPrimitives.ReadSingleLittleEndian(packet[(start + 12)..]);
            float distance = BinaryPrimitives.ReadSingleLittleEndian(packet[(start + 16)..]);
            if (duration < 0 || !float.IsFinite(xy) || !float.IsFinite(z) || !float.IsFinite(distance)) return null;
            entries[i] = new(distance, duration, xy, z);
            previousEnd = start + entryLength;
        }
        return address == 0 ? entries : null;
    }
}
