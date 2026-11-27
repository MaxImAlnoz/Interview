using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace InterviewForge.Infrastructure.Persistence.Migrations;

[DbContext(typeof(InterviewForgeDbContext))]
[Migration("20261115150000_AddCandidateAccountsSubscriptionsAndModes")]
public sealed class AddCandidateAccountsSubscriptionsAndModes : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        INSERT INTO app_role(code,name) VALUES ('candidate','Кандидат') ON CONFLICT(code) DO UPDATE SET name=EXCLUDED.name;

        CREATE TABLE subscription_plan (
            id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
            code text NOT NULL UNIQUE,
            name text NOT NULL,
            monthly_interview_limit integer NOT NULL CHECK (monthly_interview_limit > 0),
            max_turns integer NOT NULL CHECK (max_turns BETWEEN 3 AND 30),
            allowed_modes text[] NOT NULL,
            price_rub integer NOT NULL DEFAULT 0 CHECK (price_rub >= 0),
            is_active boolean NOT NULL DEFAULT true
        );
        INSERT INTO subscription_plan(code,name,monthly_interview_limit,max_turns,allowed_modes,price_rub) VALUES
          ('free','Бесплатный',3,6,ARRAY['quick','practice'],0),
          ('plus','Плюс',30,12,ARRAY['quick','practice','mock'],199);

        CREATE TABLE user_subscription (
            user_id uuid PRIMARY KEY REFERENCES app_user(id) ON DELETE CASCADE,
            plan_id uuid NOT NULL REFERENCES subscription_plan(id),
            started_at timestamptz NOT NULL DEFAULT now(),
            updated_at timestamptz NOT NULL DEFAULT now(),
            activation_mode text NOT NULL DEFAULT 'coursework_demo' CHECK (activation_mode IN ('coursework_demo','payment'))
        );

        CREATE TABLE subscription_usage (
            user_id uuid NOT NULL REFERENCES app_user(id) ON DELETE CASCADE,
            period_start date NOT NULL,
            interviews_started integer NOT NULL DEFAULT 0 CHECK (interviews_started >= 0),
            PRIMARY KEY (user_id,period_start)
        );

        ALTER TABLE interview ADD COLUMN owner_user_id uuid NULL REFERENCES app_user(id) ON DELETE SET NULL;
        CREATE INDEX ix_interview_owner_created ON interview(owner_user_id, created_at DESC) WHERE owner_user_id IS NOT NULL;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DROP INDEX IF EXISTS ix_interview_owner_created;
        ALTER TABLE interview DROP COLUMN IF EXISTS owner_user_id;
        DROP TABLE IF EXISTS subscription_usage;
        DROP TABLE IF EXISTS user_subscription;
        DROP TABLE IF EXISTS subscription_plan;
        DELETE FROM app_role WHERE code='candidate';
        """);
}
