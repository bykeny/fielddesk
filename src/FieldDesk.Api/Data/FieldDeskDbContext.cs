using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Conventions;

namespace FieldDesk.Api.Data;

public class FieldDeskDbContext(DbContextOptions<FieldDeskDbContext> options) : DbContext(options)
{
    public DbSet<DeviceModel> DeviceModels => Set<DeviceModel>();
    public DbSet<Device> Devices => Set<Device>();
    public DbSet<Manual> Manuals => Set<Manual>();
    public DbSet<ManualChunk> ManualChunks => Set<ManualChunk>();
    public DbSet<Ticket> Tickets => Set<Ticket>();
    public DbSet<TicketMessage> TicketMessages => Set<TicketMessage>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // EF adds an index to every foreign key. docs/schema.sql lists the indexes we want, so turn that off.
        configurationBuilder.Conventions.Remove<ForeignKeyIndexConvention>();
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasPostgresExtension("vector");

        modelBuilder.Entity<DeviceModel>(entity =>
        {
            entity.ToTable("device_models");
            entity.Property(m => m.Id).HasColumnName("id").UseIdentityAlwaysColumn();
            entity.Property(m => m.Code).HasColumnName("code");
            entity.Property(m => m.Name).HasColumnName("name");

            entity.HasIndex(m => m.Code, "ux_device_models_code").IsUnique();
        });

        modelBuilder.Entity<Device>(entity =>
        {
            entity.ToTable("devices", table => table.HasCheckConstraint(
                "ck_devices_battery_percent", "battery_percent BETWEEN 0 AND 100"));
            entity.Property(d => d.Id).HasColumnName("id").HasDefaultValueSql("gen_random_uuid()");
            entity.Property(d => d.Serial).HasColumnName("serial");
            entity.Property(d => d.Label).HasColumnName("label");
            entity.Property(d => d.DeviceModelId).HasColumnName("device_model_id");
            entity.Property(d => d.FirmwareVersion).HasColumnName("firmware_version");
            entity.Property(d => d.BatteryPercent).HasColumnName("battery_percent");
            entity.Property(d => d.LastErrorCode).HasColumnName("last_error_code");
            entity.Property(d => d.LastSeenAt).HasColumnName("last_seen_at");
            entity.Property(d => d.SimulatedStatus).HasColumnName("simulated_status")
                .HasColumnType("jsonb").HasDefaultValueSql("'{}'");

            entity.HasOne(d => d.DeviceModel).WithMany()
                .HasForeignKey(d => d.DeviceModelId).OnDelete(DeleteBehavior.NoAction);
            entity.HasIndex(d => d.Serial, "ux_devices_serial").IsUnique();
        });

        modelBuilder.Entity<Manual>(entity =>
        {
            entity.ToTable("manuals", table => table.HasCheckConstraint(
                "ck_manuals_kind", "kind IN ('Manual','KnownIssue')"));
            entity.Property(m => m.Id).HasColumnName("id").UseIdentityAlwaysColumn();
            entity.Property(m => m.DeviceModelId).HasColumnName("device_model_id");
            entity.Property(m => m.Kind).HasColumnName("kind").HasConversion<string>();
            entity.Property(m => m.Title).HasColumnName("title");
            entity.Property(m => m.SourcePath).HasColumnName("source_path");
            entity.Property(m => m.ContentHash).HasColumnName("content_hash");

            entity.HasOne(m => m.DeviceModel).WithMany()
                .HasForeignKey(m => m.DeviceModelId).OnDelete(DeleteBehavior.NoAction);
            entity.HasIndex(m => m.SourcePath, "ux_manuals_source_path").IsUnique();
        });

