using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace FieldDesk.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddAgentRuns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "agent_run_id",
                table: "ticket_messages",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "agent_runs",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    ticket_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false, defaultValue: "Running"),
                    outcome = table.Column<string>(type: "text", nullable: true),
                    escalation_reason = table.Column<string>(type: "text", nullable: true),
                    chat_history = table.Column<string>(type: "json", nullable: false, defaultValueSql: "'[]'"),
                    step_count = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                    model = table.Column<string>(type: "text", nullable: false),
                    prompt_version = table.Column<string>(type: "text", nullable: false),
                    input_tokens = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                    output_tokens = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                    error = table.Column<string>(type: "text", nullable: true),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    finished_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_agent_runs", x => x.id);
                    table.CheckConstraint("ck_agent_runs_outcome", "outcome IN ('Draft','Clarify','ProposeAction','Escalate')");
                    table.CheckConstraint("ck_agent_runs_status", "status IN ('Running','AwaitingApproval','Completed','Escalated','Failed')");
                    table.ForeignKey(
                        name: "FK_agent_runs_tickets_ticket_id",
                        column: x => x.ticket_id,
                        principalTable: "tickets",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "message_citations",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    message_id = table.Column<Guid>(type: "uuid", nullable: false),
                    chunk_id = table.Column<int>(type: "integer", nullable: true),
                    source_key = table.Column<string>(type: "text", nullable: false),
                    quoted_text = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_message_citations", x => x.id);
                    table.ForeignKey(
                        name: "FK_message_citations_manual_chunks_chunk_id",
                        column: x => x.chunk_id,
                        principalTable: "manual_chunks",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_message_citations_ticket_messages_message_id",
                        column: x => x.message_id,
                        principalTable: "ticket_messages",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "proposed_actions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    agent_run_id = table.Column<Guid>(type: "uuid", nullable: false),
                    device_id = table.Column<Guid>(type: "uuid", nullable: false),
                    tool_call_id = table.Column<string>(type: "text", nullable: false),
                    tool_name = table.Column<string>(type: "text", nullable: false),
                    reason = table.Column<string>(type: "text", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false, defaultValue: "Pending"),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    decided_by = table.Column<string>(type: "text", nullable: true),
                    decided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    decision_note = table.Column<string>(type: "text", nullable: true),
                    result = table.Column<string>(type: "text", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_proposed_actions", x => x.id);
                    table.CheckConstraint("ck_proposed_actions_decided", "status IN ('Pending','Expired') OR (decided_by IS NOT NULL AND decided_at IS NOT NULL)");
                    table.CheckConstraint("ck_proposed_actions_status", "status IN ('Pending','Rejected','Expired','Executing','Succeeded','Failed','Unknown')");
                    table.ForeignKey(
                        name: "FK_proposed_actions_agent_runs_agent_run_id",
                        column: x => x.agent_run_id,
                        principalTable: "agent_runs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_proposed_actions_devices_device_id",
                        column: x => x.device_id,
                        principalTable: "devices",
                        principalColumn: "id");
                });

            migrationBuilder.CreateIndex(
                name: "ux_runs_one_active",
                table: "agent_runs",
                column: "ticket_id",
                unique: true,
                filter: "status IN ('Running','AwaitingApproval')");

            migrationBuilder.CreateIndex(
                name: "ix_actions_pending",
                table: "proposed_actions",
                column: "created_at",
                filter: "status = 'Pending'");

            migrationBuilder.CreateIndex(
                name: "ux_proposed_actions_run_call",
                table: "proposed_actions",
                columns: new[] { "agent_run_id", "tool_call_id" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_ticket_messages_agent_runs_agent_run_id",
                table: "ticket_messages",
                column: "agent_run_id",
                principalTable: "agent_runs",
                principalColumn: "id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_ticket_messages_agent_runs_agent_run_id",
                table: "ticket_messages");

            migrationBuilder.DropTable(
                name: "message_citations");

            migrationBuilder.DropTable(
                name: "proposed_actions");

            migrationBuilder.DropTable(
                name: "agent_runs");

            migrationBuilder.DropColumn(
                name: "agent_run_id",
                table: "ticket_messages");
        }
    }
}
