using System.Security.Cryptography;
using System.Text;
using ChatGptMcpGateway.Configuration;
using ChatGptMcpGateway.Domain;
using Microsoft.Extensions.Options;

namespace ChatGptMcpGateway.Infrastructure;

internal sealed class JsonMailboxStore : IAgentNexusMailboxPort, IDisposable
{
    private const string MailboxLockFileName = "mailbox-state.lock";

    private readonly GatewayOptions _options;
    private readonly ISimulatedSwarmBus _simulatedSwarmBus;
    private readonly FixedWindowRateLimiter _rateLimiter;
    private readonly TimeProvider _timeProvider;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _disposed;

    public JsonMailboxStore(
        IOptions<GatewayOptions> options,
        ISimulatedSwarmBus simulatedSwarmBus,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(simulatedSwarmBus);

        _options = options.Value;
        if (string.IsNullOrWhiteSpace(_options.StorageDirectory))
        {
            throw new InvalidOperationException("Gateway:StorageDirectory must not be empty.");
        }

        _simulatedSwarmBus = simulatedSwarmBus;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _rateLimiter = new FixedWindowRateLimiter(
            _options.RateLimitMaxSends,
            TimeSpan.FromSeconds(_options.RateLimitWindowSeconds),
            _timeProvider);
    }

