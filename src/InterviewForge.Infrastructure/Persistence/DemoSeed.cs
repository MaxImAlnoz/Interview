using Npgsql;

namespace InterviewForge.Infrastructure.Persistence;

/// <summary>Repeatable, deterministic MVP catalog seed; safe to invoke at every API startup.</summary>
public static class DemoSeed
{
    private static Guid Id(string value) => Guid.Parse(value);

    public static async Task ApplyAsync(NpgsqlDataSource db, CancellationToken ct = default)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var profileId = Id("10000000-0000-4000-8000-000000000001");
        await using (var cmd = new NpgsqlCommand("""
            INSERT INTO test_profile(id,name,role,target_level) VALUES (@id,'Demo Backend Engineer','Backend Engineer','Middle')
            ON CONFLICT(id) DO UPDATE SET name=EXCLUDED.name,role=EXCLUDED.role,target_level=EXCLUDED.target_level
            """, conn, tx))
        {
            cmd.Parameters.AddWithValue("id", profileId);
            await cmd.ExecuteNonQueryAsync(ct);
        }

        var catalogTechnologies = new[]
        {
            "C", "C++", "C#", "Dart", "Go", "Java", "JavaScript", "Kotlin", "PHP", "Python", "Ruby", "Rust", "Swift", "TypeScript",
            ".NET", "Angular", "Docker", "Flutter", "MongoDB", "MySQL", "Node.js", "PostgreSQL", "React", "Redis", "Spring Boot"
        };
        foreach (var technology in catalogTechnologies)
        {
            await using var cmd = new NpgsqlCommand("INSERT INTO technology(name) VALUES (@name) ON CONFLICT(name) DO NOTHING", conn, tx);
            cmd.Parameters.AddWithValue("name", technology);
            await cmd.ExecuteNonQueryAsync(ct);
        }

        var technologies = new[] { "C#", "PostgreSQL", ".NET" };
        var technologyIds = new Dictionary<string, Guid>(StringComparer.Ordinal);
        foreach (var technology in technologies)
        {
            Guid technologyId;
            await using (var cmd = new NpgsqlCommand("INSERT INTO technology(name) VALUES (@name) ON CONFLICT(name) DO UPDATE SET name=EXCLUDED.name RETURNING id", conn, tx))
            {
                cmd.Parameters.AddWithValue("name", technology);
                technologyId = (Guid)(await cmd.ExecuteScalarAsync(ct))!;
            }
            technologyIds[technology] = technologyId;
            await using var link = new NpgsqlCommand("INSERT INTO profile_technology(profile_id,technology_id) VALUES (@profile,@technology) ON CONFLICT DO NOTHING", conn, tx);
            link.Parameters.AddWithValue("profile", profileId);
            link.Parameters.AddWithValue("technology", technologyId);
            await link.ExecuteNonQueryAsync(ct);
        }

        var competencies = new (string Code,string Name,bool Critical)[]
        {
            ("problem_solving","Problem Solving",true), ("backend_design","Backend Design",true),
            ("data_management","Data Management",false), ("engineering_practices","Engineering Practices",false)
        };
        var dimensions = new[] { "K", "P", "E", "A" };
        var levels = new[] { "Junior", "Middle" };
        var index = 0;
        foreach (var competency in competencies)
        {
            Guid competencyId;
            await using (var cmd = new NpgsqlCommand("""
                INSERT INTO competency(code,name,is_critical) VALUES (@code,@name,@critical)
                ON CONFLICT(code) DO UPDATE SET name=EXCLUDED.name,is_critical=EXCLUDED.is_critical RETURNING id
                """, conn, tx))
            {
                cmd.Parameters.AddWithValue("code", competency.Code);
                cmd.Parameters.AddWithValue("name", competency.Name);
                cmd.Parameters.AddWithValue("critical", competency.Critical);
                competencyId = (Guid)(await cmd.ExecuteScalarAsync(ct))!;
            }
            foreach (var level in levels)
            foreach (var dimension in dimensions)
            {
                var criterionId = Id($"20000000-0000-4000-8000-{++index:000000000000}");
                await using (var criterion = new NpgsqlCommand("""
                    INSERT INTO criterion(id,competency_id,level,dimension) VALUES (@id,@competency,@level,@dimension)
                    ON CONFLICT(id) DO UPDATE SET competency_id=EXCLUDED.competency_id,level=EXCLUDED.level,dimension=EXCLUDED.dimension
                    """, conn, tx))
                {
                    criterion.Parameters.AddWithValue("id", criterionId);
                    criterion.Parameters.AddWithValue("competency", competencyId);
                    criterion.Parameters.AddWithValue("level", level);
                    criterion.Parameters.AddWithValue("dimension", dimension);
                    await criterion.ExecuteNonQueryAsync(ct);
                }
                var statement = $"{competency.Name}: explain and apply a {dimension} practice appropriate for {level} level.";
                var fallback = $"Describe a real example of {competency.Name.ToLowerInvariant()} in a backend project.";
                await using var version = new NpgsqlCommand("""
                    INSERT INTO criterion_version(criterion_id,version,statement,weight,is_critical,typical_errors,fallback_question,status,review_status)
                    VALUES (@id,1,@statement,1,@critical,'[]'::jsonb,@fallback,'approved','internally_reviewed')
                    ON CONFLICT(criterion_id,version) DO UPDATE SET statement=EXCLUDED.statement,weight=EXCLUDED.weight,
                      is_critical=EXCLUDED.is_critical,fallback_question=EXCLUDED.fallback_question,status='approved'
                    """, conn, tx);
                version.Parameters.AddWithValue("id", criterionId);
                version.Parameters.AddWithValue("statement", statement);
                version.Parameters.AddWithValue("critical", competency.Critical);
                version.Parameters.AddWithValue("fallback", fallback);
                await version.ExecuteNonQueryAsync(ct);

                await using (var clearRoles = new NpgsqlCommand("DELETE FROM criterion_role WHERE criterion_id=@id", conn, tx))
                {
                    clearRoles.Parameters.AddWithValue("id", criterionId);
                    await clearRoles.ExecuteNonQueryAsync(ct);
                }
                await using (var role = new NpgsqlCommand("INSERT INTO criterion_role(criterion_id,role_key) VALUES (@id,'backend engineer') ON CONFLICT DO NOTHING", conn, tx))
                {
                    role.Parameters.AddWithValue("id", criterionId);
                    await role.ExecuteNonQueryAsync(ct);
                }
                await using (var clearTechnologies = new NpgsqlCommand("DELETE FROM criterion_technology WHERE criterion_id=@id", conn, tx))
                {
                    clearTechnologies.Parameters.AddWithValue("id", criterionId);
                    await clearTechnologies.ExecuteNonQueryAsync(ct);
                }
                var applicableTechnologies = competency.Code switch
                {
                    "problem_solving" or "backend_design" => new[] { "C#", ".NET" },
                    "data_management" => new[] { "PostgreSQL" },
                    _ => technologies
                };
                foreach (var applicableTechnology in applicableTechnologies)
                {
                    await using var mapping = new NpgsqlCommand("INSERT INTO criterion_technology(criterion_id,technology_id) VALUES (@criterion,@technology) ON CONFLICT DO NOTHING", conn, tx);
                    mapping.Parameters.AddWithValue("criterion", criterionId);
                    mapping.Parameters.AddWithValue("technology", technologyIds[applicableTechnology]);
                    await mapping.ExecuteNonQueryAsync(ct);
                }
            }
        }
        await tx.CommitAsync(ct);
    }
}
