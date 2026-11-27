# InterviewForge

InterviewForge contains an ASP.NET Core API, PostgreSQL persistence and a Flutter/Dart mobile app (`flutter/interviewforge_app`). The API applies EF migrations and a repeatable demo seed on startup.

## Local development on Windows

Docker is not required when PostgreSQL is already installed locally.
For the current development workspace, PostgreSQL 17 is already running, the local `interviewforge` role and database have been created, all three EF migrations have been applied, and the demo profile is seeded. The API was started at `http://localhost:5181`; use the setup steps below only when reproducing this environment on another machine.

### 1. Create the local database role and database

Connect to PostgreSQL as an administrator (for example, from pgAdmin Query Tool or `psql -U postgres`) and run:

```sql
DO $$ BEGIN
    IF NOT EXISTS (SELECT FROM pg_roles WHERE rolname = 'interviewforge') THEN
        CREATE ROLE interviewforge LOGIN PASSWORD 'interviewforge_dev';
    ELSE
        ALTER ROLE interviewforge WITH LOGIN PASSWORD 'interviewforge_dev';
    END IF;
END $$;
```

Create the database once in pgAdmin (Databases → Create → Database, owner `interviewforge`) or run this `psql` command as the PostgreSQL administrator (skip it if the database already exists):

```powershell
createdb -U postgres -O interviewforge interviewforge
```

If the database already exists, grant ownership/connection rights as an administrator:

```sql
ALTER DATABASE interviewforge OWNER TO interviewforge;
GRANT ALL PRIVILEGES ON DATABASE interviewforge TO interviewforge;
```

The default connection string is in `src/InterviewForge.Api/appsettings.json`. Override it with `ConnectionStrings__Default` when local PostgreSQL uses a different port or credentials.

### 2. Configure Groq for this development machine

The API defaults to Groq `openai/gpt-oss-20b` with JSON output capped at 4096 tokens. Requests are serialized in-process and transient 429/5xx responses receive bounded retries. Free-tier limits can still postpone or fail AI jobs. Store the key in User Secrets (it is not written to the repository):

```powershell
dotnet user-secrets --project src/InterviewForge.Api set "Groq:ApiKey" "YOUR_GROQ_API_KEY"
```

Alternatively, provide `GROQ_API_KEY` as an environment variable. Without a key the API can start, but AI-backed interview generation, routing, evaluation and narrative generation will fail and retry/dead-letter.

For a live classroom presentation when the AI provider is unavailable or rate-limited, the API also has a Development-only deterministic demo mode. It runs the same queue, interview, and report pipeline, but its routing and scores are explicitly heuristic, not AI results. Enable it locally with:

```powershell
dotnet user-secrets --project src/InterviewForge.Api set "InterviewForge:DemoMode" "true"
```

Disable it again for Groq-backed operation:

```powershell
dotnet user-secrets --project src/InterviewForge.Api remove "InterviewForge:DemoMode"
```

Build the matching demo APK with a visible in-app label:

```powershell
cd flutter/interviewforge_app
flutter build apk --debug --dart-define=DEMO_MODE=true
```

### 2.1. Bootstrap the catalog administrator

Staff self-registration is disabled. Set a local administrator email and a unique password (at least 12 characters) in User Secrets before the first API start:

```powershell
dotnet user-secrets --project src/InterviewForge.Api set "AdminBootstrap:Email" "admin@example.local"
dotnet user-secrets --project src/InterviewForge.Api set "AdminBootstrap:Password" "YOUR_UNIQUE_LOCAL_PASSWORD"
```

The first start creates the account with a password hash and the `admin` role. Later starts do not reset the password. The administrator can create catalog editors and expert reviewers in the Flutter admin area. Admin access tokens expire after 12 hours, are stored hashed in PostgreSQL, and can be revoked by signing out. Login is rate limited and locks an account for 15 minutes after five consecutive failed attempts.

For coursework demonstration, Development also seeds three simple role accounts when `InterviewForge:DemoRoleAccounts=true`:

| Login | Password | Role |
|---|---|---|
| `admin@admin` | `admin` | Administrator |
| `caed@caed` | `caed` | Catalog editor |
| `exre@exre` | `exre` | Expert reviewer |

These demo accounts are created only when first absent; if the earlier `admin`, `caed`, or `exre` demo login exists, Development renames it to the corresponding address-style login while preserving its password and role. Passwords are never reset on later API starts. Do not enable `DemoRoleAccounts` outside Development or use these credentials with real data. The unified Flutter sign-in routes each account to the candidate or staff area based on its assigned role.

### 3. Start the API

From this repository directory:

```powershell
dotnet run --project src/InterviewForge.Api --launch-profile http
```

At startup the API applies pending migrations and seeds the demo Backend Engineer profile and its criteria. Swagger is available at `http://localhost:5181/swagger` in Development.

### 4. Start the Flutter app

For Android Emulator, the default API address is `http://10.0.2.2:5181`:

```powershell
cd flutter/interviewforge_app
flutter pub get
flutter run
```

For iOS Simulator use `flutter run --dart-define=API_BASE_URL=http://localhost:5181`. For a physical phone, use the development computer's LAN address and allow that port through the local firewall. Local HTTP is for debug only; release builds must use HTTPS.

## Evaluation and current scope

EvalHarness instructions and Golden Set schema are in `data/golden-set/README.md`. The current 30-example course reference set is assistant-curated for exercising validation and metrics; it is not independent ground truth. Synthetic readiness simulation is available with `dotnet run --project src/InterviewForge.EvalHarness -- simulate-readiness`.
