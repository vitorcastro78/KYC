-- Corrige o drift de schema em scoring_engine_configs.
-- Bases criadas antes do refactor do scoring-engine têm
-- LocalModelName/LocalModelVersion/CloudModelName em vez de
-- ModelName/ModelVersion (o EF nunca re-executa o InitialCreate já aplicado).
-- O bloco é protegido: em bases novas (já com ModelName) é um no-op.
-- Equivalente à migration FixScoringEngineConfigModelColumns do repositório.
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

\d scoring_engine_configs