using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using PulseHub.Core.Abstractions;
using PulseHub.Core.Contracts;
using PulseHub.Core.Domain;

namespace PulseHub.Core.Services;

/// <summary>A publish request after validation and normalisation.</summary>
public sealed record ValidatedPublish(
    string Topic,
    string Type,
    Severity Severity,
    string PayloadJson,
    IReadOnlyList<string> TargetUserIds);

public sealed partial class PublishRequestValidator(IOptions<PulseHubOptions> options, IUserDirectory users)
{
    private const int MaxTypeLength = 64;

    [GeneratedRegex("^[a-z0-9][a-z0-9._-]*$")]
    private static partial Regex TypePattern();

    /// <exception cref="ValidationFailedException">Field-level errors.</exception>
    /// <exception cref="PayloadTooLargeException">Payload over the configured limit.</exception>
    public ValidatedPublish Validate(PublishEventRequest request)
    {
        var opts = options.Value;
        var errors = new Dictionary<string, string[]>();

        var topic = request.Topic?.Trim().ToLowerInvariant() ?? "";
        if (topic.Length == 0)
        {
            errors["topic"] = ["Topic is required."];
        }
        else if (!IsKnownTopic(topic))
        {
            errors["topic"] = [$"Unknown topic '{topic}'. Known topics: {string.Join(", ", opts.EffectiveTopics)}."];
        }

        var type = request.Type?.Trim().ToLowerInvariant() ?? "";
        if (type.Length == 0)
        {
            errors["type"] = ["Type is required."];
        }
        else if (type.Length > MaxTypeLength || !TypePattern().IsMatch(type))
        {
            errors["type"] = [$"Type must be 1-{MaxTypeLength} chars of a-z, 0-9, '.', '_' or '-', e.g. 'order.paid'."];
        }

        string payloadJson = "";
        if (request.Payload is not { ValueKind: JsonValueKind.Object } payload)
        {
            errors["payload"] = ["Payload is required and must be a JSON object."];
        }
        else
        {
            payloadJson = payload.GetRawText();
        }

        var targets = (request.TargetUserIds ?? [])
            .Select(t => t?.Trim() ?? "")
            .Where(t => t.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (targets.Count > opts.MaxTargets)
        {
            errors["targetUserIds"] = [$"At most {opts.MaxTargets} target users are allowed."];
        }
        else
        {
            var unknown = targets.Where(t => users.Find(t) is null).ToList();
            if (unknown.Count > 0)
            {
                errors["targetUserIds"] = [$"Unknown user(s): {string.Join(", ", unknown)}."];
            }
        }

        if (errors.Count > 0)
        {
            throw new ValidationFailedException(errors);
        }

        var size = Encoding.UTF8.GetByteCount(payloadJson);
        if (size > opts.MaxPayloadBytes)
        {
            throw new PayloadTooLargeException(size, opts.MaxPayloadBytes);
        }

        return new ValidatedPublish(topic, type, request.Severity ?? Severity.Info, payloadJson, targets);
    }

    public bool IsKnownTopic(string topic) =>
        options.Value.EffectiveTopics.Contains(topic, StringComparer.Ordinal);

    /// <summary>Normalises a topic name or throws a validation error.</summary>
    public string RequireTopic(string? topic)
    {
        var normalized = topic?.Trim().ToLowerInvariant() ?? "";
        if (!IsKnownTopic(normalized))
        {
            throw ValidationFailedException.For("topic",
                $"Unknown topic '{normalized}'. Known topics: {string.Join(", ", options.Value.EffectiveTopics)}.");
        }

        return normalized;
    }
}