    public async Task<SendAdvisoryResult> SendAdvisoryAsync(
        SendAdvisoryRequest request,
        CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(request);

        if (MailboxRequestValidator.ValidateSendRequest(request, _options) is { } validationFailure)
        {
            return validationFailure;
        }

        var normalizedRecipient = request.Recipient.Trim();
        var idempotencyKeySha256 = ComputeSha256Hex(request.IdempotencyKey.Trim());
        var (redactedSubject, subjectRedactions) = SecretRedactor.Redact(request.Subject.Trim());
        var (redactedBody, bodyRedactions) = SecretRedactor.Redact(request.Body.Trim());
        var payloadSha256 = ComputePayloadSha256(normalizedRecipient, redactedSubject, redactedBody);
        var compositeKey = BuildCompositeIdempotencyKey(request.CallerActorId, normalizedRecipient, idempotencyKeySha256);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var fileLock = await StorageFileLock.AcquireAsync(_options.StorageDirectory, MailboxLockFileName, cancellationToken)
                .ConfigureAwait(false);
            await using (fileLock.ConfigureAwait(false))
            {
                var currentState = await JsonMailboxStatePersistence.LoadAsync(_options.StorageDirectory, cancellationToken)
                    .ConfigureAwait(false);

                if (currentState.IdempotencyIndex.TryGetValue(compositeKey, out var existingId))
                {
                    var existingMessage = currentState.Messages.FirstOrDefault(
                        m => string.Equals(m.MessageId, existingId, StringComparison.Ordinal));
                    if (existingMessage is not null)
                    {
                        if (!string.Equals(existingMessage.PayloadSha256, payloadSha256, StringComparison.Ordinal))
                        {
                            return new SendAdvisoryResult
                            {
                                Status = SendAdvisoryStatus.IdempotencyConflict,
                                ErrorCode = "IDEMPOTENCY_CONFLICT",
                                ErrorMessage = "Idempotency key was already used with a different message payload.",
                            };
                        }

                        return new SendAdvisoryResult
                        {
                            Status = SendAdvisoryStatus.Deduplicated,
                            Message = existingMessage,
                        };
                    }
                }

                if (!_rateLimiter.TryAcquire(request.CallerActorId))
                {
                    return new SendAdvisoryResult
                    {
                        Status = SendAdvisoryStatus.RateLimited,
                        ErrorCode = "RATE_LIMITED",
                        ErrorMessage = "Advisory send rate limit exceeded for authenticated caller.",
                    };
                }

                var message = new AdvisoryMessage
                {
                    MessageId = $"adv_{Guid.NewGuid():N}",
                    Sender = request.CallerActorId,
                    Recipient = normalizedRecipient,
                    Subject = redactedSubject,
                    Body = redactedBody,
                    IdempotencyKeySha256 = idempotencyKeySha256,
                    PayloadSha256 = payloadSha256,
                    CreatedAtUtc = _timeProvider.GetUtcNow(),
                    IsAcked = false,
                    RedactionCount = subjectRedactions + bodyRedactions,
                };

                var candidateState = JsonMailboxStatePersistence.CloneState(currentState);
                candidateState.Messages.Add(message);
                candidateState.IdempotencyIndex[compositeKey] = message.MessageId;
                JsonMailboxStatePersistence.EnforceRetention(candidateState, Math.Max(1, _options.MaxStoredMessages));

                await JsonMailboxStatePersistence.SaveAsync(_options.StorageDirectory, candidateState, cancellationToken)
                    .ConfigureAwait(false);

                return new SendAdvisoryResult
                {
                    Status = SendAdvisoryStatus.Created,
                    Message = message,
                };
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ListMessagesResult> ListMessagesAsync(
        ListMessagesRequest request,
        CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(request);

        if (!string.IsNullOrWhiteSpace(request.RequestedRecipient) &&
            !string.Equals(request.RequestedRecipient.Trim(), request.CallerActorId, StringComparison.Ordinal))
        {
            return new ListMessagesResult
            {
                Status = ListMessagesStatus.ForbiddenRecipient,
                Recipient = request.CallerActorId,
                ErrorCode = "FORBIDDEN_RECIPIENT",
                ErrorMessage = "Caller cannot list messages belonging to another recipient.",
            };
        }

        var maxLimit = Math.Max(1, _options.MaxListLimit);
        var effectiveLimit = Math.Clamp(request.Limit ?? maxLimit, 1, maxLimit);
        var effectiveOffset = Math.Max(0, request.Offset);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var fileLock = await StorageFileLock.AcquireAsync(_options.StorageDirectory, MailboxLockFileName, cancellationToken)
                .ConfigureAwait(false);
            await using (fileLock.ConfigureAwait(false))
            {
                var state = await JsonMailboxStatePersistence.LoadAsync(_options.StorageDirectory, cancellationToken)
                    .ConfigureAwait(false);

                var matching = state.Messages
                    .Where(m => string.Equals(m.Recipient, request.CallerActorId, StringComparison.Ordinal))
                    .Where(m => request.IncludeAcked || !m.IsAcked)
                    .OrderBy(m => m.CreatedAtUtc)
                    .ThenBy(m => m.MessageId, StringComparer.Ordinal)
                    .ToList();

                var page = matching
                    .Skip(effectiveOffset)
                    .Take(effectiveLimit)
                    .ToList();

                return new ListMessagesResult
                {
                    Status = ListMessagesStatus.Ok,
                    Recipient = request.CallerActorId,
                    Messages = page,
                    TotalCount = matching.Count,
                    Offset = effectiveOffset,
                    HasMore = effectiveOffset + page.Count < matching.Count,
                };
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<AckMessageResult> AckMessageAsync(
        AckMessageRequest request,
        CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(request);

        if (string.IsNullOrWhiteSpace(request.MessageId))
        {
            return new AckMessageResult
            {
                Status = AckMessageStatus.ValidationFailed,
                ErrorCode = "INVALID_MESSAGE_ID",
                ErrorMessage = "messageId must not be empty.",
            };
        }

        var trimmedId = request.MessageId.Trim();

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var fileLock = await StorageFileLock.AcquireAsync(_options.StorageDirectory, MailboxLockFileName, cancellationToken)
                .ConfigureAwait(false);
            await using (fileLock.ConfigureAwait(false))
            {
                var currentState = await JsonMailboxStatePersistence.LoadAsync(_options.StorageDirectory, cancellationToken)
                    .ConfigureAwait(false);
                var index = currentState.Messages.FindIndex(
                    m => string.Equals(m.MessageId, trimmedId, StringComparison.Ordinal));

                if (index < 0)
                {
                    return new AckMessageResult
                    {
                        Status = AckMessageStatus.NotFound,
                        MessageId = trimmedId,
                        ErrorCode = "MESSAGE_NOT_FOUND",
                        ErrorMessage = $"Advisory message '{trimmedId}' was not found.",
                    };
                }

                var message = currentState.Messages[index];
                if (!string.Equals(message.Recipient, request.CallerActorId, StringComparison.Ordinal))
                {
                    return new AckMessageResult
                    {
                        Status = AckMessageStatus.ForbiddenRecipient,
                        MessageId = trimmedId,
                        ErrorCode = "FORBIDDEN_RECIPIENT",
                        ErrorMessage = "Caller is not the bound recipient for this advisory message.",
                    };
                }

                if (message.IsAcked)
                {
                    return new AckMessageResult
                    {
                        Status = AckMessageStatus.AlreadyAcked,
                        MessageId = message.MessageId,
                        Recipient = message.Recipient,
                        AckedAtUtc = message.AckedAtUtc,
                        BusCommitId = message.BusCommitId,
                    };
                }

                // Two-phase commit guarantee: commit ACK to the simulated SwarmBus FIRST.
                SimulatedBusCommitResult commitResult;
                try
                {
                    commitResult = await _simulatedSwarmBus.CommitAckAsync(
                        new SimulatedBusAckRequest(
                            message.MessageId,
                            message.Recipient,
                            message.Sender,
                            _timeProvider.GetUtcNow()),
                        cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is InvalidOperationException or IOException or TimeoutException or InvalidDataException or System.Text.Json.JsonException)
                {
                    return new AckMessageResult
                    {
                        Status = AckMessageStatus.BusCommitFailed,
                        MessageId = message.MessageId,
                        Recipient = message.Recipient,
                        ErrorCode = "SIMULATED_BUS_COMMIT_FAILED",
                        ErrorMessage = $"Simulated SwarmBus commit failed; message remains un-acked: {ex.Message}",
                    };
                }

                if (!commitResult.Committed || string.IsNullOrWhiteSpace(commitResult.CommitId))
                {
                    return new AckMessageResult
                    {
                        Status = AckMessageStatus.BusCommitFailed,
                        MessageId = message.MessageId,
                        Recipient = message.Recipient,
                        ErrorCode = "SIMULATED_BUS_COMMIT_FAILED",
                        ErrorMessage = commitResult.FailureReason ?? "Simulated SwarmBus rejected commit; message remains un-acked.",
                    };
                }

                var ackedAt = commitResult.CommittedAtUtc ?? _timeProvider.GetUtcNow();
                var candidateState = JsonMailboxStatePersistence.CloneState(currentState);
                candidateState.Messages[index] = message with
                {
                    IsAcked = true,
                    AckedAtUtc = ackedAt,
                    BusCommitId = commitResult.CommitId,
                };

                await JsonMailboxStatePersistence.SaveAsync(_options.StorageDirectory, candidateState, cancellationToken)
                    .ConfigureAwait(false);

                return new AckMessageResult
                {
                    Status = AckMessageStatus.Acked,
                    MessageId = message.MessageId,
                    Recipient = message.Recipient,
                    AckedAtUtc = ackedAt,
                    BusCommitId = commitResult.CommitId,
                };
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _gate.Dispose();
    }

    private static string BuildCompositeIdempotencyKey(string sender, string recipient, string keySha256) =>
        $"{sender.Length}:{sender}|{recipient.Length}:{recipient}|{keySha256.Length}:{keySha256}";

    private static string ComputePayloadSha256(string recipient, string subject, string body) =>
        ComputeSha256Hex($"{recipient.Length}:{recipient}|{subject.Length}:{subject}|{body.Length}:{body}");

    private static string ComputeSha256Hex(string input)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexStringLower(bytes);
    }
}
