using System;
using EFT;
using EFT.Interactive;
using Fika.Core.Main.Players;
using Fika.Core.Main.Utils;
using Fika.Core.Networking;
using Fika.Core.Networking.LiteNetLib;
using Fika.Core.Networking.LiteNetLib.Utils;

namespace UntarControl.Fika;

internal enum Message : byte
{
    // from the host. the first one also tells a player that the rules run over there
    Exits, Text, Relay, Verdict, Hostile, Proceed, Voice, Gesture, Shelling, Alarm,
    // from a player
    StandsAt, MayLeave, Loot, Shot, Padlock
}

public struct UntarPacket : INetSerializable
{
    internal const int Everyone = -1;

    // whose rules it is about, by his fika id
    public int Player;
    public byte Message;
    public int Who, Value, Recording;
    public float Number;
    public string Text;

    public readonly void Serialize(NetDataWriter writer)
    {
        writer.Put(Player);
        writer.Put(Message);
        writer.Put(Who);
        writer.Put(Value);
        writer.Put(Recording);
        writer.Put(Number);
        writer.Put(Text ?? "");
    }

    public void Deserialize(NetDataReader reader)
    {
        Player = reader.GetInt();
        Message = reader.GetByte();
        Who = reader.GetInt();
        Value = reader.GetInt();
        Recording = reader.GetInt();
        Number = reader.GetFloat();
        Text = reader.GetString();
    }

#if TESTING
    public override readonly string ToString() => $"{(Fika.Message)Message} for {Player}, who {Who}, value {Value}, number {Number}, {Text}";
#endif
}

internal static class Link
{
    private static IFikaNetworkManager _manager;

    internal static void Open(IFikaNetworkManager manager)
    {
        _manager = manager;
        manager.RegisterPacket<UntarPacket>(Receive);
    }

    internal static void Send(Message message, int player, int who = 0, int value = 0, int recording = 0, float number = 0f, string text = "")
    {
        if (_manager == null) return;
        var packet = new UntarPacket { Player = player, Message = (byte)message, Who = who, Value = value, Recording = recording, Number = number, Text = text };
#if TESTING
        if (message != Message.Exits) Plugin.Logger.LogInfo($"[test] sent {packet}");
#endif
        _manager.SendData(ref packet, DeliveryMethod.ReliableOrdered);
    }

    private static void Receive(UntarPacket packet) => Plugin.Try($"{(Message)packet.Message} from another PC", () =>
    {
#if TESTING
        if ((Message)packet.Message != Message.Exits) Plugin.Logger.LogInfo($"[test] received {packet}");
#endif
        if (FikaBackendUtils.IsServer) Host.Hear(packet);
        else Guest.Hear(packet);
    });

    internal static int IdOf(Player person) => person ? person.TryCast<FikaPlayer>()?.NetId ?? UntarPacket.Everyone : UntarPacket.Everyone;

    internal static FikaPlayer Find(int id) => _manager?.CoopHandler?.Players is { } players && players.TryGetValue(id, out var player) && player ? player : null;

    internal static ExfiltrationPoint FindExit(GameWorld world, string name)
    {
        if (string.IsNullOrEmpty(name) || world == null) return null;
        foreach (var exit in world.ExfiltrationController.ExfiltrationPoints)
            if (NameOf(exit) == name) return exit;
        return null;
    }

    internal static string NameOf(ExfiltrationPoint exit) => exit ? exit.Settings?.Name ?? "" : "";
}
