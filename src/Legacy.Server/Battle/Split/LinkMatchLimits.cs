using System.Net;
using System.Text.Json;
using Legacy.Server.Game;

namespace Legacy.Server.Battle.Split;

/// <summary>The bounds of the match messages.</summary>
public static class LinkMatchLimits
{
    /// <summary>Participants, leases, arms, rows, receipt participants and wear entries: the seats of one match.</summary>
    public const int Seats = ArenaBattleCodec.MaximumParticipants;

    /// <summary>A character, row or lieutenant name, in UTF-16 characters.</summary>
    public const int Name = 64;

    /// <summary>The name of the battle kind (Arena, Melee, Mock).</summary>
    public const int RulesName = 32;

    /// <summary>A reason or an outcome word.</summary>
    public const int Reason = 64;

    /// <summary>The text of an address.</summary>
    public const int Address = 64;

    /// <summary>The login token of a lease or of a Results arming.</summary>
    public const int Token = Login.LoginTicketRegistry.TokenLength;

    public const int Temper = WeaponTemperRecord.Length;

    public const int Resist = GearResist.WireLength;

    public const int Bases = CampaignMeleeLayouts.MaximumBases;

    /// <summary>Earlier launches one CreateMatch may supersede.</summary>
    public const int Supersedes = Seats;

    /// <summary>The JSON of one CreateMatch or MatchFinished (the frame itself may be 1 MiB; a match message never needs it).</summary>
    public const int MessageBytes = 64 * 1024;

    /// <summary>The first field of <paramref name="message"/> out of bounds, or null when every field is within them.</summary>
    public static string? Check(CreateMatchMessage? message)
    {
        if (message is null)
            return "message: null";
        if (message.MatchId == Guid.Empty)
            return "MatchId: empty";
        if (message.GameEpoch == Guid.Empty)
            return "GameEpoch: empty";
        if (message.RoomId <= 0)
            return $"RoomId: {message.RoomId}";
        if (message.Generation <= 0)
            return $"Generation: {message.Generation}";
        if (Rules(message.Rules) is { } rules)
            return rules;
        if (message.Participants is not { } participants)
            return "Participants: null";
        if (participants.Length is 0 or > Seats)
            return $"Participants: {participants.Length} (1..{Seats})";
        var indexes = new HashSet<int>();
        var characters = new HashSet<int>();
        for (var at = 0; at < participants.Length; at++)
        {
            if (Participant(participants[at], $"Participants[{at}]") is { } problem)
                return problem;
            if (!indexes.Add(participants[at].Index))
                return $"Participants[{at}].Index: {participants[at].Index} twice";
            if (!characters.Add(participants[at].CharacterId))
                return $"Participants[{at}].CharacterId: {participants[at].CharacterId} twice";
        }
        if (message.Leases is not { } leases)
            return "Leases: null";
        if (leases.Length != participants.Length)
            return $"Leases: {leases.Length} for {participants.Length} participants";
        var leased = new HashSet<int>();
        for (var at = 0; at < leases.Length; at++)
        {
            var name = $"Leases[{at}]";
            if (leases[at] is not { } lease)
                return $"{name}: null";
            if (Admission(lease.Admission, $"{name}.Admission") is { } problem)
                return problem;
            if (lease.Admission.RoomId != message.RoomId || lease.Admission.Generation != message.Generation)
                return $"{name}.Admission: room {lease.Admission.RoomId} generation {lease.Admission.Generation} of another launch";
            if (!participants.Any(item => item.CharacterId == lease.Admission.CharacterId && item.AccountId == lease.Admission.AccountId))
                return $"{name}.Admission: character {lease.Admission.CharacterId} is no participant";
            if (!leased.Add(lease.Admission.CharacterId))
                return $"{name}.Admission: character {lease.Admission.CharacterId} twice";
            if (TokenAndAddress(lease.Token, lease.Address, name) is { } secret)
                return secret;
        }
        if (message.Supersedes is not { } supersedes)
            return "Supersedes: null";
        if (supersedes.Length > Supersedes)
            return $"Supersedes: {supersedes.Length} (0..{Supersedes})";
        if (supersedes.Any(item => item == Guid.Empty || item == message.MatchId))
            return "Supersedes: an empty id or the match itself";
        return null;
    }

