# Provisionnement des secrets Kubernetes

Les valeurs de `netjournal-secrets` ne sont volontairement pas stockées dans Git. Avant un nouveau déploiement, exécuter `scripts/provision-k8s-secrets.sh` depuis un poste ayant accès au cluster. Le script demande les nouvelles chaînes de connexion et mots de passe sans les afficher, génère une clé API aléatoire partagée entre Search et le proxy Nginx, écrit le manifeste `k8s/02-secrets.local.yaml` avec les permissions locales `600`, puis l’applique.

Le script demande aussi la configuration LLM **externe** — `LLM__ENDPOINT`, `LLM__MODEL`, `LLM__APIKEY` — qui pointent l’annotateur vers n’importe quel serveur compatible OpenAI (Ollama, LM Studio, GPT, …). Il n’y a plus de runtime d’inférence déployé dans le cluster : l’URL du LLM est un input par environnement (elle n’est plus codée dans le ConfigMap). La clé d’API peut être vide pour Ollama/LM Studio qui l’ignorent.

Pour réappliquer le manifeste généré :

```bash
kubectl apply -f k8s/02-secrets.local.yaml
```

Ce fichier contient les secrets encodés en base64, pas chiffrés. Il est ignoré par Git; ne le commite pas, ne l’envoie pas et supprime-le des disques partagés après usage. Une option plus robuste à long terme est un gestionnaire de secrets externe ou Sealed Secrets.

Pour un cluster existant, **faire d’abord tourner les mots de passe dans PostgreSQL et RabbitMQ**, puis fournir au script les nouvelles valeurs correspondantes. La mise à jour du Secret seule ne change pas les mots de passe enregistrés dans les bases/services. Vérifier que le compte PostgreSQL applicatif a uniquement les droits nécessaires.

Après provisionnement, appliquer les manifests et attendre le redémarrage des workloads. Une installation neuve doit également initialiser PostgreSQL avec le même mot de passe fourni. Le pipeline échoue maintenant avant le déploiement si le Secret ou sa clé API manque.

La clé API sert uniquement entre le navigateur et le proxy Nginx côté serveur, puis entre Nginx et Search. Ne jamais la placer dans le code Angular, l’URL, un fichier versionné ou les logs. La clé protège le service Search contre un accès direct; si l’application est destinée à être publique, une clé commune de proxy ne constitue pas une authentification des utilisateurs finaux.
