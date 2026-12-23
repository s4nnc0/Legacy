using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>The empty main places of a Melee Confront (<see cref="Battle.FillInOfficers"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<FillInTestingRule>))]
public enum FillInTestingRule
{
    /// <summary>The empty places are never spawned (retail had AI officers there).</summary>
    Off,

    /// <summary>Event 32 for every empty place at each population: the default participants stand, with no owner.</summary>
    Standing,

    Driven,
}
