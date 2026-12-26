# MatDrive as the core product of MatCloud's Drive module

**State of 2026-12-12.** The owner decided on 12.12.2026 that **MatDrive is the core product of MatCloud's Drive module** (MatDesign
[`docs/PRODUCT-MODULES.md`](https://github.com/Real-TTX/MatDesign/blob/dev/docs/PRODUCT-MODULES.md), section 7). This file is MatDrive's part of that
concept: what MatCloud's Drive does and MatDrive does not (and the reverse), how the data maps, how the apps of the devices keep working, how the data of
today's MatCloud Drive moves, and what is done in MatDrive. It follows the pattern of the MatDo pilot (sections 1, 1a, 2, 3, 6 of PRODUCT-MODULES.md):
MatDrive builds the product as a Razor class library (`MatDrive.Web`) and, after the owner's go, a thin adapter (`MatDrive.CloudModule`); MatCloud takes
both as packages by version and never writes a second implementation. **Feature stop**: `MatCloud.Apps.Drive` gets only fixes of faults and security from
12.12. on; a feature of the Drive goes into MatDrive.

Read on 2026-12-12 from MatCloud `origin/dev` `799a009` (`src/Apps/MatCloud.Apps.Drive`, its tests `DriveTests`, `DriveApiTests`, `DriveUnitTests`,
`MatCloud.Contract/Drive`, `docs/ARCHITECTURE.md`, `MatCloud.Modules` 1.1) and MatDrive `origin/dev` `4f93f59`.

## 1. The two drives side by side

| | MatCloud's Drive (`MatCloud.Apps.Drive`) | MatDrive |
| --- | --- | --- |
| What it is | the files of one MatCloud account: pages `/Drive` (folders, recent, starred, trash, an item, its versions) and the API for the devices `/api/v1/drive` (`DriveContract`) | a drive in the browser like Google Drive: My Drive, shared drives with members, shares and links, versions, trash, stars, recent, search (names and text), WebDAV, storage locations of a NAS, the office editor (MatOffice) |
| Data | tables `DriveSpace`, `DriveNode`, `DriveNodeVersion`, `DriveBlob`, `DriveStar`, `DriveVisit`, `DriveUpload` + sequence `DriveRevision` in MatCloud's one model (schema `public`) | `Drive`, `DriveMember`, `Node`, `NodeVersion`, `NodeShare`, `ShareLink`, `NodeStar`, `NodeVisit`, `Activity`, `StorageLocation(+Access)`, `UploadSession`, `Person`, `Setting` in the schema `matdrive` (since this change) |
| Bytes | content-addressed: `/data/drive/blobs/ab/cd/<sha256>`, one file per content for the installation (`DriveBlob`), swept an hour after the last version naming it is gone | one file per version: `<files>/files/ab/cd/<guid>`, deleted with its version |
| Who reaches what | one account, its own drive only; an administrator has no access | My Drive, shared drives by membership, items by shares and links (`DriveAccess`); an administrator has no access to the files of others |
| Devices | the device token of app `drive` and its guests `write`, `calc`, `show`, `sync`, `pdf`, `matnote` (a MatNote server), `data` (ThixData, its databases), `pixel` (MatPixel, its pictures), `shred` (ThixShred, its certificates of erasure; the grant, `DriveContract.GuestApps`) | WebDAV with app passwords; since this change also the API for apps (below) |
| Other modules | `DriveApps` = `note` and `DriveOf` (MatCloud.Modules 1.7, since module 1.9.0): MatNote's module keeps the notes of a person as files in My Drive, also without them in the browser (`NeighbourDrive`: the business layer of the API for apps; its versions say "MatNote"). MatCloud asks the switches, the account and its space |
| Clients | ThixOffice (ThixWrite, ThixCalc, ThixShow, and ThixMail's drive folders), ThixPdf, ThixShot, ThixSync – each with a copy of `MatCloud.Contract` (Matthix.Apps) | the browser, WebDAV clients, MatOffice |

## 2. What MatCloud's Drive does that MatDrive did not (ported into MatDrive)

Every item is ported into MatDrive, never kept in MatCloud (PRODUCT-MODULES.md section 1a, rule 2). Status of 12.12.: ✓ done on `feature/cloud-module`.

| # | Feature of MatCloud's Drive | MatDrive before | Done in MatDrive |
| --- | --- | --- | --- |
| 1 ✓ | **The API for the devices** `/api/v1/drive` (`DriveContract`): lists (folder with sort and folders first, search, recent, starred, trash), one item with its folders, the space, folders, rename, move, copy, trash, restore, delete for good, stars, content with ranges, a new version, a new file, versions with restore, uploads in pieces | none (only WebDAV and the file API of the office editor) | `MatDrive.Web/Api` (`AppApi`, `AppApiEndpoints`) and `Services/Files/AppItems.cs`: the same routes, bodies, JSON names and status codes; the host guards the group (section 4) |
| 2 ✓ | **ETag = the version**, `If-Match` required for a new version (428), 412 with the current item, `*` overwrites; every save is a version | ETag = SHA-256, If-Match optional, saves of one person within minutes coalesce (WebDAV, office) | the API: ETag `"<version id>"`, the checks of MatCloud, no coalescing; WebDAV and the office keep theirs |
| 3 ✓ | **Who saved a version**: the device ("ANNA-PC" or "Web") and the app (`write`) on every version, `ModifiedBy` of an item | the person and the kind (`upload`, `webdav`, `office`) | `NodeVersion.Device`, `NodeVersion.App` (migration `AppApi`), set by `Saves` (the device and app of the request) |
| 4 ✓ | **"Recent" in any app**, with the app that opened or saved it | visits of the browser | `NodeVisit.App`; opening and saving through the API count as visits |
| 5 ✓ | **Names are refused, never changed** (control characters, `/ \ : * ? " < > \|`, `.`/`..`, a space or dot at the end, Windows' reserved names), unique per folder whatever the case | names cleaned by the forms (`CleanName`), unique whatever the case | `NameRules` for the API; the browser keeps cleaning |
| 6 ✓ | **409 with the item that has the name** for a new folder, a rename, a move, a new file (`onConflict` fail or rename) | a message, or a free name by itself (move) | `AppItems` checks before it calls the business layer |
| 7 ✓ | **Copy**: "Copy of …" in the same folder, its own name elsewhere, a number when taken | the same through the explorer | the API uses `CopyToAsync` with the free name |
| 8 ✓ | **Delete for good only from the trash** (409 otherwise); restore back into the folder, or to the top while it is gone or in the trash, a taken name gets a number | the same in the business layer | the API answers 409 / the item |
| 9 ✓ | **Uploads in pieces for a new version** (`itemId` + `ifMatch`), `onConflict`, all checks before the first byte, resume (`GET` state), a piece sent twice, If-Match again at the end, cancel | pieces for new files of the explorer (a new version by name) | `UploadSession.NodeId/IfMatch/OnConflict/Device/App`, `AppItems.Start/Append/Finish/CancelUploadAsync` |
| 10 ✓ | **The space with its parts**: used, quota, the trash, older versions, the largest file, the largest single request, the size of a piece | used and quota | `AppItems.QuotaAsync` (`/api/v1/drive/quota`) |
| 11 ✓ | **The live list**: `/Drive` shows what a device changed without a click (long poll on the account's revision) | the explorer showed changes after a reload | `NodeService.StateOfAsync` + `GET /live/drive/revision` (long poll) + `watchDrive()` in explorer.js (not while a dialog, a menu, a selection or an upload is open) |
| 12 ✓ | **Usage of an account and of the installation** (files, bytes of every version, last change) for MatCloud's administration, **erasure** of an account's data | numbers of the installation, the GDPR export and erase in the shell | `DriveHousekeeping.UsageOfAsync/TotalUsageAsync`, `PersonDataService.ExportAsync/EraseAsync` in the product |
| 13 ✓ | **Housekeeping** callable by the host (trash after its days, broken uploads, unused bytes) | `InstanceService.CleanUpAsync` in the app | `DriveHousekeeping.CleanUpAsync` in the product; MatCloud's `MaintainAsync` will call it |

**Not ported, on purpose** (a decision of the owner where it says so):

- **Content-addressed bytes** (`DriveBlob`: the same content once for the installation). MatDrive keeps one file per version: deleting, thinning old versions
  ("keep forever"), copying and the quota are per version and simple. The move of MatCloud's data does not need it (hard links, section 5). Recommendation:
  not now; if wanted later, it is a change of MatDrive's `BlobStore` on its own.
- **Tombstones and the sequence `DriveRevision`** ("for a sync v2"): no client reads them, the contract has no change feed. The live list uses the state of a
  drive instead (item 11).
- **`DriveOpeners`** (the seam "Open with" for web editors) became MatCloud.Modules 1.3's file handlers (13.12.2026, MatCloud docs/OFFICE-IN-MATCLOUD.md): the Drive is a file source
  (`DriveModule.FileSource` → `DriveFileSource`, since 1.3.0 over `DriveAccess` + `FileService` like the explorer: My Drive, shared drives and what was shared
  with the person, a viewer reads, an editor saves; the ETag is the checksum of the version, the saves of one person from a module within 10 minutes are one
  version), MatDrive.Web asks the seam `IFileOpeners` (MatCloud: `CloudFileOpeners` over `ICloudFiles`), opens a file at `/drive/open/{id}` and makes a new one
  in "New" (`IFileOpeners.CreatorsAsync`: "Neues Dokument", "Neue Tabelle", "Neue Präsentation" – an empty file, opened in the app that writes it).
- **The switch of the app, the grant to the office apps, the device token, MatCloud's limits by variables** (`MATCLOUD_DRIVE_QUOTA_GB`, `MATCLOUD_DRIVE_MAX_FILE_MB`):
  the host's. The adapter sets `GuestApps = write, calc, show, sync, pdf, matnote, shred, data, pixel`, maps the API with `IDeviceRoutes.ForApp(routes, "drive", guests: true)` and writes the
  limits into `matdrive.Setting` (default quota, largest file) and `VersionDays = 0` (MatCloud keeps every version).

## 3. What MatDrive does that MatCloud's Drive does not (MatCloud gets it with the module)

Shared drives with members (Viewer/Editor/Manager), shares with people, links (password, expiry, upload into a folder), the activity of an item and the log of
the administration, the text editor, zip/unzip, search in the text of text files, folder colours and descriptions, versions to keep and the thinning of old
ones, the person's quota and a quota fixed by the host, mail about shares (through `IDriveMail`), WebDAV, storage locations of a NAS, the office editor. In
MatCloud a part is the host's choice: storage locations (`DriveOptions.Locations`), WebDAV (`MapMatDriveWebDav` with an `IDavSignIn`), mail and the office
editor (`IDriveMail`, `IOfficeBindings`) are off unless the adapter offers them. Recommendation for the first version of the module: shared drives, shares,
links, activity, versions, editor and search on (they cost nothing); storage locations, WebDAV and the office editor off until the owner decides.

## 4. The contract of the devices

**Recommended (and done): MatDrive's module answers MatCloud's `DriveContract` under `/api/v1/drive/…`, the apps stay as they are.**

- `MatDrive.Web` maps the routes of the contract with its own types (`MatDrive.Api.AppApi`, `AppItem` …: the product references nothing of MatCloud); the
  JSON names, the enums by name, the limits and the status codes are the contract's, and `AppApiContractTests` holds them against the contract of 12.12. (and the feed of contract 1.33.0, 14.12.).
- The host guards the group and names the actor: MatCloud's adapter with `IDeviceRoutes.ForApp(routes, "drive", guests: true)` and `ActorOf(http)` →
  `DriveActor(account, …, Channel: Device, DeviceName, App)`; the standalone MatDrive with HTTP Basic and an app password (`X-Device-Name`, `X-App`), so an app
  can open a standalone MatDrive too.
- **Why not move the apps to an API of MatDrive's own** (as MatDo's apps move to MatDo's app API): MatDo had an app API before and the general sync of `do`
  cannot hold teams; MatDrive had none, and `DriveContract` is a tested API of items with ids and ETags that four repositories (ThixOffice with ThixWrite,
  ThixCalc, ThixShow and ThixMail, ThixPdf, ThixShot, ThixSync) speak through a copy of `MatCloud.Contract`. Moving them costs four releases and buys nothing.
- **Ids and ETags stay** (section 5): the move keeps every item's id and every version's id, so an app keeps its open documents, its ETags and its places.
- **The feed of changes** (MatDrive.Module 1.4.0, MatCloud's contract 1.33.0: `DriveContract.Changes`, `ChangesWait`, `DriveChangePage`, `DriveChange`,
  `DriveChangesWait`), for MatDrive Desktop (MatDriveDesktop `docs/DESIGN.md`), in `MatDrive.Web`, so both hosts serve it:
  - `GET /api/v1/drive/changes?cursor=&limit=` (limit 1–1000, default 500) → `{"cursor":"4711","hasMore":false,"reset":false,"changes":[{"id":12,"removed":false,
    "item":{…AppItem…}},{"id":13,"removed":true,"item":null}]}`. The person's own drive only (what `items` lists from the top). Every node carries a change
    number (`Node.ChangeSeq` from the sequence `matdrive."NodeChangeSeq"`, set by the trigger `Node_Change` BEFORE INSERT OR UPDATE, so bulk updates and WebDAV
    count; `Node.ChangeDate` = the database's clock at that moment); a node that leaves the drive – deleted for good (API, trash emptied by the housekeeping,
    erasure, a shared drive deleted) or moved into another drive – leaves a row in `matdrive."NodeTombstone"` (trigger `Node_Tombstone` AFTER DELETE and the
    `DriveId` check of `Node_Change`) with a number of the same sequence. A change is the node's current state in the order of the numbers, every node at most
    once per page; `removed` = in the trash, deleted, moved out. No cursor or `"0"`: the live tree (no trash, no tombstones). Tombstones stay 90 days
    (`AppChanges.TombstoneDays`); the housekeeping removes older ones and raises `Setting.ChangeHorizon`: a cursor below it, an unreadable one, or one beyond the
    sequence (a database restored from a backup) answers `reset: true`, `cursor: "0"`, no changes – the client lists from `0` and removes what it no longer sees.
  - **Out-of-order commits**: the cursor never passes a change younger than `DriveOptions.ChangeSettle` (5 s): such changes are delivered and delivered again; the
    cursor then reads `"settled:delivered"` (`"4711:4720"`), an opaque string for the client. A page full of young changes still moves on (one large operation).
    A file comes with its content or not at all (since module 1.10.1: the node, its first version and the used space are one transaction,
    `MatDriveDb.AsOneStepAsync`), so an item of the feed or of a list can be fetched at once; the transaction is far shorter than the settle time.
    What earlier requests left half-made (a node with the path "/", a file without a current version) is put right at the start and with the housekeeping since
    1.10.2 (`NodeRepair`); the repaired items come through the feed as changes.
  - `GET /api/v1/drive/changes/wait?cursor=&timeout=` (seconds, 0–90, default 55) → `{"changed":true,"cursor":"<the cursor sent>"}` as soon as there is a change
    beyond what was delivered (or the young ones settled, so the cursor can move on), else `changed: false` after the timeout. It looks every 2 s (index
    `IX_Node_DriveId_ChangeSeq`, `IX_NodeTombstone_DriveId_ChangeSeq`) and at once when this process saved a node of the drive (`DriveSignals`, from
    `MatDriveDb.SaveChanges`, in a step after its commit); it ends quietly when the client goes away.
- **The browser sign-in of a standalone MatDrive** (the shell, not the module: MatCloud signs devices in with `/api/v1/devices/link`): anonymous and rate limited
  (40 a minute per address), outside the HTTP Basic group: `POST /api/v1/drive/device/start` `{"app":"matdrive","deviceName":"PC-TERMINAL"}` →
  `{"deviceCode","userCode":"WXYZ-1234","verificationUrl":"<public address>/Account/Apps/Link?code=WXYZ-1234","interval":3,"expiresIn":600}`; the person signs in
  (password or MatIdentity), compares the code and connects the device for their own account; `POST /api/v1/drive/device/poll` `{"deviceCode"}` → 202
  `{"status":"pending"}`, 200 `{"status":"done","email","name","appPassword"}` (once: the app password "MatDrive · PC-TERMINAL" is made at this poll and replaces
  an older one of that name), 403 `{"status":"refused"}`, 410 `{"status":"expired"}` (also unknown or fetched already). `GET /api/v1/drive/info` (anonymous) →
  `{"product":"MatDrive","version","deviceSignIn":true}`. The table `public."DeviceLink"` keeps only the hash of the device code.
- **Sharing and more of the versions** (MatDrive.Module 1.5.0, MatCloud's contract 1.34.0), for "Freigeben" and "Versionen" of MatDrive Desktop (MatDriveDesktop
  `docs/DESIGN.md`, "Sharing and versions (server)"), in `MatDrive.Web` (`AppApiEndpoints.MapDriveAppSharing`, business layer `Services/Files/AppSharing.cs` over
  `ShareService`): `GET /api/v1/drive/items/{id}/shares` → `{"webUrl","links":[AppLink],"people":[AppSharePerson],"canShare"}`; `POST …/items/{id}/links`
  `AppLinkRequest {password?, removePassword, expiresAt?, allowUpload, allowDownload, note?}` → 201 `AppLink {id, url, hasPassword, expiresAt, allowUpload,
  allowDownload, note, visits, downloads, createdAt}`, `PUT …/links/{linkId}` (the whole state; a password left out stays), `DELETE` → 204; `POST …/items/{id}/people`
  `{"email","role":"Viewer"|"Editor"}` → 201 `AppSharePerson {id (the sharing), email, name, role, createdAt}` (the host finds the person: the exact address standalone,
  the sign-in name in MatCloud; 404 nobody, 409 shared already, 400 the person themselves), `PUT …/people/{shareId}` `{"role"}`, `DELETE` → 204. Only items of the
  person's own drive outside the trash (404 otherwise, as the browser), the mail of the browser (`ShareService.TellAsync`, MatSMTP when configured), the activity of
  every route of the API marked with the device (`ActivityLog.From`). Its own group: MatCloud maps it with `ForApp(routes, "drive", guests: false)` – the office
  apps open and save but do not share (403) –, the standalone MatDrive for every app password. `GET …/items/{id}` also answers `webUrl` (folder → explorer, file →
  its page, a folder in the trash → the trash; MatCloud: its public address + `/Drive`). A version also says `modifiedAt` (a merged save moves it), `origin`
  (`upload`, `app`, `webdav`, `office`, `editor`, `restore`, `copy`), `createdBy` (the person's name) and `keepForever`; the bytes of a version carry
  `Last-Modified` = `modifiedAt`. `PasswordService` is now registered by `AddMatDriveWeb` (MatCloud lacked it for the pages of a link).
- **Later, in the same contract**: shared drives and items shared with the person (a `driveId` on the lists, `GET …/drives`) are additions with a new minor of
  the contract; a client without them sees My Drive as today.
- **What a server can** (MatDrive.Module 1.11.0), for MatDrive on the phone (MatDriveMobile), in `MapDriveAppApi`, so both hosts serve it:
  `GET /api/v1/drive/capabilities` → `{"product":"MatDrive","version":"1.11.0","can":["download","upload","createFolder","rename","move","copy","trash","restore",
  "delete","star","recent","search","sort","quota","versions","changes"],"maxFileBytes","maxSimpleUploadBytes","chunkBytes"}`. The app shows a button only for a word
  it finds and never asks which product answers, so another server (MatFile) can speak the same API with fewer words. Words are only added; an app skips the ones it
  does not know. A server without the route can what the contract 1.34.0 has; it answers 401 there even to a signed-in
  app (the fallback policy of the host), so the app asks `quota` before it takes itself for signed out.
- **Finding out**: nothing to find out – the routes are the same before and after the switch.

## 5. Moving the data of today's MatCloud Drive

At the first start of a MatCloud with the module (step 4 of PRODUCT-MODULES.md), once, per account, as MatDo's import (section 5 there). The product side is a
service of `MatDrive.Web` that takes rows (it knows no table of MatCloud); the adapter reads MatCloud's tables and hands them over. **Built** (MatDrive.Module 1.0.0):
`Services/Import/DriveImportService` (product: `ReserveIdsAsync`, `ImportAsync`, the table `matdrive."Import"`), `DriveMove` + `DriveStart` (adapter: reads
`public."DriveSpace"`, `"DriveNode"`, `"DriveNodeVersion"`, `"DriveStar"`, `"DriveVisit"` – qualified with `public`, see the search path below –, runs at the host's
start after the migrations, before the first request). Tests: `MatDrive.CloudModule.Tests` (a fake host) and MatCloud's `DriveModuleTests` (an installation of
before, the real host).

- **Where the bytes go: nowhere.** MatCloud gives the module the folder `IModuleFiles.DirectoryOf("drive")` = `<data>/drive`, exactly where MatCloud's Drive
  keeps its bytes today (`<data>/drive/blobs/ab/cd/<sha256>`). `DriveOptions.FilesDirectory = <data>/drive`: MatDrive's versions lie in `<data>/drive/files/…`,
  its temporary files in `<data>/drive/temp` (the same folder MatCloud's Drive uses; the two never run together). Every imported version gets a **hard link**
  `<data>/drive/files/ab/cd/<new guid>` → `<data>/drive/blobs/ab/cd/<sha256>`: no byte is copied, a content shared by several versions stays one inode, deleting
  a version in MatDrive removes only its link, and MatCloud's housekeeping removes the old names after 90 days (the bytes stay as long as MatDrive's link does).
  Backups (tar, restic) keep hard links.
- **What becomes what** (tombstones are not moved; `UpdateState` 0 stays behind):

  | MatCloud | MatDrive |
  | --- | --- |
  | `DriveSpace` (Personal, `OwnerUserId`, `QuotaBytes`) | `Drive` (Personal, `OwnerId` = the account, name "My Drive"); `QuotaBytes` → `Person.QuotaBytes` |
  | the account | `Person` (id = account id, name, sign-in name as `Email`, administrator, active) |
  | `DriveNode` | `Node` with **the same `Id`**: `ParentId`, `Kind` (1/2 the same), `Name`, `Path` (the same ids, so the same text), `Size`, `ContentType` → `MimeType`, `CurrentVersionId` (the same id), `OwnerId` = the account, `ModifiedDate`, `TrashedDate`, `InTrash`, `TrashedById` = the account, `TextContent` read from the first bytes of text files; `NameKey`, `Category`, `Revision`, `ModifiedBy` (→ the version's `Device`) are dropped |
  | `DriveNodeVersion` | `NodeVersion` with **the same `Id`** (so the ETags stay): `Number`, `Sha256`, `Size`, `ContentType` → `MimeType`, `Source` (device) → `Device`, `App` → `App`, `Source` = `app` (or `upload` when it was "Web"), `BlobId` = a new guid (the hard link) |
  | `DriveStar`, `DriveVisit` (+`App`) | `NodeStar`, `NodeVisit` (+`App`) |
  | `DriveUpload` | not moved (an app starts a broken upload again; they live 24 hours) |
  | `DriveBlob` | not needed |

- **Ids**: the import inserts with the old ids into the empty tables of `matdrive` and then moves the identity sequences of `Node` and `NodeVersion` past the
  highest id (`setval`). It runs before the module serves its first request.
- **Once and safely**: per account in one transaction, a row in a table of the import (account, when, counts) makes it run once; a failed account is logged and
  tried again at the next start. `Drive.UsedBytes` is counted again afterwards (`DriveService.RecountAsync`).
- **Before the rollout**: the import against a copy of server1's database on a throwaway PostgreSQL on ve-docker-2, the counts compared with MatCloud's tables;
  a backup of server1 first, as always. The old tables stay read only for 90 days, then MatCloud's step 6 drops them.

## 6. The split of MatDrive (done on `feature/cloud-module`)

| Layer | Project | Knows |
| --- | --- | --- |
| Product | `src/MatDrive.Web` (Razor class library, namespaces `MatDrive.*`) | EF Core, ASP.NET Core, its seam; never MatCloud, never MatPlatform, never the shell (`MoveToMatdriveTests`) |
| Shell | `src/MatDrive` (the deployable) | the product as a project: accounts, sessions, sign-in (+ MatIdentity), app passwords, administration of people and the system, MatPlatform, the layout, the PWA |
| Adapter | `src/MatDrive.CloudModule` | `MatCloud.Modules` (1.2.0, PrivateAssets=all) and the product only: `DriveModule : ICloudModule`, `CloudDriveHost`, `DriveEdge` (404 while the app is off or for a device on the pages, the shell's language), `DriveMove`/`DriveStart`, `DriveRedirects` (the old addresses of `/Drive`), `_DriveCloudMenu` |

- **The seam** (`Hosting/`): `IDriveHost` (scoped: `Actor` as `DriveActor` – person, name, address, administrator, channel browser/device/WebDAV, device name,
  app, language, zone –, `Layout`, `PlainLayout`, `ConnectionString`, `PublicUrlAsync`, `AppsUrlAsync`, `PeopleAsync(ids)`, `FindPersonAsync(text)`),
  `IDriveMail`, `IOfficeBindings`, `IDavSignIn`, `DriveOptions` (`Prefix`, `FilesDirectory`, `DataDirectory`, `StorageRoot`, `Locations`), `MatDriveWeb`
  (`AddMatDriveWeb`, `MigrateMatDriveAsync`, `MapMatDriveWeb`, `MapMatDriveWebDav`, `PrefixPages`, `PageNames`), `Api/AppApiEndpoints.MapDriveAppApi`, the
  partials `_MatDriveHead`, `_MatDriveShell`, `_MatDriveMenu`.
- **Data**: `MatDriveDb` in the schema `matdrive` with its own history; `Person` (id = the host's account) and `Setting` are the product's; the keys of drives,
  members, shares and access to locations point to `Person`. The shell's migration `MoveToMatdrive` moves an installation once (the result is exactly the
  product's `Initial`, a test compares the schemas; data there and back). The shell pins its history to `public`: the database user is called `matdrive`, and
  PostgreSQL's search path (`"$user", public`) would otherwise find the product's history first. **A host whose database user is named like a product's schema
  meets the same** (MatDo: user `matdo`, schema `matdo`).
- **Paths**: pages link `@Where.Prefix/…`, page models `At(…)`, scripts `addr()` (util.js; `request()` uses it), WebDAV below the base path; MatCloud will set
  `Prefix = "Drive"` (`/Drive/drive/folder/12`) or another base, and redirect the old addresses of `/Drive` in the adapter.
- **Texts**: the product's catalog is its own (`TextCatalogTests`: every key of MatDrive.Web is in a file of MatDrive.Web); a host adds its texts with
  `TextCatalog.AddAssembly`.

## 7. Open, for the owner and for step 3/4

- **Done (12.12.2026):** the adapter `MatDrive.CloudModule`, the packages `MatDrive.Web` + `MatDrive.CloudModule` (one version `MatDriveModuleVersion`,
  `.github/workflows/module.yml`, tag `MatDrive.Module/v<x>`), the import of section 5, the redirects of `/Drive`, the module's menu. MatCloud's side is a pull
  request (`MatDriveModuleVersion`, `MatCloud.Apps.Drive` retired: its tables stay for the move, its pages and API are gone); merged only after the owner's review.
- **The grants** stayed as they were: `GuestApps` = write, calc, show, sync, pdf (`DriveContract.GuestApps`; since module 1.7.0 also `matnote`, a MatNote server that keeps notes as files, MatNote `docs/DRIVE.md`; since 1.10.0 `shred`, ThixShred with its certificates; since 1.10.3 `data`, ThixData with its databases; since 1.11.1 `pixel`, MatPixel with its pictures), `ReadingGuestApps` none. Storage locations and
  WebDAV are off in MatCloud (`DriveOptions.Locations = false`, no `/dav`); the office editor in MatCloud is the module `office` of MatOffice (file handlers, not `office.edit`).
- **MatUi's Razor kit** (MatUi 0.18.0, English and German): the forms, lists and tabs of MatDrive.Web and of the shell are MatUi's helpers since
  MatDrive.Module 1.1.0 (no own copies any more, `MatUiKitTests`). A host links `UiAssets.Stylesheets` (MatCloud does); the explorer's table/gallery switch
  is a link of the toolbar (`?show=gallery`, remembered in a cookie per list).
- **Which parts of MatDrive MatCloud offers first** (section 3; recommended: all but storage locations, WebDAV and the office editor).
- **Content-addressed bytes** (section 2): recommended not now.
- **How a share finds a person in MatCloud**: by the exact sign-in name (as MatDo's teams) until MatCloud keeps an e-mail per account.
