using System.Security.Cryptography;
using Kept.Core.Notifications;
using Kept.Core.Security;
using Kept.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kept.Api.Notifications;

/// <summary>The install's VAPID keys, decrypted once per process.</summary>
public sealed record VapidKeyPair(string PublicKey, string PrivateKey);

/// <summary>
/// Loads the install's VAPID key pair, generating it on first use. Two replicas racing to create it both insert with
/// ON CONFLICT DO NOTHING and then read back the one that won, so every replica signs with the same key.
/// </summary>
public sealed class VapidKeyStore(IServiceScopeFactory scopes, ISecretProtector protector)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private VapidKeyPair? _keys;

    public async Task<VapidKeyPair> GetAsync(CancellationToken ct)
    {
        if (_keys is { } cached)
        {
            return cached;
        }

        await _gate.WaitAsync(ct);
        try
        {
            if (_keys is { } again)
            {
                return again;
            }

            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<KeptDbContext>();
            var row = await db.VapidKeys.AsNoTracking().SingleOrDefaultAsync(ct);
            if (row is null)
            {
                var (publicKey, privateKey) = Generate();
                await db.Database.ExecuteSqlAsync(
                    $"INSERT INTO vapid_keys (id, public_key, private_key_ciphertext, created_at) VALUES ({VapidKeys.SingletonId}, {publicKey}, {protector.Protect(privateKey)}, {DateTimeOffset.UtcNow}) ON CONFLICT (id) DO NOTHING",
                    ct);
                row = await db.VapidKeys.AsNoTracking().SingleAsync(ct);
            }

            return _keys = new VapidKeyPair(row.PublicKey, protector.Unprotect(row.PrivateKeyCiphertext));
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>A fresh P-256 pair: the public key as the uncompressed point (0x04‖X‖Y), the private scalar d; both base64url.</summary>
    public static (string PublicKey, string PrivateKey) Generate()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var p = key.ExportParameters(includePrivateParameters: true);
        var point = new byte[65];
        point[0] = 0x04;
        p.Q.X!.CopyTo(point, 1);
        p.Q.Y!.CopyTo(point, 33);
        return (Base64Url(point), Base64Url(p.D!));
    }

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
