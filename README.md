# LPCS.LicenseService

The optimization and pricing engine of the LPCS platform.

It reads the Microsoft 365 usage data collected by **LPCS.ImportService**, works out
the cheapest licence that still covers what each user actually uses, resolves prices
through a 3-level pricing hierarchy (SuperAdmin → Reseller → Tenant), and serves every
dashboard and report endpoint for tenants, resellers and the super admin.

> **Architecture, API reference, flows and known issues live in [`CLAUDE.md`](./CLAUDE.md).**
> This file covers local setup only.

---

## Related services

The three LPCS backend services share one PostgreSQL database and one JWT signing key.

| Service | Repo | Local path | HTTPS / HTTP |
|---|---|---|---|
| LPCS.AuthService | `MoriKatwar/LPCS.AuthService` | `../LPCS.AuthService` | `7001` / `5094` |
| LPCS.ImportService | `MoriKatwar/LPCS.ImportService` | `../LPCS.ImportService` | `7078` / `5070` |
| **LPCS.LicenseService** | `MoriKatwar/LPCS.LicenseService` | *(this repo)* | `7013` / `5011` |

---

## Prerequisites

- **.NET 8 SDK** — `dotnet --version` should report `8.x`
- **PostgreSQL 14+** — one database shared by all three services
- **Azure AD app registration** per M365 tenant you want to sync
  (Graph application permissions: `User.Read.All`, `Directory.Read.All`,
  `Reports.Read.All`, `DeviceManagementManagedDevices.Read.All`,
  `AuditLog.Read.All`, `ThreatHunting.Read.All`)
- **Partner Center account** with an Admin Agent user — only needed for live
  price-sheet imports. Without it, seed prices from the built-in catalog instead
  (see step 6).

---

## 1. Clone all three repos side by side

```bash
mkdir -p "LPCS Backend" && cd "LPCS Backend"
git clone git@github-devx:MoriKatwar/LPCS.AuthService.git
git clone git@github-devx:MoriKatwar/LPCS.ImportService.git
git clone git@github-devx:MoriKatwar/LPCS.LicenseService.git
```

Layout is `LPCS Backend/<Repo>/<Repo>/*.csproj` — the project lives one level inside
the repo folder.

## 2. Database

```bash
createdb LPCS_Dev
```

**EF migrations do not run at startup** — the calls are commented out in
`Program.cs` in both LicenseService and ImportService. Apply the schema manually,
either from your DBA-provided SQL dump or by generating it once:

```bash
cd LPCS.AuthService/LPCS.AuthService
dotnet ef migrations add Init
dotnet ef database update
```

Table ownership per service is listed in `CLAUDE.md` §3. Bring AuthService's tables
up first — the other two read from them.

## 3. Configuration

Each service reads `appsettings.json` / `appsettings.Development.json`.
The values below must be **identical across all three services** or JWTs issued by
AuthService will be rejected by the others:

```jsonc
"ConnectionStrings": {
  "DefaultConnection": "Host=localhost;Port=5432;Database=LPCS_Dev;User Id=postgres;Password=<yours>;SSL Mode=Disable"
},
"JwtSettings": {
  "Key": "<same 32+ char secret everywhere>",
  "Issuer": "LPCS.AuthService",
  "Audience": "LPCS.Client",
  "DurationInMinutes": 60
}
```

> **Do not commit real secrets.** The tracked `appsettings.json` files currently
> contain a DB password, the JWT key, and Azure AD / Partner Center client secrets.
> Use user-secrets locally and environment variables in deployed environments:
>
> ```bash
> cd LPCS.LicenseService/LPCS.LicenseService
> dotnet user-secrets init
> dotnet user-secrets set "ConnectionStrings:DefaultConnection" "Host=localhost;..."
> dotnet user-secrets set "JwtSettings:Key" "..."
> ```

### LicenseService-specific settings

```jsonc
"PartnerCenter": {
  "TenantId": "", "ClientId": "", "ClientSecret": "",
  "Resource": "https://api.partner.microsoft.com",
  // MUST match the redirect URI registered in Azure AD, including the port
  "RedirectUri": "https://localhost:7013/api/pricing/auth/callback"
},
"PriceSheetJob": {
  "Markets": "US,GB,NL,DE,FR",
  "CurrencyCodes": "USD,GBP,EUR,EUR,EUR",
  "RunOnStartup": false          // true = import immediately on boot
}
```

