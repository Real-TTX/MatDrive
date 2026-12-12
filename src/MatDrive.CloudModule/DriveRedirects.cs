using System.Globalization;

namespace MatDrive.CloudModule;

/// <summary>
/// The addresses of MatCloud's old Drive lead to MatDrive's pages (MatDesign docs/PRODUCT-MODULES.md section 1, "Paths"); the ids are the same, so an item keeps
/// its address: <c>/Drive</c> and <c>/Drive?folder=12</c> the explorer, <c>/Drive/Item?id=40</c> the item, <c>/Drive/Versions?id=40</c> its versions,
/// <c>/Drive/Recent</c>, <c>/Drive/Starred</c>, <c>/Drive/Trash</c> the lists.
/// </summary>
public static class DriveRedirects
{
    public static void Map(IEndpointRouteBuilder routes)
    {
        var old = routes.MapGroup(DriveModule.HomePath).RequireAuthorization().ExcludeFromDescription();
        old.MapGet(string.Empty, (long? folder) => To(folder is { } f ? "/drive/folder/" + Id(f) : "/drive"));
        old.MapGet("/Item", (long? id) => To(id is { } i ? "/drive/item/" + Id(i) : "/drive"));
        old.MapGet("/Versions", (long? id) => To(id is { } i ? "/drive/item/" + Id(i) + "/versions" : "/drive"));
        old.MapGet("/Recent", () => To("/drive/recent"));
        old.MapGet("/Starred", () => To("/drive/starred"));
        old.MapGet("/Trash", () => To("/drive/trash"));
    }

    private static IResult To(string path) => Results.Redirect(DriveModule.HomePath + path);

    private static string Id(long id) => id.ToString(CultureInfo.InvariantCulture);
}
