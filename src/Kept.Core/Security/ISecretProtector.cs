namespace Kept.Core.Security;

/// <summary>
/// Encrypts secrets (connector credentials, AI keys, webhook secrets) for storage. The Infrastructure
/// implementation uses ASP.NET Data Protection with its key ring in Postgres.
/// </summary>
public interface ISecretProtector
{
    string Protect(string plaintext);
    string Unprotect(string ciphertext);
}
