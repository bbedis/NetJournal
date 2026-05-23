# Sprint 5 – Kubernetes Deployment

## Goal
Deploy the entire stack on Kubernetes with autoscaling, secrets, and CronJob collector.

## 1. Namespace
````yaml
apiVersion: v1
kind: Namespace
metadata:
  name: netjournal
``` ````

## 2. ConfigMaps & Secrets
````yaml
apiVersion: v1
kind: ConfigMap
metadata:
  name: netjournal-config
  namespace: netjournal
data:
  POSTGRES_HOST: "postgres-service"
  RABBITMQ_HOST: "rabbitmq-service"
  OPENSEARCH_HOST: "opensearch-service"
  OLLAMA_HOST: "ollama-service"
  COLLECTOR_SOURCES: "[{\"type\":\"rss\",\"url\":\"http://rss.lemonde.fr\",\"rateLimit\":10}]"
````

## 3. Collector CronJob
````yaml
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
              image: netjournal/collector:latest
              envFrom:
                - configMapRef: {name: netjournal-config}
                - secretRef: {name: netjournal-secrets}
          restartPolicy: OnFailure
``` ````

## 4. StatefulSet for Ollama
````yaml
apiVersion: apps/v1
kind: StatefulSet
metadata:
  name: ollama
  namespace: netjournal
spec:
  serviceName: "ollama"
  replicas: 1
  selector:
    matchLabels: {app: "ollama"}
  template:
    metadata:
      labels: {app: "ollama"}
    spec:
      containers:
        - name: ollama
          image: ollama/ollama:latest
          ports:
            - containerPort: 11434
          volumeMounts:
            - name: ollama-models
              mountPath: /root/.ollama
      volumes:
        - name: ollama-models
          persistentVolumeClaim:
            claimName: ollama-models-pvc
  volumeClaimTemplates:
    - metadata:
        name: ollama-models-pvc
      spec:
        accessModes: ["ReadWriteOnce"]
        resources:
          requests:
            storage: 50Gi
``` ````

## 5. Autoscaling
- Use HPA on Collector and Annotator based on CPU or message queue length.

## 6. Testing
- `kubectl apply -f` for each file.
- Verify pods are running: `kubectl get pods -n netjournal`.
- Check logs for collector and annotator.

---

**Verification:**
- Collector runs every 6 h.
- RabbitMQ, PostgreSQL, OpenSearch, and Ollama are reachable.
