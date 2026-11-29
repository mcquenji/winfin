using Windows.Security.Credentials;

namespace Winfin.Core;

/// <summary>Stores tokens/API keys in the Windows Credential Locker (encrypted per user).</summary>
public static class Secrets
{
    private const string Resource = "Winfin";

    public const string JimakuKey = "jimaku-api-key";
    public const string OpenSubtitlesKey = "opensubtitles-api-key";
    public const string OpenSubtitlesPassword = "opensubtitles-password";
    public const string SubDlKey = "subdl-api-key";
    public static string JellyfinToken(string serverId, string userId) => $"jellyfin:{serverId}:{userId}";

    public static string? Get(string key)
    {
        try
        {
            var vault = new PasswordVault();
            var cred = vault.Retrieve(Resource, key);
            cred.RetrievePassword();
            return string.IsNullOrEmpty(cred.Password) ? null : cred.Password;
        }
        catch { return null; }
    }

    public static void Set(string key, string? value)
    {
        var vault = new PasswordVault();
        try { vault.Remove(vault.Retrieve(Resource, key)); } catch { }
        if (!string.IsNullOrEmpty(value)) vault.Add(new PasswordCredential(Resource, key, value));
    }
}
