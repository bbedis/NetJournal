NetJournal est une application de veille actualitaire et financière qui collecte environ 2000 articles par cycle depuis des sources gratuites (flux RSS, APIs publiques, scraping simple). Chaque article est enrichi automatiquement par un LLM local (Ollama) qui extrait des métadonnées structurées : entreprises, personnes, pays, villes, événements, dates et tags. Ces données sont stockées dans PostgreSQL puis indexées dans OpenSearch pour permettre une recherche avancée avec facettes. Le backend en .NET 10 adopte une architecture microservices et Clean Architecture, sans MediatR (remplacé par un Dispatcher maison). Le frontend Angular 21 offre une interface moderne et fluide. L’ensemble est orchestré sur Kubernetes (cron job pour la collecte, workers RabbitMQ pour l’annotation et l’indexation). L’objectif est de fournir un moteur de recherche rapide et filtré sur l’actualité, entièrement autonome et gratuit.


Voici le plan définitif pour NetJournal intégrant toutes vos précisions.

1. Stratégie d’acquisition des articles (atteindre ~2000 articles)

1.1 Types de sources gratuites & volumineuses

Catégorie	Exemples	Volume estimé / jour
Flux RSS	News API (rss.lemonde.fr, rss.nytimes.com, bbc.com/rss, theguardian.com/rss, reuters.com/rss), Reddit (rss des subreddits finance/news), Medium, Dev.to	500-800
APIs publiques	HackerNews API (firebase), MediaStack free tier (500 req/mois → à limiter), Currents API (gratuit 1000 req/jour)	300-500
Web scraping simple (avec respect robots.txt)	Sites économiques (Bloomberg Quotable, MarketWatch), blogs finance, sites gouvernementaux de stats	200-400
Fichiers statiques / sitemaps	Sitemaps XML des sites d’actualités (ex: lemonde.fr/sitemap.xml)	200-300
1.2 Gestion des rate limits et fiabilité

Collector : pour chaque source, implémenter un RateLimiter (Polly ou System.Threading.RateLimiting).
Backoff exponentiel + circuit breaker (Polly) si une source échoue plusieurs fois.
Round-robin : planifier la collecte sur une fenêtre de 2h avec des délais aléatoires pour ne pas surcharger les endpoints.
Stockage des URLs déjà vues via un champ url_hash SHA256 avec index unique en PostgreSQL, garantissant déduplication sans mémoire locale.
1.3 Nombre de sources nécessaires

Pour 2000 articles par déclenchement cron (ex: toutes les 6h), il faut prévoir +30% de marge (2600 récupérés, 2000 uniques après déduplication). Avec un taux de succès de 70% (rate limits, indisponibilités), il faut environ 3000 tentatives de collecte par cycle.
→ Soit 30-50 sources différentes configurées initialement, avec possibilité d’ajout dynamique via base de données.


2. LLM local (Ollama / Docker)

Modèle recommandé : mistral:7b-instruct ou llama3:8b (bon compromis qualité/performance).
Déploiement : container Ollama dans le cluster k8s (StatefulSet avec volume pour les modèles).
Appel depuis l’Annotator : HTTP POST http://ollama:11434/api/generate avec prompt structuré JSON.
Prompt type :
json
{
  "model": "mistral",
  "prompt": "Extrait du texte suivant les entités au format JSON exact : { \"companies\": [], \"persons\": [], \"countries\": [], \"cities\": [], \"events\": [], \"event_date\": \"YYYY-MM-DD or null\", \"tags\": [] }. Texte : {content}",
  "format": "json",
  "stream": false
}
Cache LLM : si le même contenu est traité deux fois (déduplication antérieure), ne pas rappeler le LLM.




3. Architecture microservices enrichie

text
NetJournal.Collector (CronJob k8s)
       │
       ├─► PostgreSQL (stockage brut + metadata JSONB)
       │
       └─► RabbitMQ (exchange "articles") : routing key "collector.ready"
                │
                ▼
         NetJournal.Annotator (Deployment, replicas=2-3)
                │
                ├─► LLM (Ollama)
                │
                └─► PostgreSQL (mise à jour du champ metadata JSONB, status='annotated')
                │
                └─► RabbitMQ : routing key "annotator.done"
                         │
                         ▼
                  NetJournal.Indexer (Deployment)
                         │
                         └─► OpenSearch (index "articles")
