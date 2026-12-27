# PRGuard

Widget Windows de surveillance des PR ouvertes du compte GitHub `Stb2506`
(règle « finir avant de commencer » : plafond de 3 PR par dépôt).
Collecte via GitHub CLI (`gh`), en lecture seule. Polling 5 min + rafraîchissement manuel.

## Paramètres — Dépôts GitHub

Clic droit sur le widget → « Paramètres… ». Chaque dépôt du compte appartient à un seul niveau :

| Niveau | Comportement |
|---|---|
| **Prioritaire** | Toujours visible dans la vue principale (même 0 PR), compté dans les alertes, ordre personnalisable (boutons ↑/↓). |
| **Surveillé** (silencieux) | Masqué tant que ≤ 3 PR ; apparaît seul dans la section « À traiter » en cas de dépassement ; disparaît dès que résolu. |
| **Exclu** | Absent de la vue principale et des alertes ; visible dans les paramètres et la vue globale. |

- **Cases** : OFF+OFF = Exclu · ON+OFF = Surveillé · ON+ON = Prioritaire. Cocher « Toujours afficher »
  coche automatiquement « Suivre » ; décocher « Suivre » décoche « Toujours afficher ».
- Recherche instantanée par nom, tri par nom ou par nb de PR, filtre par niveau,
  actualisation manuelle du catalogue (⟳ Catalogue), compteur de dépôts sélectionnés.
- « Appliquer » rend les modifications visibles immédiatement (aucun redémarrage) ;
  « Annuler » jete la copie de travail. « Restaurer la configuration initiale » demande confirmation.
- **Premier lancement** : config initiale (5 prioritaires : TerraceCraft, Seconds Out, FinalCommander,
  Bosgame Ops, WikSEB ; 7 surveillés). Elle n'est jamais réappliquée par-dessus des choix ultérieurs.
- Les nouveaux dépôts découverts sont **Exclus** par défaut.
- Préférences persistées dans `%APPDATA%\PRGuard\settings.json` (section `depots`) ;
  catalogue des dépôts en cache `%APPDATA%\PRGuard\catalog.json`.
- La sélection est une **préférence locale d'affichage** : aucune action sur GitHub
  (fermer, fusionner, modifier). Clic sur une ligne (vue principale ou vue globale) →
  la page PR du dépôt dans le navigateur.
- **Vue globale** : ligne « Vue globale · N PR sur R dépôts » sous la liste → panneau dépliable
  DANS le widget listant tous les dépôts avec ≥ 1 PR (exclus compris), tri décroissant.
  Ne modifie pas les préférences.

## Build et tests

```powershell
dotnet build PRGuard.csproj -c Release                          # widget (single-file win-x64)
dotnet test tests\PRGuard.Tests\PRGuard.Tests.csproj            # tests xUnit (données simulées)
```
