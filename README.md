# VB.NET Go to Definition

Extension VS Code pour aller à la définition d’un symbole VB.NET avec **F12** ou un **clic de la molette**.

## Installation

Il faut **VS Code Desktop 1.105 ou plus récent** et le **SDK .NET 10** accessible via `dotnet`. Tu peux vérifier sa présence avec `dotnet --list-sdks`.

1. Télécharge `vbnet-definition-1.0.0.vsix` depuis la [dernière version GitHub](https://github.com/Fraisdo/vscode-vbnet-definition/releases/latest).
2. Dans VS Code, ouvre la vue **Extensions** avec `Ctrl+Maj+X`. Dans le menu **…**, choisis **Installer à partir de VSIX…**, puis sélectionne le fichier téléchargé.
3. Ouvre le dossier de ton projet `.vbproj` dans un espace de travail approuvé et affiche un fichier `.vb`.

Tu peux aussi installer le fichier depuis un terminal, dans le dossier où tu l’as téléchargé.

```powershell
code --install-extension ./vbnet-definition-1.0.0.vsix
```

## Utilisation

| Action | Geste |
| --- | --- |
| Aller à la définition | Place le curseur sur le symbole et appuie sur **F12**. |
| Aller à la définition à la souris | Clique sur le symbole avec la **molette**. |

L’extension complète le mode Visual Basic intégré à VS Code et fonctionne aussi avec **VB.NET Grammars and Snippets**.

## Fonctionnalités

- Navigation vers les déclarations de variables, types, propriétés et méthodes, dans le même fichier ou dans un autre fichier du projet.
- Résolution des surcharges, des espaces de noms et des références entre projets avec Roslyn et MSBuild. Une référence vers un projet C# peut ouvrir sa déclaration C#.
- Prise en compte du texte non enregistré dans les fichiers ouverts.
- Navigation à l’intérieur d’un fichier `.vb` isolé, même sans `.vbproj`.

La navigation cible les déclarations dont le code source est disponible. Elle ne décompile pas les bibliothèques binaires.

## Dépannage

- **Le clic de la molette défile ou a une autre action.** Vérifie que le bloc `[vb]` ou `[vbnet]` de tes paramètres VS Code utilise `"editor.mouseMiddleClickAction": "ctrlLeftClick"` et `"editor.scrollOnMiddleClick": false`.
- **Une définition du projet reste introuvable.** Vérifie que le dossier du `.vbproj` est ouvert et consulte le canal **VB.NET Definition** dans le panneau **Sortie**. Si MSBuild signale des dépendances manquantes, restaure-les avec `dotnet restore` depuis le dossier du projet. Dans la palette de commandes, exécute ensuite **VB.NET Definition : Recharger les projets**.

## Construire le VSIX

Avec le SDK .NET 10 et Node.js installés, exécute ces commandes à la racine du dépôt.

```powershell
dotnet publish server/VbDefinition.csproj -c Release -o backend
npx --yes @vscode/vsce package --no-dependencies --skip-license
```
