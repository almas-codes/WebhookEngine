using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WebhookEngine.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddEndpointSigningSecretAndDeadLetterReplay : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.RenameColumn(
                name: "SigningSecretHash",
                table: "Endpoints",
                newName: "SigningSecret");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ReplayedAt",
                table: "DeadLetterEntries",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ReplayedAt",
                table: "DeadLetterEntries");

            migrationBuilder.RenameColumn(
                name: "SigningSecret",
                table: "Endpoints",
                newName: "SigningSecretHash");
        }
    }
}
