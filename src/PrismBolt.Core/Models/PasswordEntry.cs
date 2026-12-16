namespace PrismBolt.Core.Models;

/// <summary>
/// One stored login. Passwords live only in the SQLCipher vault database; this model is
/// shared by the repository, the Google CSV importer, and the vault UI.
/// </summary>
public sealed class PasswordEntry
{
    public long Id { get; set; }
    public string Origin { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Username { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
    public string Notes { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    public string DisplayTitle =>
        !string.IsNullOrWhiteSpace(Title)
            ? Title
            : !string.IsNullOrWhiteSpace(Origin)
                ? Origin
                : Url;
}
