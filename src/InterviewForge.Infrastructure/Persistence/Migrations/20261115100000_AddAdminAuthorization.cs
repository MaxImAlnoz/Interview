using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace InterviewForge.Infrastructure.Persistence.Migrations;

[DbContext(typeof(InterviewForgeDbContext))]
[Migration("20261115100000_AddAdminAuthorization")]
public sealed class AddAdminAuthorization : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE app_user (
            id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
            email text NOT NULL,
            normalized_email text NOT NULL UNIQUE,
            display_name text NOT NULL,
            password_hash text NOT NULL,
            failed_login_count integer NOT NULL DEFAULT 0 CHECK (failed_login_count >= 0),
            locked_until timestamptz NULL,
            is_active boolean NOT NULL DEFAULT true,
            created_at timestamptz NOT NULL DEFAULT now(),
            updated_at timestamptz NOT NULL DEFAULT now()
        );

        CREATE TABLE app_role (
            id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
            code text NOT NULL UNIQUE,
            name text NOT NULL
        );

        CREATE TABLE app_user_role (
            user_id uuid NOT NULL REFERENCES app_user(id) ON DELETE CASCADE,
            role_id uuid NOT NULL REFERENCES app_role(id) ON DELETE CASCADE,
            PRIMARY KEY (user_id, role_id)
        );

        CREATE TABLE app_session (
            id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
            user_id uuid NOT NULL REFERENCES app_user(id) ON DELETE CASCADE,
            token_hash bytea NOT NULL UNIQUE,
            created_at timestamptz NOT NULL DEFAULT now(),
            expires_at timestamptz NOT NULL,
            revoked_at timestamptz NULL,
            CHECK (expires_at > created_at)
        );
        CREATE INDEX ix_app_session_user_active ON app_session(user_id, expires_at)
            WHERE revoked_at IS NULL;

        INSERT INTO app_role(code,name) VALUES
          ('admin','Администратор'),('catalog_editor','Редактор каталога'),('expert_reviewer','Эксперт проверяющий')
        ON CONFLICT(code) DO UPDATE SET name=EXCLUDED.name;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DROP TABLE IF EXISTS app_session;
        DROP TABLE IF EXISTS app_user_role;
        DROP TABLE IF EXISTS app_role;
        DROP TABLE IF EXISTS app_user;
        """);
}
