# Multi-host LLM annotation — one consumer per LLM URL — design

Date: 2026-12-21 · Revised 2026-12-24 · Status: **PROPOSED — NOT IMPLEMENTED**. No code was
written for this spec. Companion build plan: `2026-12-21-multi-llm-annotation-plan.md`.

**Revision 2026-12-24 — the user confirmed the shape.** One project, N instances; each instance is
pinned to one `(endpoint, model)` pair by scalar env. Two corrections to the original text follow
from that:

1. The "array of endpoint URL strings" in §2 is **superseded**. The array is a *deployment-level*
   list of instances (one compose block / one k8s replica per entry), not an app-config array. App
   config stays three scalars per process. §4 already recommended this; §2 now says so too.
2. Per-consumer config must carry the model **name**, not just the endpoint. The same *logical*
   model is spelled differently per host — `gpt-oss-20b` on LM Studio, `gpt-oss:20b` on Ollama
   (§8.2) — so a single shared `Llm__Model` cannot be right for both. The determinism invariant is
   about the logical model, not the string; it is enforced by convention (both instances point at
   the same logical model), not by code. See §7 and "Open decisions" below.

Note the working tree has drifted from this spec in the meantime: `Program.cs:69` currently sets
`ConcurrentMessageLimit = 3` (an experiment to get parallelism on one host), while the comments at
`Program.cs:39` and `64-65` still argue for `1`. That is the lever this spec says *not* to pull —
see "Open decisions".

## 1. Problem

Annotation is the pipeline's serial bottleneck. Verified, not estimated:

- `NetJournal.Annotator/Program.cs:69` sets `ConcurrentMessageLimit = 1` at the **consumer**
  level, so the consumer annotates **one article at a time**.
- The comment at `Program.cs:60-65` gives the reason: a single local 20B model cannot serve
  parallel full-article generations — concurrent calls starve past the ~100 s per-call timeout,
  every extraction degrades to empty metadata, and the e2e "Business" facet gate fails.
- Observed cost on this machine: ~7 s per article (LM Studio, `gpt-oss-20b`). A 588-article
  backlog is therefore ~1 hour of wall clock.

The constraint is **not** "one annotation ever". It is "one annotation **per model host**".
Two hosts running the same model can each serve one, in parallel.

## 2. The shape (user's framing, 2026-12-21)

> "it is like we use array string urls we will use consumer by url but same model"

So:

- **One consumer per `(endpoint, model)` pair**, supplied as scalar env per process
  (`Llm__Endpoint` / `Llm__Model` / `Llm__ApiKey`). The "array" is the deployment manifest's list of
  instances, never an app-config array (§4 step 3, and the env-binding trap in §5).
- **The model *name* is per-consumer**, because hosts spell the same logical model differently
  (`gpt-oss-20b` vs `gpt-oss:20b`). This is the 2026-12-24 correction: url *and* model travel
  together per instance.
- **Same *logical* model on every host.** This is the condition that keeps extracted entities
  deterministic; pointing one instance at a genuinely different model would make an article's facets
  depend on which host answered, which is exactly the drift the current serial design avoids. The
  invariant survives the per-consumer model name — it is a property of the pair, not of the string.

Today the config is three scalar values (`appsettings.json`: `Llm:Endpoint` / `Llm:Model` /
`Llm:ApiKey`) and compose feeds one endpoint in (`docker-compose.dev.yml:145-147`,
`Llm__Endpoint=${LLM_ENDPOINT:-http://host.docker.internal:1234/v1}`).

## 3. The load-balancing question

> "how we could use load balancer with code? is there any design pattern?
> i dont have a real load balancer."

**You do not need to write a load balancer.** When several consumers subscribe to the same
queue, the broker dispatches each message to exactly one of them — the **Competing Consumers**
pattern (Enterprise Integration Patterns, Hohpe & Woolf). RabbitMQ *is* the balancer.

Two realisations exist. §4 is recommended; §5 records the other so the reasoning survives.

## 4. Recommended — one process per URL (Competing Consumers)

