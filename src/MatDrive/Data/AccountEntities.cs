namespace MatDrive.Data;

public enum UserRole
{
    Admin = 1,
    User = 2,
}

public sealed class User : SoftEntity
{
    /// <summary>The address to sign in with; unique, stored in lower case.</summary>
    public string Email { get; set; } = string.Empty;

    public string DisplayName { get; set; } = string.Empty;

    public string PasswordHash { get; set; } = string.Empty;

    public UserRole Role { get; set; } = UserRole.User;

    public bool IsActive { get; set; } = true;

    /// <summary>The IANA time zone dates are shown in.</summary>
    public string TimeZone { get; set; } = "Europe/Berlin";

    /// <summary>The language of the interface: en or de; empty = the language of the browser.</summary>
    public string Language { get; set; } = string.Empty;

    public int FailedLogins { get; set; }

    public DateTime? LockoutUntil { get; set; }

    public DateTime? LastLoginDate { get; set; }

    /// <summary>system, light or dark.</summary>
    public string Theme { get; set; } = "system";

    /// <summary>standard, paper, contrast or oled.</summary>
    public string Scheme { get; set; } = "standard";

    /// <summary>The person of MatIdentity (the claim <c>sub</c>) this account is linked with; null = a local account only.</summary>
    public string? ExternalSubject { get; set; }
}

/// <summary>A signed-in browser. The cookie carries the <see cref="Token"/>; the session lives in the database.</summary>
public sealed class UserSession : Entity
{
    public Guid Token { get; set; } = Guid.NewGuid();

    public long UserId { get; set; }

    public User? User { get; set; }

    public DateTime LastSeenDate { get; set; }

    public DateTime ExpiresDate { get; set; }

    public bool IsRevoked { get; set; }

    public string? UserAgent { get; set; }

    public string? IpAddress { get; set; }

    /// <summary>The ID token of a sign-in through MatIdentity (for the sign-out there); null for a local sign-in. A secret: never exported.</summary>
    public string? IdentityToken { get; set; }

    /// <summary>The session of MatIdentity (the claim <c>sid</c>) this session started with: the back-channel logout ends it by this.</summary>
    public string? IdentitySessionId { get; set; }
}

/// <summary>
/// A password for one device or program (WebDAV in the Explorer, Finder, a sync tool): it signs in only to WebDAV, never to the pages. Only a hash is kept; a person
/// who signs in through MatIdentity has no password of their own, so this is their way to WebDAV.
/// </summary>
public sealed class AppPassword : Entity
{
    public long UserId { get; set; }

    public User? User { get; set; }

    public string Name { get; set; } = string.Empty;

    /// <summary>SHA-256 of the password (hex).</summary>
    public string Hash { get; set; } = string.Empty;

    /// <summary>The first characters, to recognise it in the list.</summary>
    public string Prefix { get; set; } = string.Empty;

    public DateTime? LastUsedDate { get; set; }
}

/// <summary>The few settings of the whole installation (one row, Id 1).</summary>
public sealed class SystemSetting : Entity
{
    /// <summary>Whether anyone may create an account (the first account of an installation can always sign up and becomes the administrator).</summary>
    public bool RegistrationOpen { get; set; }

    /// <summary>The address the app is reached at from outside (links in mails and of shared links); empty = the address of the request.</summary>
    public string? PublicUrl { get; set; }

    // The office editor before the bindings of MatPlatform 2.0 (the old page Integrations): on/off, its addresses and its key. Read once at the start and moved
    // into the binding office.edit entered by hand (OfficeService.MoveOldSettingsAsync), then cleared; the columns go in a later release.

    /// <summary>Old (before the bindings): the integration was switched on.</summary>
    public bool OfficeEnabled { get; set; }

    /// <summary>Old (before the bindings): the address of MatOffice for the browser.</summary>
    public string? OfficeUrl { get; set; }

    /// <summary>Old (before the bindings): where MatDrive reached MatOffice.</summary>
    public string? OfficeInternalUrl { get; set; }

    /// <summary>Old (before the bindings): the key MatOffice made for MatDrive, encrypted (DataProtection).</summary>
    public string? OfficeKeyProtected { get; set; }

    /// <summary>
    /// The address under which other apps (the office editor) reach this MatDrive to read and write files, e.g. inside Docker; empty = the public address.
    /// <c>MAT_INTERNAL_URL</c> wins over it.
    /// </summary>
    public string? DriveUrlForOffice { get; set; }
}
