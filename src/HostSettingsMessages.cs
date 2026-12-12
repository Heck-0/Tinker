using BaseLib.Abstracts;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;

namespace Tinker;

/// <summary>
/// Co-op: the host's settings (the card side's CardSettings, which hold every Tinker setting), sent when a run
/// starts or loads, and again whenever a client asks. Broadcast and buffered (BaseLib's default).
/// </summary>
public sealed class HostSettingsMessage : ICustomMessage, IPacketSerializable
{
    /// <summary>The host's settings JSON, or null.</summary>
    public string CardJson;

    public bool ShouldBroadcast => true;

    public void Serialize(PacketWriter writer)
    {
        writer.WriteString(CardJson ?? "");
    }

    public void Deserialize(PacketReader reader)
    {
        string json = reader.ReadString();
        CardJson = string.IsNullOrEmpty(json) ? null : json;
    }

    public void HandleMessage(ulong senderId)
    {
        if (CardJson != null)
        {
            Tinker.Card.HostSettingsSync.Receive(CardJson);
        }
    }
}

/// <summary>Co-op: a client asking the host to resend its settings, e.g. after loading a run.</summary>
public sealed class RequestHostSettingsMessage : ICustomMessage, IPacketSerializable
{
    public bool ShouldBroadcast => true;

    public void Serialize(PacketWriter writer)
    {
    }

    public void Deserialize(PacketReader reader)
    {
    }

    public void HandleMessage(ulong senderId)
    {
        Tinker.Card.HostSettingsSync.OnRequest();
    }
}