The array of URLs is the **catalog**; the deployment creates one annotator process per entry.
Each process stays single-endpoint and `ConcurrentMessageLimit = 1` stays exactly as it is.
**No C# changes** — the change is deployment configuration.

```
                    ┌──────────────────────────────┐
                    │  RabbitMQ  (queue: annotator) │
                    └──────────────┬───────────────┘
                     msg 1 ────────┤ ───────── msg 2
                                   │
              ┌────────────────────┴────────────────────┐
              │                                         │
    ┌─────────▼──────────┐                   ┌──────────▼─────────┐
    │ annotator-a        │                   │ annotator-b        │
    │ ConcurrentLimit=1  │                   │ ConcurrentLimit=1  │
    │ Llm__Endpoint      │                   │ Llm__Endpoint      │
    │  LM Studio  :1234  │                   │  Ollama    :11434  │
    └────────────────────┘                   └────────────────────┘
              Aggregate in-flight = 2, each host sees at most 1
```

Build steps:
1. Add a second annotator service to `docker-compose.dev.yml` — a copy of the existing block
   (`docker-compose.dev.yml:127-149`) with a distinct `container_name` and `Llm__Endpoint`
   pointed at Ollama.
2. Keep `ConcurrentMessageLimit = 1`. Do **not** raise it: two instances already give two
   slots, and raising both would give each *host* two concurrent requests — the opposite of the
   constraint.
3. Keep one scalar `(endpoint, model)` pair per process. Do not introduce an array-shaped config
   here — the array lives in the deployment manifest, one block per instance.

Why this is the right realisation of "consumer by url":
- Each process is one consumer pinned to one URL. That is literally "consumer by url".
- The broker does the distribution, so there is no routing code and no shared state.
- **Fault tolerance is free**: a host that is down simply is not consuming; its messages stay
  on the queue and are processed when it returns. Nothing is lost.
- **Prod falls out naturally**: the user noted they cannot run two machines in prod. Prod runs
  one process — same image, one URL. Nothing to special-case.
- Scaling out is additive: a third host is a third block of environment variables.

Correctness point worth stating explicitly: a message on a queue is delivered to **exactly
one** competing consumer. Two processes do **not** double-annotate the same article.

### Acceptance criteria
- Both processes log `Bus started` and consume from the same `annotator` queue.
- Aggregate steady state is 2 annotations in flight; each host never exceeds 1.
- Throughput is approximately 2× the single-host baseline — **measure, do not assume**.
- Annotated metadata stays consistent: same model on both, so no host-dependent drift in
  companies / persons / tags.
- Stopping one host does not lose articles; they are processed when it returns.

## 5. Rejected — one process, N URLs (client-side routing)

If the topology ever forces a single process to use both hosts, this is the shape, with the
patterns named:

- **Decorator** — `LoadBalancingLlmClient : ILlmClient` wrapping N `EndpointLlmClient`s behind
  the existing `ILlmClient` seam. The seam is already correct (`ILlmClient` is a single method,
  `ExtractAsync`), so nothing above it changes.
- **Strategy** — an `ILlmEndpointSelector` with `RoundRobin` / `LeastBusy` implementations, so
  the policy is swappable and testable.
- **Resource Pool** — a `SemaphoreSlim(1)` **per endpoint**. This is the part that actually
  delivers "each host limited to 1 at a time". Round-robin alone is only a *distribution
  heuristic*: when one request finishes early and a new one starts, alternation can transiently
  place two requests on the same host. The semaphore is the guarantee.
- **Circuit Breaker** (Polly) — so a sleeping PC is skipped instead of burning the existing
  retry budget on every article.

Rejected because it reimplements what the queue already provides, adds shared state and
failure modes to one process, and *still* needs the concurrency raised to get any speedup.

### Why not "one process, N consumers on one queue"

Tempting, and the closest reading of "consumer by url", but **not verified here**. What I did
verify from the MassTransit docs is that `ConcurrentMessageLimit` is a property of a receive
endpoint / a consumer configuration — i.e. it is set per consumer *definition*, not per
message. Registering the same consumer type N times with N different URLs would need N distinct
consumer definitions plus named DI, and I have **not** confirmed that MassTransit gives each
definition an independent limit on a shared endpoint. Do not build on that assumption without
checking it first.

