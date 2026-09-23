# Sprint 5 — Kubernetes Deployment on Local Kubeadm Cluster via Azure Pipelines

## Goal
Deploy the full NetJournal stack (Collector, Annotator, Search, Frontend, Postgres, RabbitMQ, OpenSearch, Ollama) on a local kubeadm cluster, with Azure Pipelines (SaaS) + self-hosted agent pushing images to GHCR and deploying manifests.

## Phase 0: Prepare kubeadm cluster (local machine)

### 0.1 Prerequisites
- **Docker** installed and running (needed by kubeadm)
- **kubectl** installed
- **helm** installed
- **minikube** not needed — using kubeadm directly
- **GHCR CLI** (`gh`) logged in with write access to NetJournal repo

### 0.2 Initialize master node
```bash
# Disable swap (required by kubeadm)
sudo swapoff -a
sudo sed -i '/ swap /s/^/#/' /etc/fstab

# Load kernel modules (kubelet networking)
cat <<EOF | sudo modprobe
br_netfilter
overlay
iptables
espt
EOF

cat <<EOF | sudo tee /etc/modules-load.d/k8s.conf
overlay
br_netfilter
EOF

# Network params
sudo sysctl --system

# Install containerd
sudo apt-get update
sudo apt-get install -y containerd

# Configure containerd for Cgroupfs
containerd config default | sudo tee /etc/containerd/config.toml
# Edit: Systemcgroup = true

sudo systemctl restart containerd

# Add Kubernetes apt repo
sudo apt-get update
sudo apt-get install -y kubelet kubeadm kubectl

sudo apt-mark hold kubelet kubeadm kubectl
```

### 0.3 Master init
```bash
sudo kubeadm init --pod-network-cidr=10.244.0.0/16
```

### 0.4 Kubeconfig for non-root user
```bash
mkdir -p $HOME/.kube
sudo cp -i /etc/kubernetes/admin.conf $HOME/.kube/config
sudo chown $(id -u):$(id -g) $HOME/.kube/config
```

### 0.5 Calico CNI (flannel alternative — works better with kubeadm)
```bash
kubectl apply -f https://raw.githubusercontent.com/projectcalico/calico/v3.28.0/manifests/calico.yaml
kubectl wait -n calico-system daemonset/calico-node --for=condition=Available --timeout=300s
```

### 0.6 Worker node (if you want multi-node, or run master as single node)
```bash
# Skip taint if you want to run workloads on master
kubectl taint nodes --all node-role.kubernetes.io/control-plane-
```

## Phase 1: Install self-hosted Azure DevOps agent on master

### 1.1 Create pool + PAT
1. Go to Azure DevOps → Organization → Project → **Agent pools**
2. Create new pool: `netjournal`
3. Generate a Personal Access Token (PAT) with **Agent Pools (Read & manage)** scope

### 1.2 Download agent
```bash
mkdir ~/azure-pipelines-agent && cd ~/azure-pipelines-agent
wget https://vstsagentpackage.azureedge.net/agent/3.243.0/vsts-agent-linux-x64-3.243.0.tar.gz
tar zxvf vsts-agent-linux-x64-3.243.0.tar.gz
```

### 1.3 Configure agent
```bash
./bin/Config.sh
# Enter URL: https://dev.azure.com/<your-org>
# Enter PAT
# Enter pool name: netjournal
# Enter agent name: netjournal-master
# Run as service (recommended)
sudo ./svc.sh install
sudo ./svc.sh start
```

### 1.4 Verify
```bash
# Go to Azure DevOps → Agent pools → netjournal → confirm agent is Online
```

### 1.5 Install Docker CLI on agent machine (for image building)
```bash
# Docker CLI already needed for kubectl + building images
curl -fsSL https://get.docker.com | sudo sh
sudo usermod -aG docker $USER
newgrp docker
```

### 1.6 Install `gh` CLI on agent (for GHCR auth)
```bash
(type -p wget >/dev/null || sudo apt install wget) \
  && sudo apt install apt-transport-https curl \
  && curl -s https://cli.github.com/packages/githubcli-archive-keyring.gpg | sudo dd of=/usr/share/keyrings/githubcli-archive-keyring.gpg \
  && sudo chmod go+r /usr/share/keyrings/githubcli-archive-keyring.gpg \
  && echo "deb [arch=$(dpkg --print-architecture) signed-by=/usr/share/keyrings/githubcli-archive-keyring.gpg] https://cli.github.com/packages stable main" | sudo tee /etc/apt/sources.list.d/github-cli.list > /dev/null \
  && sudo apt update \
  && sudo apt install gh
```

