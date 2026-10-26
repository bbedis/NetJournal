# Sprint 5 – Déploiement Kubernetes & CI/CD Azure Pipelines

## Objectif
Déployer l'ensemble de la stack NetJournal sur un cluster Kubernetes multi-nœuds (kubeadm, 3 VMs : 1 master + 2 workers) via Azure Pipelines (SaaS + agent self-hosted sur le master).

---

## 🏗️ Architecture Cible sur Kubernetes (Namespace `netjournal`)

```
                          [ Client / Navigateur ]
                                     │
                         NodePort / Ingress (Port 30080 / 80)
                                     │
                         ┌───────────┴───────────┐
                         ▼                       ▼
               [ Frontend Angular ]      [ Search API .NET ]
                   (Deployment)             (Deployment)
                                                 │
                                                 ▼
                                        [ OpenSearch Service ]
                                        (StatefulSet + PVC)
                                                 ▲
                                                 │ (Indexation)
[ Collector CronJob ]                     [ Annotator ]
(Toutes les 6 heures)                     (Deployment + HPA)
       │                                         │
       ├──> Sauvegarde Raw                      ▲
       │    dans PostgreSQL                     │ (Message 'ArticleCollected')
       │                                        │
       └──> Publie sur RabbitMQ ───────────────┘
                                                │ (Inférence LLM)
                                                ▼
                                         [ Ollama Service ]
                                        (StatefulSet + PVC 50Gi)
```

---

## 📋 Découpage des Étapes

### 1. Préparation sur le Mac (Développement & Code) — ✅ Terminé (vérifié le 2026-09-25)
- [x] Créer les Dockerfiles manquants : `docker/Collector.Dockerfile` et `docker/Annotator.Dockerfile`.
- [x] Créer les manifests Kubernetes dans `k8s/` :
  - `namespace.yaml`
  - `configmap.yaml` & `secrets.yaml`
  - `postgres.yaml` (Deployment/StatefulSet + Service + PVC)
  - `rabbitmq.yaml` (Deployment + Service)
  - `opensearch.yaml` (StatefulSet + Service + PVC)
  - `ollama.yaml` (StatefulSet + Service + PVC 50Gi pour modèles)
  - `collector-cronjob.yaml` (CronJob batch/v1 → dévié en Deployment dans `22-collector.yaml`)
  - `annotator.yaml` (Deployment + HPA)
  - `search.yaml` (Deployment + Service)
  - `frontend.yaml` (Deployment + Service NodePort)
- [x] Configurer `azure-pipelines.yml` à la racine pour automatiser :
  - Build & Tests (Backend .NET 10 & Frontend Angular 21)
  - Build & Push des images Docker vers GHCR (`ghcr.io/bbedis/...`)
  - Déploiement automatique sur le cluster local via `kubectl apply -f k8s/`
- [x] Valiser cohérences : model LLM (`llama3:8b`), nginx proxy `/api/`, env.prod `apiBaseUrl: ''`, Search.Dockerfile copies Shared, collector Deployment pattern
- [x] **Commit + push** → ✅ Fait (commit `d5a2cb2` — 20 fichiers, pipeline Azure déclenché automatiquement)

### 2. Configuration sur la VM Master (Agent Azure Pipelines) — ⬜ À faire
- [ ] Vérifier les droits `docker` et `kubectl` pour l'utilisateur de l'agent.
- [ ] Authentifier Docker auprès de GitHub Container Registry (`ghcr.io`).
- [ ] Créer le secret Kubernetes `ghcr-secret` dans le namespace `netjournal` pour autoriser le pull des images.
- [ ] Vérifier `kubectl get sc` — StorageClass par défaut pour PVC StatefulSet (Postgres, OpenSearch, Ollama)

### 3. Exécution & Validation E2E — ⬜ À faire
- [ ] Pipeline Azure s'exécute automatiquement au push (trigger: `main`)
- [ ] Vérification du statut de tous les pods (`kubectl get pods -n netjournal`).
- [ ] Test d'accès au frontend via l'adresse IP du master/nœud et vérification de la recherche.
