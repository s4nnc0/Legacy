namespace Legacy.Server.Persistence.Postgres;

public static class NameKeys
{
    private static readonly char[] Upper = BuildTable();

    public static string Of(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return string.Create(name.Length, name, static (span, source) =>
        {
            for (var index = 0; index < source.Length; index++)
                span[index] = Upper[source[index]];
        });
    }

    private static char[] BuildTable()
    {
        var table = new char[char.MaxValue + 1];
        for (var value = 0; value <= char.MaxValue; value++)
        {
            var unit = (char)value;
            var upper = char.ToUpperInvariant(unit);
            table[value] = !char.IsSurrogate(unit) &&
                string.Equals(unit.ToString(), upper.ToString(), StringComparison.OrdinalIgnoreCase) ? upper : unit;
        }
        return table;
    }
}
