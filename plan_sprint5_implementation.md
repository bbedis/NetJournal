# Sprint 5 — Guide d'Implémentation Détaillé : Déploiement Kubernetes & CI/CD Azure Pipelines

## 🎯 Objectif
Déployer l'ensemble de la plateforme NetJournal sur un cluster Kubernetes local (kubeadm, 3 VMs : 1 Master + 2 Workers) via Azure Pipelines SaaS connecté à l'agent self-hosted hébergé sur la VM Master.

---

## 🏗️ Rappel de l'Infrastructure & Contexte

* **Cluster Kubernetes** : 3 VMs locales (1 Master `control-plane`, 2 Workers).
* **Agent CI/CD** : Agent Azure Pipelines self-hosted installé directement sur le Master (Pool : `netjournal`, Statut : `Online`).
* **Container Registry** : GitHub Container Registry (`ghcr.io/bbedis/`).
* **Workload à déployer** :
  - **Namespace** : `netjournal`
  - **Services Applicatifs** :
    - `NetJournal.Collector` (CronJob toutes les 6 heures)
    - `NetJournal.Annotator` (Deployment de workers MassTransit + Ollama)
    - `NetJournal.Search` (Deployment API .NET 10)
    - `netjournal-app` (Deployment Frontend Angular 21 + Nginx)
  - **Services d'Infrastructure** :
    - `PostgreSQL` (Base relationnelle, JSONB)
    - `RabbitMQ` (Message broker AMQP)
    - `OpenSearch` (Moteur de recherche plein texte et facettes)
    - `Ollama` (Inférence LLM locale avec volume persistant pour les modèles)

---

## 🧭 Plan d'Action par Phases

```
┌─────────────────────────────────┐
│   Phase 1 : Sur le Mac (Dev)    │
│  - Création Dockerfiles         │
│  - Création Manifests k8s/      │
│  - Création azure-pipelines.yml │
│  - Git Commit & Push            │
└────────────────┬────────────────┘
                 │
                 ▼
┌─────────────────────────────────┐
│ Phase 2 : Sur la VM Master      │
│  - Droits docker & kubectl      │
│  - Login GHCR                   │
│  - Création secret ghcr-secret  │
└────────────────┬────────────────┘
                 │
                 ▼
┌─────────────────────────────────┐
│ Phase 3 : Déploiement & Valid   │
│  - Déclenchement automatique    │
│  - Vérification des pods        │
│  - Test end-to-end de collecte  │
└─────────────────────────────────┘
```

---

## 📊 État d'avancement (à jour au 2026-09-25)

