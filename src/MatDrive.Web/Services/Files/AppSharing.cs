using MatDrive.Api;
using MatDrive.Data;
using MatDrive.Hosting;
using MatDrive.Localization;
using Microsoft.EntityFrameworkCore;

namespace MatDrive.Services.Files;

/// <summary>Where the addresses of the browser start: the public address of the host and MatDrive's base path in it (the endpoints know them, the business layer builds the addresses).</summary>
public sealed record AppWeb(string Origin, DriveOptions Where)
{
    /// <summary>The item in the browser: a folder in the explorer, a file on its page (also from the trash), a folder in the trash in the trash.</summary>
    public string Item(long id, bool folder, bool trashed) => ShareService.WebAddress(Origin, Where, id, folder, trashed && folder);

    public string Link(Guid token) => ShareService.LinkAddress(Origin, Where, token);
}

/// <summary>
/// The business layer of sharing in the API for apps (<see cref="AppApi.Shares"/>, MatCloud contract 1.34.0): the links and the people of an item of the person's own drive,
/// on top of <see cref="ShareService"/> (the same rules as the browser: <see cref="DriveAccess"/> decides, only who may share changes anything, an item that is not the
/// person's answers 404). The host decides which apps reach it (MatCloud: MatDrive's own devices, not its guests).
/// </summary>
public static class AppSharing
{
    public static async Task<AppOutcome<Api.AppShares>> SharesAsync(MatDriveDb db, Actor actor, long id, AppWeb web, CancellationToken ct = default)
    {
        if (await OwnAsync(db, actor, id, ct) is not { } access)
        {
            return AppOutcome<Api.AppShares>.Missing();
        }

        var links = await db.ShareLinks.AsNoTracking().Where(l => l.NodeId == id).OrderByDescending(l => l.CreateDate).ThenByDescending(l => l.Id).ToListAsync(ct);
        var people = await db.NodeShares.AsNoTracking().Where(s => s.NodeId == id)
            .Select(s => new { s.Id, s.Person!.Email, s.Person.DisplayName, s.Role, s.CreateDate }).ToListAsync(ct);
        return AppOutcome<Api.AppShares>.Success(new Api.AppShares(
            web.Item(id, access.Node.Kind == NodeKind.Folder, false),
            [.. links.Select(l => LinkOf(l, web))],
            [.. people.OrderBy(p => p.DisplayName, StringComparer.CurrentCultureIgnoreCase).Select(p => new AppSharePerson(p.Id, p.Email, p.DisplayName, RoleOf(p.Role), Utc(p.CreateDate)))],
            access.CanShare));
    }

    // ---- links ------------------------------------------------------------------------------------------------------------------

    /// <summary>A new link (<paramref name="linkId"/> null) or the whole state of a link.</summary>
    public static async Task<AppOutcome<AppLink>> SaveLinkAsync(MatDriveDb db, PasswordService passwords, Actor actor, long id, long? linkId, AppLinkRequest? request, AppWeb web,
        CancellationToken ct = default)
    {
        if (await OwnAsync(db, actor, id, ct) is not { } access
            || (linkId is { } existing && !await db.ShareLinks.AnyAsync(l => l.Id == existing && l.NodeId == id, ct)))
        {
            return AppOutcome<AppLink>.Missing();
        }

        if (request is null)
        {
            return AppOutcome<AppLink>.Fail(AppFailure.Invalid, Text.T("Files.Api.BadBody"));
        }

        if (request.AllowUpload && access.Node.Kind != NodeKind.Folder)
        {
            return AppOutcome<AppLink>.Fail(AppFailure.Invalid, Text.T("Links.RoleInvalid"), "allowUpload");
        }

        if (request.ExpiresAt is { } expires && expires.UtcDateTime < DateTime.UtcNow)
        {
            return AppOutcome<AppLink>.Fail(AppFailure.Invalid, Text.T("Links.ExpiresPast"), "expiresAt");
        }

        if (!string.IsNullOrEmpty(request.Password) && request.Password.Length < 6)
        {
            return AppOutcome<AppLink>.Fail(AppFailure.Invalid, Text.T("Links.PasswordShort"), "password");
        }

        var input = new LinkInput(request.AllowUpload ? AccessRole.Editor : AccessRole.Viewer, request.Password, request.RemovePassword, request.ExpiresAt?.UtcDateTime,
            request.AllowDownload, request.Note);
        var saved = await ShareService.SaveLinkAsync(db, passwords, actor, id, linkId, input, ct);
        if (saved.NotAllowed)
        {
            return AppOutcome<AppLink>.Missing();
        }

        return saved.Ok ? AppOutcome<AppLink>.Success(LinkOf(saved.Value!, web)) : AppOutcome<AppLink>.Fail(AppFailure.Invalid, saved.Error!);
    }

    public static async Task<AppOutcome<bool>> DeleteLinkAsync(MatDriveDb db, Actor actor, long id, long linkId, CancellationToken ct = default)
        => await OwnAsync(db, actor, id, ct) is not null && await ShareService.DeleteLinkAsync(db, actor, id, linkId, ct)
            ? AppOutcome<bool>.Success(true)
            : AppOutcome<bool>.Missing();

