# API V2 replacement deployment: R01–R05

The release target is API V2 replacing API V1 while continuing to serve **Web V1**. Web V2 is a later phase. No production deployment or application database change is included in this change.

## R01: production container

The Docker build now copies `Contracts/`; `.dockerignore` includes that directory in the source allowlist. Production still excludes application settings, database files, deployment secrets, tests and Git history, and runs as a non-root user.

Run `docker build --pull -t negosuite-api-v2:r01-r05 .`, then `scripts/Test-Container.ps1 -Image negosuite-api-v2:r01-r05`. An ordinary local publish alone does not close container verification.

## R02–R04: AI/chat withdrawn

Removed `AIController`, `ChatController`, `AIDbSchema`, the DeepSeek HTTP-client registration and provider configuration. No feature flag can re-enable the removed actions. These six method/path pairs are intentionally withdrawn and return 404 with or without authentication:

- `GET /api/ai/test`
- `POST /api/ai/query`
- `GET /api/chats`
- `GET /api/chats/messages`
- `PUT /api/chats/{id}`
- `DELETE /api/chats/{id}`

This is the approved exception to V1 route parity: 249 of the original 255 actions remain required; V2 has 291 actions after removing the six chat actions. Chat persistence models/tables, saved history and `enableAIChatBot` role fields remain solely for data/schema compatibility. There is no chat API operation using them. No chat data is deleted or migrated.

Web V1 removes both desktop/mobile AI buttons and the permission toggle. At the user's request, the chat module and its API service source files are preserved but unused; the application no longer loads the chat route. Old `/chat` bookmarks redirect to the dashboard. Existing role flag values are preserved on ordinary edits; new roles default to false. The separate Fuse demo quick-chat implementation is not the retired AI integration and is not changed. Web V2 and the read-only V1 reference snapshot are not modified in this phase.

Deploy the small Web V1 update before or alongside the API replacement. Previously cached Web V1 builds may still show the old button until refreshed, but removed server endpoints remain inaccessible. Verify desktop/mobile layout, old bookmarks, sign-in, role editing and a normal business workflow in the actual Web V1 build.

## R05: external configuration

The user's deletion of `DoConfig/negosuite-api-secret.yml` is preserved. The path and local runtime env files are ignored. `DoConfig/runtime.env.example` documents required keys without credentials; `AppUrl` must point to the deployed **Web V1** frontend so invitation/reset links return there.

Tracked application settings have their credential values cleared, and the obsolete commented database connection string was removed from the EF context. Existing local credentials were moved to .NET development user-secrets with ID `negosuite-api-v2`, loaded by the existing default host in Development. User-secrets are local development storage, not an encrypted production vault. The temporary `Authentication:EnforceSingleWebSession=false` development override is unchanged. Never print or commit user-secret values. Configure development keys with `dotnet user-secrets` or environment variables on other machines.

Production reads configuration from environment variables/the external secret store. Provision the Kubernetes Secret **negosuite-api-secret** in the existing deployment namespace; keep the deployment's `secretRef`. Use the same API hostname and the intended Web V1 audience/AppUrl. Do not create a secret manifest containing real values in this repository. `scripts/Test-RepositorySecrets.ps1` checks known configuration keys/paths without echoing values and runs in the existing manual CI workflow; it is not a full secret-history scanner.

### R05 operational closure remains required

File deletion and sanitization do **not** revoke old values in Git history. Before closing R05 operationally:

1. Review the committed deletion and sanitized configuration changes.
2. Rotate any real exposed database, SMTP, Metabase and JWT credentials; revoke the retired DeepSeek key. Also review previously committed storage credentials and any retained legacy token/login keys with their owners. Review history/access without copying values into tickets or logs.
3. Provision replacement values through the deployment secret store and verify the required integrations with Web V1. Plan JWT rotation/refresh/re-login explicitly. Do not reuse example or old committed signing keys.
4. Confirm the previous credentials no longer work. Record owner/date/evidence without secret values.

No live credential rotation, cluster secret update, history rewrite, registry push or deployment has been performed by this implementation. These require the identified target/account and operational coordination. Removing a file does not erase earlier commits or other clones, and history rewriting alone does not replace rotation.

## Scope boundary for the Web V1 cutover

This change does not close R06 (reset identifier), R07 (customer-list EWT default), R08 (session enforcement), R09/R10 (CI/readiness), R11 (V1/V2 identity claims), R12 (unpaid-invoice EWT field names), or R13 (stale journal test). R06, R11 and R12 in particular must be resolved before treating API V2 as a drop-in replacement for Web V1. An overall deployment approval is not implied by closing the AI/container findings.

## Verification record

See `deployment-r01-r05-verification.json` for checks actually run. Targeted retirement tests cover anonymous/authenticated 404 responses and Swagger exclusion without a reachable database. Container smoke tests include all six removed routes. Live Web V1 and rotated-secret acceptance remain separate gates.

Subsequent compatibility fixes: see [R06/R07/R12 follow-up](web-v1-compatibility-r06-r07-r12.md), including the targeted R13 regression correction. The scope boundary above describes the original R01-R05 change.
