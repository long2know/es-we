namespace EsWe.Service;

// Preserve Unix milliseconds and JSON text verbatim until the API projects them.
public abstract class LibraryRow
{
    public long CreatedAt { get; set; }
    public required string Id { get; set; }
    public int Status { get; set; } = 1;
    public long UpdatedAt { get; set; }
}

public sealed class UserRow : LibraryRow
{
    public int LibraryMode { get; set; }
    public string? PasswordHash { get; set; }
    public string? RegistrationIp { get; set; }
    public string? RegistrationUserAgent { get; set; }
    public required string Username { get; set; }
}

public sealed class SessionRow : LibraryRow
{
    public long ExpiresAt { get; set; }
    public string? Ip { get; set; }
    public long LastActivityAt { get; set; }
    public required string Token { get; set; }
    public string? UserAgent { get; set; }
    public required string UserId { get; set; }
    public string AuthenticationMethod { get; set; } = "password";
}

public sealed class OidcIdentityRow : LibraryRow
{
    public required string Issuer { get; set; }
    public required string Subject { get; set; }
    public required string UserId { get; set; }
}

public sealed class RomRow : LibraryRow
{
    public required string FileName { get; set; }
    public string? GameBoxartFileIds { get; set; }
    public string? GameDescription { get; set; }
    public string? GameDeveloper { get; set; }
    public string? GameGenres { get; set; }
    public string? GameName { get; set; }
    public long? GamePlayers { get; set; }
    public string? GamePublisher { get; set; }
    public long? GameRating { get; set; }
    public long? GameReleaseDate { get; set; }
    public long? GameReleaseYear { get; set; }
    public string? GameThumbnailFileIds { get; set; }
    public long? LaunchboxGameId { get; set; }
    public string? LibretroGameId { get; set; }
    public required string Platform { get; set; }
    public string? RawGameMetadata { get; set; }
    public required string FileId { get; set; }
    public string? UserId { get; set; }
    public string? MountedSource { get; set; }
}

public sealed class StateRow : LibraryRow
{
    public required string Core { get; set; }
    public required string Platform { get; set; }
    public required string RomId { get; set; }
    public required string ThumbnailFileId { get; set; }
    public required string Type { get; set; }
    public required string FileId { get; set; }
    public required string UserId { get; set; }
    public string? Playlist { get; set; }
}

public sealed class InGameSaveRow
{
    public required string Core { get; set; }
    public required string Data { get; set; }
    public required string RomId { get; set; }
    public required string Source { get; set; }
    public required string UserId { get; set; }
    public required string Version { get; set; }
}

public sealed class LaunchRecordRow : LibraryRow
{
    public required string Core { get; set; }
    public required string Platform { get; set; }
    public required string RomId { get; set; }
    public required string UserId { get; set; }
}

public sealed class UserPreferenceRow : LibraryRow
{
    public string? Emulator { get; set; }
    public string? Input { get; set; }
    public string? Ui { get; set; }
    public string? User { get; set; }
    public required string UserId { get; set; }
}

public sealed class RomCorePreferenceRow : LibraryRow
{
    public required string Core { get; set; }
    public required string RomId { get; set; }
    public required string UserId { get; set; }
}

public sealed class FavoriteRow : LibraryRow
{
    public required string RomId { get; set; }
    public required string UserId { get; set; }
}

public sealed class GameCollectionRow : LibraryRow
{
    public required string Name { get; set; }
    public required string NameKey { get; set; }
    public required string UserId { get; set; }
}

public sealed class GameCollectionRomRow
{
    public required string CollectionId { get; set; }
    public required string RomId { get; set; }
}

public sealed class MountedLibrarySettingRow
{
    public long Id { get; set; }
    public bool AutomaticMetadata { get; set; }
    public int ScanIntervalSeconds { get; set; }
    public long UpdatedAt { get; set; }
}

public sealed class DrizzleMigrationRow
{
    public long? Id { get; set; }
    public required string Hash { get; set; }
    public long? CreatedAt { get; set; }
}
