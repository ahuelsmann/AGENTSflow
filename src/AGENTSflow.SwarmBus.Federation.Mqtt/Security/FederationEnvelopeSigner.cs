using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AGENTSflow.SwarmBus.Federation.Mqtt.Contracts;
using AGENTSflow.SwarmBus.Federation.Mqtt.Options;

namespace AGENTSflow.SwarmBus.Federation.Mqtt.Security;

/// <summary>
/// Cryptographic ECDSA NIST P-256 envelope signer, verifier, and bounded nonce/timestamp replay guard
/// enforcing ADR-0007 §2.3.2 pre-LLM sender authentication.
/// </summary>
public sealed class FederationEnvelopeSigner
{
    private const int MaxReplayCacheEntries = 4096;
    private const string NistP256Oid = "1.2.840.10045.3.1.7";

    private readonly MqttFederationOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly Lock _replayGate = new();
    private readonly Dictionary<string, DateTimeOffset> _seenNonces = new(StringComparer.Ordinal);

    public FederationEnvelopeSigner(MqttFederationOptions options, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>
    /// Generates an ECDSA NIST P-256 key pair encoded as Base64 PKCS#8 private key and SubjectPublicKeyInfo public key.
    /// </summary>
    public static (string PrivateKeyBase64, string PublicKeyBase64) CreateP256KeyPair()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var privateKey = Convert.ToBase64String(ecdsa.ExportPkcs8PrivateKey());
        var publicKey = Convert.ToBase64String(ecdsa.ExportSubjectPublicKeyInfo());
        return (privateKey, publicKey);
    }

