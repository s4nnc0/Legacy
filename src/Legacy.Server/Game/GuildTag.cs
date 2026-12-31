using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Text;
using Legacy.Server.Configuration;
using Legacy.Server.Game.Scenario;
using Legacy.Server.Persistence;

namespace Legacy.Server.Game;

/// <summary><see cref="GuildNamesTestingRule"/>: the guild's name on a member's body, which the client draws with the name plate.</summary>
internal static class GuildTag
{
    /// <summary>The guild's name behind the Status in 03:0F: the Status, the title, u16, u8, u32 and u8.</summary>
    public const int NameBehindStatus = 10;

    /// <summary>How often a change that is overtaken is told again; each time only because another one was stored.</summary>
    private const int MostTellings = 8;

    private static volatile GuildNamesTestingRule _rule = GuildNamesTestingRule.Off;

    [ThreadStatic] private static bool t_inside;

    /// <summary>The rule of every body afterwards (testing.guildNames, set once at start in both roles).</summary>
    public static GuildNamesTestingRule Rule => _rule;

    /// <summary>The test of the hooks: false under off.</summary>
    public static bool On => _rule != GuildNamesTestingRule.Off;

    /// <summary>Whether <see cref="Around"/> is running on this thread (the processor's inner call).</summary>
    public static bool Inside => t_inside;

    internal static Action? ToldProbe { get; set; }

    /// <summary>Sets the rule; a value outside the enum is refused and the rule stays.</summary>
    public static void Use(GuildNamesTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.guildNames must be off or retail; the configuration gives {rule:D}.");
        _rule = rule;
    }

    /// <summary>The start line of testing.guildNames.</summary>
    public static string StartLine() => _rule == GuildNamesTestingRule.Off
        ? "Guild names: Off (03:0F names no guild and 6829 is never sent)."
        : "Guild names: Retail (03:0F of a member carries its guild's name, 6829 tells its scene of a change).";

    /// <summary>The processor's answer with the guild's name in each 03:0F of a player.</summary>
    public static GameProtocolResult Around(GameProtocolProcessor processor, GameSessionContext session, ReadOnlySpan<byte> packet, IGameRepository repository)
    {
        ArgumentNullException.ThrowIfNull(processor);
        ArgumentNullException.ThrowIfNull(session);
        SocialPresence.HookProbe?.Invoke("GuildTag.Around", session.ConnectionId);
        t_inside = true;
        try
        {
            return Apply(session, processor.Process(session, packet), repository);
        }
        finally
        {
            t_inside = false;
        }
    }

    private static GameProtocolResult Apply(GameSessionContext session, GameProtocolResult response, IGameRepository repository)
    {
        GameOutboundFrame[]? frames = null;
        for (var f = 0; f < response.Frames.Count; f++)
        {
            var frame = response.Frames[f];
            byte[][]? packets = null;
            List<(int Body, int Character, string? Name)>? named = null;
            for (var p = 0; p < frame.Packets.Count; p++)
            {
                if (CharacterOf(session, frame.Packets[p]) is not { } character)
                    continue;
                var name = Read(session, repository, character);
                (named ??= []).Add((BinaryPrimitives.ReadInt32BigEndian(frame.Packets[p].AsSpan(10)), character, name));
                if (name is not null)
                    (packets ??= [.. frame.Packets])[p] = With(frame.Packets[p], name);
            }
            if (named is null)
                continue;
            var written = frame.AfterWrite;
            (frames ??= [.. response.Frames])[f] = frame with
            {
                Packets = packets ?? frame.Packets,
                AfterWrite = () =>
                {
                    written?.Invoke();
                    foreach (var (body, character, name) in named)
                        if (NameOf(character) is var now && now != name)
                            ScenePresence.TryPush(session.ConnectionId, [GuildWire.BuildBodyName(body, now)], null);
                },
            };
        }
        return frames is null ? response : response with { Frames = frames };
    }

    /// <summary>
    /// The character a 03:0F describes: the own one for 0x100, another player's for its body in the scene; null for every other packet.
    /// </summary>
    private static int? CharacterOf(GameSessionContext session, byte[] packet)
    {
        if (RetailProgressPackets.IdentityStatusOffset(packet) < 0 || session.CharacterId <= 0)
            return null;
        var body = BinaryPrimitives.ReadInt32BigEndian(packet.AsSpan(10));
        return body == GameWireCodec.PlayerEntityId ? session.CharacterId : ScenePresence.PeerInScene(session, body, out _, out _)?.CharacterId;
    }

    /// <summary>The name of the character's guild; as last known while the storage does not answer.</summary>
    private static string? Read(GameSessionContext session, IGameRepository repository, int character)
    {
        try
        {
            GuildDirectory.Of(repository, character);
        }
        catch (Exception exception) when (Guild.IsStorageFault(exception))
        {
            Guild.Fault($"guild: Game[{session.ConnectionId}] the guilds are not read for a name ({exception.GetType().Name}).");
        }
        return NameOf(character);
    }

    private static string? NameOf(int character) => GuildDirectory.Cached(character) is { } seat ? GuildRules.WireName(seat.Guild.Name) : null;

    /// <summary><paramref name="packet"/>, a 03:0F, with the name in its guild field and every byte behind the field after it.</summary>
    internal static byte[] With(byte[] packet, string name)
    {
        ArgumentNullException.ThrowIfNull(packet);
        var at = RetailProgressPackets.IdentityStatusOffset(packet) + NameBehindStatus;
        var length = at < packet.Length ? packet.AsSpan(at).IndexOf((byte)0) : -1;
        // A record without the field has no place for a name.
        if (length < 0)
            return packet;
        return [.. packet.AsSpan(0, at), .. Encoding.ASCII.GetBytes(GuildRules.WireName(name)), .. packet.AsSpan(at + length)];
    }

    /// <summary>
    /// The guild of these characters changed: 6829 with what it is called now, one frame to each connection that sees any of them.
    /// </summary>
    public static void Show(IReadOnlyList<int> characters)
    {
        ArgumentNullException.ThrowIfNull(characters);
        if (!On)
            return;
        for (var telling = 0; characters.Count > 0 && telling < MostTellings; telling++)
        {
            var names = characters.ToDictionary(character => character, NameOf);
            ScenePresence.TellBodies(names.Keys.ToHashSet(), (body, character) => GuildWire.BuildBodyName(body, names[character]));
            ToldProbe?.Invoke();
            characters = [.. characters.Where(character => NameOf(character) != names[character])];
        }
    }
}
