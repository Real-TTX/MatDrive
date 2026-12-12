namespace MatDrive.Services.WebDav;

/// <summary>The person of a WebDAV request.</summary>
public sealed record DavUser(long Id, string Email, DateTime Created);

public enum DavSignIn
{
    Ok,

    /// <summary>No credentials (the first request of most clients): 401 with the challenge.</summary>
    Missing,

    /// <summary>Wrong credentials: 401.</summary>
    Failed,

    /// <summary>Too many failed attempts from this address: 429.</summary>
    Throttled,
}

/// <summary>
/// The sign-in of a WebDAV client (HTTP Basic): the host decides who may sign in with what (the standalone MatDrive: the address and an app password, or the password
/// of a local account). A host that registers none offers no WebDAV (<see cref="Hosting.MatDriveWeb.MapMatDriveWebDav"/>).
/// </summary>
public interface IDavSignIn
{
    /// <summary>Checks the header <c>Authorization</c> of a request from <paramref name="address"/>.</summary>
    Task<(DavSignIn Result, DavUser? User)> SignInAsync(string? authorization, string? address, CancellationToken ct = default);
}
