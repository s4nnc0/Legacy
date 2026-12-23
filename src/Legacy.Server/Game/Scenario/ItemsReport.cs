using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;
using Legacy.Server.World;

namespace Legacy.Server.Game.Scenario;

public static class ItemsReport
{
    /// <summary>The Instructor's entry script of 546 (command 48: the QUEST room, <see cref="QuestRoomSession"/>).</summary>
    public const int EntrySelector = 5460102;

    /// <summary>The House's line after 546's report (S2C 035F).</summary>
    public const int HouseSelector = 5460204;

    public const int CourtyardSelector = 5460206;

    /// <summary>The Instructor's report of 546 (13 lines of the Wardrobe and the Armory, no panel).</summary>
    public const int ReportSelector = 5460202;

    /// <summary>The key of the report's one save.</summary>
    public const string ReportKey = "546/report";

    /// <summary>The name of the row of <see cref="ScriptCompletions"/> for 5460202's 1114.</summary>
    public const string ScriptRows = "546 report";

    /// <summary>The pouch's item: Anti-fire element.</summary>
    public const ushort AntiFireElement = 704;

    /// <summary>Fur Helmet+1 (LoadData/4003/0002.bin).</summary>
    public const ushort FurHelmetPlusOne = 420;

    /// <summary>The female character's piece: Tiger Skin Cap+1.</summary>
    public const ushort FemaleHeadPlusOne = 1444;

    private static readonly ConditionalWeakTable<GameSessionContext, object> Reported = new();

    /// <summary>The scripts this way starts with 7602 (a 7605 leaves none outstanding).</summary>
    public static bool StartedHere(int? selector) => selector is EntrySelector or HouseSelector or CourtyardSelector or ReportSelector;

    /// <summary>The gear piece of the gear box for a character of <paramref name="gender"/> (0 male, 1 female).</summary>
    public static ushort GearOf(byte gender) => gender == 1 ? FemaleHeadPlusOne : FurHelmetPlusOne;

    /// <summary>The spoils of 546's battle on <paramref name="record"/>.</summary>
    public static QuestBattleRecord SpoilsOf(QuestBattleRecord record, bool weapon, bool gear, bool pouch, byte gender)
    {
        ArgumentNullException.ThrowIfNull(record);
        return record with
        {
            Weapons = weapon ? [SpoilsReport.VisionStaff] : [],
            Gear = gear ? [GearOf(gender)] : [],
            Spoils = pouch ? [AntiFireElement] : [],
        };
    }

    /// <summary>Whether the arrival in the Courtyard plays 5460206: 546 Won, scenario 10.</summary>
    public static bool Arrives(CharacterProgress? progress) => ScenarioTen.Active && progress is { ItemsLesson: ItemsLessonState.Won };

    /// <summary>
    /// The click on the Courtyard's Instructor while 546 is Won (5460202) and the 1114 of a report this session gave; false for anything
    /// else.
    /// </summary>
    public static bool TryProcess(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world, IGameRepository repository,
        out GameProtocolResult result)
    {
        ArgumentNullException.ThrowIfNull(session);
        result = GameProtocolResult.None;
        if (packet.Length < 2 || session.AccountId <= 0 || session.CharacterId <= 0)
            return false;
        var opcode = BinaryPrimitives.ReadUInt16BigEndian(packet);
        if (opcode == (ushort)GameOpcode.NpcInteraction)
            return TryClick(session, packet, world, repository, out result);
        // A 1114 of 5460202 once more (a resend after its report): {seq, 1}, nothing saved twice.
        if (opcode == (ushort)GameOpcode.ClientScriptCompletion && packet.Length == 14 &&
            BinaryPrimitives.ReadInt32BigEndian(packet[10..]) == ReportSelector && session.OutstandingClientScript != ReportSelector &&
            Reported.TryGetValue(session, out _))
        {
            ConsoleLog.Info($"Game[{session.ConnectionId}] 546 report (retail): 1114 of {ReportSelector} again: {{seq, 1}}, nothing saved.");
            result = GameProtocolResult.One(ScriptCompletions.Completed(BinaryPrimitives.ReadUInt32BigEndian(packet[2..])));
            return true;
        }
        return false;
    }

