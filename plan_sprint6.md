# Sprint 6 – Optimizations

## Goal
Improve performance and reliability.

## 1. LLM Cache
- Store prompt‑response pairs in Redis with TTL.
- Key: SHA256(prompt + contentHash).
- Cache hit: skip Ollama call.

## 2. Advanced Rate Limiting
- Use Polly’s `RateLimiterPolicy` with per‑source windows.
- Exponential backoff for transient failures.

## 3. Load Testing
- Use k6 or Artillery to simulate 2000 articles per hour.
- Target latency < 200 ms for search.

## 4. Monitoring
- Export metrics from services to Prometheus.
- Grafana dashboards for article ingestion rate, queue depth, LLM latency.

## 5. Testing
- Unit tests for cache logic.
- Integration tests with mock Redis.
- End‑to‑end performance tests.

---

**Verification:**
- Cache reduces Ollama calls by >80 % under load.
- Search latency stays under 200 ms.
- No message queue back‑pressure.
