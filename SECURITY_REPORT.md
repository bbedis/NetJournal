# NetJournal — Security & Vulnerability Report

- **Date:** 2026-11-01
- **Scope:** Whole repository (`src/backend`, `src/frontend`, `k8s/`, `docker/`, `scripts/`, CI).
- **Method:** Targeted manual review of the security-relevant surface (LLM/annotation, OpenSearch, Postgres, RSS/scraper ingestion, MassTransit messaging, API auth, frontend, Kubernetes manifests, CI/CD, secrets handling).
- **Verdict:** No exploitable injection / XSS / deserialization / auth-bypass defect found in the application code. **One HIGH-severity live issue: plaintext infrastructure credentials committed to git history and not yet purged.** Several defense-in-depth gaps (documented below).

---

## Executive Summary

| ID | Severity | Category | Location | Status |
|----|----------|----------|----------|--------|
| H-1 | **HIGH** | Committed secrets / VCS history | `k8s/02-secrets.yaml` + `.gitignore` | **Open** |
| M-1 | MEDIUM | Weak / reused credentials | `k8s/02-secrets.yaml`, `k8s/10-postgres.yaml`, `k8s/11-rabbitmq.yaml` | Open |
| L-1 | LOW | No end-user auth (data open to all users) | `k8s/23-frontend.yaml`, `NetJournal.Search/Program.cs` | By-design — confirm |
| L-2 | LOW | No TLS in transit (plaintext creds on pod net) | `k8s/01-configmap.yaml`, `Program.cs` | Hardening |
| L-3 | LOW | OpenSearch security plugin disabled | `k8s/12-opensearch.yaml` | Hardening (mitigated by NetworkPolicy) |
| L-4 | LOW | No pod-level securityContext hardening | `k8s/20/21/22-*.yaml` | Hardening |
| L-5 | LOW | CI token echoed to pipeline log | `azure-pipelines.yml:43` | Low (depends on variable flag) |

**Verified SAFE** (no action needed): XSS, XXE, SQL injection, OpenSearch query injection, unsafe deserialization, exception info-leak, API-key comparison, secrets provisioning script, CORS. See §4.

---

## 1. HIGH

### H-1 — Committed plaintext credentials in git history + `.gitignore` gap
- **Severity:** HIGH
- **Confidence:** 0.90 (confirmed: `git show HEAD:k8s/02-secrets.yaml` returns content; `git check-ignore k8s/02-secrets.yaml` → **NOT IGNORED**; `git ls-files` still lists the file)
- **Location:** `k8s/02-secrets.yaml`, `.gitignore:10-11`, `scripts/provision-k8s-secrets.sh`
- **Description:**
  `k8s/02-secrets.yaml` (tracked, present in HEAD `1532a26` and all prior history) stores infrastructure credentials in **plaintext** `stringData`:
  ```
  POSTGRES_PASSWORD: "netjournal"
  RABBITMQ_DEFAULT_PASS: "netjournal"
  CONNECTIONSTRINGS__RABBITMQ: "amqp://netjournal:netjournal@rabbitmq:5672/"
  CONNECTIONSTRINGS__POSTGRES: "Host=postgres;...;Password=netjournal"
  ```
  The working tree marks this file **deleted** (`git status` → ` D k8s/02-secrets.yaml`), but:
  1. The deletion is **not staged/committed**, so it remains in the index and in every prior commit.
  2. The new `.gitignore` patterns `k8s/*.secrets.yaml` / `k8s/*.secret.yaml` **do not match** `02-secrets.yaml` (no dot before `secrets` — confirmed `git check-ignore` = NOT IGNORED), so the file is not protected against re-add.
  3. Git history is **not purged**, so the credentials survive the deletion forever.
- **Exploit scenario:** Anyone with read access to the repository (a fork, a CI build, a teammate, a public mirror) runs `git show HEAD:k8s/02-secrets.yaml` and obtains the Postgres and RabbitMQ credentials. If those weak credentials (see M-1) are in use on any reachable/long-lived instance, the attacker gains direct access to the full article database and the message broker (read/poison the `Annotate`/`Indexer` queues).
- **Recommendation:**
  1. `git rm --cached k8s/02-secrets.yaml` and **commit** the deletion.
  2. **Purge history**: `git filter-repo --path k8s/02-secrets.yaml --invert-paths` (or BFG), then force-push and rotate the exposed passwords (old values are compromised — assume leaked).
  3. Fix `.gitignore` so the pattern actually covers the file, e.g. `k8s/*-secrets.yaml` (or rename the template to `02-secrets.template.yaml`).
  4. Keep the real secret out of VCS entirely — use `scripts/provision-k8s-secrets.sh` (writes `02-secrets.local.yaml`, chmod 600, git-ignored) or Sealed Secrets. `SECRETS.md` already documents this; enforce it.

