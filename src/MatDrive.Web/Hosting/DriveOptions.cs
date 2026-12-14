namespace MatDrive.Hosting;

/// <summary>
/// Where MatDrive lives in its host and what of it the host offers (a singleton the host fills in <see cref="MatDriveWeb.AddMatDriveWeb"/>). The standalone MatDrive
/// keeps every default; MatCloud's adapter sets its base path, the folder of its files and switches off what MatCloud does not carry.
/// </summary>
public sealed class DriveOptions
{
    private string _prefix = string.Empty;

    /// <summary>
    /// The path MatDrive's pages, endpoints and scripts live under, without a slash at the end: empty in the standalone MatDrive (<c>/drive/folder/1</c>), <c>/Drive</c>
    /// in MatCloud (<c>/Drive/drive/folder/1</c>). Pages write their links as <c>@Where.Prefix/drive/…</c>, scripts read it from <c>data-matdrive-base</c>.
    /// </summary>
    public string Prefix
    {
        get => _prefix;
        set => _prefix = string.IsNullOrWhiteSpace(value) || value == "/" ? string.Empty : "/" + value.Trim().Trim('/');
    }

    /// <summary>The folder of MatDrive's bytes: the versions of the files (<c>files/ab/cd/&lt;blob&gt;</c>) and the temporary files (<c>temp/</c>).</summary>
    public string FilesDirectory { get; set; } = "/data";

    /// <summary>The host's data folder, which a storage location may never reach into (<c>/data</c>).</summary>
    public string DataDirectory { get; set; } = "/data";

    /// <summary>The folder below which local storage locations must lie (the bind mounts of the NAS, <c>/storage</c>).</summary>
    public string StorageRoot { get; set; } = "/storage";

    /// <summary>The storage locations (local folders, SMB, SFTP, FTP, WebDAV) with their pages and administration.</summary>
    public bool Locations { get; set; } = true;

    /// <summary>
    /// How old a change must be before the cursor of the feed of the API for apps passes it (<c>AppChanges</c>): transactions commit out of order, so a younger change
    /// is delivered but delivered again next time. 5 seconds.
    /// </summary>
    public TimeSpan ChangeSettle { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>The address of a path of MatDrive in this host (<c>/files/1/content</c> → <c>/Drive/files/1/content</c>).</summary>
    public string At(string path) => _prefix + (path.StartsWith('/') ? path : "/" + path);

    /// <summary>The base path as the scripts read it (always with a slash at the end): <c>/</c> or <c>/Drive/</c>.</summary>
    public string Base => _prefix + "/";
}
