using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace Apex.SolePOS.Infrastructure.Environment;

/// <summary>
/// Remembers the last username on this computer for the current Windows user ("Remember my username"), in
/// <c>%LOCALAPPDATA%\ApexSolePOS\sign-in.json</c>. Only the username is stored: never a password, PIN or token.
/// </summary>
public sealed class LoginPreferencesStore(string filePath, ILogger<LoginPreferencesStore> logger)
{
    private const int MaxUsernameLength = 64;

    public static string DefaultFilePath { get; } = Path.Combine(
        System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData), AppPaths.DefaultFolderName, "sign-in.json");

    public string FilePath { get; } = filePath;

    /// <summary>The remembered username, or null. A damaged or unreadable file is ignored.</summary>
    public string? GetRememberedUsername()
    {
        try
        {
            if (!File.Exists(FilePath))
            {
                return null;
            }

            var data = JsonSerializer.Deserialize<StoredPreferences>(File.ReadAllText(FilePath));
            var username = data?.RememberedUsername?.Trim();
            return string.IsNullOrEmpty(username) || username.Length > MaxUsernameLength ? null : username;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            logger.LogWarning(ex, "Could not read the remembered username");
            return null;
        }
    }

    /// <summary>Remembers <paramref name="username"/>, or forgets the remembered one when it is null.</summary>
    public void SetRememberedUsername(string? username)
    {
        try
        {
            var value = string.IsNullOrWhiteSpace(username) ? null : username.Trim();
            if (value is null)
            {
                if (File.Exists(FilePath))
                {
                    File.Delete(FilePath);
                }

                return;
            }

            if (value.Length > MaxUsernameLength)
            {
                return;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(new StoredPreferences(value)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Remembering the username is a convenience; failing to save it must not stop the sign-in.
            logger.LogWarning(ex, "Could not save the remembered username");
        }
    }

    private sealed record StoredPreferences(string? RememberedUsername);
}
