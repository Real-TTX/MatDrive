using MatDrive.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace MatDrive.Data;

/// <summary>
/// MatDrive's own database (PostgreSQL), in the schema <c>matdrive</c> with its own migration history (<c>matdrive.__EFMigrationsHistory</c>), on the connection the
/// host gives (<see cref="IDriveHost.ConnectionString"/>): the standalone MatDrive and MatCloud run exactly these migrations. No account, no session: a person is a row of
/// <see cref="Person"/> with the host's id (MatDesign docs/PRODUCT-MODULES.md section 2). Tables are PascalCase and singular, the key is always <c>Id</c> (BIGINT),
/// every record has CreateDate, CreateUserId, UpdateDate and UpdateUserId (filled in <see cref="SaveChangesAsync(bool, CancellationToken)"/>), and a record with an
/// <c>UpdateState</c> is deleted softly (0 = deleted, 1 = created, 2 = updated). The bytes of the files are not in the database: they lie in the data volume
/// (<c>Services/Files/BlobStore</c>).
/// </summary>
public sealed class MatDriveDb(DbContextOptions<MatDriveDb> options, CurrentPerson? current = null) : DbContext(options)
{
    /// <summary>The schema of every table of MatDrive, and of its migration history.</summary>
    public const string Schema = "matdrive";

    /// <summary>The table of the migration history (in <see cref="Schema"/>).</summary>
    public const string HistoryTable = "__EFMigrationsHistory";

    /// <summary>MatDrive's database on <paramref name="connection"/>: PostgreSQL with the history of its own migrations in the schema <c>matdrive</c>.</summary>
    public static DbContextOptionsBuilder Use(DbContextOptionsBuilder options, string connection)
        => options.UseNpgsql(connection, x => x.MigrationsHistoryTable(HistoryTable, Schema));

    public DbSet<Person> People => Set<Person>();

    public DbSet<DriveSetting> Settings => Set<DriveSetting>();

    public DbSet<Drive> Drives => Set<Drive>();

    public DbSet<DriveMember> DriveMembers => Set<DriveMember>();

    public DbSet<Node> Nodes => Set<Node>();

    public DbSet<NodeVersion> NodeVersions => Set<NodeVersion>();

    public DbSet<NodeShare> NodeShares => Set<NodeShare>();

    public DbSet<ShareLink> ShareLinks => Set<ShareLink>();

    public DbSet<NodeStar> NodeStars => Set<NodeStar>();

    public DbSet<NodeVisit> NodeVisits => Set<NodeVisit>();

    public DbSet<Activity> Activities => Set<Activity>();

    public DbSet<StorageLocation> StorageLocations => Set<StorageLocation>();

    public DbSet<StorageLocationAccess> StorageLocationAccess => Set<StorageLocationAccess>();

    public DbSet<UploadSession> UploadSessions => Set<UploadSession>();

    public DbSet<DriveImport> Imports => Set<DriveImport>();

    public DbSet<NodeTombstone> NodeTombstones => Set<NodeTombstone>();

    /// <summary>The sequence of the change numbers of the nodes and their tombstones (<see cref="Node.ChangeSeq"/>; the trigger of the migration ChangeFeed takes them).</summary>
    public const string ChangeSequence = "NodeChangeSeq";

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.HasDefaultSchema(Schema);
        b.HasSequence<long>(ChangeSequence, Schema);

