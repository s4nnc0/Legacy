using System.Buffers.Binary;
using System.Text;

namespace Legacy.Server.Game;

public static class HouseIntroductionWireCodec
{
    public const int Selector = 5730184;
    private const int PlayerInfoLength = 90;
    private const int NameOffset = 17;
    private const int MaximumNameBytes = 30;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public static byte[] BuildStart()
        => ClientScriptArguments.BuildStartWithEntity(Selector, 1, GameWireCodec.PlayerEntityId);

    /// <summary>Supplies the owned character's display name for native actor text tokens.</summary>
    public static byte[] WithPlayerContext(ReadOnlySpan<byte> playerInfo, HouseRulerCatalog ruler,
        string characterName, int serverId)
    {
        ArgumentNullException.ThrowIfNull(characterName);
        characterName = Login.CharacterNames.Wire(characterName);
        byte[] name;
        try { name = StrictUtf8.GetBytes(characterName); }
        catch (EncoderFallbackException exception)
        {
            throw new ArgumentException("Character name must be complete UTF-8.", nameof(characterName), exception);
        }
        if (name.Length is < 1 or > MaximumNameBytes || name.Contains((byte)0))
            throw new ArgumentException("Character name must occupy 1 to 30 non-null UTF-8 bytes.", nameof(characterName));

        var copy = WithRulerContext(playerInfo, ruler);
        var oldLength = playerInfo.Slice(NameOffset, MaximumNameBytes + 1).IndexOf((byte)0);
        var oldName = playerInfo.Slice(NameOffset, oldLength);
        if (oldName.SequenceEqual(name)) return copy;
        var qualified = StrictUtf8.GetBytes($"{characterName}.DH{Math.Max(1, serverId)}");
        if (OriginSuffix.Active && OriginSuffix.IsQualified(oldName, characterName)) { } else
        if (!oldName.SequenceEqual(qualified.AsSpan(0, Math.Min(MaximumNameBytes, qualified.Length))))
            throw new ArgumentException("Identity does not match the owned character name.", nameof(playerInfo));

        var oldTail = NameOffset + oldLength + 1;
        var newTail = NameOffset + name.Length + 1;
        copy.AsSpan(oldTail).CopyTo(copy.AsSpan(newTail));
        copy.AsSpan(copy.Length - (oldLength - name.Length)).Clear();
        name.CopyTo(copy.AsSpan(NameOffset));
        copy[newTail - 1] = 0;
        return copy;
    }

    /// <summary>Copies a successful fixed-length local-player 030F reply and supplies its Ruler catalog id.</summary>
    public static byte[] WithRulerContext(ReadOnlySpan<byte> playerInfo, HouseRulerCatalog ruler)
    {
        if (!Enum.IsDefined(ruler))
            throw new ArgumentOutOfRangeException(nameof(ruler));
        if (playerInfo.Length != PlayerInfoLength ||
            BinaryPrimitives.ReadUInt16BigEndian(playerInfo) != (ushort)GameOpcode.EntityInfo ||
            BinaryPrimitives.ReadInt32BigEndian(playerInfo[6..]) != 0 ||
            BinaryPrimitives.ReadInt32BigEndian(playerInfo[10..]) != GameWireCodec.PlayerEntityId)
            throw new ArgumentException("Expected a successful local-player identity reply.", nameof(playerInfo));

        var nameLength = playerInfo.Slice(NameOffset, MaximumNameBytes + 1).IndexOf((byte)0);
        if (nameLength <= 0)
            throw new ArgumentException("Expected a nonempty, terminated player name.", nameof(playerInfo));
        try { _ = StrictUtf8.GetCharCount(playerInfo.Slice(NameOffset, nameLength)); }
        catch (DecoderFallbackException exception)
        {
            throw new ArgumentException("Player name must be complete UTF-8.", nameof(playerInfo), exception);
        }

        var copy = playerInfo.ToArray();
        var afterName = NameOffset + nameLength + 1;
        copy[afterName + 4 + 2 + 2 + 1] = (byte)ruler;
        return copy;
    }
}

public enum HouseRulerCatalog : byte
{
    CaoCao = 13,
    LuBu = 14,
    LiuBei = 16,
    SunJian = 17,
    SunQuan = 18,
    DongZhuo = 19,
    YuanShao = 20,
    MaChao = 21,
    SunCe = 34,
    CaoPi = 44
}