---

## 2. MEDIUM

### M-1 — Weak, low-entropy, reused infrastructure credentials
- **Severity:** MEDIUM
- **Confidence:** 0.80
- **Location:** `k8s/02-secrets.yaml`, consumed by `k8s/10-postgres.yaml:67`, `k8s/11-rabbitmq.yaml:50-51`
- **Description:** Postgres and RabbitMQ both use `netjournal`/`netjournal` (user == password, 10-char dictionary word, reused across two services). This is brute-forceable and guessable, and the same value is used for the DB user, the broker, and the app connection strings.
- **Mitigation present:** Pod NetworkPolicies default-deny ingress, so the ports (5432/5672) are reachable only from the specific `collector`/`annotator`/`search` pods. Runtime reachability is limited.
- **Exploit scenario:** Compromise of any pod in the `netjournal` namespace (e.g. via a supply-chain image, a future NetworkPolicy misconfiguration, or a service that shares labels) → lateral movement into Postgres (all data) and RabbitMQ (queue poisoning / consuming `Annotate`/`Indexer` topics). Combined with H-1 (creds in git), the attack surface is real, not theoretical.
- **Recommendation:** Generate random per-service passwords (`openssl rand -hex 24`), never reuse the user name as the password, and rotate the values now (they are already committed — treat as leaked). Optionally least-privilege the Postgres app role (read/write `articles` only, no `CREATE`).

---

## 3. LOW / Informational (defense-in-depth — confirm intent, not blocking)

### L-1 — No end-user authentication; data open to every frontend user
- **Location:** `k8s/23-frontend.yaml:14` (NodePort `30080`), `NetJournal.Search/Program.cs:109-133`
- **Description:** `Authentication:ApiKey` is a **single shared secret** injected by nginx on behalf of every browser user (`docker/nginx.conf:25` `proxy_set_header X-API-Key "${API_KEY}"`). It is not sent to the browser (nginx sets it server-side only — verified, **not** a key leak), so it provides **zero per-user authentication**. The frontend NodePort is publicly reachable, and app-layer rate limiting is absent (only nginx `limit_req 10r/s/IP`). Any external user can enumerate and download all ~2000 indexed articles + LLM metadata.
- **Assessment:** Likely **by design** for a public news aggregator — `SECRETS.md:17` explicitly states the shared proxy key is *not* end-user authentication. No finding if that is the intent; flagged for explicit confirmation. If the data must not be public, add per-user auth + app-layer rate limiting.

### L-2 — No TLS in transit; `UseHttpsRedirection` is a no-op
- **Location:** `k8s/01-configmap.yaml:9` (`ASPNETCORE_URLS=http://0.0.0.0:8080`), `NetJournal.Search/Program.cs:105`
- **Description:** Kestrel binds HTTP only with no HTTPS port, so `app.UseHttpsRedirection()` cannot redirect. All inter-service traffic and browser→nginx traffic is plaintext, including RabbitMQ `amqp://netjournal:netjournal@...` credentials traveling in cleartext on the pod network.
- **Mitigation:** NetworkPolicy isolation + `X-Forwarded-Proto` header forwarding. Acceptable inside a trusted cluster; recommend mTLS/HTTPS termination at the ingress edge for defense-in-depth.

