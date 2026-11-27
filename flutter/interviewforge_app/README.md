# InterviewForge mobile

Flutter/Dart client for Android and iOS.

## Run against the local API

Follow the repository [README](../../README.md) to create the local PostgreSQL role/database and configure the Groq API key in User Secrets. Start PostgreSQL, then run the API from the repository root:

```powershell
dotnet run --project src/InterviewForge.Api --launch-profile http
```

The API applies EF migrations and creates a repeatable demo profile/catalog before it starts accepting requests. The Android emulator default is `http://10.0.2.2:5181`. For iOS Simulator or a physical device, override the address with the host reachable from that device:

```powershell
flutter run --dart-define=API_BASE_URL=http://localhost:5181
```

Android debug builds allow cleartext HTTP for local development. Release builds should use HTTPS.

## Configuration

Set `API_BASE_URL` at build/run time. The client stores the active interview id locally and reloads its conversation from the API after restart. While an interview is open, it resumes SSE from the last event id after a disconnect with bounded exponential backoff; periodic polling remains as a recovery path.

Each interview uses a random bearer token stored in the device secure storage. The API stores only its SHA-256 hash and requires the token for interview state, answers, finish, reports, and SSE. The active interview id itself is kept in preferences; the access token is never stored there.
