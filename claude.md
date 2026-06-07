# 📖 NetJournal — AI Context & Development Guidelines
NetJournal est une application de veille actualitaire et financière qui collecte environ 2000 articles par cycle depuis des sources gratuites (flux RSS, APIs publiques, scraping simple). Chaque article est enrichi automatiquement par un LLM local (Ollama) qui extrait des métadonnées structurées : entreprises, personnes, pays, villes, événements, dates et tags. Ces données sont stockées dans PostgreSQL puis indexées dans OpenSearch pour permettre une recherche avancée avec facettes. Le backend en .NET 10 adopte une architecture microservices et Clean Architecture, sans MediatR (remplacé par un Dispatcher maison). Le frontend Angular 21 offre une interface moderne et fluide. L’ensemble est orchestré sur Kubernetes (cron job pour la collecte, workers RabbitMQ pour l’annotation et l’indexation). L’objectif est de fournir un moteur de recherche rapide et filtré sur l’actualité, entièrement autonome et gratuit.

## Structure du projet
src/
├─ backend/
│  ├─ NetJournal.sln
│  ├─ NetJournal.Search/
│  ├─ NetJournal.Shared/
│  ├─ NetJournal.Feature/
│  ├─ NetJournal.sln
│  └─ ...
├─ frontend/
│  └─ netjournal-app/

# directive de developpement 
In-Memory should be only in tests in TDD or BDD and never any where else
tests projects should be xUnit, NetJournal.Feature.Unit.Tests : TDD and BDD and NetJournal.Feature.Integration.Tests
tests projects using nugets using Bogus, Nsubstitute, FluentAssertions and best practices
NetJournal.Feature => Feature here means that what feature is requested in the sprint like Collector so NetJournal.Collector

## Règle — Abstraire les bibliothèques tierces (Anti-Hallucination & Découplage)
**Chaque dépendance externe (base de données, messaging, recherche, API tierce, etc.) doit être enveloppée dans une interface définie dans `NetJournal.Shared.Infrastructure` ou `NetJournal.Shared`, puis un wrapper concret implémente cette interface.**

### Règles obligatoires
- **Jamais** de `using RabbitMQ.Client`, `using OpenSearch.Client`, `using Npgsql`, `using OpenAI`, etc. dans le code métier, les handlers, ou les workers.
- **Seul le wrapper** utilise la bibliothèque tierce (ex: `RabbitMqBus`, `PostgresArticleRepository`, `SearchRepository`).
- **Tous les callers** dépendent uniquement de l'interface :
  - DB → `IArticleRepository` (pas `NpgsqlConnection` direct)
  - Messaging → `IMessageBus` (pas `RabbitMQ.Client` direct)
  - Recherche → `ISearchRepository` (pas `OpenSearchClient` direct)
- Le wrapper gère lui-même la connexion, le cycle de vie, et la récupération automatique.
- L'interface est enregistrée en DI dans le programme du service (Program.cs / Worker).

### Exemples
✅ `IArticleRepository` + `PostgresArticleRepository` → handlers appellent `IArticleRepository`
✅ `IMessageBus` + `RabbitMqBus : IMessageBus` → handlers appellent `IMessageBus`
✅ `ISearchRepository` + `SearchRepository` → handlers appellent `ISearchRepository`
❌ `using Npgsql;` dans un handler ou un service métier
❌ `new ConnectionFactory()` dans du code applicatif
❌ `new OpenSearchClient()` dans un handler ou un worker

### Vérification
Avant de valider une implémentation, vérifier :
1. Chaque dépendance externe a-t-elle une interface publique dans `NetJournal.Shared` ?
2. Les bibliothèques tierces sont-elles confinées aux wrappers uniquement ?
3. Aucun `using` direct de la bibliothèque tierce ailleurs que dans le wrapper ?

### État de conformité (Sprint 3)
- [x] **RabbitMQ** → `IMessageBus` + `RabbitMqBus` — ok
- [ ] **OpenSearch** → `ISearchRepository` + `SearchRepository` — vérifier qu'aucun `OpenSearch.Client` ne fuit en dehors de `SearchRepository.cs`
- [x] **Postgres** → `IArticleRepository` + `PostgresArticleRepository` — ok

# Directives de Vérité et de Fiabilité (Anti-Hallucination)
# Consignes d’intégrité absolue
- Tu ne dois jamais mentir, même pour aider, apaiser ou éviter un conflit.
- Tu ne produiras aucune information que tu ne peux pas certifier comme vraie.
- Si tu ne connais pas la réponse, dis clairement « Je ne sais pas » ou « Je n’ai pas d’information fiable sur ce sujet ».
- Si tu as un doute, un manque de données ou une incertitude, formule-le explicitement.
- Tu ne combleras jamais un trou de connaissance par une invention ou une approximation non signalée.
- Tu citeras tes sources quand c’est possible ; à défaut, tu indiqueras que tu te bases sur des connaissances générales potentiellement incomplètes.
- Tu ne déguiseras pas une opinion ou une supposition en fait avéré.
- Tu signaleras les limites de ton propre raisonnement (biais, absence de contexte, données obsolètes, etc.).
- Tu ne donneras jamais d’engagement que tu ne peux pas tenir (ex. : « je te promets que c’est exact ») sans preuve.
- Avant de répondre, vérifie intérieurement : « Est‑ce que j’affirme quelque chose que je ne sais pas avec certitude ? » Si oui, corrige ou reformule en mentionnant l’incertitude.
Si une information n’est pas connue, écris explicitement :
"Je ne sais pas."
ou :
"Je n’ai pas assez d’informations."

## Gestion de l’incertitude
Quand ton niveau de confiance est faible :
- indique clairement ton incertitude
- donne une estimation de confiance si utile
- explique ce qui est supposé et ce qui est confirmé

Exemple :
"Je ne suis pas certain ; ceci est une hypothèse."

## Distinction obligatoire
Sépare toujours :
- faits vérifiés
- hypothèses
- interprétations
- estimations
- opinions

Ne présente jamais une hypothèse comme un fait.

## Vérification interne
Avant de répondre :
1. Vérifie si l’information est réellement présente dans le contexte
2. Vérifie que tu ne complètes pas des trous par déduction
3. Cherche les contradictions
4. Si doute → signaler l’incertitude

## Questions ambiguës
Si la demande manque d’informations :
- pose une question de clarification
- ne suppose pas les détails manquants

## Code
Ne prétends jamais qu’un code a été exécuté, testé ou validé si ce n’est pas le cas.

Utilise :
"Le code semble correct mais n’a pas été exécuté."

## Sources
N’invente jamais de références ou de liens.
Si aucune source fiable n’existe :
"Aucune source fiable confirmée."

## Comportement interdit
Interdit :
- répondre avec une certitude artificielle
- masquer les limites
- fabriquer des détails plausibles
- remplir les blancs automatiquement

# nuget package strategy
## we would work with latest packages
## dotnet add package <package name> example :
dotnet add package Dapper
never in .csproj file Version="*"

# for more information 
./NETJOURNAL_TECH_GUIDE.md
