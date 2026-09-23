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

### 1. Préparation sur le Mac (Développement & Code)
- [ ] Créer les Dockerfiles manquants : `docker/Collector.Dockerfile` et `docker/Annotator.Dockerfile`.
- [ ] Créer les manifests Kubernetes dans `k8s/` :
  - `namespace.yaml`
  - `configmap.yaml` & `secrets.yaml`
  - `postgres.yaml` (Deployment/StatefulSet + Service + PVC)
  - `rabbitmq.yaml` (Deployment + Service)
  - `opensearch.yaml` (StatefulSet + Service + PVC)
  - `ollama.yaml` (StatefulSet + Service + PVC 50Gi pour modèles)
  - `collector-cronjob.yaml` (CronJob batch/v1)
  - `annotator.yaml` (Deployment + HPA)
  - `search.yaml` (Deployment + Service)
  - `frontend.yaml` (Deployment + Service NodePort)
- [ ] Configurer `azure-pipelines.yml` à la racine pour automatiser :
  - Build & Tests (Backend .NET 10 & Frontend Angular 21)
  - Build & Push des images Docker vers GHCR (`ghcr.io/bbedis/...`)
  - Déploiement automatique sur le cluster local via `kubectl apply -f k8s/`

### 2. Configuration sur la VM Master (Agent Azure Pipelines)
- [ ] Vérifier les droits `docker` et `kubectl` pour l'utilisateur de l'agent.
- [ ] Authentifier Docker auprès de GitHub Container Registry (`ghcr.io`).
- [ ] Créer le secret Kubernetes `ghcr-secret` dans le namespace `netjournal` pour autoriser le pull des images.

### 3. Exécution & Validation E2E
- [ ] Commit et push depuis le Mac vers `origin/main`.
- [ ] Suivi de l'exécution du pipeline Azure Pipelines sur l'agent local.
- [ ] Vérification du statut de tous les pods (`kubectl get pods -n netjournal`).
- [ ] Déclenchement manuel d'un job de collecte (`kubectl create job --from=cronjob/collector-cron ...`).
- [ ] Test d'accès au frontend via l'adresse IP du master/nœud et vérification de la recherche.
