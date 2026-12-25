using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;
using NpgsqlTypes;
using Pgvector;

#nullable disable

namespace FieldDesk.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class InitialCreate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterDatabase()
                .Annotation("Npgsql:PostgresExtension:vector", ",,");

            migrationBuilder.CreateTable(
                name: "device_models",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    code = table.Column<string>(type: "text", nullable: false),
                    name = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_device_models", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "devices",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    serial = table.Column<string>(type: "text", nullable: false),
                    label = table.Column<string>(type: "text", nullable: false),
                    device_model_id = table.Column<int>(type: "integer", nullable: false),
                    firmware_version = table.Column<string>(type: "text", nullable: false),
                    battery_percent = table.Column<int>(type: "integer", nullable: true),
                    last_error_code = table.Column<string>(type: "text", nullable: true),
                    last_seen_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    simulated_status = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "'{}'")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_devices", x => x.id);
                    table.CheckConstraint("ck_devices_battery_percent", "battery_percent BETWEEN 0 AND 100");
                    table.ForeignKey(
                        name: "FK_devices_device_models_device_model_id",
                        column: x => x.device_model_id,
                        principalTable: "device_models",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "manuals",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    device_model_id = table.Column<int>(type: "integer", nullable: false),
                    kind = table.Column<string>(type: "text", nullable: false),
                    title = table.Column<string>(type: "text", nullable: false),
                    source_path = table.Column<string>(type: "text", nullable: false),
                    content_hash = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_manuals", x => x.id);
                    table.CheckConstraint("ck_manuals_kind", "kind IN ('Manual','KnownIssue')");
                    table.ForeignKey(
                        name: "FK_manuals_device_models_device_model_id",
                        column: x => x.device_model_id,
                        principalTable: "device_models",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "tickets",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    subject = table.Column<string>(type: "text", nullable: false),
                    customer_email = table.Column<string>(type: "text", nullable: false),
                    device_id = table.Column<Guid>(type: "uuid", nullable: true),
                    device_model_id = table.Column<int>(type: "integer", nullable: true),
                    category = table.Column<string>(type: "text", nullable: true),
                    urgency = table.Column<string>(type: "text", nullable: true),
                    status = table.Column<string>(type: "text", nullable: false, defaultValue: "New"),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_tickets", x => x.id);
                    table.CheckConstraint("ck_tickets_status", "status IN ('New','Processing','AwaitingApproval','AwaitingCustomer','DraftReady','Escalated','Resolved')");
                    table.ForeignKey(
                        name: "FK_tickets_device_models_device_model_id",
                        column: x => x.device_model_id,
                        principalTable: "device_models",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "FK_tickets_devices_device_id",
                        column: x => x.device_id,
                        principalTable: "devices",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "manual_chunks",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    manual_id = table.Column<int>(type: "integer", nullable: false),
                    device_model_id = table.Column<int>(type: "integer", nullable: false),
                    ordinal = table.Column<int>(type: "integer", nullable: false),
                    source_key = table.Column<string>(type: "text", nullable: false),
                    heading = table.Column<string>(type: "text", nullable: false),
                    content = table.Column<string>(type: "text", nullable: false),
                    error_codes = table.Column<string[]>(type: "text[]", nullable: false, defaultValueSql: "'{}'"),
                    embedding = table.Column<Vector>(type: "vector(1536)", nullable: false),
                    search_vector = table.Column<NpgsqlTsVector>(type: "tsvector", nullable: true, computedColumnSql: "to_tsvector('english', heading || ' ' || content)", stored: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_manual_chunks", x => x.id);
                    table.ForeignKey(
                        name: "FK_manual_chunks_device_models_device_model_id",
                        column: x => x.device_model_id,
                        principalTable: "device_models",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "FK_manual_chunks_manuals_manual_id",
                        column: x => x.manual_id,
                        principalTable: "manuals",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ticket_messages",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    ticket_id = table.Column<Guid>(type: "uuid", nullable: false),
                    author = table.Column<string>(type: "text", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    body = table.Column<string>(type: "text", nullable: false),
                    ai_body = table.Column<string>(type: "text", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ticket_messages", x => x.id);
                    table.CheckConstraint("ck_ticket_messages_author", "author IN ('Customer','Ai','Agent')");
                    table.CheckConstraint("ck_ticket_messages_status", "status IN ('Received','Draft','Sent','Rejected')");
                    table.ForeignKey(
                        name: "FK_ticket_messages_tickets_ticket_id",
                        column: x => x.ticket_id,
                        principalTable: "tickets",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ux_device_models_code",
                table: "device_models",
                column: "code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_devices_serial",
                table: "devices",
                column: "serial",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_chunks_codes",
                table: "manual_chunks",
                column: "error_codes")
                .Annotation("Npgsql:IndexMethod", "gin");

            migrationBuilder.CreateIndex(
                name: "ix_chunks_search",
                table: "manual_chunks",
                column: "search_vector")
                .Annotation("Npgsql:IndexMethod", "gin");

            migrationBuilder.CreateIndex(
                name: "ux_manual_chunks_manual_id_ordinal",
                table: "manual_chunks",
                columns: new[] { "manual_id", "ordinal" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_manual_chunks_source_key",
                table: "manual_chunks",
                column: "source_key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_manuals_source_path",
                table: "manuals",
                column: "source_path",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_messages_ticket",
                table: "ticket_messages",
                columns: new[] { "ticket_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_tickets_status",
                table: "tickets",
                columns: new[] { "status", "created_at" },
                descending: new[] { false, true });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "manual_chunks");

            migrationBuilder.DropTable(
                name: "ticket_messages");

            migrationBuilder.DropTable(
                name: "manuals");

            migrationBuilder.DropTable(
                name: "tickets");

            migrationBuilder.DropTable(
                name: "devices");

            migrationBuilder.DropTable(
                name: "device_models");
        }
    }
}
