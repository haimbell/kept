using Kept.Core.Security;
using Microsoft.AspNetCore.DataProtection;

namespace Kept.Infrastructure.Security;

/// <summary>Secrets at rest via ASP.NET Data Protection; the key ring lives in Postgres.</summary>
public sealed class DataProtectionSecretProtector(IDataProtectionProvider provider) : ISecretProtector
{
    private readonly IDataProtector _protector = provider.CreateProtector("Kept.Secrets.v1");

    public string Protect(string plaintext) => _protector.Protect(plaintext);

    public string Unprotect(string ciphertext) => _protector.Unprotect(ciphertext);
}
