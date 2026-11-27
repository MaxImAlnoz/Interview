using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace InterviewForge.Infrastructure.Persistence.Migrations;

[DbContext(typeof(InterviewForgeDbContext))]
[Migration("20261115170000_AddEmailVerificationCodes")]
public sealed class AddEmailVerificationCodes : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE app_user ADD COLUMN email_verified_at timestamptz NULL;
        UPDATE app_user SET email_verified_at=created_at
        WHERE EXISTS (SELECT 1 FROM app_user_role ur JOIN app_role r ON r.id=ur.role_id
                      WHERE ur.user_id=app_user.id AND r.code<>'candidate');

        CREATE TABLE email_verification_code (
            id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
            user_id uuid NOT NULL REFERENCES app_user(id) ON DELETE CASCADE,
            purpose text NOT NULL CHECK (purpose IN ('verify_email','reset_password')),
            code_hash bytea NOT NULL,
            expires_at timestamptz NOT NULL,
            attempts integer NOT NULL DEFAULT 0 CHECK (attempts BETWEEN 0 AND 5),
            consumed_at timestamptz NULL,
            created_at timestamptz NOT NULL DEFAULT now()
        );
        CREATE INDEX ix_email_verification_user_purpose ON email_verification_code(user_id,purpose,created_at DESC);
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DROP TABLE IF EXISTS email_verification_code;
        ALTER TABLE app_user DROP COLUMN IF EXISTS email_verified_at;
        """);
}
