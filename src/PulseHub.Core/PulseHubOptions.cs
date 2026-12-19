namespace PulseHub.Core;

public sealed class PulseHubOptions
{
    public const string Section = "PulseHub";

    public static readonly string[] DefaultTopics = ["orders", "deployments", "alerts"];

    /// <summary>Topics clients may publish to and subscribe to. Empty means <see cref="DefaultTopics"/>.</summary>
    /// <remarks>Starts empty on purpose: the configuration binder appends to non-empty arrays.</remarks>
    public string[] Topics { get; set; } = [];

    public IReadOnlyList<string> EffectiveTopics => Topics.Length > 0 ? Topics : DefaultTopics;

    /// <summary>Maximum size of the serialized event payload, in bytes.</summary>
    public int MaxPayloadBytes { get; set; } = 8 * 1024;

    /// <summary>Maximum number of explicit target users per event.</summary>
    public int MaxTargets { get; set; } = 50;

    /// <summary>Maximum events returned by one GetMissed / inbox call. Clients page with the last id.</summary>
    public int MaxBatch { get; set; } = 200;
}
