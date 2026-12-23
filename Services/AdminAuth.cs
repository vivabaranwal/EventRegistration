using System.Security.Cryptography;
using System.Text;

namespace EventRegistration.Services;

/// <summary>The single admin password from ADMIN_PASSWORD. Unset (or too short) means admin is off.</summary>
public sealed class AdminAuth
{
    public const int MinimumLength = 12;
    public const string Scheme = "AdminCookie";

    private readonly byte[]? _passwordHash;

    public AdminAuth(IConfiguration configuration)
    {
        var password = configuration["ADMIN_PASSWORD"];
        if (string.IsNullOrEmpty(password))
        {
            DisabledReason = "The admin area is disabled because ADMIN_PASSWORD is not set.";
        }
        else if (password.Length < MinimumLength)
        {
            DisabledReason = $"The admin area is disabled because ADMIN_PASSWORD is shorter than {MinimumLength} characters.";
        }
        else
        {
            _passwordHash = SHA256.HashData(Encoding.UTF8.GetBytes(password));
        }
    }

    public bool Enabled => _passwordHash is not null;
    public string? DisabledReason { get; }

    public bool Verify(string? candidate)
    {
        if (_passwordHash is null || string.IsNullOrEmpty(candidate) || candidate.Length > 512) return false;
        var candidateHash = SHA256.HashData(Encoding.UTF8.GetBytes(candidate));
        return CryptographicOperations.FixedTimeEquals(candidateHash, _passwordHash);
    }
}
