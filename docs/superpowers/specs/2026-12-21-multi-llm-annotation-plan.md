# Multi-host LLM annotation — implementation plan

Date: 2026-12-24 · Spec : [`2026-12-21-multi-llm-annotation-design.md`](./2026-12-21-multi-llm-annotation-design.md)
· Status: **Phase 1 + T0.2 + T0.3 executed 2026-12-24.** Phase 2 (T2.1–T2.5) still **not done** —
it needs the stack rebuilt with both instances. T0.3 is measured; see below.

### T0.3 RESULT — measured 2026-12-24, the truncation was real

Second PC confirmed at `192.168.1.43:11434`. `/api/tags` lists **`gpt-oss:latest`** (20.9B, MXFP4,
`thinking` capability) — *not* `gpt-oss:20b`, so the compose default was corrected to the pulled tag.

One article (the longest in `real-annotated-articles.json`, 2672 chars) sent to both hosts with the
annotator's real prompt, `temperature: 0`, `max_completion_tokens: 1500`:

| Host | finish_reason | completion_tokens | JSON parses |
|---|---|---|---|
| LM Studio `gpt-oss-20b` | `stop` | 800 (38 reasoning) | **yes** |
| Ollama `gpt-oss:latest` | **`length`** | **1500** (at the cap) | **no** — truncated mid-object |

At `max_completion_tokens: 4000` the Ollama host finishes: `finish_reason=stop`, **1759**
completion tokens, JSON parses, 12.2 s.

