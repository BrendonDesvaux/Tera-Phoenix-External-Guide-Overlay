# ILMAGUIDE

ILMAGUIDE est un overlay Windows pour TERA Phoenix. Il affiche l’état du guide
en haut à droite et les alertes de combat au centre. Il utilise un flux local
en lecture seule et peut fonctionner pendant que ShinraMeter est ouvert.

## Utilisation

1. Extraire une version portable dans son propre dossier.
2. Ouvrir `ILMAGUIDE.exe`. Si TERA est déjà ouvert, attendre que le guide affiche
   l’état de la zone. Sinon, lancer le jeu normalement.
3. Utiliser **Démarrer Guide** ou **Arrêter Guide** pour piloter l’acquisition.
   Le bouton **−** place ILMAGUIDE dans la zone de notification près de l’horloge.
   Un double-clic sur son icône rouvre la fenêtre.
4. Si nécessaire, utiliser les deux boutons **Tester…** pour vérifier séparément
   l’affichage du bloc d’entrée et celui du texte central.

Les réglages utilisateur sont conservés dans
`%LOCALAPPDATA%/PhoenixHsdnOverlay/settings.json`. La couverture dépend du
donjon et des événements disponibles. Les tests d’affichage utilisent des
messages de démonstration.

## Dossier source

| Dossier | Rôle |
|---|---|
| `ILMAGUIDE/` | Tableau de bord WinForms et orchestration |
| `Consumer/` | Sources C# du lecteur local et des tests de décodage |
| `Overlay/` | Sources C# de la fenêtre d’affichage et de ses tests |

Le dossier a été récupéré à partir des sources embarquées dans les symboles
de débogage du portable. L’historique Git d’origine et la chaîne complète de
packaging ne sont pas inclus. Le projet .NET du tableau de bord se compile
avec le SDK .NET 8 ou compatible, sous Windows.

```powershell
dotnet build .\ILMAGUIDE\ILMAGUIDE.csproj -c Release
```

Cette commande compile le tableau de bord. Pour fabriquer un portable complet,
il faut aussi les projets de build de `Consumer` et `Overlay`, leurs dépendances
locales et les ressources Guide présentes dans le dossier portable. Cette
procédure reste à documenter et à automatiser dans ce dépôt.

## Publication

Le dépôt source et les distributions portables sont deux livrables distincts.
Le `.gitignore` écarte les binaires, les sorties de compilation, les réglages
locaux et les captures de diagnostic. Vérifier les droits de redistribution des
guides, données de jeu et dépendances avant de les inclure dans un dépôt public
ou dans une release. Les fichiers sources récupérés peuvent conserver des
mentions de licence propres à leurs auteurs.
