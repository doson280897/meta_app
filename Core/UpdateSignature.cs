using System.Security.Cryptography;
using System.Text;

namespace Tooliko.Core;

/// <summary>
/// Versions are signed on a PC of the developer with sign.ps1. The key never leaves that PC, so somebody who gets into the GitHub account
/// can publish a file, but this app doesn't install it. The list of tools is signed in the same way.
/// </summary>
public static class UpdateSignature
{
    /// <summary>The public half of the key of each PC that may sign, made with "sign.ps1 -NewKey".</summary>
    internal static readonly string[] Keys =
    [
        "yE/hjrI+6ePbV30YH/6n5ft8Bm6W561OcGRnJJPuORxZpbvjUUqr8lcDilk/kxhypx1SN4heGdFWHrQ3k0KYzg==",
    ];

    /// <summary>The signature covers the number too. Otherwise an old version with a known problem could be offered as a new one.</summary>
    private static string TextOf(Version version, long size, string sha256) => $"Tooliko {version}\nTooliko.exe {size} bytes\nsha256 {sha256.ToLowerInvariant()}\n";

    public static bool IsValid(Version version, long size, string sha256, string signature) => IsValid(version, size, sha256, signature, Keys);

    internal static bool IsValid(Version version, long size, string sha256, string signature, IEnumerable<string> keys) => IsSigned(Encoding.UTF8.GetBytes(TextOf(version, size, sha256)), signature, keys);

    internal static bool IsSigned(byte[] text, string signature, IEnumerable<string> keys)
    {
        try
        {
            var signed = Convert.FromBase64String(signature.Trim());
            return keys.Any(key =>
            {
                var point = Convert.FromBase64String(key);
                using var known = ECDsa.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new() { X = point[..32], Y = point[32..] } });
                return known.VerifyData(text, signed, HashAlgorithmName.SHA256);
            });
        }
        catch (Exception e) when (e is FormatException or CryptographicException) { return false; }
    }
}
