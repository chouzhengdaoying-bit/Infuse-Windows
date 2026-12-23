using System.Security.Cryptography;
namespace Luma.Infrastructure;
public static class Passcode
{
    public static string Create(string password){var salt=RandomNumberGenerator.GetBytes(24);var hash=Rfc2898DeriveBytes.Pbkdf2(password,salt,210000,HashAlgorithmName.SHA256,32);return "1:"+Convert.ToBase64String(salt)+":"+Convert.ToBase64String(hash);}
    public static bool Verify(string password,string secret)
    {try{var parts=secret.Split(':');if(parts.Length!=3||parts[0]!="1")return false;var salt=Convert.FromBase64String(parts[1]);var expected=Convert.FromBase64String(parts[2]);if(salt.Length!=24||expected.Length!=32)return false;return CryptographicOperations.FixedTimeEquals(expected,Rfc2898DeriveBytes.Pbkdf2(password,salt,210000,HashAlgorithmName.SHA256,32));}catch(FormatException){return false;}}
}
