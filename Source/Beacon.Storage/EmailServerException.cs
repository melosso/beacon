namespace Beacon.Storage;

/// <summary>The email provider is unreachable or refuses the account. The recipient is not the cause.</summary>
public sealed class EmailServerException(string code, Exception inner) : Exception(code, inner)
{
    /// <summary>Error type or status code. Excludes the server response, which can contain an email address.</summary>
    public string Code { get; } = code;
}
