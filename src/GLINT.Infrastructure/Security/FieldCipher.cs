using System.Security.Cryptography;
using System.Text;

namespace GLINT.Infrastructure.Security;

/// <summary>
/// Encrypts individual text columns (names, notes) so a copied database file is unreadable on another account or PC.
/// Values carry a prefix, so plaintext written before encryption existed (or off-Windows, with no protector) still reads.
/// </summary>
public sealed class FieldCipher(ISecretProtector? protector)
{
    private const string Prefix = "dpapi:";
    internal const string Unreadable = "(unreadable on this account)";

    public static FieldCipher None { get; } = new(null);

    /// <summary>Empty strings stay empty: they are used as "nothing here" markers in queries.</summary>
    public string? Seal(string? value)
        => string.IsNullOrEmpty(value) || protector is null ? value : Prefix + Convert.ToBase64String(protector.Protect(Encoding.UTF8.GetBytes(value)));

    public string? Open(string? stored)
    {
        if (stored is null || !stored.StartsWith(Prefix, StringComparison.Ordinal)) return stored;
        if (protector is null) return Unreadable;
        try { return Encoding.UTF8.GetString(protector.Unprotect(Convert.FromBase64String(stored[Prefix.Length..]))); }
        catch (Exception ex) when (ex is CryptographicException or FormatException or PlatformNotSupportedException) { return Unreadable; }
    }
}