| Item | Statut |
|------|--------|
| 1.1 Dockerfiles (Collector, Annotator, Search, frontend) | ✅ Créés |
| 1.2 Manifests k8s/ (11 fichiers) | ✅ Créés |
| 1.3 azure-pipelines.yml (3 stages) | ✅ Créé |
| .dockerignore | ✅ Créé |
| `apiBaseUrl: ''` + proxy nginx `/api/` → `search:8080` | ✅ Vérifié |
| Clés config k8s ↔ code (`CONNECTIONSTRINGS__*`, `LLM__*`, `OPENSEARCH__INDEXNAME`, `COLLECTOR__POLLINGINTERVALHOURS`) | ✅ Vérifiées cohérentes |
| Schéma init.sql ↔ `PostgresArticleRepository` (colonne par colonne) | ✅ Vérifié |
| Routes Search (`/`, `/api/articles`, `/api/articles/search`) ↔ probes & frontend | ✅ Vérifié |
| `Collector:Sources` (appsettings.json embarqué dans l'image) | ✅ Vérifié |
| ✅ Nom du modèle LLM | ✅ Aligné : ConfigMap `llama3:8b`, vérifié dans `k8s/01-configmap.yaml:16` |
| ✅ Déviation Collector → Deployment | ✅ Documenté dans `k8s/22-collector.yaml:9-10` |
| ✅ Frontend Dockerfile build output | ✅ `dist/netjournal-app/browser` correspond Angular 21 default |
| ✅ nginx proxy `/api/` → `search:8080` | ✅ Vérifié cohérent avec `apiBaseUrl: ''` dans `environment.prod.ts` |
| ✅ azure-pipelines.yml test script | ✅ `test:unit` confirmé dans package.json frontend |
| ⚠️ Code non commit/push | 🔴 **BLOQUANT** — tout code sprint 5 en staging local (git status montre M/??) |
| Phase 2 (VM Master) | ⬜ À faire |
| Phase 3 (Push + Déploiement + E2E) | ⬜ À faire |
| ⚠️ Risque : StorageClass par défaut sur cluster kubeadm (PVC StatefulSet → Pending sinon) | ⬜ Vérifier `kubectl get sc` sur le master |

---

## ✅ BLOC A TERMINÉ — Commit + Push (2026-09-25)

> **Commit** : `d5a2cb2` — `feat: Sprint 5 — manifests k8s, Dockerfiles CI/CD, pipeline Azure DevOps`
> **Push** : `f1cd6cc..d5a2cb2 main -> main` → déclenche pipeline Azure automatiquement (trigger: `main`)

## 🔴 RESTE À FAIRE — Plan d'exécution Sprint 5

### Bloc A : Commit + Push (Mac) → **action immédiate nécessaire**
> Bloquant : tout code sprint 5 est en staging local. Pipeline ne se déclenchera pas sans push.

```bash
git add docker/Collector.Dockerfile docker/Annotator.Dockerfile k8s/ azure-pipelines.yml .dockerignore src/frontend/netjournal-app/src/environments/environment.prod.ts
git commit -m "feat: Sprint 5 — manifests k8s, Dockerfiles CI/CD, pipeline Azure DevOps"
git push origin main
```

### Bloc B : VM Master (SSH — one-time setup)
1. `ssh master` → `docker ps` + `kubectl get nodes` (droits utilisateur agent)
2. `echo "$GHCR_PAT" | docker login ghcr.io -u bbedis --password-stdin`
3. `kubectl create secret docker-registry ghcr-secret \`
   `--docker-server=ghcr.io --docker-username=bbedis \`
   `--docker-password=$GHCR_PAT --docker-email=bbedis@gmail.com -n netjournal`
4. `kubectl get sc` → vérifier storageclass par défaut (PVC StatefulSet bloquerait sans)
5. `ollama pull llama3:8b` (si StatefulSet pas encore prêt)

### Bloc C : Pipeline Azure + E2E validation
1. Pipeline se déclenche **automatiquement** au push (trigger: `main`)
2. 3 stages : Test → Build/Push GHCR → Deploy kubectl
3. Surveiller Azure DevOps -> Pipelines -> `netjournal`
4. Après deploy : `kubectl get pods -n netjournal -o wide`
5. Test collecte : `kubectl rollout restart deployment/collector -n netjournal` + `kubectl logs -f deployment/collector -n netjournal`
6. Accès frontend : `http://<IP_MASTER>:30080`
7. Test recherche : vérifier `/api/articles/search` répond

## Phase 1 : Fichiers à préparer sur le Mac (Code & Configurations) — ✅ TERMINÉ

### 1.1 Dockerfiles applicatifs manquants (`docker/`) — ✅

1. **`docker/Collector.Dockerfile`** :
   ```dockerfile
   FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
   WORKDIR /src
   COPY src/backend/NetJournal.Shared/ NetJournal.Shared/
   COPY src/backend/NetJournal.Collector/ NetJournal.Collector/
   RUN dotnet restore NetJournal.Collector/NetJournal.Collector.csproj
   RUN dotnet publish NetJournal.Collector/NetJournal.Collector.csproj -c Release -o /app

   FROM mcr.microsoft.com/dotnet/aspnet:10.0
   WORKDIR /app
   COPY --from=build /app .
   ENTRYPOINT ["dotnet", "NetJournal.Collector.dll"]
   ```

2. **`docker/Annotator.Dockerfile`** :
   ```dockerfile
   FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
   WORKDIR /src
   COPY src/backend/NetJournal.Shared/ NetJournal.Shared/
   COPY src/backend/NetJournal.Annotator/ NetJournal.Annotator/
   RUN dotnet restore NetJournal.Annotator/NetJournal.Annotator.csproj
   RUN dotnet publish NetJournal.Annotator/NetJournal.Annotator.csproj -c Release -o /app

   FROM mcr.microsoft.com/dotnet/aspnet:10.0
   WORKDIR /app
   COPY --from=build /app .
   ENTRYPOINT ["dotnet", "NetJournal.Annotator.dll"]
   ```

3. **`docker/Search.Dockerfile`** :
   *Vérifier que le contexte copie également `NetJournal.Shared` requis pour le build.*

4. **`docker/frontend.Dockerfile`** :
   *Build multi-stage Node 22 (Angular) -> Nginx alpine.*

---

### 1.2 Manifests Kubernetes (`k8s/`)

Tous les fichiers doivent cibler le namespace `netjournal`.

1. **`k8s/00-namespace.yaml`** :
   - Déclaration du namespace `netjournal`.
2. **`k8s/01-configmap.yaml`** :
   - Hôtes internes : `postgres:5432`, `rabbitmq:5672`, `opensearch:9200`, `ollama:11434`.
   - Index OpenSearch : `netjournal-articles`.
3. **`k8s/02-secrets.yaml`** :
   - Mots de passe PostgreSQL et RabbitMQ.
4. **`k8s/10-postgres.yaml`** :
   - Service `postgres` (port 5432) + StatefulSet avec PVC persistant.
5. **`k8s/11-rabbitmq.yaml`** :
   - Service `rabbitmq` (port 5672, management 15672) + Deployment.
6. **`k8s/12-opensearch.yaml`** :
   - Service `opensearch` (port 9200) + StatefulSet mono-nœud (`discovery.type=single-node`) + PVC.
7. **`k8s/13-ollama.yaml`** :
   - Service `ollama` (port 11434) + StatefulSet avec PVC de 50Go pour stocker les modèles LLM (`/root/.ollama`).
8. **`k8s/20-annotator.yaml`** :
   - Deployment de l'Annotator (2 réplicas) avec `imagePullSecrets: [name: ghcr-secret]`.
9. **`k8s/21-search.yaml`** :
   - Deployment de l'API Search (2 réplicas) + Service ClusterIP.
10. **`k8s/22-collector-cronjob.yaml`** :
    - CronJob batch/v1 planifié toutes les 6h (`0 */6 * * *`) pour exécuter la récolte d'articles.
11. **`k8s/23-frontend.yaml`** :
    - Deployment du frontend Angular + Service NodePort (port `30080`) pour un accès immédiat depuis le réseau local.

---

### 1.3 Pipeline CI/CD (`azure-pipelines.yml`)

Le fichier sera placé à la racine du dépôt :
* **Pool** : `netjournal` (votre agent sur le master).
* **Stage 1 (Test & Validate)** :
  - `dotnet test src/backend/NetJournal.sln`
  - `npm test` dans `src/frontend/netjournal-app`
* **Stage 2 (Build & Push Images)** :
  - Build des 4 images Docker (`netjournal-collector`, `netjournal-annotator`, `netjournal-search`, `netjournal-frontend`).
  - Push vers `ghcr.io/bbedis/<image>:$(Build.BuildId)` et `latest`.
* **Stage 3 (Deploy)** :
  - Déploiement direct via `kubectl apply -f k8s/` (l'agent étant sur le master, il exécute directement les commandes K8s en local).

---

## Phase 2 : Configuration ponctuelle sur la VM Master (À faire une seule fois) — ⬜ EN COURS

L'agent Azure Pipelines s'exécute sur le master sous son propre compte utilisateur. Connectez-vous en SSH sur le master pour vérifier les points suivants :

### 2.1 Vérification de l'accès Docker
```bash
# Vérifier que l'utilisateur de l'agent peut lancer docker sans sudo
docker ps

# Si erreur de permission :
sudo usermod -aG docker $USER
newgrp docker
# Redémarrer le service de l'agent azure si nécessaire :
# sudo ./svc.sh stop && sudo ./svc.sh start
```

### 2.2 Vérification de l'accès Kubernetes (`kubectl`)
```bash
# L'utilisateur doit pouvoir interroger le cluster sans sudo
kubectl get nodes

# Si erreur "The connection to the server localhost:8080 was refused" :
mkdir -p $HOME/.kube
sudo cp -i /etc/kubernetes/admin.conf $HOME/.kube/config
sudo chown $(id -u):$(id -g) $HOME/.kube/config
```

### 2.3 Authentification sur GitHub Container Registry (GHCR)
Générer un Personal Access Token (PAT) GitHub avec les scopes `write:packages`, `read:packages`, `delete:packages` :
```bash
# Se connecter à GHCR pour permettre le docker push
echo "VOTRE_GITHUB_PAT" | docker login ghcr.io -u bbedis --password-stdin
```

### 2.4 Création du secret `ghcr-secret` dans Kubernetes
Pour que les nœuds Workers puissent télécharger les images privées depuis GHCR :
```bash
kubectl create namespace netjournal --dry-run=client -o yaml | kubectl apply -f -

kubectl create secret docker-registry ghcr-secret \
  --docker-server=ghcr.io \
  --docker-username=bbedis \
  --docker-password=VOTRE_GITHUB_PAT \
  --docker-email=bbedis@gmail.com \
  -n netjournal
```

---

## Phase 3 : Déploiement & Validation

1. **Push Git** :
   Depuis votre Mac :
   ```bash
   git add .
   git commit -m "feat: Sprint 5 Kubernetes manifests & Azure Pipelines"
   git push origin main
   ```
2. **Suivi Azure DevOps** :
   - Ouvrir Azure DevOps -> Pipelines -> Suivre l'exécution sur l'agent `netjournal`.
3. **Vérification des Pods sur le cluster** :
   ```bash
   kubectl get pods -n netjournal -o wide
   kubectl get svc -n netjournal
   ```
4. **Vérification du modèle Ollama** :
   ```bash
   # Modèle attendu par la ConfigMap (LLM__MODEL) — DOIT être llama3:8b
   kubectl exec -it -n netjournal statefulset/ollama -- ollama pull llama3:8b
   kubectl exec -it -n netjournal statefulset/ollama -- ollama list
   ```
5. **Test manuel de la collecte** :
   Le Collector est un **Deployment** (pas un CronJob) : le 1er cycle part automatiquement
   au démarrage du pod. Pour forcer un nouveau cycle :
   ```bash
   kubectl rollout restart deployment/collector -n netjournal
   kubectl logs -f deployment/collector -n netjournal
   # Attendre "Collection complete: N retrieved, M new articles"
   ```
6. **Accès Frontend** :
   - Accéder via navigateur à `http://<IP_DU_MASTER_OU_WORKER>:30080`.
