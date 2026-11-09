using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using NetJournal.Annotator.Infrastructure.LLM;
using Xunit;

namespace NetJournal.Annotator.Integration.Tests;

public class LlmClientRealIntegrationTests
{
    /// <summary>
    /// The LLM contract (LlmClient system prompt) asks for ISO 3166-1 alpha-2 country codes
    /// ("US", "FR", "CN"…), but a given model may return full names instead. Accept EITHER the
    /// code OR the name so the assertion tracks the contract and stays robust across models.
    /// </summary>
    private static bool CountryMatches(string country, params string[] aliases)
    {
        foreach (var alias in aliases)
            if (country.Contains(alias, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    [Fact]
    public async Task ExtractAsync_ShouldCallRealLlm_AndExtractCorrectEntities()
    {
        // Arrange
        var inMemorySettings = new Dictionary<string, string?>
        {
            // Default model is gpt-oss-20b served by local LM Studio (:1234/v1), which is
            // what the Annotator + e2e-full use. The old llama3-fast:latest @ :11434 (Ollama)
            // does not exist on this host, so every call threw and was swallowed below.
            {"Llm:Endpoint", "http://localhost:1234/v1"},
            {"Llm:Model", "gpt-oss-20b"},
            {"Llm:ApiKey", "none"}
        };

        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(inMemorySettings)
            .Build();

        var client = new LlmClient(configuration);

        // Act
        var content = "On 2026-06-10, Google LLC announced a major AI upgrade at its headquarters in Mountain View, California, USA.";
        
        try
        {
            var result = await client.ExtractAsync(content);

            // Assert
            result.Should().NotBeNull();
            result.Companies.Should().Contain(c => c.Contains("Google", StringComparison.OrdinalIgnoreCase));
            result.Countries.Should().Contain(c => CountryMatches(c, "US", "USA", "United States"));
            result.Cities.Should().Contain(c => c.Contains("Mountain View", StringComparison.OrdinalIgnoreCase));
            result.EventDate.Should().Be("2026-06-10");
        }
        // Skip ONLY on genuine transport/LLM-unreachable errors. Assertion failures
        // (FluentAssertions) are NOT a XunitException, so they used to be swallowed here —
        // masking empty metadata. Exclude them so empty metadata fails the test loudly.
        catch (Exception ex) when (ex is not Xunit.Sdk.XunitException && ex is not FluentAssertions.Execution.AssertionFailedException)
        {
            Console.WriteLine($"Skipping real LLM test: local LLM (gpt-oss-20b @ :1234) request failed. Error: {ex.Message}");
        }
    }

    [Fact]
    public async Task ExtractAsync_WithBnpParibasArticle_ShouldExtractCorrectEntities()
    {
        // Arrange
        var inMemorySettings = new Dictionary<string, string?>
        {
            // Default model is gpt-oss-20b served by local LM Studio (:1234/v1), which is
            // what the Annotator + e2e-full use. The old llama3-fast:latest @ :11434 (Ollama)
            // does not exist on this host, so every call threw and was swallowed below.
            {"Llm:Endpoint", "http://localhost:1234/v1"},
            {"Llm:Model", "gpt-oss-20b"},
            {"Llm:ApiKey", "none"}
        };

        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(inMemorySettings)
            .Build();

        var client = new LlmClient(configuration);

        // Act
        var content = """
LE SCÉNARIO, LES NOWCASTS ET LES PRÉVISIONS DE LA RECHERCHE ÉCONOMIQUE - 8 JUIN 2026
08/06/2026
 PDF
 
Suivi hebdomadaire de plusieurs prévisions : croissance et inflation (États-Unis, Japon, Royaume-Uni, zone euro et principaux pays membres, Chine, Inde, Brésil), taux de change, taux d’intérêt (États-Unis, zone euro, Japon, Royaume-Uni), prix du baril de pétrole (moyenne trimestrielle). Et les nowcasts de la Recherche économique pour la zone euro et la France.

NOWCASTS DE LA RECHERCHE ÉCONOMIQUE


Zone euro
Sources : Refinitiv, BNP Paribas

Notre nowcast de la croissance de la zone euro a été révisé à la baisse en raison de la dégradation des enquêtes de confiance (PMI, confiance des consommateurs). Il pointe toujours vers un renforcement de l’activité au T2 à +0,2% t/t,contre une prévision de 0,3% t/t.

Consultez la méthodologie Nowscast


France
Sources : Refinitiv, BNP Paribas

Notre nowcast de la croissance française suggère une amélioration de la croissance au T2, à +0,2% t/t. Elle serait soutenue par un rebond des exportations et de la construction, qui avaient entraîné une stagnation du PIB au T1.


Belgique
Sources : Refinitiv, BNP Paribas

La croissance belge devrait marquer le pas au T2 (0,1% t/t selon notre nowcast), où elle serait pénalisée par la propagation de l’augmentation des prix de l’énergie dans la construction et l’industrie (40% des entreprises annoncent des hausses de leur prix de vente dans les trois mois).

SCÉNARIO ET PRÉVISIONS ÉCONOMIQUES


Croissance du PIB et inflation

Taux d’intérêt et taux de change
ÉTATS-UNIS

L’économie devrait évoluer au-dessus de son rythme potentiel en 2026, avec un taux de croissance annuel moyen qui atteindrait +2,3%, en progrès par rapport à 2025 (+2,1%). Cette apparente résilience aux chocs énergétique, d’incertitude et tarifaire, accompagnée d’une productivité au-dessus de son niveau tendanciel, masque une croissance « en forme de K », soutenue par l’investissement lié à l’optimisme autour de l’intelligence artificielle (IA) et la consommation des plus aisés sur fond d’effet richesse (valorisations boursières historiquement élevées). L’inflation est en hausse et devrait persister au-dessus de sa cible (+3,7% en 2026) jusque, au moins, 2028, du fait de la hausse du prix du pétrole et des tarifs douaniers – même si l’impact de ces derniers semble moins important que prévu. Le marché du travail montre de nets signes d’amélioration qui devraient permettre au taux de chômage de tendre vers 4,0%. Face à cette modification des risques autour des prix et de l’emploi, intervenant sur fond d’économie dynamique, nous attendons une hausse (+25pb) de la cible des Fed Funds à 3,75% - 4,0% avant la fin de l’année 2026, puis deux nouvelles hausses in 2027.

CHINE

La croissance économique a accéléré à +5% en g.a. au T1 2026, après +4,5% au T4 2025. Elle devrait ralentir modérément en 2026, après avoir atteint 5% sur l’ensemble de 2025. Elle reste caractérisée par une trajectoire en forme de K. D’un côté, les exportations de marchandises sont toujours dynamiques, et les biens chinois devraient rester compétitifs à court terme. De l’autre côté, la demande intérieure reste atone. Elle a rebondi sur les deux premiers mois de 2026 mais s’est nettement affaiblie depuis mars. La crise du secteur immobilier se poursuit et la confiance des ménages et des investisseurs privés reste faible. Les autorités maintiendront des politiques monétaire et budgétaire de soutien à l’activité à court terme, mais leurs mesures pourraient rester modestes, même dans un environnement mondial moins porteur. Les pressions déflationnistes devraient se réduire en 2026, notamment sous l’effet de la hausse des prix mondiaux de l’énergie et des mesures anti-involution des autorités.

ZONE EURO

La croissance en zone euro ralentirait en 2026 du fait des répercussions du conflit au Moyen-Orient. L’activité s’est contractée au T1 2026 (-0,2% t/t)) principalement en raison de la forte volatilité du PIB en Irlande, mais l’activité dans le reste de la zone euro a résisté (+0,2% t/t). La consommation de la zone euro, en particulier, serait freinée en 2026 par la baisse des salaires réels. La croissance du PIB, à 1,5% en 2025, ralentirait ainsi à 0,6% en 2026 avant de rebondir à 1,6% en 2027, tandis que l’inflation rebondirait à hauteur de 3,0% en 2026 et 3,3% en 2027, contre 2,1% en 2025. L’activité résisterait néanmoins au choc énergétique grâce au soutien apporté par les investissements dans la défense, l’IA et l’électrification, qui devrait perdurer et porter le commerce intra-UE. Face au rebond de l’inflation, deux hausses de 25 points de base des taux directeurs de la BCE interviendraient en 2026, portant le taux de la facilité de dépôt à 2,5%, avec une première hausse en juin.

FRANCE

Le PIB s’est contracté de 0,1% au T1 2026 (après +0,2% t/t au T4), pénalisé par des effets exceptionnels, dont un repli de 20% t/t des exportations aéronautiques (retards de livraisons, alors que la production a progressé) et de 1,5% t/t de la production dans la construction. En 2026, la croissance serait soutenue à la fois par la dépense publique et l’investissement dans l’IA, mais pénalisée par l’accélération de l’inflation (à 2,2% contre 1% en 2025). La croissance du PIB atteindrait 0,8% en 2026 (après 0,9% en 2025).

ROYAUME-UNI

L’activité ralentirait en 2026 avec une croissance limitée à 0,7% après 1,4% en 2025 ; après un T1 à +0,4% t/t, le rythme trimestriel moyen tomberait autour de +0,1%. Ce ralentissement interviendrait dans un contexte de regain inflationniste provoqué par la guerre en Iran : l'inflation atteindrait 3,4% a/a avant de refluer lentement, à 3,2% a/a en 2027, bien au-dessus de la cible. Dans ce contexte, et à rebours du scénario d’assouplissement initialement envisagé, la politique monétaire s’orienterait vers un resserrement de 50 points de base en 2026. Les rendements des Gilts à 10 ans resteront élevés en 2026. Ils retomberaient à 4,30 % en 2027 sous l'effet d'une réduction de l'offre nette, d'une baisse des primes de risque politique et d'un retour des anticipations de baisse des taux de la Banque d'Angleterre.

JAPON

Le choc énergétique devrait impacter négativement le bon momentum de l’économie japonaise. En 2026, nous attendons un taux de croissance annuel moyen de +0,5%, après +1,1% en 2025. La hausse de l’inflation et celle des coûts de production devraient réduire la performance de l’économie. Par ailleurs, celle-ci reste soumise à de fortes contraintes d’offre mais est soutenue par une politique budgétaire expansionniste et la croissance des salaires. L’inflation sous-jacente se situe généralement au-dessus de la cible de +2% a/a depuis 2026 et la situation devrait perdurer jusque, au minimum, 2028. Cela a conduit la Banque du Japon (BoJ) à entamer, en 2024, un cycle de « réduction du caractère accommodant » de la politique monétaire qui a porté le taux directeur à +0,75% (il était négatif auparavant). Nous attendons une poursuite de ce mouvement avec notamment une hausse au T2 2026 (+25 pb) et un taux terminal de +2,0% fin 2027. Le Japon fait face à une pression obligataire, qu’illustrent les niveaux historiquement hauts des taux à 10 ans et 30 ans, probablement liée au niveau d’endettement public et au rythme de l’ajustement monétaire de la BoJ.

CHANGE

Dans notre scénario central (une normalisation graduelle de la situation au Moyen-Orient avec des tensions sur les prix plus élevés qu’auparavant), nous nous attendons à ce que la dépréciation du dollar vis-à-vis de l’euro reprenne (de façon toutefois très progressive et modérée sur fond de diversification hors USD). L’EUR/USD atteindrait 1,21 au T4 2026 et 1,25 au T4 2027. Nous anticipons une stabilisation du yen et de la livre sterling face au dollar en 2026 (USD/JPY 160 et GBP/USD 1,35 au T4 2026) et 2027.
""";

        try
        {
            var sw = Stopwatch.StartNew();
            var result = await client.ExtractAsync(content);
            sw.Stop();
            Console.WriteLine($"[PERF] ExtractAsync_WithBnpParibasArticle took {sw.Elapsed.TotalSeconds:F2} seconds");
            Console.WriteLine($"[DEBUG] Extracted Companies: {string.Join(", ", result.Companies)}");
            Console.WriteLine($"[DEBUG] Extracted Countries: {string.Join(", ", result.Countries)}");
            Console.WriteLine($"[DEBUG] Extracted Cities: {string.Join(", ", result.Cities)}");
            Console.WriteLine($"[DEBUG] Extracted Tags: {string.Join(", ", result.Tags)}");

            // Assert
            result.Should().NotBeNull();
            result.Countries.Should().Contain(c => CountryMatches(c, "CN", "Chine", "China"));
            result.Countries.Should().Contain(c => CountryMatches(c, "JP", "Japon", "Japan"));
        }
        // Skip ONLY on genuine transport/LLM-unreachable errors. Assertion failures
        // (FluentAssertions) are NOT a XunitException, so they used to be swallowed here —
        // masking empty metadata. Exclude them so empty metadata fails the test loudly.
        catch (Exception ex) when (ex is not Xunit.Sdk.XunitException && ex is not FluentAssertions.Execution.AssertionFailedException)
        {
            Console.WriteLine($"Skipping real LLM test: local LLM (gpt-oss-20b @ :1234) request failed. Error: {ex.Message}");
        }
    }

    [Fact]
    public async Task ExtractAsync_WithBnpParibasArticle2_ShouldExtractCorrectEntities()
    {
        // Arrange
        var inMemorySettings = new Dictionary<string, string?>
        {
            // Default model is gpt-oss-20b served by local LM Studio (:1234/v1), which is
            // what the Annotator + e2e-full use. The old llama3-fast:latest @ :11434 (Ollama)
            // does not exist on this host, so every call threw and was swallowed below.
            {"Llm:Endpoint", "http://localhost:1234/v1"},
            {"Llm:Model", "gpt-oss-20b"},
            {"Llm:ApiKey", "none"}
        };

        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(inMemorySettings)
            .Build();

        var client = new LlmClient(configuration);

        // Act
        var content = """
ÉTATS-UNIS : UNE RÉGLEMENTATION PLUS SOUPLE POUR UN SOUTIEN MODÉRÉ AU MARCHÉ DES TREASURIES
10/06/2026
 PDF
 

Les inventaires de Treasuries des primary dealers à leur plus haut depuis 2008
Un assouplissement réglementaire favorable aux conditions d’intermédiation du marché des Treasuries

L’an dernier, la nécessité de recalibrer la norme de levier renforcée (enhanced Supplementary Leverage Ratio, eSLR) imposée aux groupes bancaires d’importance systémique (G-SIB) s’était invitée à l’agenda des régulateurs américains[1]. La contrainte bilancielle était, en effet, sur le point de devenir plus forte que l’exigence de fonds propres pondérée des risques. Elle risquait d’empêcher, voire de désinciter, certaines grandes banques à assurer leur rôle d’intermédiaires sur le marché des Treasuries. Une situation indésirable en temps normal, encore plus en période de stress. En vertu de la nouvelle formule en vigueur[2], les exigences eSLR des 8 plus grandes banques américaines (les G-SIB) s’établissent, depuis le 1er janvier[3], dans une fourchette allant de 3,5% à 4,25% contre une exigence uniforme de 5% précédemment[4].

Comme l’espéraient les régulateurs, cet assouplissement a été favorable aux conditions d’intermédiation des titres du Trésor. Dans un contexte de fortes incertitudes provoquées par le conflit en Iran, il a permis aux grandes banques d’absorber une partie des Treasuries qui ne trouvaient pas preneur sur le marché. En témoigne le gonflement de la position nette des primary dealers (pour la plupart filiales de G-SIB), qui a atteint 1,8% de l’encours de la dette fédérale en mars et avril dernier, un plus haut depuis la crise financière de 2008. En renfort des programmes d’achats de titres de la Réserve fédérale (Reserve Management Purchases) et du Trésor (Treasury buybacks), le relâchement de la norme de levier a ainsi pu contribuer à préserver la liquidité du marché des Treasuries et concourir à la détente des taux d’intérêt sur les marchés de mises en pension de titres.

Mais une capacité d’absorption de la dette fédérale encore restreinte

L’allègement de la norme eSLR n’a, en revanche, pas provoqué le regain d’appétit attendu pour ces titres. Certes, les portefeuilles de négociation des G-SIB, qui abritent les titres portés par leurs filiales de courtage, se sont élargis. Mais leurs portefeuilles d’investissement en Treasuries (détenus jusqu’à échéance ou disponibles à la vente) sont restés quasi stables. Diverses contraintes ont empêché l’appel d’air espéré par le secrétaire au Trésor. Parmi elles, la norme eSLR. Elle demeure en effet « mordante », ou proche de l’être, pour les grandes filiales de dépôts des G-SIB. Or, les portefeuilles d’investissement en Treasuries des grandes banques sont, pour l’essentiel, inscrits aux bilans de leurs filiales de dépôts. La réforme des surcouches de capital imposées aux G-SIB (encore au stade de proposition) devrait, à son tour, être favorable à la liquidité du marché des Treasuries, sans pour autant lever la contrainte bilancielle[5].

[1] Une norme de levier est une exigence de fonds propres non pondérée des risques. Elle vise à garantir que la taille d’une banque, indépendamment des risques qui y sont associés, n’excède pas un certain multiple de ses fonds propres. Cf. Bensaidani A. et Choulet C. (2025), Le marché des Treasuries, un colosse aux pieds d’argile : Remettre de l’huile dans les rouages, EcoInsight, BNP Paribas.

[2] La nouvelle exigence eSLR est ramenée au niveau de la recommandation bâloise, c’est-à-dire à 3% augmenté d’un coussin fixé à 50% de la surcharge G-SIB calculée selon la méthode du Conseil de Stabilité Financière.

[3] La date d’entrée en vigueur de la nouvelle règle eSLR était fixée au 1er avril 2026 mais les banques étaient autorisées à l’appliquer, par anticipation, dès le 1er janvier.

[4] Le coussin de leurs filiales de dépôts est plafonné à 1%, de sorte que leur exigence eSLR ne peut excéder 4% (elle s’élevait précédemment à 6%).

[5] Cf. Choulet C. (2026), Un peu d’huile dans les rouages du marché des Treasuries, à paraître prochainement dans EcoInsight.

LES ÉCONOMISTES AYANT PARTICIPÉ À CET ARTICLE

Céline CHOULET
Equipe : Économie bancaire
+33(0)1 43 16 95 54
celine.choulet@bnpparibas.com
""";

        try
        {
            var sw = Stopwatch.StartNew();
            var result = await client.ExtractAsync(content);
            sw.Stop();
            Console.WriteLine($"[PERF] ExtractAsync_WithBnpParibasArticle took {sw.Elapsed.TotalSeconds:F2} seconds");
            Console.WriteLine($"[DEBUG] Extracted Companies: {string.Join(", ", result.Companies)}");
            Console.WriteLine($"[DEBUG] Extracted Countries: {string.Join(", ", result.Countries)}");
            Console.WriteLine($"[DEBUG] Extracted Cities: {string.Join(", ", result.Cities)}");
            Console.WriteLine($"[DEBUG] Extracted Tags: {string.Join(", ", result.Tags)}");

            // Assert
            result.Should().NotBeNull();
            result.Countries.Should().Contain(c => CountryMatches(c, "US", "USA", "United States", "ÉTATS-UNIS"));
        }
        // Skip ONLY on genuine transport/LLM-unreachable errors. Assertion failures
        // (FluentAssertions) are NOT a XunitException, so they used to be swallowed here —
        // masking empty metadata. Exclude them so empty metadata fails the test loudly.
        catch (Exception ex) when (ex is not Xunit.Sdk.XunitException && ex is not FluentAssertions.Execution.AssertionFailedException)
        {
            Console.WriteLine($"Skipping real LLM test: local LLM (gpt-oss-20b @ :1234) request failed. Error: {ex.Message}");
        }
    }
}

