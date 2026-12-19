using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using PulseHub.Core.Domain;

namespace PulseHub.Api.Auth;

public sealed class JwtSettings
{
    public const string Section = "Jwt";

    public string Issuer { get; set; } = "pulsehub";
    public string Audience { get; set; } = "pulsehub-clients";

    /// <summary>HMAC key, at least 32 bytes. Supply via env var Jwt__SigningKey; never commit it.</summary>
    public string? SigningKey { get; set; }

    public int TokenLifetimeMinutes { get; set; } = 120;
}

public static class ClaimNames
{
    public const string Subject = "sub";
    public const string Name = "name";
    public const string Role = "role";
}

/// <summary>Issues and describes how to validate the HS256 tokens used by REST and the hub.</summary>
public sealed class JwtTokenService
{
    private readonly JwtSettings _settings;
    private readonly SymmetricSecurityKey _key;
    private readonly TimeProvider _clock;

    public JwtTokenService(IOptions<JwtSettings> options, IHostEnvironment env, TimeProvider clock, ILogger<JwtTokenService> logger)
    {
        _settings = options.Value;
        _clock = clock;

        byte[] keyBytes;
        if (string.IsNullOrWhiteSpace(_settings.SigningKey))
        {
            if (!env.IsDevelopment())
            {
                throw new InvalidOperationException("Jwt:SigningKey must be configured outside Development (env var Jwt__SigningKey).");
            }

            // Development convenience: a random per-process key. Tokens stop working on restart, which is fine for the demo.
            keyBytes = RandomNumberGenerator.GetBytes(32);
            logger.LogWarning("Jwt:SigningKey not set; using an ephemeral development key.");
        }
        else
        {
            keyBytes = Encoding.UTF8.GetBytes(_settings.SigningKey);
            if (keyBytes.Length < 32)
            {
                throw new InvalidOperationException("Jwt:SigningKey must be at least 32 bytes.");
            }
        }

        _key = new SymmetricSecurityKey(keyBytes);
    }

    public TimeSpan Lifetime => TimeSpan.FromMinutes(_settings.TokenLifetimeMinutes);

    public TokenValidationParameters ValidationParameters => new()
    {
        ValidIssuer = _settings.Issuer,
        ValidAudience = _settings.Audience,
        IssuerSigningKey = _key,
        ValidateIssuerSigningKey = true,
        ValidateLifetime = true,
        ClockSkew = TimeSpan.FromSeconds(30),
        NameClaimType = ClaimNames.Name,
        RoleClaimType = ClaimNames.Role,
    };

    public string Issue(DemoUser user)
    {
        var claims = new List<Claim>
        {
            new(ClaimNames.Subject, user.Id),
            new(ClaimNames.Name, user.DisplayName),
        };
        claims.AddRange(user.Roles.Select(r => new Claim(ClaimNames.Role, r)));

        var now = _clock.GetUtcNow().UtcDateTime;
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Subject = new ClaimsIdentity(claims),
            Issuer = _settings.Issuer,
            Audience = _settings.Audience,
            IssuedAt = now,
            NotBefore = now,
            Expires = now.Add(Lifetime),
            SigningCredentials = new SigningCredentials(_key, SecurityAlgorithms.HmacSha256),
        });
    }
}
