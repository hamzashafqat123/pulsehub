using Microsoft.Extensions.Options;
using PulseHub.Core.Abstractions;
using PulseHub.Core.Domain;

namespace PulseHub.Infrastructure.Users;

public sealed class DemoUserDefinition
{
    public string Id { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string[] Roles { get; set; } = [];
}

public sealed class DemoUsersOptions
{
    public const string Section = "DemoUsers";

    public List<DemoUserDefinition> Users { get; set; } = [];
}

/// <summary>
/// Users come from configuration because identity is out of scope for this project:
/// a real deployment would trust tokens from an identity provider instead.
/// </summary>
public sealed class ConfigUserDirectory(IOptions<DemoUsersOptions> options) : IUserDirectory
{
    private readonly Lazy<IReadOnlyList<DemoUser>> _users = new(() => options.Value.Users
        .Where(u => !string.IsNullOrWhiteSpace(u.Id))
        .Select(u => new DemoUser(u.Id.Trim(), string.IsNullOrWhiteSpace(u.DisplayName) ? u.Id : u.DisplayName, u.Roles))
        .ToList());

    public IReadOnlyList<DemoUser> All => _users.Value;

    public DemoUser? Find(string userId) => All.FirstOrDefault(u => string.Equals(u.Id, userId, StringComparison.Ordinal));
}