    /// <summary>
    /// The first field of the arming part of <paramref name="message"/> out of bounds (its arms, rows and keys), or null.
    /// </summary>
    public static string? CheckArms(MatchFinishedMessage? message)
    {
        if (message is null)
            return "message: null";
        if (message.MatchId == Guid.Empty)
            return "MatchId: empty";
        if (message.GameEpoch == Guid.Empty || message.BattleEpoch == Guid.Empty)
            return "GameEpoch or BattleEpoch: empty";
        if (message.Result is { } result && result.ResultId != message.MatchId)
            return "Result.ResultId: not the match id";
        if (message.Rows is not { } rows)
            return "Rows: null";
        if (rows.Length > Seats)
            return $"Rows: {rows.Length} (0..{Seats})";
        for (var at = 0; at < rows.Length; at++)
            if (rows[at] is not { } row)
                return $"Rows[{at}]: null";
            else if (Text(row.Name, Name, $"Rows[{at}].Name") is { } problem)
                return problem;
        if (message.Arms is not { } arms)
            return "Arms: null";
        if (arms.Length > Seats)
            return $"Arms: {arms.Length} (0..{Seats})";
        if (message.Replay && arms.Length > 0)
            return "Arms: a replayed result arms nothing";
        var armed = new HashSet<int>();
        for (var at = 0; at < arms.Length; at++)
        {
            var name = $"Arms[{at}]";
            if (arms[at] is not { } arm)
                return $"{name}: null";
            if (Admission(arm.Admission, $"{name}.Admission") is { } problem)
                return problem;
            if (arm.Result is not { } seat)
                return $"{name}.Result: null";
            if (seat.CharacterId != arm.Admission.CharacterId || seat.AccountId != arm.Admission.AccountId)
                return $"{name}.Result: character {seat.CharacterId} is not the admission's {arm.Admission.CharacterId}";
            if (!armed.Add(arm.Admission.CharacterId))
                return $"{name}.Admission: character {arm.Admission.CharacterId} twice";
            if (TokenAndAddress(arm.Token, arm.Address, name) is { } secret)
                return secret;
        }
        return null;
    }

    /// <summary>A reason or outcome word: present and at most <see cref="Reason"/> characters.</summary>
    public static string? CheckWord(string? word, string field) => Text(word, Reason, field);

    /// <summary>Whether the JSON of a match message is within <see cref="MessageBytes"/>.</summary>
    public static bool Fits<T>(T message, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> info) =>
        JsonSerializer.SerializeToUtf8Bytes(message, info).Length <= MessageBytes;

    private static string? Rules(LinkRules? rules)
    {
        if (rules is null)
            return "Rules: null";
        if (Text(rules.Name, RulesName, "Rules.Name") is { } name)
            return name;
        if (rules.TimeLimitSeconds <= 0)
            return $"Rules.TimeLimitSeconds: {rules.TimeLimitSeconds}";
        if (LinkRoomForces.Refusal(rules) is { } roomForces)
            return roomForces;
        if (rules.Bases is not { } bases)
            return "Rules.Bases: null";
        if (bases.Length > Bases)
            return $"Rules.Bases: {bases.Length} (0..{Bases})";
        for (var at = 0; at < bases.Length; at++)
            if (bases[at] is null)
                return $"Rules.Bases[{at}]: null";
        if (ObjectiveRefusal(rules) is { } objective)
            return objective;
        if (rules.RetreatPowerup is > ArenaWireCodec.RetreatPowerupEnhanced)
            return $"Rules.RetreatPowerup: {rules.RetreatPowerup} (0..{ArenaWireCodec.RetreatPowerupEnhanced})";
        return null;
    }

