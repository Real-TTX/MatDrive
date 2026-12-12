using System.Security.Cryptography;
using MatDrive.Data;
using MatDrive.Localization;
using MatPlatform;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace MatDrive.Services;

/// <summary>What happened at the start to the settings of the old page Integrations (<see cref="OldOfficeSettingsMove.MoveOldSettingsAsync"/>).</summary>
public enum OldOfficeSettings
{
    /// <summary>There were none.</summary>
    None,

    /// <summary>Moved into the binding entered by hand, then cleared.</summary>
    Moved,

    /// <summary>The variables bind the capability: the old values stay, they move once the variables are gone.</summary>
    Kept,

    /// <summary>Switched off, incomplete, unreadable, or a binding was entered by hand already: cleared without moving.</summary>
    Dropped,
}


/// <summary>The settings of the old page Integrations (before the bindings of MatPlatform 2.0): the shell moves them into the binding office.edit entered by hand, once.</summary>
public static class OldOfficeSettingsMove
{
    /// <summary>The purpose of the key of the old settings (only read to move them into the binding).</summary>
    public const string OldKeyPurpose = "MatDrive.Office.ApiKey";

    /// <summary>
    /// Once at the start: the settings of the old page Integrations become the binding entered by hand, when they say "on" with an address and a key, nothing was entered
    /// by hand yet and no variable binds <c>office.edit</c>; then they are cleared. While the variables bind it, they stay (and move once the variables are gone).
    /// Settings that were switched off, incomplete or unreadable are cleared. The address of MatDrive for other apps stays: it is MatDrive's own setting.
    /// </summary>
    public static async Task<OldOfficeSettings> MoveOldSettingsAsync(AppDbContext db, IDataProtectionProvider protection, MatBindings bindings, MatBindingStore store, CancellationToken ct = default)
    {
        var s = await db.SystemSettings.FirstOrDefaultAsync(x => x.Id == 1, ct);
        if (s is null || (!s.OfficeEnabled && s.OfficeUrl is null && s.OfficeInternalUrl is null && s.OfficeKeyProtected is null))
        {
            return OldOfficeSettings.None;
        }

        if (bindings.IsFixed(MatCapabilities.OfficeEdit) || !bindings.CanBindByHand)
        {
            return OldOfficeSettings.Kept;
        }

        var result = OldOfficeSettings.Dropped;
        var key = OldKey(protection, s.OfficeKeyProtected);
        if (s.OfficeEnabled && s.OfficeUrl is not null && key is not null && await store.UsedAsync(MatCapabilities.OfficeEdit, ct) is null)
        {
            var problems = await bindings.SaveByHandAsync(MatCapabilities.OfficeEdit, new Dictionary<string, string?>
            {
                [MatCapabilities.Url] = s.OfficeUrl,
                [MatCapabilities.InternalUrl] = s.OfficeInternalUrl,
                [MatCapabilities.Key] = key,
            }, Languages.Default, ct);
            result = problems.Count == 0 ? OldOfficeSettings.Moved : OldOfficeSettings.Dropped;
        }

        s.OfficeEnabled = false;
        s.OfficeUrl = null;
        s.OfficeInternalUrl = null;
        s.OfficeKeyProtected = null;
        await db.SaveChangesAsync(ct);
        return result;
    }

    private static string? OldKey(IDataProtectionProvider protection, string? protectedKey)
    {
        if (string.IsNullOrEmpty(protectedKey))
        {
            return null;
        }

        try
        {
            return protection.CreateProtector(OldKeyPurpose).Unprotect(protectedKey);
        }
        catch (CryptographicException)
        {
            return null; // the keys of the data volume changed: it cannot be read any more
        }
    }

}