### L-3 — OpenSearch security plugin disabled (no auth)
- **Location:** `k8s/12-opensearch.yaml:27` (`plugins.security.disabled: true`)
- **Description:** OpenSearch runs with no authentication. Reachability is restricted by `k8s/12b-opensearch-policy.yaml` to ingress from `app: search` on port 9200 only.
- **Assessment:** Mitigated by NetworkPolicy. If the NetworkPolicy is absent on the cluster (CNI that doesn't enforce it), the index is fully open. Verify the CNI enforces NetworkPolicies.

### L-4 — No pod-level securityContext hardening
- **Location:** `k8s/20-annotator.yaml`, `k8s/21-search.yaml`, `k8s/22-collector.yaml`, `k8s/23-frontend.yaml`
- **Description:** Dockerfiles run as non-root (`USER app`) — good — but the Deployments set no `securityContext` (`runAsNonRoot: true`, `readOnlyRootFilesystem: true`, `capabilities.drop: [ALL]`, `allowPrivilegeEscalation: false`).
- **Recommendation:** Add a restrictive pod-level `securityContext` as defense-in-depth.

### L-5 — CI pipeline token echoed to the log
- **Location:** `azure-pipelines.yml:43` (`echo "$(GHCR_PAT)" | docker login ... --password-stdin`)
- **Description:** `--password-stdin` is the correct pattern; the leak occurs **only if** `GHCR_PAT` is created as a **non-secret** variable (then `echo` writes it to the build log). Azure DevOps masks variables flagged as *secret* by default.
- **Recommendation:** Confirm `GHCR_PAT` is set with the "Secret" flag; optionally avoid echoing by using `$(GHCR_PAT)` only inside the `--password-stdin` pipe.

---

## 4. Verified SAFE (no action)

| Area | Location | Why it is safe |
|------|----------|----------------|
| **XSS** | `article-detail.component.html:41`, `article-card.component.html:15`, `search.component.html`, `search-filters.component.html` | Angular template interpolation `{{ }}` auto-escapes; no `bypassSecurityTrust*`, `innerHTML`, or `DOMSanitizer` anywhere in `src/frontend`. `[href]` bindings are sanitized by Angular's default URL sanitizer (blocks `javascript:`). |
| **XXE (RSS)** | `NetJournal.Collector/Infrastructure/Sources/RssReader.cs:24-30` | `DtdProcessing.Prohibit`, `XmlResolver = null`, `MaxCharactersFromEntities = 1024`, `MaxCharactersInDocument` capped. Bounded read stream. Hardened. |
| **SQL injection** | `NetJournal.Shared/Infrastructure/Repositories/PostgresArticleRepository.cs` | All queries parameterized via Dapper (`@Id`, `@Url`, `@Status`, …); bulk import uses **typed binary COPY** (`NpgsqlDbType.*`), no string interpolation of untrusted data into SQL. |
| **OpenSearch query injection** | `NetJournal.Search/Infrastructure/OpenSearch/SearchRepository.cs:98-148`, `Validators/SearchQueryValidator.cs` | Structured .NET client (`MultiMatch`, `Terms`) — values are JSON fields, not raw query-DSL interpolation. Inputs length-capped (query ≤300, term arrays ≤50 values, ≤100 chars each) and null-char-rejected by validators. |
| **Unsafe deserialization** | `AnnotateConsumer.cs`, `IndexerConsumer.cs`, `LlmClient.cs` | Type-safe MassTransit messages (`ArticleCollected` → `AnnotateCommand(Guid)`), no mass-assignment; LLM output parsed with **source-generated** `JsonSerializerContext` (no polymorphic `JsonSerializer.Deserialize<object>`). |
| **Exception info-leak** | `NetJournal.Shared/.../CustomExeptionHandler.cs:33-51` | 500s return a fixed generic message; only 4xx paths echo `exception.Message`/type name (validation messages, not secrets). |
| **API-key comparison** | `NetJournal.Search/Program.cs:111-133` | `CryptographicOperations.FixedTimeEquals`; multi-header input → `null` → 401 (no bypass); middleware runs before endpoints for all `/api/*`. |
| **Secrets provisioning** | `scripts/provision-k8s-secrets.sh` | `openssl rand -hex 32` API key, `umask 077`, `mktemp`+trap cleanup, `chmod 600`, secrets read without echoing. Good. |
| **CORS** | `NetJournal.Search/Program.cs:72-82` | Restricted to configured `AllowedOrigins`; never `AllowAnyOrigin`. |
| **Fail-fast credentials** | `Program.cs` (Search/Annotator/Collector) | Missing `Authentication:ApiKey` / connection strings throw in non-Development. Good. |
| **Container non-root** | `docker/*.Dockerfile` | Images run `USER app`. (See L-4 for the missing pod-level hardening.) |

---

## 5. Remediation Roadmap (priority order)

1. **Now (H-1):** `git rm --cached k8s/02-secrets.yaml`, commit the deletion, purge history (`git filter-repo`/BFG), fix the `.gitignore` pattern to actually match the filename. Treat the committed `netjournal`/`netjournal` values as **compromised**.
2. **Now (M-1):** Rotate and randomize Postgres + RabbitMQ passwords; stop reusing the user name as the password; enforce via `scripts/provision-k8s-secrets.sh`.
3. **Confirm intent (L-1):** Decide whether article data is public. If not, add per-user authentication and app-layer rate limiting.
4. **Harden (L-2/L-3/L-4):** Add ingress TLS termination, verify CNI enforces NetworkPolicies (OpenSearch), add pod-level `securityContext`.
5. **Verify (L-5):** Confirm `GHCR_PAT` is a secret-scoped Azure DevOps variable.

---

## 6. Confidence & Limitations

- Findings H-1 and M-1 are confirmed by direct inspection of `git show`/`git check-ignore` output.
- Application-code areas (§4) were reviewed for the listed defect classes and found safe under the stated assumptions (NetworkPolicy enforcement, trusted operator-provided source config in `appsettings.json`).
- Not covered: dependency/patch-level CVEs (out of scope, managed separately), and runtime behavior that requires executing the cluster. This report reflects a static review of the current working tree + HEAD; it has **not** been validated by executing the application.