    /// <summary>
    /// Populates <see cref="FederationEnvelope.KeyId"/>, <see cref="FederationEnvelope.Nonce"/>,
    /// and <see cref="FederationEnvelope.Signature"/> when signing credentials are configured.
    /// </summary>
    public FederationEnvelope SignOutbound(FederationEnvelope envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        if (string.IsNullOrWhiteSpace(_options.SigningPrivateKeyBase64) ||
            string.IsNullOrWhiteSpace(_options.SigningKeyId))
        {
            if (_options.RequireSignedEnvelopes)
            {
                throw new InvalidOperationException("SigningPrivateKeyBase64 and SigningKeyId are required when RequireSignedEnvelopes is true.");
            }

            return envelope;
        }

        var nonce = string.IsNullOrWhiteSpace(envelope.Nonce)
            ? Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant()
            : envelope.Nonce;

        var stamped = envelope with
        {
            KeyId = _options.SigningKeyId.Trim(),
            Nonce = nonce,
        };

        var canonicalBytes = BuildCanonicalSigningBytes(stamped);
        using var ecdsa = ECDsa.Create();
        ecdsa.ImportPkcs8PrivateKey(Convert.FromBase64String(_options.SigningPrivateKeyBase64), out _);
        EnsureNistP256(ecdsa);
        var sigBytes = ecdsa.SignData(canonicalBytes, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return stamped with { Signature = Convert.ToBase64String(sigBytes) };
    }

    /// <summary>
    /// Verifies cryptographic NIST P-256 signature, key-to-peer binding, timestamp window, and bounded nonce uniqueness fail-closed.
    /// </summary>
    public FederationAclDecision VerifyInbound(FederationEnvelope envelope, bool isRetainedSnapshotKind)
    {
        ArgumentNullException.ThrowIfNull(envelope);

        if (!_options.RequireSignedEnvelopes)
        {
            if (!MqttFederationOptions.IsLoopbackHost(_options.BrokerHost))
            {
                return FederationAclDecision.Deny("Unsigned envelopes are forbidden for non-loopback brokers.");
            }

            return FederationAclDecision.Permit();
        }

        if (string.IsNullOrWhiteSpace(envelope.KeyId) ||
            string.IsNullOrWhiteSpace(envelope.Nonce) ||
            string.IsNullOrWhiteSpace(envelope.Signature))
        {
            return FederationAclDecision.Deny("Missing required KeyId, Nonce, or Signature on inbound envelope.");
        }

        if (!_options.TrustedPeers.TryGetValue(envelope.SenderNodeId.Trim(), out var peer))
        {
            return FederationAclDecision.Deny($"SenderNodeId '{envelope.SenderNodeId}' is not in TrustedPeers.");
        }

        if (!string.Equals(peer.SenderIdentity.Trim(), envelope.SenderIdentity.Trim(), StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(peer.KeyId.Trim(), envelope.KeyId.Trim(), StringComparison.Ordinal))
        {
            return FederationAclDecision.Deny("Envelope SenderIdentity or KeyId does not match TrustedPeers binding.");
        }

        var now = _timeProvider.GetUtcNow();
        if (envelope.TimestampUtc > now.Add(_options.MaxFutureClockSkew))
        {
            return FederationAclDecision.Deny("Envelope TimestampUtc exceeds allowed future clock skew.");
        }

        if (!isRetainedSnapshotKind && now - envelope.TimestampUtc > _options.MaxMessageAge)
        {
            return FederationAclDecision.Deny("Envelope TimestampUtc is older than MaxMessageAge (stale/replayed).");
        }

        if (envelope.ExpiresAtUtc.HasValue && now > envelope.ExpiresAtUtc.Value)
        {
            return FederationAclDecision.Deny("Envelope ExpiresAtUtc has elapsed.");
        }

        byte[] signatureBytes;
        byte[] publicKeyBytes;
        try
        {
            signatureBytes = Convert.FromBase64String(envelope.Signature);
            publicKeyBytes = Convert.FromBase64String(peer.PublicKeyBase64);
        }
        catch (FormatException)
        {
            return FederationAclDecision.Deny("Invalid Base64 signature or peer public key.");
        }

        try
        {
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(publicKeyBytes, out _);
            EnsureNistP256(ecdsa);
            var canonicalBytes = BuildCanonicalSigningBytes(envelope);
            var valid = ecdsa.VerifyData(
                canonicalBytes,
                signatureBytes,
                HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            if (!valid)
            {
                return FederationAclDecision.Deny("Cryptographic envelope signature verification failed.");
            }
        }
        catch (CryptographicException)
        {
            return FederationAclDecision.Deny("Malformed or non-P256 ECDSA public key or signature.");
        }

        if (!isRetainedSnapshotKind)
        {
            var replayKey = $"{envelope.SenderNodeId.Trim().ToLowerInvariant()}:{envelope.Nonce.Trim()}";
            lock (_replayGate)
            {
                if (_seenNonces.Count >= MaxReplayCacheEntries)
                {
                    PruneExpiredNoncesLocked(now);
                    if (_seenNonces.Count >= MaxReplayCacheEntries)
                    {
                        return FederationAclDecision.Deny("Replay protection cache is full; rejecting inbound message fail-closed.");
                    }
                }

                if (!_seenNonces.TryAdd(replayKey, envelope.TimestampUtc))
                {
                    return FederationAclDecision.Deny("Replayed envelope Nonce detected and rejected fail-closed.");
                }
            }
        }

        return FederationAclDecision.Permit();
    }

    private void PruneExpiredNoncesLocked(DateTimeOffset now)
    {
        var cutoff = now.Subtract(_options.MaxMessageAge).Subtract(TimeSpan.FromMinutes(1));
        List<string>? expiredKeys = null;
        foreach (var entry in _seenNonces)
        {
            if (entry.Value < cutoff)
            {
                expiredKeys ??= [];
                expiredKeys.Add(entry.Key);
            }
        }

        if (expiredKeys is not null)
        {
            foreach (var key in expiredKeys)
            {
                _seenNonces.Remove(key);
            }
        }
    }

    private static void EnsureNistP256(ECDsa ecdsa)
    {
        var parameters = ecdsa.ExportParameters(includePrivateParameters: false);
        if (ecdsa.KeySize != 256 || !string.Equals(parameters.Curve.Oid?.Value, NistP256Oid, StringComparison.Ordinal))
        {
            throw new CryptographicException("Only ECDSA NIST P-256 keys are permitted.");
        }
    }

    private static byte[] BuildCanonicalSigningBytes(FederationEnvelope envelope)
    {
        // JSON array serialization guarantees unambiguous field boundaries for all variable-length fields.
        string?[] fields =
        [
            envelope.ProtocolVersion,
            envelope.A2aCompatVersion,
            envelope.MessageId,
            envelope.TeamId.Trim().ToLowerInvariant(),
            envelope.WorkspaceId.Trim().ToLowerInvariant(),
            envelope.Kind,
            envelope.SenderNodeId.Trim().ToLowerInvariant(),
            envelope.SenderIdentity.Trim(),
            envelope.KeyId,
            envelope.Nonce,
            envelope.TimestampUtc.UtcTicks.ToString(CultureInfo.InvariantCulture),
            envelope.ExpiresAtUtc?.UtcTicks.ToString(CultureInfo.InvariantCulture),
            envelope.CorrelationId,
            envelope.ResponseTopic,
            envelope.A2aContextId,
            envelope.A2aTaskId,
            envelope.ModelFamily,
            envelope.CanonicalModelId,
            envelope.PayloadJson,
        ];
        return JsonSerializer.SerializeToUtf8Bytes(fields, FederationJson.SerializerOptions);
    }
}
