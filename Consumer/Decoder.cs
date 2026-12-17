using System.Buffers.Binary;
using System.IO;
using Tera;
using Tera.Game;
using Tera.Game.Messages;

internal sealed class Decoder
{
    // The pinned assembly stores its opcode delegates in a static dictionary.
    private static readonly object Gate = new();
    private readonly MessageFactory factory;
    internal ushort DungeonMessage { get; }
    internal ushort QuestBalloon { get; }
    private readonly ushort topo, npc, action;

    internal Decoder(string map)
    {
        var namer = new OpCodeNamer(map);
        DungeonMessage = namer.GetCode("S_DUNGEON_EVENT_MESSAGE");
        QuestBalloon = namer.GetCode("S_QUEST_BALLOON");
        topo = namer.GetCode("S_LOAD_TOPO");
        npc = namer.GetCode("S_SPAWN_NPC");
        action = namer.GetCode("S_ACTION_STAGE");
        if (topo == 0 || npc == 0 || action == 0)
            throw new InvalidDataException("Missing required opcode");
        lock (Gate) factory = new MessageFactory(namer, "EUC", 376012);
    }

    private bool Selected(ushort opcode) => opcode == topo || opcode == npc || opcode == action;

    internal ParsedMessage? Decode(byte[] packet)
    {
        if (packet.Length < 2 || !Selected(BinaryPrimitives.ReadUInt16LittleEndian(packet))) return null;
        return DecodeSelected(new Message(DateTime.UnixEpoch, MessageDirection.ServerToClient, new ArraySegment<byte>(packet)));
    }

    internal ParsedMessage? Decode(Message message)
    {
        if (message.Data.Count < 2) throw new InvalidDataException("Missing game opcode");
        if (!Selected(message.OpCode)) return null;
        return DecodeSelected(message) ?? throw new InvalidDataException("Selected game message failed decoding");
    }

    private ParsedMessage? DecodeSelected(Message packet)
    {
        lock (Gate)
        {
            var message = factory.Create(packet);
            return message is S_LOAD_TOPO or SpawnNpcServerMessage or S_ACTION_STAGE ? message : null;
        }
    }
}
