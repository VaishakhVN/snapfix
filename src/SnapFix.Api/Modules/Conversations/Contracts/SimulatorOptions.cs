namespace SnapFix.Api.Modules.Conversations.Contracts;

/// <summary>The customer simulator. Off unless turned on; when off, its routes do not exist.</summary>
public sealed class SimulatorOptions
{
    public const string SectionName = "Simulator";

    public bool Enabled { get; set; }
}
