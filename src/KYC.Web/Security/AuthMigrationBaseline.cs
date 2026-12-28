using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace KYC.Web.Security;

/// <summary>
/// As bases existentes têm as tabelas Identity criadas antes de o histórico de
/// migrações da AuthDbContext as registrar (a app antiga aplicava migrações no
/// arranque e o baseline do squash Kyc partilha a mesma <c>__EFMigrationsHistory</c>).
/// Regista <c>AddIdentityAuth</c> quando as tabelas AspNet já existem, para que
/// <see cref="DatabaseFacade.MigrateAsync"/> não a reaplique (erro 42P07).
/// </summary>
public static class AuthMigrationBaseline
{
    public const string AddIdentityAuthId = "20260528141208_AddIdentityAuth";
    public const string ProductVersion = "9.0.0";

    public static async Task EnsureIdentityBaselineAsync(
        AuthDbContext db, ILogger? logger = null, CancellationToken ct = default)
    {
        if (!await db.Database.CanConnectAsync(ct))
            return;

        var hasIdentityTables = await ScalarBoolAsync(db, """
            SELECT EXISTS (
              SELECT 1 FROM information_schema.tables
              WHERE table_schema = 'public' AND table_name = 'AspNetUsers')
            """, ct);
        if (!hasIdentityTables)
            return;

        await db.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS "__EFMigrationsHistory" (
                "MigrationId" character varying(150) NOT NULL,
                "ProductVersion" character varying(32) NOT NULL,
                CONSTRAINT "PK___EFMigrationsHistory" PRIMARY KEY ("MigrationId")
            );
            """, ct);

        var alreadyRecorded = await ScalarBoolAsync(db, $"""
            SELECT EXISTS (
              SELECT 1 FROM "__EFMigrationsHistory"
              WHERE "MigrationId" = '{AddIdentityAuthId}')
            """, ct);
        if (alreadyRecorded)
            return;

        logger?.LogWarning(
            "Baselining EF history da Identity (tabelas AspNet existentes, missing {MigrationId})",
            AddIdentityAuthId);

        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
            VALUES ({0}, {1})
            ON CONFLICT ("MigrationId") DO NOTHING;
            """, AddIdentityAuthId, ProductVersion);
    }

    private static async Task<bool> ScalarBoolAsync(AuthDbContext db, string sql, CancellationToken ct)
    {
        await using var cmd = db.Database.GetDbConnection().CreateCommand();
        cmd.CommandText = sql;
        if (cmd.Connection!.State != System.Data.ConnectionState.Open)
            await db.Database.OpenConnectionAsync(ct);
        var result = await cmd.ExecuteScalarAsync(ct);
        return result is true || result is bool b && b;
    }
}