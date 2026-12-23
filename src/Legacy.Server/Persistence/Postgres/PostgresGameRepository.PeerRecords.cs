using Legacy.Server.Domain;

namespace Legacy.Server.Persistence.Postgres;

public sealed partial class PostgresGameRepository : ICharacterRecordCache
{
    private const int AllCharacters = int.MinValue;

    private CharacterRecordCache? _records;

    [ThreadStatic] private static int t_runDepth;
    [ThreadStatic] private static PostgresGameRepository? t_runOwner;
    [ThreadStatic] private static List<(PostgresGameRepository Owner, int CharacterId)>? t_touched;

    public Character? GetCachedCharacter(int accountId, int characterId) => Records.Get(accountId, characterId);

    /// <summary>The read model, made at the first cached read: a storage only read directly keeps no slots.</summary>
    internal CharacterRecordCache Records
    {
        get
        {
            var records = Volatile.Read(ref _records);
            if (records is not null)
                return records;
            Interlocked.CompareExchange(ref _records, new CharacterRecordCache(GetCharacter) { BeforeJoin = RefuseJoin }, null);
            return _records!;
        }
    }

    /// <summary>The read model if a cached read has made it.</summary>
    internal CharacterRecordCache? RecordsIfCreated => Volatile.Read(ref _records);

    private PostgresGameRepository? EnterRun()
    {
        var outer = t_runOwner;
        t_runOwner = this;
        t_runDepth++;
        return outer;
    }

    private static void ExitRun(PostgresGameRepository? outer)
    {
        t_runOwner = outer;
        if (--t_runDepth > 0)
            return;
        BumpTouched();
    }

    /// <summary>Bumps every character the thread's transactions named; the list is empty afterwards.</summary>
    private static void BumpTouched()
    {
        var touched = t_touched;
        if (touched is null || touched.Count == 0)
            return;
        t_touched = null;
        try
        {
            foreach (var (owner, characterId) in touched)
            {
                var records = Volatile.Read(ref owner._records);
                if (records is null)
                    continue;
                if (characterId == AllCharacters)
                    records.BumpAll();
                else
                    records.Bump(characterId);
            }
        }
        finally
        {
            touched.Clear();
            t_touched ??= touched;
        }
    }

    /// <summary>A statement of the running transaction changes what GetCharacter returns for this character.</summary>
    private static void Touched(int characterId)
    {
        var owner = t_runOwner ?? throw new InvalidOperationException("A character write outside a repository transaction.");
        (t_touched ??= []).Add((owner, characterId));
    }
}