    /// <summary>The objective and Judgment of a Melee room (<see cref="LinkRules.Objective"/>).</summary>
    internal static string? ObjectiveRefusal(LinkRules rules)
    {
        if (LobbyJudgment.AcceptsLink(rules.Objective, rules.Judgment))
            return null;
        if (rules.Objective is null && rules.Judgment is null)
            return null;
        if (rules.Objective is not (0 or 2 or 3 or 4))
            return $"Rules.Objective: {rules.Objective?.ToString() ?? "null"} (0, 2, 3 or 4 with a Judgment)";
        if (rules.Judgment is not (0 or 2 or 3))
            return $"Rules.Judgment: {rules.Judgment?.ToString() ?? "null"} (0, 2 or 3 with an objective)";
        return null;
    }

    private static string? Participant(LinkParticipant? participant, string name)
    {
        if (participant is null)
            return $"{name}: null";
        if (participant.Index is < 0 or >= ArenaBattleCodec.RoleCount)
            return $"{name}.Index: {participant.Index} (0..{ArenaBattleCodec.RoleCount - 1})";
        if (participant.AccountId <= 0 || participant.CharacterId <= 0)
            return $"{name}: account {participant.AccountId} character {participant.CharacterId}";
        if (Text(participant.Name, Name, $"{name}.Name") is { } text)
            return text;
        if (participant.Spawn is null)
            return $"{name}.Spawn: null";
        if (participant.Loadout is not { } loadout)
            return $"{name}.Loadout: null";
        if (loadout.Character is not { } character)
            return $"{name}.Loadout.Character: null";
        if (character.Id != participant.CharacterId || character.AccountId != participant.AccountId)
            return $"{name}.Loadout.Character: character {character.Id} of account {character.AccountId} is not the participant";
        if (Text(character.Name, Name, $"{name}.Loadout.Character.Name") is { } characterName)
            return characterName;
        if (loadout.Temper is not { Length: Temper })
            return $"{name}.Loadout.Temper: {loadout.Temper?.Length.ToString() ?? "null"} bytes ({Temper})";
        if (loadout.Resist is not { Length: Resist })
            return $"{name}.Loadout.Resist: {loadout.Resist?.Length.ToString() ?? "null"} bytes ({Resist})";
        if (LinkBattleCopy.Refusal(loadout, name) is { } battleCopy)
            return battleCopy;
        if (BattleGearColours.Refusal(loadout, name) is { } colours)
            return colours;
        if (loadout.Gear is null)
            return $"{name}.Loadout.Gear: null";
        if (loadout.Lieutenant is { } lieutenant && Text(lieutenant.Name, Name, $"{name}.Loadout.Lieutenant.Name") is { } lieutenantName)
            return lieutenantName;
        return null;
    }

    private static string? Admission(LinkAdmission? admission, string name)
    {
        if (admission is null)
            return $"{name}: null";
        if (admission.AccountId <= 0 || admission.CharacterId <= 0 || admission.RoomId <= 0 || admission.SourceConnectionId <= 0 ||
            admission.Generation <= 0)
            return $"{name}: every id is above 0";
        return null;
    }

    /// <summary>The token's length and the address's form; the line never quotes either.</summary>
    private static string? TokenAndAddress(byte[]? token, string? address, string name)
    {
        if (token is not { Length: Token })
            return $"{name}.Token: {token?.Length.ToString() ?? "null"} bytes ({Token})";
        if (address is null || address.Length > Address || !IPAddress.TryParse(address, out _))
            return $"{name}.Address: not an address of at most {Address} characters";
        return null;
    }

    private static string? Text(string? text, int limit, string name) =>
        text is null ? $"{name}: null" : text.Length > limit ? $"{name}: {text.Length} characters (0..{limit})" : null;
}