**Action taken:** `MaxOutputTokenCount` raised 1500 → 4000 in `LlmClient.cs` (a cap bounds, it does
not target — LM Studio's 800 is unaffected). A per-host `Llm:MaxOutputTokens` config key was
*not* added: one budget for both hosts keeps them comparable and is one number instead of three
files. Revisit if a longer article truncates.

**Also observed, and it cuts against §7's determinism claim:** the same article returned different
entities per host — LM Studio `[Iran, Hormuz Shipping]` vs Ollama
`[Reuters, Bloomberg.com, WSJ, FOREX.com, OilPrice.com, Iran]`. One sample, so not proof, but T2.4
must be checked rather than assumed.
· **Revised 2026-12-24:** the shape is confirmed as *one project, N instances*. The earlier
  "array of endpoint URLs" framing is dead; the array is a deployment manifest, not app config.

Decided by the requester 2026-12-24:
- **the consumer is not split** — `NetJournal.Annotator` stays one project, instantiated N times;
- **the retry sweep is split** — it moves to its own single-instance app, *not* gated by a flag
  ("I dont like enabled retry or not");
- config is **scalar `(endpoint, model)` per process**, never an app-config array;
- the model **name is per-consumer** — same logical model, different spelling per host
  (`gpt-oss-20b` on LM Studio, `gpt-oss:20b` on Ollama) — so url *and* model travel together;
- **any OpenAI-compatible API** works (LM Studio and Ollama named);
- deliverable for now is **design + this plan only — no implementation**.

**Legend**: ✅ à faire · 🔴 test d'abord (TDD) · 🟢 implémentation · 🧪 validation.

**Estimated size**: two pieces. The annotation side is mostly *not* C# — the broker already is the
load balancer, so it is deployment configuration plus the `ConcurrentMessageLimit` reset. The retry
side is a real (small) code change: one new single-instance project moving `RetryAnnotateWorker`
verbatim, plus its tests, plus removing the registration from the annotator.

---

## Phase 0 — Cadrage (settle the open decisions first)

Nothing below is executed until these are answered; they change what Phase 1 does.

### T0.1 ✅ DECIDED 2026-12-24 — the retry worker moves to its own app

`RetryAnnotateWorker` is a `BackgroundService` in the same host (`Program.cs:79`). With N annotation
instances, **N workers** sweep Postgres on the same timer and each re-publishes `ArticleCollected`
for every `pending_annotation`/`failed` row. Competing Consumers dedupes *delivery*, not
*production* — so the same article is announced N times.

The requester rejected a `Retry__Enabled` flag ("I dont like enabled retry or not"). The sweep moves
to **its own single-instance app** instead: it is never duplicated, so it needs no switch. The N
annotation instances register the consumer only.

*(Lighter alternative, not taken: Market already runs one image under three `MARKET__RUNMODE`
values; an `ANNOTATOR__RUNMODE` would reuse that pattern without a new project. The requester asked
for the retry in "its own app", so a separate app is the reading used here.)*

### T0.2 ✅ Reset `ConcurrentMessageLimit` to 1

The working tree sets `3` (`Program.cs:69`) — an experiment to get parallelism on one host. That is
the lever the design says not to pull: two instances already give two slots, and raising it gives
*each host* two concurrent requests, which starves the model. Set back to `1` when the shape lands.
The comments at `Program.cs:39` and `64-65` already argue for `1`; they are currently stale.

### T0.3 🔴 Measure the Ollama token budget before trusting 2×

Design §8.3 is still unmeasured. Ollama's doc says `max_completion_tokens` counts reasoning tokens,
and GPT-OSS "cannot disable thinking". If it counts against `MaxOutputTokenCount = 1500`
(`LlmClient.cs:113`), JSON truncates mid-object and lands in the malformed-JSON retry path
(`LlmClient.cs:148-152`) instead of failing loudly. Run **one** article through the Ollama host and
read the parse rate. Do not publish the throughput figure until this passes.

---

## Phase 1 — Deployment (the shape)

### T1.1 🟢 Keep the scalar config as-is

`Llm:Endpoint` / `Llm:Model` / `Llm:ApiKey` stay three scalars (`appsettings.json`). Do **not**
introduce an array: a bare `Llm__Endpoint=<a>,<b>` binds to an **empty** `string[]` — one key per
index (`Llm__Endpoint__0`, `__1`, …), the same trap as `Cors__AllowedOrigins`. It would silently
fall back to one host while appearing to use two.

### T1.2 🟢 Add the second annotator block to `docker-compose.dev.yml`

A copy of the existing annotator block (the one feeding `Llm__*` at
`docker-compose.dev.yml:154-156`) with a distinct `container_name` and:

```yaml
Llm__Endpoint: http://<second-pc-ip>:11434/v1   # Ollama
Llm__Model:    gpt-oss:20b                        # Ollama's spelling — NOT gpt-oss-20b
Llm__ApiKey:   none                               # Ollama ignores it
```

The first block keeps `Llm__Model: gpt-oss-20b`. Neither block carries a retry flag — the sweep is a
separate app (T1.4/T1.5), so the annotation blocks never register it.

Both point at the **same logical model**; only the spelling differs. That is the determinism
invariant, enforced by convention — see the design's §7 (2026-12-24).

### T1.3 🟢 Keep `ConcurrentMessageLimit = 1` on both

Do not raise either. Two instances already give two aggregate slots.

### T1.4 🔴🟢 Move the retry worker into its own app

New single-instance project (proposed name `NetJournal.Annotator.Retry`; the repo's runtime projects
are flat, so `NetJournal.RetryAnnotate` is the flat alternative — rename freely). It owns:

- `RetryAnnotateWorker` (moved verbatim — keep its error handling and validation),
- its own `Program.cs`: Postgres via `IArticleRepository`, `IPublishEndpoint`, the CQRS dispatcher,
  and `AddHostedService<RetryAnnotateWorker>`. **No** MassTransit consumer, **no** `ILlmClient`,
  **no** body fetcher — it only re-announces, it does not annotate.
- xUnit tests per the project rule (`NetJournal.Annotator.Retry.Unit.Tests`): the sweep re-publishes
  for `pending_annotation`/`failed` and nothing else.

Then **remove** `builder.Services.AddHostedService<RetryAnnotateWorker>()` from
`NetJournal.Annotator/Program.cs:79` so the N annotation instances never sweep. TDD: write the
sweep test first, then move.

### T1.5 🟢 Deploy the retry app as exactly one instance

One compose block (or one k8s replica), `replicas: 1` semantics — it is the only component in the
stack that must not be scaled. Adding a second annotation instance must never add a second sweeper.

---

## Phase 2 — Validation (🧪, all measured not assumed)

### T2.1 Both processes consume the same `annotator` queue
Both log `Bus started`; neither double-annotates (a queue message goes to exactly one consumer).

### T2.2 Aggregate steady state is 2 in flight, each host ≤ 1
Watch the two hosts' logs; confirm neither ever shows two concurrent generations.

### T2.3 Throughput ≈ 2× the single-host baseline — **measure**
Baseline is ~7 s/article and a 588-article backlog on this Mac. Time a fixed batch on one host, then
on two. Publish the number, not the projection.

### T2.4 Extracted metadata stays consistent
Same logical model on both ⇒ no host-dependent drift in companies / persons / tags. Spot-check the
same article annotated by each host.

### T2.5 Stopping one host loses nothing
Stop instance B mid-run; its in-flight message stays on the queue and is processed when B returns.

### T2.6 Ollama parse rate (from T0.3)
If the parse rate is poor, the truncation is real and the 1500 budget must rise for that host —
record the measured value, do not guess it.

---

## Out of scope (unchanged from the design's §6)

- No Kubernetes work — compose is the only runtime exercised here.
- No dynamic endpoint discovery, health-based or weighted routing.
- No mixing of different *logical* models across hosts.
- No change to `ILlmClient`, the annotation handler, or the message contracts.

---

## Verification status of this plan

**Verified by reading code in this repository (2026-12-24):**
- `ConcurrentMessageLimit = 3` — `NetJournal.Annotator/Program.cs:69`; the serialisation rationale
  comment at `Program.cs:60-65` and the body-fetch politeness comment at `Program.cs:39`.
- Scalar `Llm:Endpoint` / `Llm:Model` / `Llm:ApiKey` — `NetJournal.Annotator/appsettings.json`.
- Compose feeds scalar `Llm__*` env — `docker-compose.dev.yml:154-156` (and `264-266`, `316-318`),
  `docker-compose.e2e.full.yml:144`.
- `RetryAnnotateWorker` is an unconditioned `BackgroundService` — `Program.cs:79`.
- `AnnotateHandler` publishes `AnnotatorDoneMessage` on success — `AnnotateHandler.cs:81-82`.

**Assumed / NOT verified — confirm before building:**
- Network reachability between the two machines on the annotation port.
- Both hosts can reach RabbitMQ; compose uses the internal hostname `rabbitmq`, which only resolves
  inside the compose network.
- The 2× throughput figure is a **projection**, not a measurement (T2.3).
- Ollama's reasoning-token accounting (T0.3).