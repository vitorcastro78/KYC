using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KYC.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddUniqueActiveAgentRunIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_agent_runs_KycCaseId_Trigger",
                table: "agent_runs");

            migrationBuilder.CreateIndex(
                name: "IX_agent_runs_KycCaseId_Trigger",
                table: "agent_runs",
                columns: new[] { "KycCaseId", "Trigger" },
                unique: true,
                filter: "\"Status\" IN (0, 1, 2)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_agent_runs_KycCaseId_Trigger",
                table: "agent_runs");

            migrationBuilder.CreateIndex(
                name: "IX_agent_runs_KycCaseId_Trigger",
                table: "agent_runs",
                columns: new[] { "KycCaseId", "Trigger" });
        }
    }
}
