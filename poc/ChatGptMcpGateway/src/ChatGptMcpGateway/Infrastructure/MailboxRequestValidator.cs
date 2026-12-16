using System.Text.RegularExpressions;
using ChatGptMcpGateway.Configuration;
using ChatGptMcpGateway.Domain;

namespace ChatGptMcpGateway.Infrastructure;

internal static partial class MailboxRequestValidator
{
    public static bool ContainsLoneSurrogate(string value)
    {
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (char.IsHighSurrogate(c))
            {
                if (i + 1 >= value.Length || !char.IsLowSurrogate(value[i + 1]))
                {
                    return true;
                }

                i++;
            }
            else if (char.IsLowSurrogate(c))
            {
                return true;
            }
        }

        return false;
    }

    public static SendAdvisoryResult? ValidateSendRequest(SendAdvisoryRequest request, GatewayOptions options)
    {
        if (!string.IsNullOrWhiteSpace(request.RequestedSender) &&
            !string.Equals(request.RequestedSender.Trim(), request.CallerActorId, StringComparison.Ordinal))
        {
            return new SendAdvisoryResult
            {
                Status = SendAdvisoryStatus.SenderSpoofRejected,
                ErrorCode = "SENDER_SPOOF_REJECTED",
                ErrorMessage = "Sender identity is bound to the authenticated caller token and cannot be overridden.",
            };
        }

        if (string.IsNullOrWhiteSpace(request.Recipient) ||
            ContainsLoneSurrogate(request.Recipient) ||
            request.Recipient.Trim().Length > options.MaxRecipientLength ||
            !ActorIdRegex().IsMatch(request.Recipient.Trim()))
        {
            return ValidationFailure(
                "INVALID_RECIPIENT",
                $"recipient must be valid UTF-8, non-empty, <= {options.MaxRecipientLength} characters, and match [a-zA-Z0-9][a-zA-Z0-9._-]*.");
        }

        if (SecretRedactor.Redact(request.Recipient.Trim()).RedactionCount > 0)
        {
            return ValidationFailure(
                "INVALID_RECIPIENT",
                "recipient must not contain credential-like patterns.");
        }

        if (string.IsNullOrWhiteSpace(request.Subject) ||
            ContainsLoneSurrogate(request.Subject) ||
            request.Subject.Trim().Length > options.MaxSubjectLength)
        {
            return ValidationFailure(
                "INVALID_SUBJECT",
                $"subject must be valid UTF-8, non-empty, and <= {options.MaxSubjectLength} characters.");
        }

        if (string.IsNullOrWhiteSpace(request.Body) ||
            ContainsLoneSurrogate(request.Body) ||
            request.Body.Trim().Length > options.MaxBodyLength)
        {
            return ValidationFailure(
                "INVALID_BODY",
                $"body must be valid UTF-8, non-empty, and <= {options.MaxBodyLength} characters.");
        }

        if (string.IsNullOrWhiteSpace(request.IdempotencyKey) ||
            ContainsLoneSurrogate(request.IdempotencyKey) ||
            request.IdempotencyKey.Trim().Length > options.MaxIdempotencyKeyLength)
        {
            return ValidationFailure(
                "INVALID_IDEMPOTENCY_KEY",
                $"idempotencyKey must be valid UTF-8, non-empty, and <= {options.MaxIdempotencyKeyLength} characters.");
        }

        return null;
    }

    private static SendAdvisoryResult ValidationFailure(string code, string message) =>
        new()
        {
            Status = SendAdvisoryStatus.ValidationFailed,
            ErrorCode = code,
            ErrorMessage = message,
        };

    [GeneratedRegex(@"^[a-zA-Z0-9][a-zA-Z0-9._-]*$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex ActorIdRegex();
}
