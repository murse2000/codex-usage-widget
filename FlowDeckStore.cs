using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace CodexUsageWidget;

internal sealed class DeckIdentity : IDisposable
{
    internal DeckIdentity(X509Certificate2 certificate)
    {
        Certificate = certificate;
        Fingerprint = Convert.ToHexString(SHA256.HashData(certificate.RawData)).ToLowerInvariant();
    }

    internal X509Certificate2 Certificate { get; }
    internal string Fingerprint { get; }

    public void Dispose() => Certificate.Dispose();
}

/// <summary>
/// Flow Deck 전용 데이터 폴더. 인증서 개인키와 연결 토큰은 DPAPI로 보호한 파일에만 저장한다.
/// </summary>
internal sealed class FlowDeckStore
{
    private const string PfxPassword = "CodexUsageWidget.FlowDeck.Pfx";
    private readonly object gate = new();

    internal FlowDeckStore(string? directory = null)
    {
        DirectoryPath = Path.GetFullPath(directory ?? Path.Combine(AppPaths.DataDirectory, "flowdeck"));
    }

    internal string DirectoryPath { get; }
    internal string IdentityPath => Path.Combine(DirectoryPath, "identity.pfx.protected");
    internal string TokenPath => Path.Combine(DirectoryPath, "token.protected");
    internal string TokenRevokedMarkerPath => Path.Combine(DirectoryPath, "token.revoked");
    internal bool WasTokenRevoked => File.Exists(TokenRevokedMarkerPath);

    internal DeckIdentity LoadOrCreateIdentity()
    {
        lock (gate)
        {
            Directory.CreateDirectory(DirectoryPath);
            try
            {
                if (File.Exists(IdentityPath) && TryLoadIdentity(out var existing) && existing is not null)
                    return existing;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException)
            {
            }
            return CreateIdentity();
        }
    }

    internal DeckIdentity RegenerateIdentity()
    {
        lock (gate)
        {
            Directory.CreateDirectory(DirectoryPath);
            return CreateIdentity();
        }
    }

    private DeckIdentity CreateIdentity()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=Flow Deck", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, false));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        var now = DateTimeOffset.UtcNow;
        using var created = request.CreateSelfSigned(now.AddDays(-1), now.AddYears(5));
        var pfx = created.Export(X509ContentType.Pfx, PfxPassword);
        var protectedBytes = SecretStore.Protect(Convert.ToBase64String(pfx));
        if (protectedBytes is null) throw new CryptographicException("인증서를 보호하지 못했습니다.");
        WriteAtomic(IdentityPath, protectedBytes);
        return new DeckIdentity(Import(pfx));
    }

    private bool TryLoadIdentity(out DeckIdentity? identity)
    {
        identity = null;
        var protectedText = File.ReadAllText(IdentityPath, Encoding.UTF8);
        var pfx64 = SecretStore.Unprotect(protectedText);
        if (string.IsNullOrWhiteSpace(pfx64)) return false;
        var pfx = Convert.FromBase64String(pfx64);
        var certificate = Import(pfx);
        if (!certificate.HasPrivateKey || certificate.NotAfter <= DateTime.UtcNow
            || certificate.NotBefore > DateTime.UtcNow.AddDays(1))
        {
            certificate.Dispose();
            return false;
        }
        identity = new DeckIdentity(certificate);
        return true;
    }

    private static X509Certificate2 Import(byte[] pfx)
    {
        // Windows SChannel은 임시(ephemeral) 키를 TLS 서버 인증서로 받지 않으므로 사용자 키 저장소를 거친다.
        var certificate = new X509Certificate2(pfx, PfxPassword, X509KeyStorageFlags.Exportable | X509KeyStorageFlags.UserKeySet);
        if (!certificate.HasPrivateKey) throw new CryptographicException("개인키가 없습니다.");
        return certificate;
    }

    internal string? LoadToken()
    {
        lock (gate)
        {
            try
            {
                if (!File.Exists(TokenPath)) return null;
                var token = SecretStore.Unprotect(File.ReadAllText(TokenPath, Encoding.UTF8));
                return IsToken(token) ? token : null;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
    }

    internal string IssueToken()
    {
        lock (gate)
        {
            Directory.CreateDirectory(DirectoryPath);
            var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
            var protectedToken = SecretStore.Protect(token);
            if (protectedToken is null) throw new CryptographicException("토큰을 보호하지 못했습니다.");
            WriteAtomic(TokenPath, protectedToken);
            try { if (File.Exists(TokenRevokedMarkerPath)) File.Delete(TokenRevokedMarkerPath); } catch { }
            return token;
        }
    }

    internal void RevokeToken()
    {
        lock (gate)
        {
            try { if (File.Exists(TokenPath)) File.Delete(TokenPath); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            try
            {
                Directory.CreateDirectory(DirectoryPath);
                WriteAtomic(TokenRevokedMarkerPath, "revoked");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    internal static bool IsToken(string? token)
    {
        if (token is null || token.Length is < 16 or > 128) return false;
        foreach (var c in token)
        {
            if (!(char.IsAsciiLetterOrDigit(c) || c is '_' or '-')) return false;
        }
        return true;
    }

    internal static void WriteAtomic(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, content, new UTF8Encoding(false));
        File.Move(temp, path, true);
    }

    internal static bool FixedTimeEquals(string? left, string? right)
    {
        if (left is null || right is null) return false;
        var a = Encoding.UTF8.GetBytes(left);
        var b = Encoding.UTF8.GetBytes(right);
        return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
    }
}