        modelBuilder.Entity<ManualChunk>(entity =>
        {
            entity.ToTable("manual_chunks");
            entity.Property(c => c.Id).HasColumnName("id").UseIdentityAlwaysColumn();
            entity.Property(c => c.ManualId).HasColumnName("manual_id");
            entity.Property(c => c.DeviceModelId).HasColumnName("device_model_id");
            entity.Property(c => c.Ordinal).HasColumnName("ordinal");
            entity.Property(c => c.SourceKey).HasColumnName("source_key");
            entity.Property(c => c.Heading).HasColumnName("heading");
            entity.Property(c => c.Content).HasColumnName("content");
            entity.Property(c => c.ErrorCodes).HasColumnName("error_codes").HasDefaultValueSql("'{}'");
            entity.Property(c => c.Embedding).HasColumnName("embedding").HasColumnType("vector(1536)");
            entity.Property(c => c.SearchVector).HasColumnName("search_vector")
                .HasComputedColumnSql("to_tsvector('english', heading || ' ' || content)", stored: true);
            // In schema.sql the generated column is nullable.
            entity.Property(c => c.SearchVector).IsRequired(false);

            entity.HasOne(c => c.Manual).WithMany()
                .HasForeignKey(c => c.ManualId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(c => c.DeviceModel).WithMany()
                .HasForeignKey(c => c.DeviceModelId).OnDelete(DeleteBehavior.NoAction);
            entity.HasIndex(c => c.SourceKey, "ux_manual_chunks_source_key").IsUnique();
            entity.HasIndex(c => new { c.ManualId, c.Ordinal }, "ux_manual_chunks_manual_id_ordinal").IsUnique();
            entity.HasIndex(c => c.SearchVector, "ix_chunks_search").HasMethod("gin");
            entity.HasIndex(c => c.ErrorCodes, "ix_chunks_codes").HasMethod("gin");
        });

        modelBuilder.Entity<Ticket>(entity =>
        {
            entity.ToTable("tickets", table => table.HasCheckConstraint(
                "ck_tickets_status",
                "status IN ('New','Processing','AwaitingApproval','AwaitingCustomer','DraftReady','Escalated','Resolved')"));
            entity.Property(t => t.Id).HasColumnName("id").HasDefaultValueSql("gen_random_uuid()");
            entity.Property(t => t.Subject).HasColumnName("subject");
            entity.Property(t => t.CustomerEmail).HasColumnName("customer_email");
            entity.Property(t => t.DeviceId).HasColumnName("device_id");
            entity.Property(t => t.DeviceModelId).HasColumnName("device_model_id");
            entity.Property(t => t.Category).HasColumnName("category");
            entity.Property(t => t.Urgency).HasColumnName("urgency");
            entity.Property(t => t.Status).HasColumnName("status")
                .HasConversion<string>().HasDefaultValue(TicketStatus.New);
            entity.Property(t => t.CreatedAt).HasColumnName("created_at").HasDefaultValueSql("now()");

            entity.HasOne(t => t.Device).WithMany()
                .HasForeignKey(t => t.DeviceId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne(t => t.DeviceModel).WithMany()
                .HasForeignKey(t => t.DeviceModelId).OnDelete(DeleteBehavior.NoAction);
            entity.HasMany(t => t.Messages).WithOne()
                .HasForeignKey(m => m.TicketId).OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(t => new { t.Status, t.CreatedAt }, "ix_tickets_status").IsDescending(false, true);
        });

        modelBuilder.Entity<TicketMessage>(entity =>
        {
            entity.ToTable("ticket_messages", table =>
            {
                table.HasCheckConstraint("ck_ticket_messages_author", "author IN ('Customer','Ai','Agent')");
                table.HasCheckConstraint(
                    "ck_ticket_messages_status", "status IN ('Received','Draft','Sent','Rejected')");
            });
            entity.Property(m => m.Id).HasColumnName("id").HasDefaultValueSql("gen_random_uuid()");
            entity.Property(m => m.TicketId).HasColumnName("ticket_id");
            entity.Property(m => m.Author).HasColumnName("author").HasConversion<string>();
            entity.Property(m => m.Status).HasColumnName("status").HasConversion<string>();
            entity.Property(m => m.Body).HasColumnName("body");
            entity.Property(m => m.AiBody).HasColumnName("ai_body");
            entity.Property(m => m.CreatedAt).HasColumnName("created_at").HasDefaultValueSql("now()");

            entity.HasIndex(m => new { m.TicketId, m.CreatedAt }, "ix_messages_ticket");
        });
    }
}