    private static bool TryClick(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world, IGameRepository repository,
        out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (packet.Length != 10 || session.PendingSceneKey != 0)
            return false;
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
        var entity = BinaryPrimitives.ReadInt32BigEndian(packet[6..]);
        var scene = session.CurrentSceneKey;
        if (!CityCourtyard.TryGetCity(scene, out var city) || city.CourtyardKey != scene ||
            !CityNpcRoster.TryFind(session, scene, entity, out var npc) || npc.RoleCode != CityCourtyard.InstructorRole ||
            session.OutstandingClientScript is not null || session.ClickMenuOpen || session.PendingFarewellRemoval != 0 ||
            session.Lieutenants.FarewellEntityId != 0 || session.FirstBattle.Phase != FirstBattlePhase.None)
            return false;
        var character = repository.GetCharacter(session.AccountId, session.CharacterId);
        if (character is null || !CourtyardRuler.TryCourtyard(world, character.Force, out var courtyard, out _) || courtyard.Key != scene ||
            ProgressOf(repository, session) is not { DojoEnrolled: true, ItemsLesson: ItemsLessonState.Won })
            return false;
        // The report's 1114 is this type's row (first dispatch of a 5460202 registers it once).
        ScriptCompletions.Register(ScriptRows, Completion);
        CityNpcMenus.Forget(session);
        session.OutstandingClientScript = ReportSelector;
        session.StartedClientScripts.Add(ReportSelector);
        var packets = new List<byte[]> { GameWireCodec.BuildNpcInteractionCompletion(sequence, npc.EntityId) };
        if (CityNpcPopulation.TurnToward(session, scene, npc) is { } turn)
            packets.Add(turn);
        packets.Add(QuestRoomSession.BuildEntryStart(ReportSelector, npc.EntityId));
        ConsoleLog.Info($"Game[{session.ConnectionId}] Instructor (retail): 546 Won -> 7602 {ReportSelector} (the Wardrobe and the Armory; no panel).");
        result = GameProtocolResult.Aggregate([.. packets]);
        return true;
    }

    /// <summary>The row of <see cref="ScriptCompletions"/>: 1114 {seq, 1, 5460202} records the report once (546 Completed).</summary>
    private static bool Completion(GameSessionContext session, IGameRepository repository, uint sequence, int value, int selector)
    {
        if (selector != ReportSelector || value != 1)
            return false;
        var text = Report(session, repository);
        Reported.AddOrUpdate(session, new object());
        ConsoleLog.Info($"Game[{session.ConnectionId}] 546 report (retail): 1114 of {ReportSelector}: {text}.");
        return true;
    }

    private static string Report(GameSessionContext session, IGameRepository repository)
    {
        if (QuestProgressStore.Of(repository) is not { } quests || repository.GetCharacter(session.AccountId, session.CharacterId) is not { } character)
            return "not recorded (no quest records)";
        try
        {
            var outcome = quests.TryReportItems(CharacterProgressIdentity.Of(character), DateTimeOffset.UtcNow, ReportKey).Outcome;
            return outcome == QuestChangeOutcome.Applied ? "546 Completed, in the quest history, Stage Dojo" : $"546 not reported ({outcome})";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return $"not recorded (the storage failed, {exception.GetType().Name}); 546 stays Won, the next click starts {ReportSelector} again";
        }
    }

    private static CharacterProgress? ProgressOf(IGameRepository repository, GameSessionContext session)
    {
        try
        {
            return CharacterProgressStore.Of(repository)?.GetProgress(session.AccountId, session.CharacterId);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