**Trap if a list-shaped config is introduced anywhere:** this codebase documents that a bare
`Cors__AllowedOrigins=<url>` binds to an **empty** `string[]` — one key per index
(`Cors__AllowedOrigins__0`, `__1`, …). An endpoint array would fail the same way and silently
fall back to one host while appearing to use two. §4 avoids this entirely by keeping one
scalar endpoint per process.

## 6. Non-goals

- No Kubernetes work. Manifests exist but no cluster has ever been contacted here; compose is
  the only runtime exercised.
- No dynamic endpoint discovery, health-based routing, or weighted routing.
- No mixing of different *logical* models across hosts — explicitly excluded (§2). The model
  *name* may differ per host (same logical model, different spelling); that is not mixing.
- No change to `ILlmClient`, the annotation handler, or the message contracts.

## 7. Decisions log

### 2026-12-21

| Decision | Value |
|---|---|
| Second host | A separate PC with its own GPU, reached by IP |
| Runtimes | This Mac: LM Studio · second PC: Ollama |
| Model | **Same** on both (`gpt-oss-20b`) |
| Config shape | Array of endpoint URL strings; one consumer per URL |
| Concurrency per host | 1 annotation at a time |
| Aggregate concurrency | 2, pool semantics (one enters as one finishes) |
| Mechanism | Two RabbitMQ consumers (Competing Consumers), no custom balancer |
| Prod | Cannot run two machines → runs one process, no special-casing |
| Deliverable for now | This specification only — **no implementation** |

### 2026-12-24 (revision — supersedes the rows above where they conflict)

| Decision | Value |
|---|---|
| Annotation project split | **None for the consumer.** One project (`NetJournal.Annotator`), instantiated N times |
| Retry worker | **Its own single-instance app** — physically separated, not gated by a flag (§7b.1) |
| Config shape | Scalar `(endpoint, model)` per process — the "array" is a deployment manifest, not app config |
| Model name | **Per-consumer.** Same logical model, different spelling per host (`gpt-oss-20b` vs `gpt-oss:20b`) |
| Model determinism | Preserved by convention: every instance points at the same *logical* model |
| Any OpenAI-compatible API | Yes — LM Studio and Ollama named; anything OpenAI-shaped works via `Llm__Endpoint` |
| Concurrency per host | Still 1 (the working tree's `= 3` is an experiment, see Open decisions) |
| Deliverable now | Design + companion plan. **No code.** |

## 7b. Open decisions (must be settled before the plan is executed)

1. ~~The retry worker runs in every instance.~~ **DECIDED 2026-12-24 — the retry gets its own app.**
   `RetryAnnotateWorker` is a `BackgroundService` registered in the same host (`Program.cs:79`). With
   N annotation instances, N workers sweep Postgres on the same timer and each re-publishes
   `ArticleCollected` for every `pending_annotation`/`failed` row — duplicate messages for the same
   article, and a race between them. Competing Consumers dedupes *delivery*, not *production*.
   The requester rejected the `Retry__Enabled` flag ("I dont like enabled retry or not") and chose
   physical separation instead: the sweep moves to **its own single-instance app**, so it is never
   duplicated and needs no switch. The N annotation instances register the consumer only.
   *(Lighter alternative, not taken: the Market service already runs one image under three
   `MARKET__RUNMODE` values; an `ANNOTATOR__RUNMODE` would reuse that pattern without a new project.
   The requester asked for the retry in "its own app", so a separate app is the reading used here.)*
2. **`ConcurrentMessageLimit = 3` in the working tree** (`Program.cs:69`) contradicts per-host = 1
   and the comments at `Program.cs:39`, `64-65`. It is the single-host parallelism lever this spec
   says not to pull. Recommended: reset to `1` when the N-instance shape lands. **Not decided.**
3. **Ollama token-budget risk (§8.3) is still unmeasured.** If Ollama counts reasoning tokens
   against `MaxOutputTokenCount`, GPT-OSS JSON can truncate mid-object and land in the malformed-JSON
   retry path rather than failing loudly. Run one article through the Ollama host and check the parse
   rate before trusting the 2× figure.

## 8. What the Ollama documentation settles

The user supplied the official Ollama OpenAI-compatibility page
(`docs.ollama.com/api/openai-compatibility`). Two findings.

### 8.1 The API surface is compatible — no code change needed

| What `LlmClient` uses | Ollama `/v1/chat/completions` |
|---|---|
| `OpenAIClient` + `ApiKeyCredential` | "The client requires an API key value, but Ollama ignores it" — their examples pass `api_key='ollama'`, so `Llm__ApiKey=none` works as-is |
| `CompleteChatAsync` | supported |
| `Temperature = 0f` | `temperature` supported |
| `MaxOutputTokenCount = 1500` | `max_tokens` and `max_completion_tokens` both supported |
| *(deliberately no `response_format`)* | supported but unused — no conflict |

The annotator uses no field outside Ollama's supported subset (it sends no `tools`,
`logprobs`, `n`, `user` or `tool_choice`). Base URL is `http://<host>:11434/v1/`, the same
shape as the current `http://localhost:1234/v1`. **§4's "no C# changes" claim holds.**

