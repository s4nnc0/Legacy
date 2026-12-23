namespace Legacy.Server.Battle;

public static partial class ArenaBattleCodec
{
    public sealed partial class Events
    {
        internal int LeadingRole(uint id) =>
            !_lean && _fields.Count >= 2 && _fields[0].Value == id && _fields[0].Bits == 7 && _fields[1].Bits == 7
                ? (int)_fields[1].Value
                : -1;
    }
}
