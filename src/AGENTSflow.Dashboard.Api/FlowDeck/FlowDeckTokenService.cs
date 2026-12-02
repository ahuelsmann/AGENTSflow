using System.Security.Cryptography;
using System.Text;

namespace AGENTSflow.Dashboard.Api.FlowDeck;

/// <summary>
/// Singleton service holding a per-process ephemeral 256-bit CSPRNG capability token in memory only.
/// Never persisted to disk or configuration files (<c>ADR-0004</c>).
/// </summary>
public sealed class FlowDeckTokenService
{
    private const int TokenByteLength = 32;
    private const int MaxCandidateCharacters = 256;

    private readonly string _token;
    private readonly byte[] _tokenUtf8Bytes;

    public FlowDeckTokenService()
    {
        var randomBytes = RandomNumberGenerator.GetBytes(TokenByteLength);
        _token = ToBase64Url(randomBytes);
        _tokenUtf8Bytes = Encoding.UTF8.GetBytes(_token);
    }

    public string Token => _token;

    public bool IsValid(string? candidate)
    {
        if (string.IsNullOrEmpty(candidate) || candidate.Length > MaxCandidateCharacters)
        {
            return false;
        }

        var candidateBytes = Encoding.UTF8.GetBytes(candidate);
        return CryptographicOperations.FixedTimeEquals(_tokenUtf8Bytes, candidateBytes);
    }

    private static string ToBase64Url(ReadOnlySpan<byte> bytes)
    {
        return Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }
}