### 1.7 GHCR login on agent
```bash
echo "$GHCR_TOKEN" | gh auth login --with-token
docker login ghcr.io -u <your-gh-username> -p "$GHCR_TOKEN"
```

## Phase 2: Azure Pipelines YAML

### 2.1 Create `azure-pipelines.yml` at project root

```yaml
# azure-pipelines.yml
trigger:
  branches:
    include:
      - main
  paths:
    include:
      - src/backend/**
      - src/frontend/**
      - docker/**
      - k8s/**
      - azure-pipelines.yml

pr:
  branches:
    include:
      - main

variables:
  registry: ghcr.io
  imageTag: $[ format('{0}-{1}', variables['Build.BuildId'], format('{0:yyyyMMdd}{1:HHmm}', pipeline.startTime, 0)) ]
  backendImage: netjournal-search
  frontendImage: netjournal-frontend
  collectorImage: netjournal-collector
  annotatorImage: netjournal-annotator

stages:
  ####################
  # Stage 1: Build & Test Backend
  ####################
  - stage: BackendBuild
    jobs:
      - job: BuildAndTest
        pool:
          name: netjournal
        container: mcr.microsoft.com/dotnet/sdk:10.0
        steps:
          - script: |
              dotnet restore src/backend/NetJournal.sln
            displayName: 'Restore packages'
          - script: |
              dotnet build src/backend/NetJournal.sln --no-restore -c Release
            displayName: 'Build backend'
          - script: |
              dotnet test src/backend/NetJournal.sln --no-build -c Release --logger "trx;LogFileName=test-results.trx"
            displayName: 'Run backend tests'
          - task: PublishTestResults@2
            condition: succeededOrFailed()
            inputs:
              testResultsFormat: TRx
              testResultsFiles: '**/test-results.trx'
              mergeTestResults: true

  ####################
  # Stage 2: Build & Test Frontend
  ####################
  - stage: FrontendBuild
    dependsOn: BackendBuild
    condition: succeeded()
    jobs:
      - job: BuildAndTest
        pool:
          name: netjournal
        container: node:22-alpine
        steps:
          - script: |
              npm ci
            workingDirectory: src/frontend/netjournal-app
            displayName: 'Install frontend deps'
          - script: |
              npm run build -- --configuration production
            workingDirectory: src/frontend/netjournal-app
            displayName: 'Build frontend'
          - script: |
              npm test -- --no-watch
            workingDirectory: src/frontend/netjournal-app
            displayName: 'Run frontend tests'

  ####################
  # Stage 3: Build Docker Images + Push to GHCR
  ####################
  - stage: ImageBuild
    dependsOn: FrontendBuild
    condition: succeeded()
    jobs:
      - job: BuildBackendImages
        pool:
          name: netjournal
        steps:
          - task: Docker@2
            displayName: 'Login to GHCR'
            inputs:
              containerRegistry: 'ghcr-connection'
              command: 'login'
          - task: Docker@2
            displayName: 'Build & push NetJournal.Search'
            inputs:
              command: 'buildAndPush'
              Dockerfile: 'docker/Search.Dockerfile'
              buildContext: '.'
              containerRegistry: 'ghcr-connection'
              repository: 'ghcr.io/${{ variables.ghcr_username }}/${{ variables.backendImage }}'
              tag: '$(imageTag)'
          - task: Docker@2
            displayName: 'Build & push netjournal-collector'
            inputs:
              command: 'buildAndPush'
              Dockerfile: 'docker/Collector.Dockerfile'
              buildContext: '.'
              containerRegistry: 'ghcr-connection'
              repository: 'ghcr.io/${{ variables.ghcr_username }}/${{ variables.collectorImage }}'
              tag: '$(imageTag)'
          - task: Docker@2
            displayName: 'Build & push netjournal-annotator'
            inputs:
              command: 'buildAndPush'
              Dockerfile: 'docker/Annotator.Dockerfile'
              buildContext: '.'
              containerRegistry: 'ghcr-connection'
              repository: 'ghcr.io/${{ variables.ghcr_username }}/${{ variables.annotatorImage }}'
              tag: '$(imageTag)'
          - task: Docker@2
            displayName: 'Build & push netjournal-frontend'
            inputs:
              command: 'buildAndPush'
              Dockerfile: 'docker/frontend.Dockerfile'
              buildContext: '.'
              containerRegistry: 'ghcr-connection'
              repository: 'ghcr.io/${{ variables.ghcr_username }}/${{ variables.frontendImage }}'
              tag: '$(imageTag)'

  ####################
  # Stage 4: Deploy to Kubeadm Cluster
  ####################
  - stage: Deploy
    dependsOn: ImageBuild
    condition: succeeded()
    jobs:
      - job: DeployManifests
        pool:
          name: netjournal
        steps:
          - task: Kubernetes@1
            displayName: 'Apply namespace + ConfigMaps'
            inputs:
              connectionType: 'CLI'
              kubernetesCluster: 'local-kubeadm'
              namespace: 'netjournal'
              command: 'apply'
              arguments: '-f k8s/namespace.yaml -f k8s/configmap.yaml'
          - task: Kubernetes@1
            displayName: 'Apply secrets'
            inputs:
              connectionType: 'CLI'
              kubernetesCluster: 'local-kubeadm'
              namespace: 'netjournal'
              command: 'apply'
              arguments: '-f k8s/secrets.yaml'
          - task: Kubernetes@1
            displayName: 'Apply infra StatefulSets (postgres, rabbitmq, opensearch)'
            inputs:
              connectionType: 'CLI'
              kubernetesCluster: 'local-kubeadm'
              namespace: 'netjournal'
              command: 'apply'
              arguments: '-f k8s/infra.yaml'
          - task: Kubernetes@1
            displayName: 'Wait for infra to be ready'
            inputs:
              connectionType: 'CLI'
              kubernetesCluster: 'local-kubeadm'
              namespace: 'netjournal'
              command: 'wait'
              arguments: '--for=condition=Ready pod -l app=infra'
              timeout: 300
          - task: Kubernetes@1
            displayName: 'Deploy Collector CronJob'
            inputs:
              connectionType: 'CLI'
              kubernetesCluster: 'local-kubeadm'
              namespace: 'netjournal'
              command: 'apply'
              arguments: '-f k8s/collector-cronjob.yaml'
          - task: Kubernetes@1
            displayName: 'Deploy Annotator Deployment'
            inputs:
              connectionType: 'CLI'
              kubernetesCluster: 'local-kubeadm'
              namespace: 'netjournal'
              command: 'apply'
              arguments: '-f k8s/annotator-deployment.yaml'
          - task: Kubernetes@1
            displayName: 'Deploy Search API Deployment + Service'
            inputs:
              connectionType: 'CLI'
              kubernetesCluster: 'local-kubeadm'
              namespace: 'netjournal'
              command: 'apply'
              arguments: '-f k8s/search-deployment.yaml'
          - task: Kubernetes@1
            displayName: 'Deploy Frontend Deployment + Service'
            inputs:
              connectionType: 'CLI'
              kubernetesCluster: 'local-kubeadm'
              namespace: 'netjournal'
              command: 'apply'
              arguments: '-f k8s/frontend-deployment.yaml'
          - task: Kubernetes@1
            displayName: 'Verify all pods running'
            inputs:
              connectionType: 'CLI'
              kubernetesCluster: 'local-kubeadm'
              namespace: 'netjournal'
              command: 'get'
              arguments: 'pods --show-labels'

```

