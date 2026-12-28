using KYC.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KYC.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Repara o drift de schema em <c>scoring_engine_configs</c>: bases criadas antes do
    /// refactor do scoring-engine têm <c>LocalModelName</c>/<c>LocalModelVersion</c>/<c>CloudModelName</c>
    /// em vez de <c>ModelName</c>/<c>ModelVersion</c> (o EF nunca re-executa o InitialCreate já aplicado,
    /// incluindo quando a base foi baselined por <see cref="KycMigrationBaseline"/>).
    /// Protegido por DO/IF EXISTS: em bases novas (já com ModelName) é um no-op.
    /// </summary>
    [DbContext(typeof(KycDbContext))]
    [Migration("20261228120000_FixScoringEngineConfigModelColumns")]
    public partial class FixScoringEngineConfigModelColumns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$
                BEGIN
                    IF EXISTS (
                        SELECT 1 FROM information_schema.columns
                        WHERE table_schema = 'public'
                          AND table_name = 'scoring_engine_configs'
                          AND column_name = 'LocalModelName'
                    ) THEN
                        ALTER TABLE scoring_engine_configs ADD COLUMN IF NOT EXISTS "ModelName" character varying(128);
                        ALTER TABLE scoring_engine_configs ADD COLUMN IF NOT EXISTS "ModelVersion" character varying(64);

                        UPDATE scoring_engine_configs
                        SET "ModelName" = COALESCE(NULLIF("LocalModelName", ''), NULLIF("CloudModelName", ''), 'qwen3.5:9b'),
                            "ModelVersion" = COALESCE(NULLIF("LocalModelVersion", ''), 'latest')
                        WHERE "ModelName" IS NULL;

                        UPDATE scoring_engine_configs
                        SET "ModelVersion" = 'latest'
                        WHERE "ModelVersion" IS NULL;

                        ALTER TABLE scoring_engine_configs ALTER COLUMN "ModelName" SET NOT NULL;
                        ALTER TABLE scoring_engine_configs ALTER COLUMN "ModelVersion" SET NOT NULL;

                        ALTER TABLE scoring_engine_configs DROP COLUMN IF EXISTS "LocalModelName";
                        ALTER TABLE scoring_engine_configs DROP COLUMN IF EXISTS "LocalModelVersion";
                        ALTER TABLE scoring_engine_configs DROP COLUMN IF EXISTS "CloudModelName";
                    END IF;
                END $$;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Não restaura o shape pré-refactor (os dados de ModelName não são reversíveis
            // para Local/Cloud de forma determinística). Mantido como no-op documentado.
        }
    }
}