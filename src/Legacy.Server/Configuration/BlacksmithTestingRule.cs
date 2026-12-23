using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

[Flags]
[JsonConverter(typeof(JsonStringEnumConverter<BlacksmithTestingRule>))]
public enum BlacksmithTestingRule
{
    None = 0,

    Temper = 1,

    /// <summary>With <see cref="Temper"/>: a Temper may grant a special upgrade (+1 blue bar of that stat, at most 4).</summary>
    Specials = 2,

    /// <summary>Modify: Simple (229, gold) and Detailed (228, Legacy Points).</summary>
    Modify = 4,

    /// <summary>Repair Temper (319), Elemental Repair (320); Max Temper Repair (457) as a guard.</summary>
    Repair = 8,

    /// <summary>Remove Tempering (235, Legacy Points).</summary>
    Remove = 16,

    /// <summary>Activate (108): the list of every saved copy (<see cref="Game.Scenario.RetailActivate"/>).</summary>
    Activate = 32,

    All = Temper | Specials | Modify | Repair | Remove | Activate,
}
