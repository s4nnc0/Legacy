using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>
/// Which rows of the House Wardrobe's testing closet (<see cref="GearClosetTestingRule.All"/>,
/// <see cref="GearClosetTestingRule.AllCapes"/>) an opening sends.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<GearClosetPagesTestingRule>))]
public enum GearClosetPagesTestingRule
{
    /// <summary>The next 89 rows of the list at every new opening, the worn piece first.</summary>
    Rotate,

    /// <summary>
    /// The first 89 rows of the list at every opening and on every connection; the worn piece keeps its row and is marked there, or, when
    /// it is not among them, follows as row 90.
    /// </summary>
    Fixed,
}