### 2.2 GitHub Service Connection (for GHCR push)

In Azure DevOps:
1. **Project settings → Service connections** → New service connection
2. Choose **GitHub**
3. Authorize your GitHub account → gives access to GHCR

### 2.3 Docker Registry Connection (GHCR)

In Azure DevOps:
1. **Project settings → Service connections** → New service connection
2. Choose **Docker Registry**
3. Registry: `ghcr.io`
4. Username: your GH username
5. Password: your GitHub PAT
6. Name: `ghcr-connection`

### 2.4 Kubernetes Cluster Connection (via CLI)

On the master node agent machine:
```bash
# Create kubeconfig reference in Azure DevOps as a secret variable
kubectl config get-contexts
# Copy the context name and create a secret in Azure DevOps:
# k8s.kubeconfig = base64 content of /home/$USER/.kube/config
```

Then in pipeline create a **Kubernetes service connection** using **CLI** method pointing to the master node.

## Phase 3: Kubernetes Manifests

### 3.1 Create `k8s/` directory structure

```
k8s/
├── namespace.yaml
├── configmap.yaml
├── secrets.yaml
├── infra.yaml          # postgres, rabbitmq, opensearch StatefulSets + services
├── ollama.yaml         # ollama StatefulSet + service
├── collector-cronjob.yaml
├── annotator-deployment.yaml
├── search-deployment.yaml
└── frontend-deployment.yaml
```

