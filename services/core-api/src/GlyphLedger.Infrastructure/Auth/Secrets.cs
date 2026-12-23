using System.Security.Cryptography;
using System.Text;
using Microsoft.IdentityModel.Tokens;

namespace GlyphLedger.Infrastructure.Auth;

/// <summary>Random secrets for programs. The prefix says what a leaked one is and lets scanners find it.</summary>
public static class Secrets
{
    public const string ApiKeyPrefix = "glk_";
    public const string WebhookPrefix = "whsec_";

    public static string Create(string prefix) => prefix + Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));

    public static string Hash(string secret) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(secret)));
}