Communication asynchrone uniquement (pas d’appel direct entre services).


4. Implémentation détaillée (.NET 10 / C# 14)

4.1 Structure des projets (Clean Architecture par service)

Chaque microservice suit la même organisation :

text
NetJournal.Collector/
├── Domain/
│   ├── Entities/Article.cs
│   ├── Enums/ArticleStatus.cs
│   └── ValueObjects/SourceConfig.cs
├── Application/
│   ├── Commands/CollectArticlesCommand.cs (implémente ICommand<CollectResult>)
│   ├── Handlers/CollectArticlesHandler.cs (implémente ICommandHandler<...>)
│   ├── Queries/GetSourcesQuery.cs (IQuery<List<SourceConfig>>)
│   └── Dispatcher/ (IDispatcher, ICommand, IQuery)
├── Infrastructure/
│   ├── Data/ (Dapper repository pour PostgreSQL)
│   ├── Messaging/RabbitMqPublisher.cs
│   ├── Sources/ (RssReader, ApiReader, Scraper avec implémentations)
│   └── RateLimiting/ (Polly policies)
└── Worker/ (BackgroundService ou console app pour k8s job)
Remarque : Le Dispatcher maison est partagé via une librairie NetJournal.Shared.

4.2 Exemple concret : commande de collecte

csharp
// Application/Commands/CollectArticlesCommand.cs
public record CollectArticlesCommand(int MaxArticles = 2000) : ICommand<CollectResult>;

public record CollectResult(int RetrievedCount, int NewArticlesCount);

// Handlers/CollectArticlesHandler.cs
public class CollectArticlesHandler : ICommandHandler<CollectArticlesCommand, CollectResult>
{
    private readonly IEnumerable<ISourceReader> _sources;
    private readonly IArticleRepository _repo;
    private readonly IRabbitMqPublisher _publisher;

    public async Task<CollectResult> HandleAsync(CollectArticlesCommand cmd, CancellationToken ct)
    {
        var allArticles = new List<Article>();
        foreach (var source in _sources)
        {
            try
            {
                var articles = await source.FetchAsync(cmd.MaxArticles - allArticles.Count, ct);
                allArticles.AddRange(articles);
            }
            catch (RateLimitException) { /* backoff + log */ }
        }
        var newArticles = await _repo.InsertUniqueArticlesAsync(allArticles);
        foreach (var article in newArticles)
            await _publisher.PublishAsync("collector.ready", article);
        return new CollectResult(allArticles.Count, newArticles.Count);
    }
}
4.3 Base de données – schéma final

sql
CREATE TABLE articles (
    id UUID PRIMARY KEY,
    title TEXT NOT NULL,
    content TEXT,
    url TEXT UNIQUE NOT NULL,
    source_name TEXT,
    published_at TIMESTAMP,
    collected_at TIMESTAMP DEFAULT NOW(),
    status TEXT DEFAULT 'pending_annotation', -- pending_annotation, annotated, indexed
    metadata JSONB DEFAULT '{}', -- contient toutes les entités extraites
    created_at TIMESTAMP DEFAULT NOW(),
    updated_at TIMESTAMP
);

CREATE INDEX idx_status ON articles(status);
CREATE INDEX idx_published ON articles(published_at DESC);
CREATE INDEX idx_metadata_gin ON articles USING GIN (metadata);
4.4 RabbitMQ – topologie

Exchange : topic:netjournal.events
Queues :

collector.new_articles → liée avec collector.ready
annotator.to_annotate → liée avec collector.ready (directe)
indexer.to_index → liée avec annotator.done
Messages (JSON) :

json
// collector.ready
{ "articleId": "guid", "title": "...", "content": "...", "url": "..." }

// annotator.done
{ "articleId": "guid", "metadata": { "companies": [...], "persons": [...], ... } }





5. Frontend Angular 21

5.1 Structure

text
src/app/
├── modules/
│   ├── article-list/ (composant principal)
│   ├── search-filters/ (barre de recherche + facettes)
│   └── shared/ (material components, animations)
├── services/
│   ├── article.service.ts (appel API)
│   └── search-state.service.ts (signal pour filtres)
└── models/ (Article, Facet, SearchQuery)
5.2 Appel API recherche

typescript
// article.service.ts
search(query: SearchQuery): Observable<SearchResponse> {
  return this.http.post<SearchResponse>('/api/articles/search', query);
}
Le backend utilise OpenSearch.Client pour construire la requête booléenne avec aggregations (facettes).

5.3 Design moderne & fluide

Thème : Material Design 3 (M3) avec couleurs vives (bleu océan, blanc cassé).
Animations : transition sur les cartes (scale au hover), chargement progressif (skeleton loader).
Pagination : infini scroll ou pagination classique (Material paginator).
Facettes : composant “chip list” avec compteurs dynamiques (ex: “Tesla (12)”).


6. Déploiement sur k8s local (VMs)

6.1 Fichiers essentiels

Namespace : netjournal

ConfigMap (app-config.yaml) :

yaml
apiVersion: v1
kind: ConfigMap
metadata:
  name: netjournal-config
data:
  POSTGRES_HOST: "postgres-service"
  RABBITMQ_HOST: "rabbitmq-service"
  OPENSEARCH_HOST: "opensearch-service"
  OLLAMA_HOST: "ollama-service"
  COLLECTOR_SOURCES: "[{\"type\":\"rss\",\"url\":\"http://rss.lemonde.fr\",\"rateLimit\":10}, ...]"
CronJob pour le collector :

yaml
apiVersion: batch/v1
kind: CronJob
metadata:
  name: collector-cron
spec:
  schedule: "0 */6 * * *"   # toutes les 6h
  jobTemplate:
    spec:
      template:
        spec:
          containers:
          - name: collector
            image: netjournal/collector:latest
            envFrom:
            - configMapRef:
                name: netjournal-config
            - secretRef:
                name: netjournal-secrets
          restartPolicy: OnFailure
Deployments : annotator (replicas: 2), indexer (replicas: 1), api (replicas: 2), ollama (statefulset avec ressource GPU/CPU).

6.2 Gestion des volumes pour Ollama

yaml
apiVersion: apps/v1
kind: StatefulSet
metadata:
  name: ollama
spec:
  serviceName: ollama
  replicas: 1
  template:
    spec:
      containers:
      - name: ollama
        image: ollama/ollama:latest
        volumeMounts:
        - name: ollama-models
          mountPath: /root/.ollama
        ports:
        - containerPort: 11434
  volumeClaimTemplates:
  - metadata:
      name: ollama-models
    spec:
      accessModes: [ "ReadWriteOnce" ]
      resources:
        requests:
          storage: 50Gi



7. Plan de développement par sprints (2 semaines chacun)

Sprint	Objectif
Sprint 0	Setup infrastructure Docker Compose (Postgres, RabbitMQ, OpenSearch, Ollama). Création du template .NET 10 avec Dispatcher partagé.
Sprint 1	Service Collector : lecture RSS + stockage PostgreSQL + publication RabbitMQ. Atteindre 500 articles par cycle.
Sprint 2	Service Annotator : consommation RabbitMQ → appel Ollama → mise à jour PostgreSQL → republish. Tests avec contenu réel.
Sprint 3	Service Indexer : écoute des messages annotés → indexation OpenSearch. API backend : endpoint de recherche avec facettes.
Sprint 4	Frontend Angular : liste paginée, barre recherche, facettes dynamiques, design fluide.
Sprint 5	Intégration k8s (CronJob, déploiements, secrets). Ajout de 20 nouvelles sources pour atteindre 2000 articles. Monitoring (Serilog + Elastic Stack optionnel).
Sprint 6	Optimisations : cache LLM, rate limiting avancé, déduplication robuste, tests de charge. Livraison finale.


8. Points de vigilance & recommandations

Volume des sources : prévoir un mécanisme de configuration externe (JSON dans ConfigMap ou table SQL sources) pour ajouter/supprimer des sources sans redéployer.
Rate limits des APIs : certaines (ex: Yahoo Finance) imposent des quotas très bas. Privilégier le RSS et le scraping avec HttpClient + User-Agent réaliste.
LLM local : sur des VMs sans GPU, mistral:7b peut être lent (10-20 secondes par article). Pour 2000 articles, il faut paralléliser (plusieurs réplicas de l’Annotator) et augmenter le timeout HTTP.
Alternatives : si trop lent, passer à un modèle plus petit (phi3:mini) ou utiliser un LLM cloud avec quota gratuit (Gemini 1.5 Flash) comme fallback.
Déduplication : utiliser un champ url_hash (SHA256) avec index unique pour éviter les doublons même si l’URL change légèrement.