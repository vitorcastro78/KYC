-- Baseline do histórico EF quando o schema já está atualizado
-- (ex.: banco criado por migração manual antes do deploy automatizado).
INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
VALUES ('20261227032238_AddAgentOrchestration', '9.0.0'),
       ('20261227134448_AddUniqueActiveAgentRunIndex', '9.0.0')
ON CONFLICT ("MigrationId") DO NOTHING;

SELECT "MigrationId" FROM "__EFMigrationsHistory" ORDER BY 1;