using Npgsql;

public static class CourseworkDemoSeed
{
    public static async Task ApplyAsync(NpgsqlDataSource db, CancellationToken ct = default)
    {
        foreach (var file in new[] { "coursework_demo_seed.sql", "coursework_catalog_seed.sql" })
        {
            var path = Path.Combine(AppContext.BaseDirectory, file);
            if (!File.Exists(path)) throw new FileNotFoundException("Coursework seed was not copied to the API output.", path);
            var sql = await File.ReadAllTextAsync(path, ct);
            await using var connection = await db.OpenConnectionAsync(ct);
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync(ct);
        }
    }
}
