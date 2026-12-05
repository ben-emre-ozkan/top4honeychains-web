# TOP4HoneyChains – rules for this repo

## Scope
- The live app is `TOP4HONEYCHAINS/TOP4HoneyChains.Web` (.NET 8 MVC, EF Core, ASP.NET Identity).
- Do **not** modify `TOP4HoneyChains.API` (unused template) or `TOP4HoneyChainsWebApps` (legacy, nested git repo).
- Background: `docs/ARCHITECTURE.md`. Deploy steps: `docs/GO-LIVE.md`. Keep both up to date when a change affects them.

## Build and run locally
- Build: `dotnet build TOP4HONEYCHAINS/TOP4HoneyChains.Web` (must be 0 errors).
- Tests: `dotnet test TOP4HONEYCHAINS/TOP4HoneyChains.Web.Tests` (xUnit; must pass). `Category=E2E` tests host the app against a throw-away LocalDB database `TOP4HoneyChainsE2E` (schema from the EF model, reference tables copied from the local database, no personal data); stop the running app first so the build is not locked.
- Run: `dotnet run --project TOP4HONEYCHAINS/TOP4HoneyChains.Web --launch-profile http` → http://localhost:5255 (the profile sets `ASPNETCORE_ENVIRONMENT=Development`; `appsettings.Development.json` switches the organization model on, as on the live server).
- DB: `(localdb)\MSSQLLocalDB`, database `TOP4HoneyChainsDb`. The connection string lives in `appsettings.Development.json`; never edit the connection string in `appsettings.json`.
- QR generation uses System.Drawing, so the app runs on Windows only.
- E-mail: local SMTP settings live in `dotnet user-secrets` and point to smtp4dev (`localhost:2525`, web UI http://localhost:5100). Install with `dotnet tool install -g Rnwood.Smtp4dev` and run `smtp4dev --urls=http://localhost:5100 --smtpport=2525 --db=""`. Never test mail with the Gmail settings from `appsettings.json`.
- Local login: a local-only test admin `zz_local_admin` (email `zz.local.admin@example.invalid`) exists in the LocalDB copy only, in the Administrator role. The password is kept by the user, not in the repo. Never use real users' accounts.
- sqlcmd: pass `-I` (QUOTED_IDENTIFIER ON) for any DML, otherwise deletes fail on indexed tables.

## Data safety
- The local DB is a **copy of production with real personal data**.
  - Never print rows from tables that hold personal data (AspNetUsers, Beekeepers, Apiaries, ApiaryPhotos, Wholesalers, …). Counts and schema only.
  - Create test data through the app, use obviously fake values (e.g. `zz_test_*`, `@example.invalid`), and delete it afterwards.
  - Don't take screenshots of pages that list personal data (beekeepers, apiaries, batches with beekeeper names). Playwright MCP output in `.playwright-mcp/` (git-ignored) can contain such data; delete it after a session.
- Never connect to production or any other remote server or database (e.g. `SAHINAYDIN-PC`). The only allowed git remote is `git push` to `origin`.
- Package registries (nuget.org, npm) are allowed for development dependencies (restore, tools such as smtp4dev); the rule above is about production and remote servers and databases only.

## Assistant: data and provider rules (branch feat/assistant, docs/design/assistant-brief.md section 6)
- The model provider's API may be called, only through the assistant's own model layer and alias vault (`Services/Assistant/`). Never paste database rows, personal data or passwords into a prompt, a test script or a report.
- `TOP4HoneyChainsDb` holds real personal data. The assistant with a real provider never runs against it: with a provider other than `Fake`, `Features:Assistant` is honoured only when the database name is listed in `Assistant:AllowedDatabases` (startup guard).
- Development database: the LocalDB database `TOP4HoneyChainsAssistant`, built like a fresh installation (install scripts, all migrations, then `create-test-set`), so it holds only reference data and the TEST cast. Never print the generated passwords; they stay in the folder the command writes.
- `run-assistant.ps1` (repo root, modelled on `run-demo.ps1`) starts the app on port 5256 against that database with the switch on and the fake SMS provider; it reads the provider and the key from user-secrets or the environment and falls back to `Fake`.
- A provider's free tier may use submitted content to improve its products and let people review it. The rule is the same on every tier: only test data and aliases ever go to a provider.
- The key (`Assistant:ApiKey`) lives in user-secrets or an environment variable only; never in a tracked file, a log or a report.
- Measurement runs use the E2E database only (brief section 9).
- This branch is not merged into `main` and not tagged until the owner decides (brief section 10).

## Database changes
- Business tables are database-first. EF migrations cover Identity tables only.
- Every schema change is a new numbered SQL script in `db/migrations/` (`001_description.sql`, `002_…`). Scripts must be:
  - idempotent (guard with `IF NOT EXISTS` / `COL_LENGTH` / `OBJECT_ID`);
  - additive and backward-compatible only: no drops, renames or type narrowing;
  - compatible with SQL Server 2019 (compatibility level 150).
- Apply the script to the local DB, then keep the EF model (`Data/TOP4HoneyChainsContext.cs`, `Models/Entities/`) in sync.
- Add a line to `docs/GO-LIVE.md` if a script needs a manual step.
- Never produce `.bak` files or database dumps for deployment.

## Secrets
- Secrets never go into tracked files.
- Locally, use `dotnet user-secrets` (the Web csproj has a `UserSecretsId`).
- `appsettings.json` holds placeholders only; real values live in server-side config.

## Workflow
- Create one branch per work item: `fix/…` or `feat/…`, branched from `main`. `main` is the development line; releases are tagged at deployment.
- Keep changes scoped to the work item. Don't refactor unrelated code.
- Before committing:
  - build with 0 errors;
  - run the app and verify the change in the browser (Playwright MCP is available), including the security-relevant negative cases.
- A branch whose checks above passed may be merged into `main` and `main` pushed to `origin` without asking.
- **Ask the user first** before creating or pushing a tag, before any deployment, and before running a script that deletes or changes data (the local test-data cleanup of your own `zz_test_*` records is exempt).
- Nothing is deployed piecemeal. Everything goes live together via `docs/GO-LIVE.md`.

## Documentation
- Update docs only when a decision or the deploy steps change (`docs/DECISIONS.md`, the migration list in `docs/GO-LIVE.md`).
- No new summary documents unless the user asks for one.

## Language
- Code, comments, commits, docs and reports to the user: English. Reports at most 5 lines unless the user asks otherwise.
- Exception: `docs/LIMITS-TO-VERIFY-TR.md` stays in Turkish; it is meant for a Turkish laboratory.