### 8.2 The model name differs — this will bite

The project pins `gpt-oss-20b` (hyphen) in three places: `LlmClient.cs:27`,
`appsettings.json`, and `docker-compose.dev.yml:146`. Ollama's own examples name the same
model `gpt-oss:20b` (colon). One `Llm__Model` value cannot be right for both hosts unless
aliased. Ollama's docs give the exact remedy — their "Default model names on a local server"
section exists for this:

```shell
ollama cp gpt-oss:20b gpt-oss-20b
```

Run that on the second PC and keep `Llm__Model=gpt-oss-20b` everywhere. That preserves the
"same model on both" invariant from §2 with no code change.

### 8.3 Risk worth testing — not asserted

Ollama's doc states `max_completion_tokens` limits "total generated tokens, **including
reasoning tokens**", and that GPT-OSS "cannot disable thinking". If Ollama counts thinking
tokens against the 1500 budget at `LlmClient.cs:113`, the JSON could be truncated
mid-object — which lands in the existing `malformed JSON` retry path (`LlmClient.cs:148-152`)
rather than failing loudly. **I have not measured this.** Run one article through the Ollama
host and check the parse rate before trusting the 2× figure.

## 9. Verification status of this document

**Verified by reading code / docs in this repository (2026-12-21):**
- `ConcurrentMessageLimit = 1` — `NetJournal.Annotator/Program.cs:69`.
- The serialisation rationale — comment at `Program.cs:60-65`; the body-fetch politeness
  comment at `Program.cs:37-40`.
- MassTransit version is **8.3.6** — `NetJournal.Shared.csproj:17`.
- Current LLM config is three scalar values — `NetJournal.Annotator/appsettings.json`.
- Compose feeds one endpoint in — `docker-compose.dev.yml:145-147`.
- `ILlmClient` is a single-method abstraction; `LlmClient` builds one `ChatClient`.
- `RetryAnnotateWorker` re-announces `pending_annotation` / `failed` every 5 min, batch 50.
- MassTransit exposes `ConcurrentMessageLimit` at **both** endpoint and consumer level, with
  consumer-level overriding endpoint-level; `PrefetchCount` defaults to 120% of the limit when
  unset (so limit 1 ⇒ prefetch 1). Source: MassTransit docs via Context7.
- Measured ~7 s per annotation and a 588-article backlog on this machine.

**Assumed / NOT verified — confirm before building:**
- **Ollama's OpenAI-compatible endpoint** — now VERIFIED from the official page the user
  supplied; see §8. Base path `/v1/chat/completions`, API key present but ignored. The earlier
  "unverified" flag on this item is resolved.
- Network reachability between the two machines on the annotation port.
- Both hosts must reach RabbitMQ; compose currently uses the internal hostname `rabbitmq`,
  which only resolves inside the compose network.
- The 2× throughput figure is a **projection** from two independent hosts, not a measurement.