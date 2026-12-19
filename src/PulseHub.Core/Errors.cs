namespace PulseHub.Core;

/// <summary>Input failed validation. Mapped to 400 problem+json (HTTP) or HubException (SignalR).</summary>
public sealed class ValidationFailedException(IDictionary<string, string[]> errors)
    : Exception("One or more validation errors occurred.")
{
    public IDictionary<string, string[]> Errors { get; } = errors;

    public static ValidationFailedException For(string field, string message) =>
        new(new Dictionary<string, string[]> { [field] = [message] });
}

/// <summary>Payload exceeds the configured limit. Mapped to 413.</summary>
public sealed class PayloadTooLargeException(int actualBytes, int maxBytes)
    : Exception($"Payload is {actualBytes} bytes; the limit is {maxBytes} bytes.")
{
    public int ActualBytes { get; } = actualBytes;
    public int MaxBytes { get; } = maxBytes;
}

public sealed class NotFoundException(string message) : Exception(message);