        b.Entity<Person>(e =>
        {
            e.ToTable("Person");
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.DisplayName).HasMaxLength(120);
            e.Property(x => x.Email).HasMaxLength(254);
            e.Property(x => x.Language).HasMaxLength(5);
            e.Property(x => x.View).HasMaxLength(10);
            e.HasIndex(x => x.Email);
        });

        b.Entity<DriveSetting>(e =>
        {
            e.ToTable("Setting");
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.OfficeFormats).HasColumnType("jsonb");
            e.Property(x => x.OfficeFormatsBinding).HasMaxLength(64);
            e.Property(x => x.OfficeProblem).HasMaxLength(200);
        });

        b.Entity<Drive>(e =>
        {
            e.ToTable("Drive");
            e.HasIndex(x => x.OwnerId);
            e.HasOne(x => x.Owner).WithMany().HasForeignKey(x => x.OwnerId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.Name).HasMaxLength(120);
            e.Property(x => x.Colour).HasMaxLength(7);
            e.Property(x => x.Description).HasMaxLength(1000);
            e.HasQueryFilter(x => x.UpdateState != SoftEntity.Deleted);
        });

        b.Entity<DriveMember>(e =>
        {
            e.ToTable("DriveMember");
            e.HasIndex(x => new { x.DriveId, x.UserId }).IsUnique();
            e.HasIndex(x => x.UserId);
            e.HasOne(x => x.Drive).WithMany(x => x.Members).HasForeignKey(x => x.DriveId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Person).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<Node>(e =>
        {
            e.ToTable("Node");
            e.HasIndex(x => new { x.DriveId, x.ParentId, x.Name });
            e.HasIndex(x => x.Path);
            e.HasIndex(x => x.OwnerId);
            e.HasIndex(x => new { x.DriveId, x.InTrash });
            e.HasIndex(x => new { x.DriveId, x.ChangeSeq });

            // set by the trigger on every insert and update (bulk updates too), read back after a save, never written by the code
            e.Property(x => x.ChangeSeq).HasDefaultValueSql($"nextval('{Schema}.\"{ChangeSequence}\"')").ValueGeneratedOnAddOrUpdate();
            e.Property(x => x.ChangeDate).HasDefaultValueSql("clock_timestamp()").ValueGeneratedOnAddOrUpdate();
            e.HasOne(x => x.Drive).WithMany().HasForeignKey(x => x.DriveId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Parent).WithMany().HasForeignKey(x => x.ParentId).OnDelete(DeleteBehavior.NoAction);
            e.Property(x => x.Name).HasMaxLength(255);
            e.Property(x => x.Path).HasMaxLength(2000);
            e.Property(x => x.MimeType).HasMaxLength(200);
            e.Property(x => x.Description).HasMaxLength(2000);
            e.Property(x => x.Colour).HasMaxLength(7);
            e.Property(x => x.TextContent).HasMaxLength(20000);
            e.HasQueryFilter(x => x.UpdateState != SoftEntity.Deleted);
        });

        b.Entity<NodeVersion>(e =>
        {
            e.ToTable("NodeVersion");
            e.HasIndex(x => new { x.NodeId, x.Number }).IsUnique();
            e.HasIndex(x => x.BlobId).IsUnique();
            e.HasOne(x => x.Node).WithMany().HasForeignKey(x => x.NodeId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.Sha256).HasMaxLength(64);
            e.Property(x => x.MimeType).HasMaxLength(200);
            e.Property(x => x.Source).HasMaxLength(20);
            e.Property(x => x.Comment).HasMaxLength(500);
            e.Property(x => x.Device).HasMaxLength(100);
            e.Property(x => x.App).HasMaxLength(32);
        });

        b.Entity<NodeShare>(e =>
        {
            e.ToTable("NodeShare");
            e.HasIndex(x => new { x.NodeId, x.UserId }).IsUnique();
            e.HasIndex(x => x.UserId);
            e.HasOne(x => x.Node).WithMany(x => x.Shares).HasForeignKey(x => x.NodeId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Person).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<ShareLink>(e =>
        {
            e.ToTable("ShareLink");
            e.HasIndex(x => x.Token).IsUnique();
            e.HasIndex(x => x.NodeId);
            e.HasOne(x => x.Node).WithMany().HasForeignKey(x => x.NodeId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.PasswordHash).HasMaxLength(200);
            e.Property(x => x.Note).HasMaxLength(200);
        });

        b.Entity<NodeStar>(e =>
        {
            e.ToTable("NodeStar");
            e.HasIndex(x => new { x.UserId, x.NodeId }).IsUnique();
            e.HasOne(x => x.Node).WithMany().HasForeignKey(x => x.NodeId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<NodeVisit>(e =>
        {
            e.ToTable("NodeVisit");
            e.HasIndex(x => new { x.UserId, x.NodeId }).IsUnique();
            e.HasIndex(x => new { x.UserId, x.VisitDate });
            e.Property(x => x.App).HasMaxLength(32);
            e.HasOne(x => x.Node).WithMany().HasForeignKey(x => x.NodeId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<Activity>(e =>
        {
            e.ToTable("Activity");
            e.HasIndex(x => x.OccurredDate);
            e.HasIndex(x => new { x.NodeId, x.OccurredDate });
            e.HasIndex(x => new { x.DriveId, x.OccurredDate });
            e.Property(x => x.Action).HasMaxLength(30);
            e.Property(x => x.Target).HasMaxLength(255);
            e.Property(x => x.Detail).HasMaxLength(1000);
        });

        b.Entity<StorageLocation>(e =>
        {
            e.ToTable("StorageLocation");
            e.Property(x => x.Name).HasMaxLength(120);
            e.Property(x => x.RootPath).HasMaxLength(500);
            e.Property(x => x.Host).HasMaxLength(255);
            e.Property(x => x.Share).HasMaxLength(255);
            e.Property(x => x.Username).HasMaxLength(255);
            e.Property(x => x.SecretProtected).HasMaxLength(2000);
            e.Property(x => x.Domain).HasMaxLength(255);
            e.Property(x => x.Url).HasMaxLength(500);
            e.Property(x => x.PrivateKeyProtected).HasMaxLength(20000);
            e.Property(x => x.Note).HasMaxLength(1000);
            e.HasQueryFilter(x => x.UpdateState != SoftEntity.Deleted);
        });

        b.Entity<StorageLocationAccess>(e =>
        {
            e.ToTable("StorageLocationAccess");
            e.HasIndex(x => new { x.LocationId, x.UserId }).IsUnique();
            e.HasOne(x => x.Location).WithMany(x => x.Access).HasForeignKey(x => x.LocationId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Person).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<DriveImport>(e =>
        {
            e.ToTable("Import");
            e.HasIndex(x => new { x.Source, x.PersonId }).IsUnique();
            e.Property(x => x.Source).HasMaxLength(40);
        });

        b.Entity<NodeTombstone>(e =>
        {
            e.ToTable("NodeTombstone");
            e.HasIndex(x => new { x.DriveId, x.ChangeSeq });
            e.HasIndex(x => x.CreateDate);
        });

        b.Entity<UploadSession>(e =>
        {
            e.ToTable("UploadSession");
            e.HasIndex(x => x.Token).IsUnique();
            e.Property(x => x.RelativePath).HasMaxLength(1000);
            e.Property(x => x.IfMatch).HasMaxLength(100);
            e.Property(x => x.Device).HasMaxLength(100);
            e.Property(x => x.App).HasMaxLength(32);
        });
    }

    // the drives the open step changed: the waits of their feed are woken when others can see it
    private List<long>? _changedInStep;

    /// <summary>
    /// Runs <paramref name="work"/> – saves and bulk updates that belong together – as one step for everybody else: one transaction, so they see all of it or nothing,
    /// also when the process ends or the request breaks off in the middle. Inside a transaction that is already open it is a part of that one.
    /// <para>
    /// Only the database belongs into a step, and as little of it as possible: the change numbers of its nodes are taken before anybody can see them, and the feed passes a
    /// number after <see cref="DriveOptions.ChangeSettle"/> (Services/Files/AppChanges). So bytes are written and read before it, and what it may have to wait for (the row
    /// of the drive) comes before its last write of a node. A step that fails leaves the context empty: what it tracked is not in the database.
    /// </para>
    /// </summary>
    public async Task<T> AsOneStepAsync<T>(Func<Task<T>> work, CancellationToken ct = default)
    {
        if (Database.CurrentTransaction is not null)
        {
            return await work();
        }

        List<long> changed = [];
        T result;
        try
        {
            _changedInStep = changed;
            await using var transaction = await Database.BeginTransactionAsync(ct);
            result = await work();
            await transaction.CommitAsync(CancellationToken.None); // nobody knows whether a commit that was cancelled happened
        }
        catch
        {
            ChangeTracker.Clear();
            throw;
        }
        finally
        {
            _changedInStep = null;
        }

        Services.Files.DriveSignals.Notify(changed);
        return result;
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        Stamp();
        var drives = ChangedDrives();
        var saved = base.SaveChanges(acceptAllChangesOnSuccess);
        Tell(drives);
        return saved;
    }

    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        Stamp();
        var drives = ChangedDrives();
        var saved = await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        Tell(drives);
        return saved;
    }

    /// <summary>Wakes the waits of the feed of these drives: now, or at the end of the step.</summary>
    private void Tell(List<long> drives)
    {
        if (_changedInStep is { } step)
        {
            step.AddRange(drives);
        }
        else
        {
            Services.Files.DriveSignals.Notify(drives);
        }
    }

    /// <summary>The drives whose nodes this save changes (the waits of the feed of these drives look at once, <see cref="Services.Files.DriveSignals"/>).</summary>
    private List<long> ChangedDrives()
    {
        var drives = new List<long>();
        foreach (var entry in ChangeTracker.Entries<Node>())
        {
            if (entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            {
                drives.Add(entry.Entity.DriveId);
                if (entry.State == EntityState.Modified && entry.Property(x => x.DriveId).OriginalValue is var before && before != entry.Entity.DriveId)
                {
                    drives.Add(before);
                }
            }
        }

        return drives;
    }

    /// <summary>Fills the audit columns, and turns the delete of a soft record into UpdateState 0.</summary>
    private void Stamp()
    {
        var now = DateTime.UtcNow;
        var user = current?.Id;
        foreach (var entry in ChangeTracker.Entries<Entity>().ToList())
        {
            var entity = entry.Entity;
            if (entry.State == EntityState.Deleted && entity is SoftEntity soft)
            {
                entry.State = EntityState.Modified;
                soft.UpdateState = SoftEntity.Deleted;
            }

            switch (entry.State)
            {
                case EntityState.Added:
                    if (entity.CreateDate == default)
                    {
                        entity.CreateDate = now;
                    }

                    entity.CreateUserId ??= user;
                    entity.UpdateDate = now;
                    entity.UpdateUserId = user ?? entity.CreateUserId;
                    break;
                case EntityState.Modified:
                    entity.UpdateDate = now;
                    entity.UpdateUserId = user ?? entity.UpdateUserId;
                    if (entity is SoftEntity { UpdateState: not SoftEntity.Deleted } updated)
                    {
                        updated.UpdateState = SoftEntity.Updated;
                    }

                    break;
            }
        }
    }
}

/// <summary>For <c>dotnet ef migrations add</c>: no database is needed to create a migration.</summary>
public sealed class MatDriveDbDesignTimeFactory : IDesignTimeDbContextFactory<MatDriveDb>
{
    public MatDriveDb CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<MatDriveDb>();
        MatDriveDb.Use(options, "Host=localhost;Database=matdrive;Username=matdrive;Password=matdrive");
        return new MatDriveDb(options.Options);
    }
}
