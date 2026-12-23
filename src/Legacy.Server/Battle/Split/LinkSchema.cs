using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace Legacy.Server.Battle.Split;

/// <summary>
/// The link contract: <see cref="Major"/>.<see cref="Minor"/> and a SHA-256 over the names and types of the fields of every message (and of
/// every type nested in one), read by reflection at the first use.
/// </summary>
public static class LinkSchema
{
    public const int Major = 2, Minor = 2;

    /// <summary>Every message the link carries; a new message type is added here.</summary>
    internal static readonly Type[] MessageTypes =
    [
        typeof(ChallengeMessage), typeof(HelloMessage), typeof(WelcomeMessage), typeof(HandshakeRefusedMessage),
        typeof(PingMessage), typeof(PongMessage), typeof(StatusMessage), typeof(AckMessage), typeof(RefusedMessage),
        typeof(RetireSourceMessage), typeof(RetiredMessage),
        // The match messages (LinkMatchMessages.cs).
        typeof(CreateMatchMessage), typeof(CreatedMessage), typeof(RevokeMessage), typeof(SourceClosedMessage),
        typeof(MatchFinishedMessage), typeof(ArmedMessage), typeof(DurableMessage), typeof(ReturnedToGameMessage),
        typeof(MatchClosedMessage),
        // The solo messages of a Campaign battle (LinkPveMessages.cs).
        typeof(CreateSoloMessage), typeof(SoloCreatedMessage), typeof(SoloRevokeMessage), typeof(SoloFinishedMessage),
        typeof(SoloArmedMessage), typeof(SoloDurableMessage), typeof(SoloReturnedMessage), typeof(SoloClosedMessage),
    ];

    private static readonly Lazy<string> Computed = new(() => Of(MessageTypes), LazyThreadSafetyMode.ExecutionAndPublication);

    public static string Hash => Computed.Value;

    /// <summary>The hash of any list of message types.</summary>
    internal static string Of(IEnumerable<Type> messages) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Describe(messages))));

    /// <summary>One line per type, sorted: "Name{Field:Type;…}", enums with their members and values.</summary>
    internal static string Describe(IEnumerable<Type> messages)
    {
        var seen = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var pending = new Stack<Type>(messages);
        while (pending.Count > 0)
        {
            var type = pending.Pop();
            var name = type.FullName ?? type.Name;
            if (seen.ContainsKey(name))
                continue;
            if (type.IsEnum)
            {
                var members = Enum.GetNames(type).Order(StringComparer.Ordinal)
                    .Select(member => $"{member}={Convert.ToInt64(Enum.Parse(type, member), System.Globalization.CultureInfo.InvariantCulture)}");
                seen[name] = $"{name}:{Enum.GetUnderlyingType(type).Name}{{{string.Join(';', members)}}}";
                continue;
            }
            var fields = type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(property => property.GetIndexParameters().Length == 0 && property.Name != "EqualityContract")
                .OrderBy(property => property.Name, StringComparer.Ordinal)
                .Select(property => $"{property.Name}:{TypeName(property.PropertyType)}");
            seen[name] = $"{name}{{{string.Join(';', fields)}}}";
            foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
                foreach (var nested in Nested(property.PropertyType))
                    pending.Push(nested);
        }
        return string.Join('\n', seen.Values);
    }

    private static IEnumerable<Type> Nested(Type type)
    {
        if (type.IsArray)
        {
            foreach (var nested in Nested(type.GetElementType()!))
                yield return nested;
            yield break;
        }
        if (type.IsGenericType)
        {
            foreach (var argument in type.GetGenericArguments())
                foreach (var nested in Nested(argument))
                    yield return nested;
            yield break;
        }
        // Every type of this assembly a message holds, whatever its namespace (a match message may carry a type of the battle code).
        if (type.Assembly == typeof(LinkSchema).Assembly)
            yield return type;
    }

    private static string TypeName(Type type)
    {
        if (type.IsArray)
            return TypeName(type.GetElementType()!) + "[]";
        if (!type.IsGenericType)
            return type.FullName ?? type.Name;
        var definition = type.GetGenericTypeDefinition().FullName ?? type.Name;
        var tick = definition.IndexOf('`', StringComparison.Ordinal);
        return $"{(tick < 0 ? definition : definition[..tick])}<{string.Join(',', type.GetGenericArguments().Select(TypeName))}>";
    }
}
