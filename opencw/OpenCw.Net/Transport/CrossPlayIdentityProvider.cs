using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using OpenCommonwealth.Core;
using OpenCommonwealth.Net.Protocol;

namespace OpenCommonwealth.Net.Transport;

public sealed record CrossPlayIdentitySecret(
    CrossPlayAccountId AccountId,
    byte[] SecretKey)
{
    public const int SecretKeySizeBytes = 32;

    public string ExportBase64()
    {
        var writer = new PacketWriter(96);
        writer.WriteByte(1);
        writer.WriteString(AccountId.Format());
        writer.WriteBytes(SecretKey);
        return Convert.ToBase64String(writer.WrittenSpan);
    }

    public static bool TryImportBase64(string? encoded, out CrossPlayIdentitySecret? secret)
    {
        secret = null;
        if (string.IsNullOrWhiteSpace(encoded))
        {
            return false;
        }
        byte[] raw;
        try
        {
            raw = Convert.FromBase64String(encoded.Trim());
        }
        catch (FormatException)
        {
            return false;
        }
        var reader = new PacketReader(raw);
        if (!reader.TryReadByte(out var version) ||
            version != 1 ||
            !reader.TryReadString(out var formattedAccount, 256) ||
            !CrossPlayAccountId.TryParse(formattedAccount, out var accountId) ||
            !reader.TryReadBytes(out var key, 128) ||
            key.Length != SecretKeySizeBytes)
        {
            return false;
        }
        secret = new CrossPlayIdentitySecret(accountId, key);
        return true;
    }
}

public readonly record struct CrossPlayChallenge(
    ulong Nonce,
    long IssuedUtcTicks,
    string ServerId);

public sealed record CrossPlayAuthToken(
    CrossPlayAccountId AccountId,
    ulong ChallengeNonce,
    long IssuedUtcTicks,
    byte[] Signature)
{
    public const byte WireVersion = 1;
    public const int SignatureLengthBytes = 32;

    public byte[] ToBytes()
    {
        var writer = new PacketWriter(128);
        writer.WriteByte(WireVersion);
        writer.WriteString(AccountId.Format());
        writer.WriteUInt64(ChallengeNonce);
        writer.WriteInt64(IssuedUtcTicks);
        writer.WriteBytes(Signature);
        return writer.ToArray();
    }

    public static bool TryParse(ReadOnlySpan<byte> bytes, out CrossPlayAuthToken? token)
    {
        token = null;
        var reader = new PacketReader(bytes);
        if (!reader.TryReadByte(out var version) ||
            version != WireVersion ||
            !reader.TryReadString(out var accountText, 256) ||
            !CrossPlayAccountId.TryParse(accountText, out var accountId) ||
            !reader.TryReadUInt64(out var nonce) ||
            !reader.TryReadInt64(out var issuedTicks) ||
            !reader.TryReadBytes(out var signature, 64) ||
            signature.Length != SignatureLengthBytes)
        {
            return false;
        }
        token = new CrossPlayAuthToken(accountId, nonce, issuedTicks, signature);
        return true;
    }
}

public sealed record CrossPlayVerificationResult(
    bool IsValid,
    CrossPlayAccountId AccountId,
    string Detail);

public sealed class CrossPlayIdentityProvider
{
    public static readonly TimeSpan DefaultChallengeLifetime = TimeSpan.FromMinutes(2);

    private readonly object _gate = new();
    private readonly Dictionary<string, byte[]> _knownSecrets = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<ulong> _consumedNonces = new();

    public static CrossPlayIdentitySecret CreatePersistentIdentity(AccountPlatform platform, string? existingId = null)
    {
        var secretKey = new byte[CrossPlayIdentitySecret.SecretKeySizeBytes];
        RandomNumberGenerator.Fill(secretKey);

        string id;
        if (!string.IsNullOrWhiteSpace(existingId))
        {
            id = existingId.Trim();
        }
        else
        {
            var fingerprint = SHA256.HashData(secretKey);
            id = Convert.ToHexString(fingerprint.AsSpan(0, 8)).ToLowerInvariant();
        }

        var accountId = platform switch
        {
            AccountPlatform.Steam => new CrossPlayAccountId(AccountPlatform.Steam, id),
            AccountPlatform.Gog => CrossPlayAccountId.ForGog(id),
            _ => CrossPlayAccountId.ForLocal(id),
        };

        return new CrossPlayIdentitySecret(accountId, secretKey);
    }

    public static CrossPlayChallenge IssueChallenge(string serverId = "garden-server", long? utcTicks = null)
    {
        Span<byte> nonceBytes = stackalloc byte[8];
        RandomNumberGenerator.Fill(nonceBytes);
        var nonce = BinaryPrimitives.ReadUInt64LittleEndian(nonceBytes);
        if (nonce == 0UL)
        {
            nonce = 1UL;
        }
        var ticks = utcTicks ?? DateTime.UtcNow.Ticks;
        return new CrossPlayChallenge(nonce, ticks, string.IsNullOrWhiteSpace(serverId) ? "garden-server" : serverId.Trim());
    }

    public static CrossPlayAuthToken SignChallenge(CrossPlayIdentitySecret secret, CrossPlayChallenge challenge)
    {
        ArgumentNullException.ThrowIfNull(secret);
        if (secret.SecretKey is null || secret.SecretKey.Length != CrossPlayIdentitySecret.SecretKeySizeBytes)
        {
            throw new ArgumentException("Secret key must be 32 bytes.", nameof(secret));
        }
        var payload = BuildCanonicalPayload(secret.AccountId, challenge);
        var signature = HMACSHA256.HashData(secret.SecretKey, payload);
        return new CrossPlayAuthToken(secret.AccountId, challenge.Nonce, challenge.IssuedUtcTicks, signature);
    }

