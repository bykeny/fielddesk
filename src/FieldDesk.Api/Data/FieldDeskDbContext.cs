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
    public DbSet<AgentRun> AgentRuns => Set<AgentRun>();
    public DbSet<TicketMessage> TicketMessages => Set<TicketMessage>();
    public DbSet<MessageCitation> MessageCitations => Set<MessageCitation>();
    public DbSet<ProposedAction> ProposedActions => Set<ProposedAction>();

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

        modelBuilder.Entity<AgentRun>(entity =>
        {
            entity.ToTable("agent_runs", table =>
            {
                table.HasCheckConstraint(
                    "ck_agent_runs_status", "status IN ('Running','AwaitingApproval','Completed','Escalated','Failed')");
                table.HasCheckConstraint(
                    "ck_agent_runs_outcome", "outcome IN ('Draft','Clarify','ProposeAction','Escalate')");
            });
            entity.Property(r => r.Id).HasColumnName("id").HasDefaultValueSql("gen_random_uuid()");
            entity.Property(r => r.TicketId).HasColumnName("ticket_id");
            entity.Property(r => r.Status).HasColumnName("status")
                .HasConversion<string>().HasDefaultValue(AgentRunStatus.Running);
            entity.Property(r => r.Outcome).HasColumnName("outcome").HasConversion<string>();
            entity.Property(r => r.EscalationReason).HasColumnName("escalation_reason");
            // json, not jsonb: jsonb reorders keys, but "$type" must come first when the messages are loaded.
            entity.Property(r => r.ChatHistory).HasColumnName("chat_history")
                .HasColumnType("json").HasDefaultValueSql("'[]'");
            entity.Property(r => r.StepCount).HasColumnName("step_count").HasDefaultValue(0);
            entity.Property(r => r.Model).HasColumnName("model");
            entity.Property(r => r.PromptVersion).HasColumnName("prompt_version");
            entity.Property(r => r.InputTokens).HasColumnName("input_tokens").HasDefaultValue(0);
            entity.Property(r => r.OutputTokens).HasColumnName("output_tokens").HasDefaultValue(0);
            entity.Property(r => r.Error).HasColumnName("error");
            entity.Property(r => r.StartedAt).HasColumnName("started_at").HasDefaultValueSql("now()");
            entity.Property(r => r.FinishedAt).HasColumnName("finished_at");

            entity.HasOne(r => r.Ticket).WithMany()
                .HasForeignKey(r => r.TicketId).OnDelete(DeleteBehavior.Cascade);
            // Only one active run per ticket.
            entity.HasIndex(r => r.TicketId, "ux_runs_one_active").IsUnique()
                .HasFilter("status IN ('Running','AwaitingApproval')");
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
            entity.Property(m => m.AgentRunId).HasColumnName("agent_run_id");
            entity.Property(m => m.Author).HasColumnName("author").HasConversion<string>();
            entity.Property(m => m.Status).HasColumnName("status").HasConversion<string>();
            entity.Property(m => m.Body).HasColumnName("body");
            entity.Property(m => m.AiBody).HasColumnName("ai_body");
            entity.Property(m => m.DecidedBy).HasColumnName("decided_by");
            entity.Property(m => m.DecidedAt).HasColumnName("decided_at");
            entity.Property(m => m.CreatedAt).HasColumnName("created_at").HasDefaultValueSql("now()");

            entity.HasOne(m => m.AgentRun).WithMany()
                .HasForeignKey(m => m.AgentRunId).OnDelete(DeleteBehavior.NoAction);
            entity.HasMany(m => m.Citations).WithOne()
                .HasForeignKey(c => c.MessageId).OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(m => new { m.TicketId, m.CreatedAt }, "ix_messages_ticket");
        });

        modelBuilder.Entity<MessageCitation>(entity =>
        {
            entity.ToTable("message_citations");
            entity.Property(c => c.Id).HasColumnName("id").UseIdentityAlwaysColumn();
            entity.Property(c => c.MessageId).HasColumnName("message_id");
            entity.Property(c => c.ChunkId).HasColumnName("chunk_id");
            entity.Property(c => c.SourceKey).HasColumnName("source_key");
            entity.Property(c => c.QuotedText).HasColumnName("quoted_text");

            entity.HasOne(c => c.Chunk).WithMany()
                .HasForeignKey(c => c.ChunkId).OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<ProposedAction>(entity =>
        {
            entity.ToTable("proposed_actions", table =>
            {
                table.HasCheckConstraint(
                    "ck_proposed_actions_status",
                    "status IN ('Pending','Rejected','Expired','Executing','Succeeded','Failed','Unknown')");
                table.HasCheckConstraint(
                    "ck_proposed_actions_decided",
                    "status IN ('Pending','Expired') OR (decided_by IS NOT NULL AND decided_at IS NOT NULL)");
            });
            entity.Property(a => a.Id).HasColumnName("id").HasDefaultValueSql("gen_random_uuid()");
            entity.Property(a => a.AgentRunId).HasColumnName("agent_run_id");
            entity.Property(a => a.DeviceId).HasColumnName("device_id");
            entity.Property(a => a.ToolCallId).HasColumnName("tool_call_id");
            entity.Property(a => a.ToolName).HasColumnName("tool_name");
            entity.Property(a => a.Reason).HasColumnName("reason");
            entity.Property(a => a.Status).HasColumnName("status")
                .HasConversion<string>().HasDefaultValue(ProposedActionStatus.Pending);
            entity.Property(a => a.ExpiresAt).HasColumnName("expires_at");
            entity.Property(a => a.DecidedBy).HasColumnName("decided_by");
            entity.Property(a => a.DecidedAt).HasColumnName("decided_at");
            entity.Property(a => a.DecisionNote).HasColumnName("decision_note");
            entity.Property(a => a.Result).HasColumnName("result");
            entity.Property(a => a.CreatedAt).HasColumnName("created_at").HasDefaultValueSql("now()");

            entity.HasOne(a => a.AgentRun).WithMany()
                .HasForeignKey(a => a.AgentRunId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(a => a.Device).WithMany()
                .HasForeignKey(a => a.DeviceId).OnDelete(DeleteBehavior.NoAction);
            entity.HasIndex(a => new { a.AgentRunId, a.ToolCallId }, "ux_proposed_actions_run_call").IsUnique();
            entity.HasIndex(a => a.CreatedAt, "ix_actions_pending").HasFilter("status = 'Pending'");
        });
    }
}
