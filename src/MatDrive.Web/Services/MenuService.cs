using MatDrive.Data;
using MatDrive.Hosting;
using MatDrive.Services.Files;
using MatDrive.Services.Locations;
using MatDrive.Services.Office;
using Microsoft.EntityFrameworkCore;

namespace MatDrive.Services;

/// <summary>What the menu shows: the drive of the person, the shared drives, the storage locations, the space used, what "New" can make.</summary>
public sealed class MenuModel
{
    public long MyDriveId { get; init; }

    public IReadOnlyList<(long Id, string Name, string? Colour)> SharedDrives { get; init; } = [];

    public IReadOnlyList<(long Id, string Name, LocationKind Kind)> Locations { get; init; } = [];

    public DriveUsage Usage { get; init; } = new(0, null);

    public IReadOnlyList<OfficeKind> OfficeKinds { get; init; } = [];

    /// <summary>The apps of the host that make new files (MatCloud: "Neues Dokument" …), <see cref="Hosting.IFileOpeners.CreatorsAsync"/>.</summary>
    public IReadOnlyList<Hosting.FileCreator> Creators { get; init; } = [];

    public int Trash { get; init; }

    /// <summary>The command of a new document of the office editor (the menus of a shell, data-app-command): <c>new-office-&lt;kind&gt;</c>, the kind in the characters a command may have.</summary>
    public static string OfficeCommand(string kind) => "new-office-" + System.Text.RegularExpressions.Regex.Replace(kind.ToLowerInvariant(), "[^a-z0-9-]", "-");
}

/// <summary>The menu of the person in MatDrive (one per request): their drive, the shared drives, the storage locations, the space, the trash, what "New" makes.</summary>
public sealed class MenuService(MatDriveDb db, CurrentPerson me, Hosting.IOfficeBindings bindings, Hosting.IFileOpeners openers)
{
    private MenuModel? _model;

    public async Task<MenuModel> GetAsync()
    {
        if (_model is not null)
        {
            return _model;
        }

        var userId = me.RequiredId;
        var mine = await DriveService.MyDriveAsync(db, userId);
        var shared = await DriveService.SharedDrivesAsync(db, userId);
        var trash = await db.Nodes.CountAsync(n => n.DriveId == mine.Id && n.TrashedDate != null);
        _model = new MenuModel
        {
            MyDriveId = mine.Id,
            SharedDrives = shared.Select(d => (d.Id, d.Name, d.Colour)).ToList(),
            Locations = await LocationAccess.ListForMenuAsync(db, userId),
            Usage = await DriveService.UsageAsync(db, mine),
            OfficeKinds = await OfficeService.ActiveKindsAsync(db, bindings),
            Creators = await openers.CreatorsAsync(),
            Trash = trash,
        };
        return _model;
    }
}
