# AGENTS.md — KYC AI Platform

## Project Overview

**KYC AI Platform** is an on-prem, self-hosted Know Your Customer stack for corporate credit in Portugal. It automates corporate KYC: entity resolution, sanctions/PEP/adverse-media screening, document ingestion (OCR/LLM field extraction), risk scoring, and narrative report generation via the **CodeForge harness** (OpenAI-compatible LLM endpoint). Workflows are designed around BdP (Banco de Portugal) compliance expectations: analyst/supervisor review gates, append-only audit trail, PAC screening, and retention.

Repository: `github.com/vitorcastro78/KYC` · License: **AGPL-3.0**

## Stack

| Layer | Technology |
| --- | --- |
| Backend / UI | .NET 9, Blazor (web UI + background workers) |
| Database | PostgreSQL (host port `5433` in Docker) |
| Messaging | RabbitMQ (management UI on `15672`) |
| AI / scoring | CodeForge harness / OpenAI-compatible LLM endpoint (`LLM__BaseUrl`), model via `DEFAULT_LLM_MODEL` |
| Screening sources | OFAC, EU FSF, OpenSanctions, NewsAPI, ICIJ |
| Packaging | Docker Compose, GHCR image (`kyc`), npm + PyPI SDK (`kyc-ai-platform`) |
| CI | GitHub Actions (`.github/workflows/ci.yml`) |

## Build / Run / Test

### Docker (recommended full stack)

```bash
cp .env.example .env      # then edit secrets
docker compose up --build -d
```

Helper scripts (prefer these over hand-written compose commands):

```bash
./scripts/docker-run.sh --build          # Linux/macOS
.\scripts\docker-run.ps1 -Build          # Windows
```

Endpoints: Web UI `http://localhost:8080`, health `http://localhost:8080/health`, RabbitMQ mgmt `http://localhost:15672`, Postgres `localhost:5433`. Seed admin: `admin@kyc.local` / `ChangeMe@1234` (override `KYC_ADMIN_PASSWORD`).

### Local .NET

```bash
dotnet build KYC.sln
dotnet run --project src/<web project>
dotnet test
```

### Tests

Run `dotnet test` from the repo root (solution-level). Tests live under `tests/`. CI runs the same build + test path — if it fails locally, it will fail in CI.

## Key Directories

| Path | Purpose |
| --- | --- |
| `src/` | Application source: Blazor web UI, workers, domain/persistence code |
| `tests/` | Unit/integration tests |
| `sdk/` | Client SDKs published to npm and PyPI (`kyc-ai-platform`) |
| `scripts/` | Docker/dev helper scripts (`docker-run.sh`, `docker-run.ps1`) |
| `docker/` | Dockerfiles and image assets |
| `deploy/` | Deployment/VPS assets |
| `docs/` | Documentation |
| `.github/` | CI workflows |
| Compose files | `docker-compose.yml` (base), `.db.yml`, `.ghcr.yml`, `.prod.yml` |
| `version.txt`, `CHANGELOG.md` | Versioning and release notes |

## Configuration

- All secrets and environment-specific values come from `.env` (copy `.env.example`). Never hardcode.
- Key vars: `POSTGRES_PASSWORD`, `RABBITMQ_PASSWORD`, `KYC_ADMIN_PASSWORD`, `LLM_BASE_URL`, `LLM_API_KEY`, `DEFAULT_LLM_MODEL`, `KYC_WEB_PORT`, `POSTGRES_HOST_PORT`, `OPENSANCTIONS_API_KEY`, `NEWSAPI_*`.
- Compose overlays are additive — keep `docker-compose.yml` as the base and add behavior via overlays rather than editing it per-environment.

## Conventions

- Target **.NET 9**; keep language features consistent with the rest of `src/`.
- Follow `cursorrules.md` and `CONTRIBUTING.md` in the repo root — they are the authoritative style/process rules.
- Keep README badges, `version.txt`, and `CHANGELOG.md` in sync when changing versions or publishing.
- Screening integrations are external and rate-limited: run them in parallel where the pipeline allows, and treat each provider behind a configurable client (API key from env, timeouts, graceful degradation when a provider is unavailable).
- Audit trail is **append-only**. Never update or delete audit records; add new ones.
- Human review gates (analyst → supervisor) must not be bypassed by automation; automated steps produce proposals, not final decisions.
- Scoring must remain explainable: persist the narrative/rationale alongside the score (Art. 22 / GDPR-oriented explainability).

## Do

- Read the relevant `src/` module and existing tests before adding behavior.
- Add or update tests for any new screening source, scoring rule, or workflow state change.
- Update `.env.example` whenever you introduce a new environment variable.
- Update `docs/` and `README.md` for user-visible changes; add a `CHANGELOG.md` entry.
- Verify the stack boots (`/health`) after changes to compose files, Dockerfiles, or startup config.
- Keep SDK (`sdk/`) changes backward compatible — they are published packages.

## Don't

- **Never commit secrets.** `.db-password`, `.hostinger-token`, `.vps-key`, `.vps-key.pub`, `wf.b64`, `wf.json` are local/credential artifacts — do not read, print, echo, or commit them, and do not add them to docs or logs.
- Don't weaken AGPL-3.0 licensing or add dependencies with incompatible licenses without flagging it.
- Don't invent screening results, risk scores, or audit entries — no fabricated data in code, fixtures, or docs.
- Don't bypass review gates, audit logging, or retention rules "for speed".
- Don't hardcode ports, passwords, model names, or API endpoints; use env vars.
- Don't edit generated compose overlays in ways that break the base `docker-compose.yml` contract.
- Don't run destructive DB commands (drop/reset) against a real or seeded database without explicit instruction.
- Don't push, tag releases, or publish to GHCR/npm/PyPI unless explicitly asked.

## Quick Checklist Before Finishing a Task

1. `dotnet build` and `dotnet test` pass.
2. New env vars documented in `.env.example` and README config table.
3. Tests added for new logic.
4. CHANGELOG/docs updated if user-visible.
5. No secrets or credentials touched or exposed.