    public void RegisterSecret(CrossPlayIdentitySecret secret)
    {
        ArgumentNullException.ThrowIfNull(secret);
        RegisterSecret(secret.AccountId, secret.SecretKey);
    }

    public void RegisterSecret(CrossPlayAccountId accountId, ReadOnlySpan<byte> secretKey)
    {
        if (!accountId.IsValid || secretKey.Length != CrossPlayIdentitySecret.SecretKeySizeBytes)
        {
            throw new ArgumentException("Valid account ID and 32-byte secret key are required.");
        }
        lock (_gate)
        {
            _knownSecrets[accountId.Format()] = secretKey.ToArray();
        }
    }

    public bool TryGetRegisteredSecret(CrossPlayAccountId accountId, out byte[]? secretKey)
    {
        lock (_gate)
        {
            if (_knownSecrets.TryGetValue(accountId.Format(), out var found))
            {
                secretKey = found.ToArray();
                return true;
            }
            secretKey = null;
            return false;
        }
    }

    public CrossPlayVerificationResult VerifyToken(
        CrossPlayAuthToken token,
        CrossPlayChallenge expectedChallenge,
        ReadOnlySpan<byte> expectedSecretKey,
        TimeSpan? maxAge = null,
        long? nowUtcTicks = null,
        bool consumeNonce = true)
    {
        ArgumentNullException.ThrowIfNull(token);
        if (!token.AccountId.IsValid)
        {
            return new CrossPlayVerificationResult(false, CrossPlayAccountId.Empty, "Token account ID is invalid.");
        }
        if (expectedSecretKey.Length != CrossPlayIdentitySecret.SecretKeySizeBytes)
        {
            return new CrossPlayVerificationResult(false, token.AccountId, "Expected secret key length is invalid.");
        }
        if (token.Signature is null || token.Signature.Length != CrossPlayAuthToken.SignatureLengthBytes)
        {
            return new CrossPlayVerificationResult(false, token.AccountId, "Token signature length is invalid.");
        }
        if (token.ChallengeNonce != expectedChallenge.Nonce)
        {
            return new CrossPlayVerificationResult(false, token.AccountId, "Challenge nonce mismatch.");
        }
        if (token.IssuedUtcTicks != expectedChallenge.IssuedUtcTicks)
        {
            return new CrossPlayVerificationResult(false, token.AccountId, "Challenge timestamp mismatch.");
        }

        var lifetime = maxAge ?? DefaultChallengeLifetime;
        var currentTicks = nowUtcTicks ?? DateTime.UtcNow.Ticks;
        var ageTicks = currentTicks - expectedChallenge.IssuedUtcTicks;
        if (ageTicks < -TimeSpan.TicksPerMinute || ageTicks > lifetime.Ticks)
        {
            return new CrossPlayVerificationResult(false, token.AccountId, "Challenge has expired.");
        }

        lock (_gate)
        {
            if (_consumedNonces.Contains(token.ChallengeNonce))
            {
                return new CrossPlayVerificationResult(false, token.AccountId, "Challenge nonce has already been consumed.");
            }
        }

        var canonical = BuildCanonicalPayload(token.AccountId, expectedChallenge);
        var computed = HMACSHA256.HashData(expectedSecretKey, canonical);
        if (!CryptographicOperations.FixedTimeEquals(computed, token.Signature))
        {
            return new CrossPlayVerificationResult(false, token.AccountId, "HMAC-SHA256 signature verification failed.");
        }

        if (consumeNonce)
        {
            lock (_gate)
            {
                if (!_consumedNonces.Add(token.ChallengeNonce))
                {
                    return new CrossPlayVerificationResult(false, token.AccountId, "Challenge nonce replay detected.");
                }
            }
        }

        return new CrossPlayVerificationResult(true, token.AccountId, "Cross-play identity verified.");
    }

    public CrossPlayVerificationResult VerifyRegisteredToken(
        ReadOnlySpan<byte> tokenBytes,
        CrossPlayChallenge expectedChallenge,
        TimeSpan? maxAge = null,
        long? nowUtcTicks = null)
    {
        if (!CrossPlayAuthToken.TryParse(tokenBytes, out var token) || token is null)
        {
            return new CrossPlayVerificationResult(false, CrossPlayAccountId.Empty, "Auth token binary payload is malformed.");
        }
        byte[]? secretKey;
        lock (_gate)
        {
            _knownSecrets.TryGetValue(token.AccountId.Format(), out secretKey);
        }
        if (secretKey is null)
        {
            return new CrossPlayVerificationResult(false, token.AccountId, "Account secret is not registered on this server.");
        }
        return VerifyToken(token, expectedChallenge, secretKey, maxAge, nowUtcTicks);
    }

    private static byte[] BuildCanonicalPayload(CrossPlayAccountId accountId, CrossPlayChallenge challenge)
    {
        var text = string.Create(
            CultureInfo.InvariantCulture,
            $"ge-xplay-v1|{accountId.Format()}|{challenge.Nonce:X16}|{challenge.IssuedUtcTicks}|{challenge.ServerId}");
        return Encoding.UTF8.GetBytes(text);
    }
}
