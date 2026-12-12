namespace MatDrive.Hosting;

/// <summary>
/// The person of the request for MatDrive: the host's <see cref="IDriveHost.Actor"/>, or the person a WebDAV sign-in or a link named. The audit columns of
/// <see cref="MatDrive.Data.MatDriveDb"/> are stamped with <see cref="Id"/>.
/// </summary>
public sealed class CurrentPerson(IDriveHost host)
{
    /// <summary>Set where the host's actor is not the person (a WebDAV request signs in itself): the audit columns name them.</summary>
    public long? ActingId { get; set; }

    /// <summary>The actor of the host (null outside a request and for a visitor of a link).</summary>
    public DriveActor? Actor => host.Actor;

    public long? Id => ActingId ?? host.Actor?.PersonId;

    /// <summary>The id of the person; throws when there is none (only call it behind the host's sign-in).</summary>
    public long RequiredId => Id ?? throw new InvalidOperationException("No signed-in person.");

    public bool IsAdmin => host.Actor?.IsAdmin == true;

    public string DisplayName => host.Actor?.DisplayName ?? string.Empty;

    public string TimeZone => host.Actor?.TimeZone ?? "Europe/Berlin";
}
