using System.Text.RegularExpressions;

namespace SystemPulsePro.Core.Security;

/// <summary>
/// Scrubs sensitive local paths, usernames, credentials/tokens, and hardware serial numbers
/// from user-facing error dialogs and diagnostic logs.
/// </summary>
public static partial class SensitiveTextSanitizer
{
    public static string Sanitize(string? input, string? currentUserName = null, string? machineName = null)
    {
        if (string.IsNullOrWhiteSpace(input))
            return string.Empty;

        string text = input;

        // 1. Redact Windows user profile paths (C:\Users\<name>\... or /Users/<name>/...)
        text = UserProfilePathRegex().Replace(text, "$1<redacted>");

        // 2. Redact explicit current username & machine name if provided
        string user = currentUserName ?? Environment.UserName;
        if (!string.IsNullOrWhiteSpace(user) && user.Length >= 3)
        {
            text = Regex.Replace(text, $@"\b{Regex.Escape(user)}\b", "<user>", RegexOptions.IgnoreCase);
        }

        string host = machineName ?? Environment.MachineName;
        if (!string.IsNullOrWhiteSpace(host) && host.Length >= 3)
        {
            text = Regex.Replace(text, $@"\b{Regex.Escape(host)}\b", "<host>", RegexOptions.IgnoreCase);
        }

        // 3. Redact Bearer/Authorization/GitHub/API tokens
        text = TokenRegex().Replace(text, "$1<redacted-token>");

        // 4. Redact SerialNumber= / S/N: values
        text = SerialRegex().Replace(text, "$1<redacted-serial>");

        return text;
    }

    public static (string UserSummary, string SanitizedDetails) FormatException(Exception ex)
    {
        ArgumentNullException.ThrowIfNull(ex);
        string safeMessage = Sanitize(ex.Message);
        string summary = $"{ex.GetType().Name}: {safeMessage}";
        string details = Sanitize(ex.ToString());
        return (summary, details);
    }

    [GeneratedRegex(@"([A-Za-z]:\\Users\\|/Users/)[^\\/\s""']+", RegexOptions.IgnoreCase)]
    private static partial Regex UserProfilePathRegex();

    [GeneratedRegex(@"(Bearer\s+|token[=:]\s*|ghp_|github_pat_|apikey[=:]\s*)([A-Za-z0-9_\-\.]{8,})", RegexOptions.IgnoreCase)]
    private static partial Regex TokenRegex();

    [GeneratedRegex(@"(SerialNumber[=:]\s*|Serial[=:]\s*|S/N[=:]\s*)([A-Za-z0-9\-_]{5,})", RegexOptions.IgnoreCase)]
    private static partial Regex SerialRegex();
}