### 3.2 `k8s/namespace.yaml`

```yaml
apiVersion: v1
kind: Namespace
metadata:
  name: netjournal
```

### 3.3 `k8s/configmap.yaml`

```yaml
apiVersion: v1
kind: ConfigMap
metadata:
  name: netjournal-config
  namespace: netjournal
data:
  ASPNETCORE_ENVIRONMENT: Production
  OLLAMA_HOST: ollama-service.netjournal.svc.cluster.local
  COLLECTOR_SOURCES: |
    [
      {"type":"rss","url":"https://feeds.lemonde.fr/fr/full.xml","rateLimit":10},
      {"type":"rss","url":"https://www.lefigaro.fr/sections/actualites.figaro.xml","rateLimit":10}
    ]
```

### 3.4 `k8s/secrets.yaml`

```yaml
apiVersion: v1
kind: Secret
metadata:
  name: netjournal-secrets
  namespace: netjournal
type: Opaque
stringData:
  POSTGRES_CONNECTION_STRING: "Host=postgres-service.netjournal.svc.cluster.local;Database=netjournal;Username=netjournal;Password=netjournal"
  RABBITMQ_CONNECTION_STRING: "amqp://guest:guest@rabbitmq-service.netjournal.svc.cluster.local:5672/"
  OPENSEARCH_URL: "http://opensearch-service.netjournal.svc.cluster.local:9200"
```

### 3.5 `k8s/infra.yaml` — Postgres, RabbitMQ, OpenSearch

```yaml
---
apiVersion: v1
kind: Service
metadata:
  name: postgres-service
  namespace: netjournal
spec:
  selector:
    app: postgres
  ports:
    - port: 5432
---
apiVersion: apps/v1
kind: StatefulSet
metadata:
  name: postgres
  namespace: netjournal
spec:
  serviceName: postgres
  replicas: 1
  selector:
    matchLabels:
      app: postgres
  template:
    metadata:
      labels:
        app: postgres
    spec:
      containers:
        - name: postgres
          image: postgres:15
          env:
            - name: POSTGRES_USER
              value: netjournal
            - name: POSTGRES_PASSWORD
              value: netjournal
            - name: POSTGRES_DB
              value: netjournal
          ports:
            - containerPort: 5432
          volumeMounts:
            - name: pgdata
              mountPath: /var/lib/postgresql/data
      volumes:
        - name: pgdata
          persistentVolumeClaim:
            claimName: postgres-pvc
---
apiVersion: v1
kind: PersistentVolumeClaim
metadata:
  name: postgres-pvc
  namespace: netjournal
spec:
  accessModes: ["ReadWriteOnce"]
  resources:
    requests:
      storage: 10Gi
---
apiVersion: v1
kind: Service
metadata:
  name: rabbitmq-service
  namespace: netjournal
spec:
  selector:
    app: rabbitmq
  ports:
    - name: amqp
      port: 5672
    - name: management
      port: 15672
---
apiVersion: apps/v1
kind: StatefulSet
metadata:
  name: rabbitmq
  namespace: netjournal
spec:
  serviceName: rabbitmq
  replicas: 1
  selector:
    matchLabels:
      app: rabbitmq
  template:
    metadata:
      labels:
        app: rabbitmq
    spec:
      containers:
        - name: rabbitmq
          image: rabbitmq:3-management
          ports:
            - containerPort: 5672
            - containerPort: 15672
---
apiVersion: v1
kind: Service
metadata:
  name: opensearch-service
  namespace: netjournal
spec:
  selector:
    app: opensearch
  ports:
    - port: 9200
---
apiVersion: apps/v1
kind: StatefulSet
metadata:
  name: opensearch
  namespace: netjournal
spec:
  serviceName: opensearch
  replicas: 1
  selector:
    matchLabels:
      app: opensearch
  template:
    metadata:
      labels:
        app: opensearch
    spec:
      containers:
        - name: opensearch
          image: opensearchproject/opensearch:2
          env:
            - name: discovery.type
              value: single-node
            - name: DISABLE_INSTALL_DEMO_CONFIG
              value: "true"
            - name: DISABLE_SECURITY_PLUGIN
              value: "true"
            - name: "OPENSEARCH_JAVA_OPTS"
              value: "-Xms512m -Xmx512m"
          ports:
            - containerPort: 9200
          readinessProbe:
            httpGet:
              path: /
              port: 9200
            initialDelaySeconds: 30
            periodSeconds: 10
```

