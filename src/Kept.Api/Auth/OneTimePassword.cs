using System.Security.Cryptography;

namespace Kept.Api.Auth;

/// <summary>The password an admin hands a new person, or one whose password they reset: "kept-" and 16 random hex digits.</summary>
public static class OneTimePassword
{
    public static string New() => "kept-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));
}
