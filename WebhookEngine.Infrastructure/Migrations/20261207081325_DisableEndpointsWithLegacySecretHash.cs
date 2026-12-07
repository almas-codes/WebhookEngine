using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WebhookEngine.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class DisableEndpointsWithLegacySecretHash : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // AddEndpointSigningSecretAndDeadLetterReplay renamed SigningSecretHash to SigningSecret and kept the values.
            // those old values are hashes, not keys: signing with them would send signatures no receiver can verify.
            // disable such endpoints so they get no new deliveries; they must be registered again.
            migrationBuilder.Sql("""
                UPDATE "Endpoints"
                SET "Status" = 'Disabled'
                WHERE "SigningSecret" NOT LIKE 'whsec\_%'
                  AND "SigningSecret" NOT LIKE 'enc:v1:%';
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // data-only change; the old hashes were never usable keys, so there is nothing to restore
        }
    }
}