### 3.6 `k8s/ollama.yaml`

```yaml
apiVersion: v1
kind: Service
metadata:
  name: ollama-service
  namespace: netjournal
spec:
  selector:
    app: ollama
  ports:
    - port: 11434
---
apiVersion: apps/v1
kind: StatefulSet
metadata:
  name: ollama
  namespace: netjournal
spec:
  serviceName: ollama
  replicas: 1
  selector:
    matchLabels:
      app: ollama
  template:
    metadata:
      labels:
        app: ollama
    spec:
      containers:
        - name: ollama
          image: ollama/ollama:latest
          ports:
            - containerPort: 11434
          volumeMounts:
            - name: ollama-models
              mountPath: /root/.ollama
  volumeClaimTemplates:
    - metadata:
        name: ollama-models-pvc
      spec:
        accessModes: ["ReadWriteOnce"]
        resources:
          requests:
            storage: 50Gi
```

### 3.7 `k8s/collector-cronjob.yaml`

```yaml
apiVersion: batch/v1
kind: CronJob
metadata:
  name: collector-cron
  namespace: netjournal
spec:
  schedule: "0 */6 * * *"
  jobTemplate:
    spec:
      template:
        spec:
          containers:
            - name: collector
              image: ghcr.io/<YOUR_USERNAME>/netjournal-collector:latest
              envFrom:
                - configMapRef:
                    name: netjournal-config
                - secretRef:
                    name: netjournal-secrets
          restartPolicy: OnFailure
```

### 3.8 `k8s/annotator-deployment.yaml`

```yaml
apiVersion: v1
kind: Service
metadata:
  name: annotator-service
  namespace: netjournal
spec:
  selector:
    app: annotator
  ports:
    - port: 8080
---
apiVersion: apps/v1
kind: Deployment
metadata:
  name: annotator
  namespace: netjournal
spec:
  replicas: 2
  selector:
    matchLabels:
      app: annotator
  template:
    metadata:
      labels:
        app: annotator
    spec:
      containers:
        - name: annotator
          image: ghcr.io/<YOUR_USERNAME>/netjournal-annotator:latest
          envFrom:
            - configMapRef:
                name: netjournal-config
            - secretRef:
                name: netjournal-secrets
          env:
            - name: ASPNETCORE_URLS
              value: "http://+:8080"
```

### 3.9 `k8s/search-deployment.yaml`

```yaml
apiVersion: v1
kind: Service
metadata:
  name: search-service
  namespace: netjournal
spec:
  selector:
    app: search
  ports:
    - port: 8080
---
apiVersion: apps/v1
kind: Deployment
metadata:
  name: search
  namespace: netjournal
spec:
  replicas: 2
  selector:
    matchLabels:
      app: search
  template:
    metadata:
      labels:
        app: search
    spec:
      containers:
        - name: search
          image: ghcr.io/<YOUR_USERNAME>/netjournal-search:latest
          ports:
            - containerPort: 8080
          envFrom:
            - configMapRef:
                name: netjournal-config
            - secretRef:
                name: netjournal-secrets
          readinessProbe:
            httpGet:
              path: /health
              port: 8080
            initialDelaySeconds: 10
            periodSeconds: 5
```

### 3.10 `k8s/frontend-deployment.yaml`

```yaml
apiVersion: v1
kind: Service
metadata:
  name: frontend-service
  namespace: netjournal
spec:
  selector:
    app: frontend
  ports:
    - port: 80
  type: LoadBalancer   # or NodePort if no external LB
---
apiVersion: apps/v1
kind: Deployment
metadata:
  name: frontend
  namespace: netjournal
spec:
  replicas: 2
  selector:
    matchLabels:
      app: frontend
  template:
    metadata:
      labels:
        app: frontend
    spec:
      containers:
        - name: frontend
          image: ghcr.io/<YOUR_USERNAME>/netjournal-frontend:latest
          ports:
            - containerPort: 80
          readinessProbe:
            httpGet:
              path: /
              port: 80
            initialDelaySeconds: 5
            periodSeconds: 10
```

## Phase 4: Additional Dockerfiles needed

### 4.1 `docker/Collector.Dockerfile`

```dockerfile
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY backend/NetJournal.Collector/NetJournal.Collector.csproj .
RUN dotnet restore
COPY backend/NetJournal.Collector/ .
RUN dotnet publish -c Release -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
ENTRYPOINT ["dotnet", "NetJournal.Collector.dll"]
```