    // ---- people -----------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Shares an item with the one person of exactly this address (the host finds them: the standalone MatDrive by the address, MatCloud by the sign-in name) and tells
    /// them by mail like the browser does. 404 when nobody has it, 409 when the item is shared with them already, 400 for the person themselves.
    /// </summary>
    public static async Task<AppOutcome<AppSharePerson>> AddPersonAsync(MatDriveDb db, IDriveHost host, IDriveMail mail, Actor actor, long id, AppShareRequest? request, AppWeb web,
        CancellationToken ct = default)
    {
        if (await OwnAsync(db, actor, id, ct) is not { } access)
        {
            return AppOutcome<AppSharePerson>.Missing();
        }

        if (request is null || !Enum.IsDefined(request.Role))
        {
            return AppOutcome<AppSharePerson>.Fail(AppFailure.Invalid, Text.T("Members.RoleInvalid"), "role");
        }

        if (string.IsNullOrWhiteSpace(request.Email))
        {
            return AppOutcome<AppSharePerson>.Fail(AppFailure.Invalid, Text.T("Files.Api.Share.EmailMissing"), "email");
        }

        var person = await PeopleService.FindAsync(db, host, request.Email, ct);
        if (person is null)
        {
            return AppOutcome<AppSharePerson>.Fail(AppFailure.NotFound, Text.T("Files.Api.Share.NoAccount", request.Email.Trim()), "email");
        }

        if (await db.NodeShares.AnyAsync(s => s.NodeId == id && s.UserId == person.Id, ct))
        {
            return AppOutcome<AppSharePerson>.Fail(AppFailure.Conflict, Text.T("Members.AlreadyMember"), "email");
        }

        var added = await ShareService.AddAsync(db, actor, id, person.Id, AccessOf(request.Role), ct);
        if (added.NotAllowed)
        {
            return AppOutcome<AppSharePerson>.Missing();
        }

        if (!added.Ok)
        {
            return AppOutcome<AppSharePerson>.Fail(AppFailure.Invalid, added.Error!, "email");
        }

        var sender = await PeopleService.NameOfAsync(db, actor.UserId ?? 0, ct) ?? string.Empty;
        await ShareService.TellAsync(db, mail, sender, access.Node.Name, added.Value!, web.Item(id, access.Node.Kind == NodeKind.Folder, false), ct);
        return await PersonAsync(db, id, person.Id, ct);
    }

    public static async Task<AppOutcome<AppSharePerson>> SetRoleAsync(MatDriveDb db, Actor actor, long id, long shareId, AppShareRoleRequest? request, CancellationToken ct = default)
    {
        if (await OwnAsync(db, actor, id, ct) is null || await ShareOfAsync(db, id, shareId, ct) is not { } share)
        {
            return AppOutcome<AppSharePerson>.Missing();
        }

        if (request is null || !Enum.IsDefined(request.Role))
        {
            return AppOutcome<AppSharePerson>.Fail(AppFailure.Invalid, Text.T("Members.RoleInvalid"), "role");
        }

        if (share.Role != AccessOf(request.Role) && !await ShareService.SetRoleAsync(db, actor, id, share.UserId, AccessOf(request.Role), ct))
        {
            return AppOutcome<AppSharePerson>.Missing();
        }

        return await PersonAsync(db, id, share.UserId, ct);
    }

    public static async Task<AppOutcome<bool>> RemovePersonAsync(MatDriveDb db, Actor actor, long id, long shareId, CancellationToken ct = default)
        => await OwnAsync(db, actor, id, ct) is not null && await ShareOfAsync(db, id, shareId, ct) is { } share
            && await ShareService.RemoveAsync(db, actor, id, share.UserId, ct)
            ? AppOutcome<bool>.Success(true)
            : AppOutcome<bool>.Missing();

    // ---- the steps ----------------------------------------------------------------------------------------------------------------

    /// <summary>An item of the person's own drive outside the trash that they may share (the API for apps reaches their own drive only), or null.</summary>
    private static async Task<NodeAccess?> OwnAsync(MatDriveDb db, Actor actor, long id, CancellationToken ct)
    {
        var drive = await DriveService.MyDriveAsync(db, actor.UserId ?? throw new InvalidOperationException("The API for apps needs a person."), ct);
        if (!await db.Nodes.AnyAsync(n => n.Id == id && n.DriveId == drive.Id && !n.InTrash, ct))
        {
            return null;
        }

        return await DriveAccess.FindAsync(db, actor, id, AccessRole.Manager, ct: ct);
    }

    private static Task<NodeShare?> ShareOfAsync(MatDriveDb db, long id, long shareId, CancellationToken ct)
        => db.NodeShares.AsNoTracking().FirstOrDefaultAsync(s => s.Id == shareId && s.NodeId == id, ct);

    private static async Task<AppOutcome<AppSharePerson>> PersonAsync(MatDriveDb db, long id, long userId, CancellationToken ct)
    {
        var row = await db.NodeShares.AsNoTracking().Where(s => s.NodeId == id && s.UserId == userId)
            .Select(s => new { s.Id, s.Person!.Email, s.Person.DisplayName, s.Role, s.CreateDate }).FirstOrDefaultAsync(ct);
        return row is null
            ? AppOutcome<AppSharePerson>.Missing()
            : AppOutcome<AppSharePerson>.Success(new AppSharePerson(row.Id, row.Email, row.DisplayName, RoleOf(row.Role), Utc(row.CreateDate)));
    }

    private static AppLink LinkOf(ShareLink l, AppWeb web)
        => new(l.Id, web.Link(l.Token), l.PasswordHash is not null, l.ExpiresDate is { } e ? Utc(e) : null, l.Role >= AccessRole.Editor, l.AllowDownload, l.Note, l.Visits,
            l.Downloads, Utc(l.CreateDate));

    private static AppShareRole RoleOf(AccessRole role) => role >= AccessRole.Editor ? AppShareRole.Editor : AppShareRole.Viewer;

    private static AccessRole AccessOf(AppShareRole role) => role == AppShareRole.Editor ? AccessRole.Editor : AccessRole.Viewer;

    private static DateTimeOffset Utc(DateTime value) => new(DateTime.SpecifyKind(value, DateTimeKind.Utc));
}
