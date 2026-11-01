using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using GLINT.Core.Settings;

namespace GLINT.Infrastructure.Security;

/// <summary>Encrypts/decrypts secret bytes. Abstracted so storage logic is testable off-Windows.</summary>
public interface ISecretProtector
{
    byte[] Protect(byte[] plaintext);
    byte[] Unprotect(byte[] ciphertext);
}

/// <summary>
/// Windows DPAPI, CurrentUser scope: ciphertext is only decryptable by the same Windows account on the same machine.
/// Keys are therefore never stored in plaintext, in source control, or in settings.json.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class DpapiSecretProtector : ISecretProtector
{
    private static readonly byte[] Entropy = "GLINT.secrets.v1"u8.ToArray();
    public byte[] Protect(byte[] plaintext) => ProtectedData.Protect(plaintext, Entropy, DataProtectionScope.CurrentUser);
    public byte[] Unprotect(byte[] ciphertext) => ProtectedData.Unprotect(ciphertext, Entropy, DataProtectionScope.CurrentUser);
}

/// <summary>Used off-Windows: refuses to persist secrets rather than storing them insecurely. GEMINI_API_KEY still works.</summary>
public sealed class UnavailableSecretProtector : ISecretProtector
{
    private const string Reason = "Encrypted secret storage is only available on Windows. Use the GEMINI_API_KEY environment variable.";
    public byte[] Protect(byte[] plaintext) => throw new PlatformNotSupportedException(Reason);
    public byte[] Unprotect(byte[] ciphertext) => throw new PlatformNotSupportedException(Reason);
}

public sealed class ProtectedFileSecretStore(string directory, ISecretProtector protector) : ISecretStore
{
    public async Task<string?> GetAsync(string name, CancellationToken ct = default)
    {
        var path = PathFor(name);
        if (!File.Exists(path)) return null;
        var cipher = await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
        try { return Encoding.UTF8.GetString(protector.Unprotect(cipher)); }
        catch (CryptographicException) { return null; } // Written by another user/machine: treat as absent, user re-enters it.
    }

    public async Task SetAsync(string name, string value, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        var path = PathFor(name);
        Directory.CreateDirectory(directory);
        var tmp = path + ".tmp";
        await File.WriteAllBytesAsync(tmp, protector.Protect(Encoding.UTF8.GetBytes(value.Trim())), ct).ConfigureAwait(false);
        File.Move(tmp, path, overwrite: true);
    }

    public Task DeleteAsync(string name, CancellationToken ct = default)
    {
        File.Delete(PathFor(name));
        return Task.CompletedTask;
    }

    private string PathFor(string name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > 64 || !name.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-'))
            throw new ArgumentException("Secret names must be lowercase letters, digits or '-'.", nameof(name));
        return Path.Combine(directory, name + ".secret");
    }
}
