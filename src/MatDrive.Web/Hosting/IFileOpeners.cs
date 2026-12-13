namespace MatDrive.Hosting;

/// <summary>An app of the host that opens a kind of file ("Texte" of MatCloud's office module).</summary>
/// <param name="Id">The host's id of it (handed back to <see cref="IFileOpeners.OpenUrlAsync"/>).</param>
/// <param name="Label">What the person reads: "Öffnen in Texte".</param>
/// <param name="Icon">An icon of the sprite, or null.</param>
/// <param name="Rank">Above 0 a click on the file opens it there instead of MatDrive's preview; 0 only offers it in the menu.</param>
public sealed record FileOpener(string Id, string Label, string? Icon, int Rank);

/// <summary>
/// The apps of the host that open MatDrive's files in the browser (MatCloud: the file handlers of its other modules, MatCloud docs/OFFICE-IN-MATCLOUD.md). A host
/// without any registers <see cref="NoOpeners"/> (the standalone MatDrive: its office editor comes through <see cref="IOfficeBindings"/>).
/// </summary>
public interface IFileOpeners
{
    /// <summary>The apps that open a file of this name, the one a click takes first.</summary>
    Task<IReadOnlyList<FileOpener>> ForAsync(string fileName, CancellationToken ct = default);

    /// <summary>The address that opens the file in the app (<paramref name="openerId"/>, or the first one), or null when none opens it.</summary>
    Task<string?> OpenUrlAsync(long nodeId, string fileName, string? openerId, CancellationToken ct = default);
}

/// <summary>A host without apps that open MatDrive's files.</summary>
public sealed class NoOpeners : IFileOpeners
{
    public Task<IReadOnlyList<FileOpener>> ForAsync(string fileName, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<FileOpener>>([]);

    public Task<string?> OpenUrlAsync(long nodeId, string fileName, string? openerId, CancellationToken ct = default) => Task.FromResult<string?>(null);
}
