namespace Legacy.Server.Battle;

public sealed partial class ArenaNpcField
{
    /// <summary>How long a group that just came is kept.</summary>
    public static readonly TimeSpan FreshHold = TimeSpan.FromSeconds(10);

    private readonly DateTimeOffset[] _activatedAt = new DateTimeOffset[ObjectLimit];

    private void NoteActivated(Group group, DateTimeOffset now)
    {
        if (group.Source.ObjectId < _activatedAt.Length)
            _activatedAt[group.Source.ObjectId] = now;
    }

    private bool Fresh(Group group, DateTimeOffset now) =>
        group.Source.ObjectId < _activatedAt.Length && _activatedAt[group.Source.ObjectId] != default &&
        now - _activatedAt[group.Source.ObjectId] < FreshHold;
}