### 4.2 `docker/Annotator.Dockerfile`

```dockerfile
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY backend/NetJournal.Annotator/NetJournal.Annotator.csproj .
RUN dotnet restore
COPY backend/NetJournal.Annotator/ .
RUN dotnet publish -c Release -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
ENTRYPOINT ["dotnet", "NetJournal.Annotator.dll"]
```

## Phase 5: HPA (Autoscaling)

### 5.1 Install Metrics Server (required for HPA)

```bash
kubectl apply -f https://github.com/kubernetes-sigs/metrics-server/releases/latest/download/components.yaml
```

### 5.2 HPA manifests

```yaml
apiVersion: autoscaling/v2
kind: HorizontalPodAutoscaler
metadata:
  name: search-hpa
  namespace: netjournal
spec:
  scaleTargetRef:
    apiVersion: apps/v1
    kind: Deployment
    name: search
  minReplicas: 2
  maxReplicas: 5
  metrics:
    - type: Resource
      resource:
        name: cpu
        target:
          type: Utilization
          averageUtilization: 70
    - type: Resource
      resource:
        name: memory
        target:
          type: Utilization
          averageUtilization: 80
---
apiVersion: autoscaling/v2
kind: HorizontalPodAutoscaler
metadata:
  name: annotator-hpa
  namespace: netjournal
spec:
  scaleTargetRef:
    apiVersion: apps/v1
    kind: Deployment
    name: annotator
  minReplicas: 2
  maxReplicas: 5
  metrics:
    - type: Resource
      resource:
        name: cpu
        target:
          type: Utilization
          averageUtilization: 70
```

## Phase 6: Verification Steps

| Step | Command | Expected |
|---|---|---|
| Namespace exists | `kubectl get ns netjournal` | netjournal in Active |
| Infra pods running | `kubectl get pods -n netjournal -l app=infra` | Running |
| Ollama running | `kubectl get pods -n netjournal -l app=ollama` | Running |
| Search pods | `kubectl get pods -n netjournal -l app=search` | 2 Running |
| Annotator pods | `kubectl get pods -n netjournal -l app=annotator` | 2 Running |
| Frontend service | `kubectl get svc -n netjournal frontend-service` | ExternalIP assigned |
| CronJob created | `kubectl get cronjob -n netjournal` | collector-cron listed |
| All HPA active | `kubectl get hpa -n netjournal` | READY showing |
| kubectl port-forward frontend | `kubectl port-forward svc/frontend-service 8080:80 -n netjournal` | Browser at localhost:8080 loads Angular app |

## Implementation Order

1. **Phase 0** — Initialize kubeadm cluster on local machine (2h)
2. **Phase 1** — Install self-hosted Azure DevOps agent on master (30min)
3. **Phase 4** — Create missing Dockerfiles (Collector.Dockerfile, Annotator.Dockerfile) (15min)
4. **Phase 2** — Write azure-pipelines.yml + configure service connections in Azure DevOps (30min)
5. **Phase 3** — Create all k8s manifests in `k8s/` directory (1h)
6. **Phase 5** — Install metrics server + HPA manifests (20min)
7. **Phase 6** — Verify everything (30min)

## Files to Create

| File | Purpose |
|---|---|
| `k8s/namespace.yaml` | Namespace definition |
| `k8s/configmap.yaml` | Shared env vars |
| `k8s/secrets.yaml` | DB/RabbitMQ/OpenSearch connection strings |
| `k8s/infra.yaml` | Postgres, RabbitMQ, OpenSearch StatefulSets + Services |
| `k8s/ollama.yaml` | Ollama StatefulSet + Service |
| `k8s/collector-cronjob.yaml` | Collector CronJob |
| `k8s/annotator-deployment.yaml` | Annotator Deployment + Service |
| `k8s/search-deployment.yaml` | Search API Deployment + Service |
| `k8s/frontend-deployment.yaml` | Frontend Deployment + Service |
| `docker/Collector.Dockerfile` | Collector Docker image |
| `docker/Annotator.Dockerfile` | Annotator Docker image |
| `azure-pipelines.yml` | CI/CD pipeline |

## Not Done (Sprint 6)

- HPA real metrics (RabbitMQ queue depth metrics via rabbitmq-exporter)
- Ingress routing (traefik/nginx ingress controller)
- Helm chart packaging for production deploy
- Monitoring: Prometheus + Grafana dashboards
