-- Verificação do schema na VPS (executar via psql stdin).
SELECT indexname, indexdef FROM pg_indexes
WHERE schemaname = 'public' AND tablename LIKE 'agent%' ORDER BY 1;

SELECT column_name FROM information_schema.columns
WHERE table_name = 'agent_runs' ORDER BY ordinal_position;

SELECT "MigrationId", "ProductVersion" FROM "__EFMigrationsHistory" ORDER BY 1;