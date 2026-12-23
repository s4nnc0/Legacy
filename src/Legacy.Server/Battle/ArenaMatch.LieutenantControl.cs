using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Game;

namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    private static LieutenantPlaceTestingRule _lieutenantPlaceRule = LieutenantPlaceTestingRule.Row;
    private static LieutenantCommandTestingRule _lieutenantCommandRule = LieutenantCommandTestingRule.Off;

    public static void UseLieutenantPlaceRule(LieutenantPlaceTestingRule rule) => _lieutenantPlaceRule = rule;

    public static void UseLieutenantCommandRule(LieutenantCommandTestingRule rule) => _lieutenantCommandRule = rule;

    public const int LieutenantCallEvent = 5;
    public static readonly TimeSpan LieutenantCallInterval = TimeSpan.FromMilliseconds(400);

    private readonly LieutenantPlaceTestingRule _lieutenantPlace = _lieutenantPlaceRule;
    private readonly LieutenantCommandTestingRule _lieutenantCommands = _lieutenantCommandRule;
    private readonly byte[] _ltCommand = new byte[ArenaBattleCodec.RoleCount];
    private readonly DateTimeOffset[] _ltCallAt = new DateTimeOffset[ArenaBattleCodec.RoleCount];
    private int _ltCallLines;

    private static readonly string[] CommandNames = ["Attack", "Capture", "Wait"];

    /// <summary>The client's Life maximum of this master's lieutenant (its block's byte 51).</summary>
    private ushort LieutenantMaximum(int master) => Find(master)?.Loadout?.Lieutenant?.MaxLife ?? LieutenantLife;

    /// <summary>Where event 29 puts the lieutenant: its companion row, or beside its master.</summary>
    private CampaignMeleeObject LieutenantPlace(int master)
    {
        var row = _ltRow[master]!;
        if (_lieutenantPlace != LieutenantPlaceTestingRule.Master)
            return row;
        var id = LieutenantIdOf(master);
        var (x, z) = _npcPlaced[id] ? (_npcPlaces[id].X / 50, _npcPlaces[id].Z / 50) : _positions[master];
        return row with
        {
            X = (ushort)Math.Clamp(x, 0, LieutenantPlaceLimit),
            Z = (ushort)Math.Clamp(z, 0, LieutenantPlaceLimit),
        };
    }

    /// <summary>C2S 5 in a master's report: the next command to the master (the same value is never sent).</summary>
    private void ObserveLieutenantCall(int participant, ReadOnlySpan<byte> payload, IReadOnlyList<ArenaBattleCodec.ClientEvent> events,
        ArenaBattleCodec.Events own)
    {
        if (_lieutenants == LieutenantTestingRule.Off)
            return;
        foreach (var item in events)
        {
            if (item.Id != LieutenantCallEvent || item.BodyLength != 1)
                continue;
            var now = _clock();
            var ride = ArenaBattleCodec.ReadBits(payload, item.BodyOffset, 1) == 1;
            if (ride || _lieutenantCommands != LieutenantCommandTestingRule.Call || !_ltPresent[participant] || _ltDown[participant] ||
                _down[participant] || _gone[participant] || now - _ltCallAt[participant] < LieutenantCallInterval)
            {
                if (_ltCallLines++ < 100 || BattleLogSplit)
                    LieutenantLog($"Arena match {Id}: p{participant} lieutenant call (C2S 5, {(ride ? "ride" : "call")}) at {LogTime(now):HH:mm:ss.fff}" +
                        $"{(_lieutenantCommands == LieutenantCommandTestingRule.Call && !ride ? ", not taken" : "")}.");
                continue;
            }
            _ltCallAt[participant] = now;
            var before = _ltCommand[participant];
            _ltCommand[participant] = (byte)((before + 1) % 3);
            own.Add((27, 7), ((uint)participant, 5), (_ltCommand[participant], 2));
            if (_ltCallLines++ < 100 || BattleLogSplit)
                LieutenantLog($"Arena match {Id}: p{participant} lieutenant command {CommandNames[before]} → " +
                    $"{CommandNames[_ltCommand[participant]]} (C2S 5, S2C 27) at {LogTime(now):HH:mm:ss.fff}.");
        }
    }

    internal byte LieutenantCommandOf(int master) { lock (_gate) return _ltCommand[master]; }
}
