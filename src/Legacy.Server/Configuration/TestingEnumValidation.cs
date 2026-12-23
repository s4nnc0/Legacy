using System.Globalization;
using System.Numerics;
using System.Reflection;
using System.Text.Json;

namespace Legacy.Server.Configuration;

/// <summary>Every enum rule of <see cref="TestingOptions"/> must hold a value its enum defines.</summary>
public static class TestingEnumValidation
{
    private sealed record Rule(PropertyInfo Property, string Name, bool Flags, ulong Bits, string Allowed);

    private static readonly Rule[] Rules = [.. typeof(TestingOptions)
        .GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Where(property => EnumOf(property) is not null)
        .Select(RuleOf)];

    /// <summary>The configuration names of the checked rules (<c>testing.&lt;name&gt;</c>).</summary>
    public static IReadOnlyList<string> Names { get; } = [.. Rules.Select(rule => rule.Name)];

    /// <summary>
    /// Throws <see cref="InvalidDataException"/> naming the first rule whose value its enum does not define, with the allowed values and
    /// the number the configuration gives.
    /// </summary>
    public static void Validate(TestingOptions testing)
    {
        ArgumentNullException.ThrowIfNull(testing);
        foreach (var rule in Rules)
        {
            if (rule.Property.GetValue(testing) is not Enum value)
                continue;
            if (rule.Flags ? (BitsOf(value) & ~rule.Bits) == 0 : Enum.IsDefined(value.GetType(), value))
                continue;
            throw new InvalidDataException($"testing.{rule.Name} must be {rule.Allowed}; the configuration gives {value:D}.");
        }
    }

    private static Type? EnumOf(PropertyInfo property)
    {
        var type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
        return type.IsEnum ? type : null;
    }

    private static Rule RuleOf(PropertyInfo property)
    {
        var type = EnumOf(property)!;
        var members = Enum.GetNames(type).Select(name => (Name: Camel(name), Bits: BitsOf((Enum)Enum.Parse(type, name)))).ToArray();
        var bits = members.Aggregate(0UL, (mask, member) => mask | member.Bits);
        var flags = type.IsDefined(typeof(FlagsAttribute), inherit: false);
        var allowed = flags
            ? string.Concat(members.Where(member => member.Bits == 0).Take(1).Select(member => member.Name + " or ")) +
              "a combination of " + List(members.Where(member => BitOperations.IsPow2(member.Bits)).Select(member => member.Name), "and")
            : List(members.Select(member => member.Name), "or");
        return new Rule(property, Camel(property.Name), flags, bits, allowed);
    }

    private static string Camel(string name) => JsonNamingPolicy.CamelCase.ConvertName(name);

    private static string List(IEnumerable<string> names, string last)
    {
        var all = names.ToArray();
        return all.Length < 2 ? string.Concat(all) : $"{string.Join(", ", all[..^1])} {last} {all[^1]}";
    }

    private static ulong BitsOf(Enum value) => Type.GetTypeCode(value.GetType()) switch
    {
        TypeCode.SByte or TypeCode.Int16 or TypeCode.Int32 or TypeCode.Int64 =>
            unchecked((ulong)Convert.ToInt64(value, CultureInfo.InvariantCulture)),
        _ => Convert.ToUInt64(value, CultureInfo.InvariantCulture),
    };
}
