using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FieldDesk.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddMessageDecisions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "decided_at",
                table: "ticket_messages",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "decided_by",
                table: "ticket_messages",
                type: "text",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "decided_at",
                table: "ticket_messages");

            migrationBuilder.DropColumn(
                name: "decided_by",
                table: "ticket_messages");
        }
    }
}
