using System.Text;
using Legacy.Server.Domain;
using Legacy.Server.Protocol;

namespace Legacy.Server.Game;

/// <summary>The body of a Domestic Contribution answer - <c>0x1128</c>, the War Records row that asks on an opcode of its own.</summary>
public static class DomesticContributionWireCodec
{
    private const int HeaderLength = 2 + (8 * 2) + 4 + (5 * 4);

    private const int SummaryLength = 0x11 + 0x0E;

    /// <summary>Contribution rows the page can hold.</summary>
    public const int MaximumRows = 5;

    /// <summary>Longest name the copy loop keeps.</summary>
    public const int MaximumNameLength = 0x1F;

    /// <summary>Builds the answer with no contribution rows, but with the character's own appearance behind the doll.</summary>
    public static byte[] Build(GameOpcode opcode, int requestId, Character character)
    {
        ArgumentNullException.ThrowIfNull(character);
        var appearance = GameWireCodec.BuildAppearancePayload(character);
        if (appearance.Length != SummaryLength)
            throw new InvalidOperationException("The appearance block is not 0x1F bytes long.");
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16((ushort)opcode);
        writer.WriteInt32(requestId);
        writer.WriteInt32(0);

        for (var at = 0; at < HeaderLength; at++)
            writer.WriteByte(0);

        writer.WriteUInt16(0);

        writer.WriteBytes(appearance);

        // The name the page puts at its head.
        var encoded = Encoding.UTF8.GetBytes(Login.CharacterNames.Wire(character.Name));
        if (encoded.Length > MaximumNameLength)
            encoded = encoded[..MaximumNameLength];
        writer.WriteBytes(encoded);
        writer.WriteByte(0);
        return writer.ToArray();
    }
}
