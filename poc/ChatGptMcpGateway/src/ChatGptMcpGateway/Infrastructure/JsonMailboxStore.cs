using ChatGptMcpGateway.Configuration;
using ChatGptMcpGateway.Domain;
using Microsoft.Extensions.Options;

namespace ChatGptMcpGateway.Infrastructure;

internal sealed class JsonMailboxStore : IAgentNexusMailboxPort, IDisposable
{
    private const string MailboxLockFileName = "mailbox-state.lock";
    private const string NonLeakingNotFoundOrForbiddenMessage =
        "Advisory message was not found or is not accessible to the authenticated recipient.";

    private readonly GatewayOptions _options;
    private readonly ISimulatedSwarmBus _simulatedSwarmBus;
    private readonly FixedWindowRateLimiter _rateLimiter;
    private readonly TimeProvider _timeProvider;
    private readonly Action? _beforeStateMoveHook;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _disposed;

    public JsonMailboxStore(
        IOptions<GatewayOptions> options,
        ISimulatedSwarmBus simulatedSwarmBus,
        TimeProvider? timeProvider = null)
        : this(options, simulatedSwarmBus, timeProvider, beforeStateMoveHook: null)
    {
    }

    internal JsonMailboxStore(
        IOptions<GatewayOptions> options,
        ISimulatedSwarmBus simulatedSwarmBus,
        TimeProvider? timeProvider,
        Action? beforeStateMoveHook)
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
        _beforeStateMoveHook = beforeStateMoveHook;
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
        var trimmedSubject = request.Subject.Trim();
        var trimmedBody = request.Body.Trim();
        var trimmedKey = request.IdempotencyKey.Trim();
        var (redactedSubject, subjectRedactions) = SecretRedactor.Redact(trimmedSubject);
        var (redactedBody, bodyRedactions) = SecretRedactor.Redact(trimmedBody);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var fileLock = await StorageFileLock.AcquireAsync(_options.StorageDirectory, MailboxLockFileName, cancellationToken)
                .ConfigureAwait(false);
            await using (fileLock.ConfigureAwait(false))
            {
                var currentState = await JsonMailboxStatePersistence.LoadAsync(_options.StorageDirectory, cancellationToken)
                    .ConfigureAwait(false);

                // F5: Fail closed if HMAC key is missing or mismatches an existing non-empty mailbox.
                var (hmacKey, keyId) = await IdempotencyHmacProvider.GetOrValidateKeyAsync(
                    _options,
                    currentState.HmacKeyId,
                    currentState.Messages.Count > 0,
                    cancellationToken).ConfigureAwait(false);

                // A3: Compute keyed HMAC-SHA256 over the original unredacted payload,
                // with idempotency strictly scoped per (authenticatedSender, idempotencyKey).
                var idempotencyKeyHmacSha256 = IdempotencyHmacProvider.ComputeHmacHex(hmacKey, trimmedKey);
                var payloadHmacSha256 = ComputePayloadHmacSha256(hmacKey, normalizedRecipient, trimmedSubject, trimmedBody);
                var compositeKey = BuildCompositeIdempotencyKey(request.CallerActorId, idempotencyKeyHmacSha256);

                if (currentState.IdempotencyIndex.TryGetValue(compositeKey, out var existingId))
                {
                    var existingMessage = currentState.Messages.FirstOrDefault(
                        m => string.Equals(m.MessageId, existingId, StringComparison.Ordinal));
                    if (existingMessage is not null)
                    {
                        if (!string.Equals(existingMessage.PayloadHmacSha256, payloadHmacSha256, StringComparison.Ordinal))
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
                            DeliveryState = existingMessage.IsAcked ? "acked" : "accepted",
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

                // Prepare candidate state and enforce open-message preservation BEFORE bus delivery.
                var candidateState = JsonMailboxStatePersistence.CloneState(currentState);
                if (!JsonMailboxStatePersistence.TryMakeCapacityForNewMessage(
                        candidateState,
                        Math.Max(1, _options.MaxStoredMessages)))
                {
                    return new SendAdvisoryResult
                    {
                        Status = SendAdvisoryStatus.CapacityExceeded,
                        DeliveryState = "rejected",
                        ErrorCode = "MAILBOX_CAPACITY_EXCEEDED",
                        ErrorMessage = "Mailbox capacity exceeded with unacknowledged messages; acknowledge existing messages before sending.",
                    };
                }

                // F2: Deterministic messageId derived from keyed composite idempotency key so
                // retries after a post-bus persistence fault deduplicate to a single bus delivery.
                var messageId = $"adv_{IdempotencyHmacProvider.ComputeHmacHex(hmacKey, $"msg|{compositeKey}")[..32]}";
                var createdAt = _timeProvider.GetUtcNow();

                SimulatedBusDeliveryResult deliveryResult;
                try
                {
                    deliveryResult = await _simulatedSwarmBus.RecordAdvisoryAcceptedAsync(
                        new SimulatedBusSendRequest(messageId, normalizedRecipient, request.CallerActorId, createdAt),
                        cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is InvalidOperationException or IOException or TimeoutException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
                {
                    return SendOutcomeUnknownResult();
                }

                if (!deliveryResult.Accepted || string.IsNullOrWhiteSpace(deliveryResult.DeliveryId))
                {
                    return new SendAdvisoryResult
                    {
                        Status = SendAdvisoryStatus.BusDeliveryRejected,
                        DeliveryState = "rejected",
                        ErrorCode = "SIMULATED_BUS_DELIVERY_REJECTED",
                        ErrorMessage = "Simulated SwarmBus rejected advisory acceptance.",
                    };
                }

                var message = new AdvisoryMessage
                {
                    MessageId = messageId,
                    Sender = request.CallerActorId,
                    Recipient = normalizedRecipient,
                    Subject = redactedSubject,
                    Body = redactedBody,
                    IdempotencyKeyHmacSha256 = idempotencyKeyHmacSha256,
                    PayloadHmacSha256 = payloadHmacSha256,
                    BusDeliveryId = deliveryResult.DeliveryId,
                    CreatedAtUtc = createdAt,
                    IsAcked = false,
                    RedactionCount = subjectRedactions + bodyRedactions,
                };

                candidateState.HmacKeyId = keyId;
                candidateState.Messages.Add(message);
                candidateState.IdempotencyIndex[compositeKey] = message.MessageId;

                try
                {
                    _beforeStateMoveHook?.Invoke();
                    await JsonMailboxStatePersistence.SaveAsync(_options.StorageDirectory, candidateState, cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    return SendOutcomeUnknownResult();
                }

                return new SendAdvisoryResult
                {
                    Status = SendAdvisoryStatus.Created,
                    DeliveryState = deliveryResult.DeliveryState,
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

        if (string.IsNullOrWhiteSpace(request.MessageId) ||
            MailboxRequestValidator.ContainsLoneSurrogate(request.MessageId))
        {
            return new AckMessageResult
            {
                Status = AckMessageStatus.ValidationFailed,
                OutcomeState = "rejected",
                ErrorCode = "INVALID_MESSAGE_ID",
                ErrorMessage = "messageId must be valid UTF-8 and non-empty.",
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

                if (index < 0 ||
                    !string.Equals(currentState.Messages[index].Recipient, request.CallerActorId, StringComparison.Ordinal))
                {
                    return new AckMessageResult
                    {
                        Status = AckMessageStatus.NotFoundOrForbidden,
                        MessageId = trimmedId,
                        OutcomeState = "rejected",
                        ErrorCode = "MESSAGE_NOT_FOUND_OR_FORBIDDEN",
                        ErrorMessage = NonLeakingNotFoundOrForbiddenMessage,
                    };
                }

                var message = currentState.Messages[index];
                if (message.IsAcked)
                {
                    return new AckMessageResult
                    {
                        Status = AckMessageStatus.AlreadyAcked,
                        MessageId = message.MessageId,
                        Recipient = message.Recipient,
                        AckedAtUtc = message.AckedAtUtc,
                        BusCommitId = message.BusCommitId,
                        OutcomeState = "acked",
                    };
                }

                // Bus-commit-before-ACK ordering: commit ACK to the simulated SwarmBus FIRST.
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
                catch (Exception ex) when (ex is InvalidOperationException or IOException or TimeoutException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
                {
                    return AckOutcomeUnknownResult(message);
                }

                if (!commitResult.Committed || string.IsNullOrWhiteSpace(commitResult.CommitId))
                {
                    return new AckMessageResult
                    {
                        Status = AckMessageStatus.BusCommitRejected,
                        MessageId = message.MessageId,
                        Recipient = message.Recipient,
                        OutcomeState = "rejected",
                        ErrorCode = "SIMULATED_BUS_COMMIT_REJECTED",
                        ErrorMessage = "Simulated SwarmBus rejected commit; message remains un-acked.",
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

                try
                {
                    _beforeStateMoveHook?.Invoke();
                    await JsonMailboxStatePersistence.SaveAsync(_options.StorageDirectory, candidateState, cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    return AckOutcomeUnknownResult(message);
                }

                return new AckMessageResult
                {
                    Status = AckMessageStatus.Acked,
                    MessageId = message.MessageId,
                    Recipient = message.Recipient,
                    AckedAtUtc = ackedAt,
                    BusCommitId = commitResult.CommitId,
                    OutcomeState = "acked",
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

    private static SendAdvisoryResult SendOutcomeUnknownResult() =>
        new()
        {
            Status = SendAdvisoryStatus.OutcomeUnknown,
            DeliveryState = "outcome_unknown",
            ErrorCode = "SEND_OUTCOME_UNKNOWN",
            ErrorMessage = "Send outcome unknown; retry nexus_send_advisory with the same idempotencyKey.",
        };

    private static AckMessageResult AckOutcomeUnknownResult(AdvisoryMessage message) =>
        new()
        {
            Status = AckMessageStatus.OutcomeUnknown,
            MessageId = message.MessageId,
            Recipient = message.Recipient,
            OutcomeState = "outcome_unknown",
            ErrorCode = "ACK_OUTCOME_UNKNOWN",
            ErrorMessage = "Acknowledge outcome unknown; retry nexus_ack_message with the same messageId.",
        };

    private static string BuildCompositeIdempotencyKey(string sender, string keyHmacSha256) =>
        $"{sender.Length}:{sender}|{keyHmacSha256.Length}:{keyHmacSha256}";

    private static string ComputePayloadHmacSha256(byte[] hmacKey, string recipient, string subject, string body) =>
        IdempotencyHmacProvider.ComputeHmacHex(
            hmacKey,
            $"{recipient.Length}:{recipient}|{subject.Length}:{subject}|{body.Length}:{body}");
}