Serilog writes to console plus `/var/log/lpcs/lpcs-license-*.txt` and
`lpcs-license-audit-*.txt`. On macOS create the directory first, or repoint the
`Serilog.WriteTo[].Args.path` values at a local folder:

```bash
sudo mkdir -p /var/log/lpcs && sudo chown "$USER" /var/log/lpcs
```

### ImportService-specific settings

```jsonc
"SyncJob": { "IntervalHours": 24, "ReportPeriod": 90 }
```

`ScheduledSyncJob` waits 2 minutes after startup, then syncs every tenant that has an
active `sso_providers` row. Raise `IntervalHours` while developing so it doesn't fire
mid-debug.

### AuthService-specific settings

```jsonc
"AzureAd":       { "CallbackUrl": "https://localhost:7001/api/auth/Sso/callback" },
"GraphSettings": { "ClientId": "...", "ClientSecret": "...", "TenantId": "...",
                   "SkipM365Verification": true }   // true = skip Graph checks on register
```

Keep `SkipM365Verification: true` locally unless you're specifically testing tenant
verification.

## 4. Restore, build, run

```bash
# from "LPCS Backend"
dotnet restore LPCS.AuthService/LPCS.AuthService
dotnet restore LPCS.ImportService/LPCS.ImportService
dotnet restore LPCS.LicenseService/LPCS.LicenseService

dotnet build LPCS.LicenseService/LPCS.LicenseService
```

Run each in its own terminal (order matters only for the first token):

```bash
dotnet run --project LPCS.AuthService/LPCS.AuthService      --launch-profile https   # 7001
dotnet run --project LPCS.ImportService/LPCS.ImportService  --launch-profile https   # 7078
dotnet run --project LPCS.LicenseService/LPCS.LicenseService --launch-profile https  # 7013
```

Swagger (Development environment only):

- https://localhost:7001/swagger — Auth
- https://localhost:7078/swagger — Import
- https://localhost:7013/swagger — License

Click **Authorize** in Swagger and paste `Bearer <accessToken>`.

If HTTPS complains about the dev certificate:

```bash
dotnet dev-certs https --trust
```

## 5. Smoke test — end to end

```bash
AUTH=https://localhost:7001
IMPORT=https://localhost:7078
LICENSE=https://localhost:7013

# 1. Create a reseller + its admin
curl -k -X POST $AUTH/api/auth/register/reseller \
  -H 'Content-Type: application/json' \
  -d '{"companyName":"Acme CSP","contactEmail":"admin@acme.test","password":"P@ssw0rd!","adminRoleName":"reseller_admin"}'

# 2. Log in → grab accessToken
TOKEN=$(curl -sk -X POST $AUTH/api/auth/login \
  -H 'Content-Type: application/json' \
  -d '{"email":"admin@acme.test","password":"P@ssw0rd!"}' | jq -r .accessToken)

# 3. Create a tenant under that reseller
curl -k -X POST $AUTH/api/auth/register/tenant -H "Authorization: Bearer $TOKEN" \
  -H 'Content-Type: application/json' \
  -d '{"resellerId":"<RESELLER_ID>","tenantName":"Contoso","email":"admin@contoso.test","password":"P@ssw0rd!"}'

# 4. Register the tenant's Azure AD app — required before any sync
curl -k -X POST $AUTH/api/auth/Sso/provider -H "Authorization: Bearer $TOKEN" \
  -H 'Content-Type: application/json' \
  -d '{"tenantId":"<TENANT_ID>","providerName":"Microsoft365","clientId":"<AAD_CLIENT_ID>","clientSecret":"<AAD_SECRET>","authorityUrl":"https://login.microsoftonline.com/<AAD_TENANT_ID>","scopes":["https://graph.microsoft.com/.default"],"contactDomain":"contoso.test","slug":"contoso"}'

# 5. Pull M365 data
curl -k -X POST $IMPORT/api/Import/sync -H "Authorization: Bearer $TOKEN" \
  -H 'Content-Type: application/json' \
  -d '{"tenantId":"<TENANT_ID>","jobType":"full","reportPeriod":90}'

curl -k "$IMPORT/api/Import/summary/<TENANT_ID>" -H "Authorization: Bearer $TOKEN"

# 6. Seed the licence catalog + fallback prices (skip if importing from Partner Center)
curl -k -X POST "$LICENSE/api/pricing/catalog/seed" -H "Authorization: Bearer $TOKEN"

# 7. Run the optimization engine
curl -k -X POST $LICENSE/api/optimization/run -H "Authorization: Bearer $TOKEN" \
  -H 'Content-Type: application/json' \
  -d '{"tenantId":"<TENANT_ID>","resellerId":"<RESELLER_ID>","countryCode":"NL","currencyCode":"EUR"}'

# 8. Read the results
curl -k "$LICENSE/api/optimization/summary/<TENANT_ID>" -H "Authorization: Bearer $TOKEN"
curl -k "$LICENSE/api/optimization/recommendations/<TENANT_ID>?limit=20" -H "Authorization: Bearer $TOKEN"
curl -k "$LICENSE/api/dashboard/tenant/<TENANT_ID>?resellerId=<RESELLER_ID>" -H "Authorization: Bearer $TOKEN"
```

