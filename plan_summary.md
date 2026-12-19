# Plan Summary

This document links the full project plan into manageable sprint‑based files. Use the table of contents below to navigate to the detailed plans for each sprint.

**📊 Current Progress:** See [PROGRESS.md](./PROGRESS.md) for latest test results, resolved issues, and runtime state (last updated: 2026-12-17).

| Sprint | File | Goal |
|---|---|---|
| 0 | [plan_sprint0.md](./plan_sprint0.md) | Set up infrastructure, shared architecture, DB schema, and messaging topology. |
| 1 | [plan_sprint1.md](./plan_sprint1.md) | Build the Collector service: RSS/API reading, PostgreSQL storage, RabbitMQ publication. |
| 2 | [plan_sprint2.md](./plan_sprint2.md) | Implement the Annotator: Ollama integration, metadata extraction, PostgreSQL update. |
| 3 | [plan_sprint3.md](./plan_sprint3.md) | Indexer service and OpenSearch‑backed search API. |
| 4 | [plan_sprint4.md](./plan_sprint4.md) | Frontend Angular 21: search UI, facets, UX. |
| 5 | [plan_sprint5.md](./plan_sprint5.md) | Kubernetes orchestration, CronJob, scaling to 2000 articles. |
| 6 | [plan_sprint6.md](./plan_sprint6.md) | Optimizations: LLM caching, advanced rate limiting, load testing. |

Each sprint file contains the detailed architecture, implementation steps, and verification points.
