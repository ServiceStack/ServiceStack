#nullable enable

namespace ServiceStack.Auth;

public static class ApiKeyUtils
{
    public const int MaxApiKeyLength = 256;

    /// <summary>
    /// Whether the API Key is well-formed: 1 to 256 printable ASCII characters
    /// </summary>
    public static bool IsValidApiKey(string? apiKey)
    {
        if (string.IsNullOrEmpty(apiKey) || apiKey!.Length > MaxApiKeyLength)
            return false;

        foreach (var c in apiKey)
        {
            if (c is < ' ' or > '~')
                return false;
        }
        return true;
    }
}
