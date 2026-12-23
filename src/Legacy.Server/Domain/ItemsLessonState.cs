using System.Text.Json.Serialization;

namespace Legacy.Server.Domain;

[JsonConverter(typeof(JsonStringEnumConverter<ItemsLessonState>))]
public enum ItemsLessonState
{
    /// <summary>Not played to its end (a break, a Leave or a lost connection records nothing).</summary>
    None,

    /// <summary>The battle ended (the second box or the time limit, both "Quest complete"): the record saved, not reported yet.</summary>
    Won,

    /// <summary>Reported to the Instructor (5460202's 1114): 546 in the quest history, never played again.</summary>
    Completed,
}