## 6. Live Partner Center prices (optional)

```bash
# Returns { loginUrl } — open it in a BROWSER, not curl.
curl -k "$LICENSE/api/pricing/auth/login" -H "Authorization: Bearer $TOKEN"

# After consenting, verify:
curl -k "$LICENSE/api/pricing/auth/status" -H "Authorization: Bearer $TOKEN"

# Import a market
curl -k -X POST $LICENSE/api/pricing/pricelist/import -H "Authorization: Bearer $TOKEN" \
  -H 'Content-Type: application/json' -d '{"market":"NL","currencyCode":"EUR"}'
```

The authorization code expires in ~60–90 seconds, so complete the browser redirect
immediately — a stalled redirect produces `AADSTS70008`. `PartnerCenter:RedirectUri`
must exactly match the redirect URI registered in Azure AD, port included.

---

## Troubleshooting

| Symptom | Cause / fix |
|---|---|
| `401` on Import/License with a valid Auth token | `JwtSettings:Key`, `Issuer` or `Audience` differ between services. `ClockSkew` is `0`, so machine clock drift also matters. |
| `403` on ImportService for a `super_admin` | ImportService policies use `RequireClaim("permission", …)` — a role alone doesn't satisfy them. The user's roles must actually map to the permission rows. See `CLAUDE.md` §4. |
| Sync returns `401 No valid Graph token` | No active `sso_providers` row for the tenant, or the Azure AD app lacks admin consent for the application permissions. |
| Sync job stuck at `running` | The collector threw before the status update. Check `sync_jobs.error_message` and the Serilog output. |
| `POST /api/optimization/run` returns all zeros | Nothing synced yet, or `license_component_map` is empty — run `POST /api/pricing/catalog/seed` first. |
| Everything shows `AlreadyOptimal` | No priced alternatives. Check `price_list_items` for the requested `countryCode`/`currencyCode`, or that `erp_commercial > 0` in the catalog. |
| 404 on `/api/pricing/effective` | No `price_list_items` row **and** no `license_component_map` entry for that SKU. |
| `NullReferenceException` in `PricingService` | Known bug on the catalog-ERP fallback path — see `CLAUDE.md` §8. |
| Serilog crashes on startup | `/var/log/lpcs` doesn't exist or isn't writable. |
| Swagger returns 404 | Swagger is Development-only. Set `ASPNETCORE_ENVIRONMENT=Development`. |

---

## Project layout

```
LPCS.LicenseService/
├── CLAUDE.md                      ← architecture, API reference, flows, gotchas
├── README.md                      ← you are here
└── LPCS.LicenseService/
    ├── Program.cs                 ← DI, JWT, authorization policies, Swagger, jobs
    ├── Controllers/               ← Pricing, Optimization, Dashboard, Reseller,
    │                                 SuperAdmin, SuperAdminReport, TenantReport
    ├── Services/                  ← the optimization engine + pricing engine
    ├── Domain/                    ← EF entities ([Table] / [Column] mapped)
    ├── DTOs/                      ← request/response records
    ├── Interfaces/                ← service abstractions
    ├── Infrastructure/            ← LicenseDbContext (+ read-only mirrors)
    └── Jobs/                      ← ScheduledPriceSheetJob (monthly)
```
