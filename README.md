# GitHub Profile Analytics

REST API for querying GitHub profiles and computing activity metrics. Users register, authenticate with JWT, then fetch profile data and analytics for any GitHub username.

[![.NET build & test](https://github.com/StanislavKozachenko/GitHubProfileAnalytics/actions/workflows/ci.yml/badge.svg)](https://github.com/StanislavKozachenko/GitHubProfileAnalytics/actions/workflows/ci.yml)

## Tech stack

- **ASP.NET Core 10** — Web API
- **PostgreSQL 18** + **EF Core** (Npgsql)
- **JWT** access tokens + refresh tokens
- **Octokit.NET** — GitHub API client

## Getting started

**Prerequisites:** [.NET 10 SDK](https://dotnet.microsoft.com/download), [Docker](https://www.docker.com/)

```bash
# 1. Start PostgreSQL
docker compose up -d

# 2. Set secrets
cd src/GitHubProfileAnalytics
dotnet user-secrets set "ConnectionStrings:DefaultConnection" "Host=localhost;Port=5432;Database=github_analytics;Username=postgres;Password=postgres"
dotnet user-secrets set "Jwt:Key" "<random-256-bit-key>"
dotnet user-secrets set "Jwt:Issuer" "GitHubProfileAnalytics"
dotnet user-secrets set "Jwt:Audience" "GitHubProfileAnalytics"
dotnet user-secrets set "GitHub:Token" "<your-github-pat>"

# 3. Create the database tables
dotnet tool install --global dotnet-ef   # once
dotnet ef database update

# 4. Run
dotnet run
```

The API is available at `http://localhost:5270`; `dotnet run --launch-profile https` serves `https://localhost:7038` as well (needs a trusted development certificate: `dotnet dev-certs https --trust`).
Interactive API docs (Scalar) are available at `/scalar/v1` in development mode.

## Configuration

| Key | Description |
|-----|-------------|
| `ConnectionStrings:DefaultConnection` | PostgreSQL connection string; the application refuses to start without it |
| `Jwt:Key` | JWT signing key, at least 32 bytes; the application refuses to start without it |
| `Jwt:Issuer` | JWT issuer claim |
| `Jwt:Audience` | JWT audience claim |
| `GitHub:Token` | GitHub personal access token, used for the REST and the GraphQL API; the application refuses to start without it |
| `GitHub:TimeoutSeconds` | How long a single request to GitHub may take before the API answers `504` (optional, default `15`) |
| `ProfileCache:TtlHours` | How long a fetched profile is served from the database cache (optional, default `1`) |
| `AnalyticsCache:TtlHours` | How long computed analytics are served from the database cache (optional, default `1`) |
| `Auth:MinPasswordLength` | Minimum password length accepted on registration (optional, default `1`; a higher value such as `8` is recommended) |
| `ComparisonCache:TtlHours` | How long a comparison result is kept in memory (optional, default `1`) |
| `AuthRateLimit:PermitLimit` | How many requests to `/api/auth/*` one client may send per window (optional, default `20`; `0` turns the limit off) |
| `AuthRateLimit:WindowSeconds` | Length of that window (optional, default `60`) |
| `ReverseProxy:KnownProxies` | List of IP addresses and networks (`10.0.0.0/8`) of reverse proxies in front of the application (optional) |

Setting a cache TTL to `0` disables that cache. Database rows older than the TTL are deleted at startup and then every hour.

In production set these as environment variables using `__` as separator (e.g. `ConnectionStrings__DefaultConnection`).

### Behind a reverse proxy

Requests to `/api/auth/*` are limited per client address (per `/64` network for IPv6). Behind a reverse proxy that address is the one of the proxy, so all clients would share one limit. List the proxy in `ReverseProxy:KnownProxies`, e.g. `ReverseProxy__KnownProxies__0=172.18.0.0/16`; the client address is then taken from its `X-Forwarded-For` header. The header is ignored when it comes from any other address, because clients can send it too. A proxy on the same machine that connects through `localhost` is recognized without configuration.

## API

| Method | Endpoint | Description |
|--------|----------|-------------|
| `POST` | `/api/auth/register` | Create an account, returns an access/refresh token pair (`400` if the email or password is invalid, `409` if the email is taken) |
| `POST` | `/api/auth/login` | Exchange email and password for a token pair |
| `POST` | `/api/auth/refresh` | Exchange a refresh token for a new token pair |
| `GET` | `/api/github/users/{username}` | GitHub profile of a user |
| `GET` | `/api/github/{username}` | The same; cannot look up the users named `history` and `compare`, whose names are endpoints |
| `GET` | `/api/github/history?limit=100` | Usernames recently looked up by the current user, newest first; `limit` must be between 1 and 1000 (`400` otherwise), default 100 |
| `GET` | `/api/github/compare?users=user1,user2` | Analytics of two users side by side with a composite score and the winner |
| `GET` | `/api/analytics/{username}` | Profile, repository and activity metrics plus the weekly contribution graph; only public activity is counted |

`activity` and the contribution graph describe the past 30 days. `activity.totalEvents` and the graph are taken from the event list GitHub provides, which holds at most 300 events. The graph has an entry for every week (starting on Monday, UTC) of that period, with `0` for weeks without events. If the list is full, the graph starts with the week the list goes back to, because too little is known about the time before. Some listed events are dated before the period, because GitHub gives certain pull request events a date long before they happened; they count towards `activity.totalEvents` but not towards the graph. `activity.commits`, `activity.pullRequests`, `activity.reviews` and `activity.issues` do not depend on that list. They are the contributions GitHub credits to the user on the contribution graph of the profile page, public repositories only:

- `commits`: mainly commits to the default branch
- `pullRequests` and `issues`: the ones the user opened, also in forks; labeling, merging, closing and other events count only towards `activity.totalEvents` and the graph
- `reviews`: reviewed pull requests; several reviews of the same pull request count once, and replies on one's own pull request usually do not count

GitHub counts whole days, so the first day of the period is included completely. Organizations and apps have `0` for all four, because GitHub credits contributions only to users.

Commits make up 25% of the comparison score, opened pull requests and reviews together another 25%.

All endpoints except `/api/auth/*` require an `Authorization: Bearer <accessToken>` header. Access tokens are valid for 1 hour, refresh tokens for 7 days; a refresh token can be used only once, and only its SHA-256 hash is stored.

When a refresh token is presented again more than 30 seconds after its use, it may have been stolen. All refresh tokens that descend from the same login are then revoked, and the client has to log in again; other logins of the user are not affected. Access tokens that were already issued stay valid until they expire. Within the 30 seconds the repeated request is only answered with `401`, so a client that refreshes twice at the same time keeps its session and should go on with the token pair it did receive. Refresh tokens are deleted 30 days after they expire.

Requests to `/api/auth/*` above the limit (by default 20 per minute and client, all three endpoints together) are answered with `429` and a `Retry-After` header.

Emails are case-insensitive and are stored trimmed and lower-cased. Registration rejects a malformed email, a blank password, a password shorter than `Auth:MinPasswordLength` and a password longer than 72 bytes (the part BCrypt would silently ignore).

```bash
# Register and get tokens
curl -X POST http://localhost:5270/api/auth/register \
  -H "Content-Type: application/json" \
  -d '{"email": "user@example.com", "password": "<password>"}'

# Query analytics
curl http://localhost:5270/api/analytics/octocat \
  -H "Authorization: Bearer <accessToken>"
```

Errors are returned as [problem details](https://www.rfc-editor.org/rfc/rfc9457). Failures related to the GitHub username or the GitHub API map to:

| Status | Meaning |
|--------|---------|
| `400` | The username contains characters a GitHub login cannot have (anything but letters, digits, `-`, `_`, `[` and `]`); such a name is not sent to GitHub |
| `404` | GitHub user does not exist |
| `502` | GitHub API returned an unexpected error (e.g. the configured token was rejected) |
| `503` | GitHub API rate limit is exhausted; `Retry-After` is set when GitHub reports the reset time |
| `504` | GitHub API did not respond in time |

When a client disconnects, the application sends no further requests to GitHub for it. The lookup is then added to the history only if all data had already arrived.

## Upgrading

The application does not apply database migrations on startup. After updating, apply them before starting the new version (the connection string is taken from the `ConnectionStrings__DefaultConnection` environment variable or, if it is not set, from the `ConnectionStrings:DefaultConnection` user secret):

```bash
cd src/GitHubProfileAnalytics
dotnet tool install --global dotnet-ef   # once
dotnet ef database update
```

Version-specific notes:

- **1.8.1** — `contributionGraph` covers only the past 30 days, like the other activity metrics. A single event that GitHub dated years back used to add hundreds of weeks with a count of `0`. Such events no longer appear in the graph, so its counts can add up to less than `activity.totalEvents`. For very active users the graph starts where GitHub's event list ends. Results cached before the update keep the old graph until `AnalyticsCache:TtlHours` passes.
- **1.8.0** — `activity.pullRequests`, `activity.reviews` and `activity.issues` are taken from the GitHub GraphQL API like `activity.commits`, so all four cover the same 30 days. They used to be counted from GitHub's list of at most 300 events, which covers only a few days for very active users; for them the numbers rise, and comparison scores change. Several reviews of the same pull request now count once, replies on one's own pull request usually no longer count as reviews, and organizations and apps get `0`. Results cached before the update keep the old numbers until `AnalyticsCache:TtlHours` passes.
- **1.7.0** — rows of `ProfileCaches` and `AnalyticsCaches` that are older than the cache TTL are deleted at startup and then every hour. They were never served, only kept.
- **1.7.0** — `contributionGraph` also contains the weeks without events, with a count of `0`. It used to skip them and was empty for a user without events.
- **1.7.0** — migration `AddRefreshTokenFamily` adds the column `FamilyId` and its index to `RefreshTokens`. Apply it before starting the new version, which cannot log in or refresh without the column; an older version that is still running keeps working. The table is locked while the migration runs. Tokens that were already issued stay valid, but the ones issued before the update are not linked to each other: reusing one of them does not revoke its successors.
- **1.7.0** — presenting a used refresh token again after more than 30 seconds revokes all tokens of the same login. Clients that share one login between several processes or tabs must always use the newest token. Refresh tokens that expired more than 30 days ago are deleted at startup and then every hour.
- **1.7.0** — `activity.pullRequests` and `activity.issues` count only opened pull requests and issues instead of every event such as labeling or merging, so the numbers are lower and comparison scores change. Results cached before the update keep the old numbers until `AnalyticsCache:TtlHours` passes.
- **1.6.0** — the application no longer starts when `GitHub:Token` or `ConnectionStrings:DefaultConnection` is missing or empty; check the configuration before deploying.
- **1.6.0** — a username that cannot be a GitHub login is answered with `400` instead of `404`.
- **1.6.0** — `activity.commits` is no longer always `0`: it is the number of commits of the past 30 days, taken from the GitHub GraphQL API. Comparison scores change accordingly. Results cached before the update keep the old numbers until `AnalyticsCache:TtlHours` passes.
- **1.6.0** — migration `AddCacheAndHistoryIndexes` removes duplicate rows from `ProfileCaches` and `AnalyticsCaches`, keeping the newest row of each username, and adds a unique index to both tables and an index to `SearchHistories`. Apply it before starting the new version, which cannot store cache entries without the unique indexes. Writing to these tables waits while the migration runs.
- **1.6.0** — `/api/auth/*` is limited to 20 requests per minute and client address and answers `429` above that. If the application runs behind a reverse proxy, set `ReverseProxy:KnownProxies`; otherwise all clients share one limit.
- **1.5.0** — the application no longer starts when `Jwt:Key` is missing, empty or shorter than 32 bytes, or when `Jwt:Issuer` or `Jwt:Audience` is empty; check the configuration before deploying. `GET /api/github/history` rejects `limit` above 1000 with `400`.
- **1.5.0** — migration `HashRefreshTokens` replaces stored refresh tokens with their SHA-256 hashes. Tokens that were already issued keep working, nobody has to log in again. Instances of an older version that are still running during the rollout cannot refresh tokens until they are replaced (clients get `401` and have to log in again), so apply the migration and switch versions together. Rolling the migration back deletes all refresh tokens.
- **1.4.0** — migration `AddUniqueUserEmailIndex` adds a unique index on `Users.Email`. It fails if the table contains two rows with exactly the same email; find them with `SELECT "Email" FROM "Users" GROUP BY "Email" HAVING count(*) > 1` and remove the duplicates first. The new optional setting `Auth:MinPasswordLength` defaults to `1`.

## Tests

From the root of the repository:

```bash
cd src
dotnet test
```

Integration tests use [Testcontainers](https://testcontainers.com/) — Docker must be running.

## Code style and CI

Every pull request must pass the `build` check, which fails on compiler warnings and on formatting differences. Run the same checks locally from `src/` before pushing:

```bash
dotnet build -warnaserror
dotnet format --verify-no-changes
dotnet tool restore
dotnet csharpier check .     # "dotnet csharpier format ." fixes the formatting
```

CI also runs [Stryker](https://stryker-mutator.io/docs/stryker-net/introduction/) mutation tests for the code changed in the pull request, without the integration tests (see `src/stryker-config.json`). Pull requests that only touch documentation skip the build and tests.
