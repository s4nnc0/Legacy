namespace Legacy.Server.Persistence;

/// <summary>
/// The storage's side of the battle-result journal (<c>testing.persistence: journal</c>): the storage's identity, which names the journal
/// file, and keyed battle results.
/// </summary>
internal interface IResultJournalStorage
{
    /// <summary>The storage as the journal's lines and header name it (no user, no password).</summary>
    string JournalName { get; }

    /// <summary>
    /// The storage's identity: on PostgreSQL the one row of <c>storage_identity</c> (in the schema), on JSON the <c>.identity</c> file
    /// beside the save.
    /// </summary>
    Guid? JournalIdentity(bool create);

    /// <summary>Whether <see cref="IBattleResultRepository.ApplyBattleResult"/> keys every result by its result id.</summary>
    bool KeyedResults { get; set; }

    /// <summary>Removes the keys of results applied more than <paramref name="keep"/> ago; how many were removed.</summary>
    int PruneAppliedResults(TimeSpan keep);
}
