# BTC Ticker

Application de bureau WPF qui affiche le cours spot du Bitcoin fourni par Coinbase et son historique.

## Fonctionnalités

- Choix de la paire **BTC/EUR** ou **BTC/DOL** (marché Coinbase **BTC-USD**).
- Rafraîchissement toutes les **1, 5 ou 10 secondes**, ou toutes les **1 minute**. L’intervalle par défaut est une minute.
- Interface disponible en français, anglais, espagnol et allemand.
- Affichage du cours actuel et d’un graphique historique.
- Conservation des relevés bruts au fil de l’eau dans un fichier JSON Lines par paire. Au lancement et lors d’un changement de paire, l’application recharge les données du fichier correspondant. Le graphique agrège les points pour limiter son utilisation mémoire; les relevés bruts ne sont pas supprimés.
- Mémorisation de la paire, de l’intervalle et de la langue choisis.

## Capture d’écran / Screenshot

![Capture d’écran de BTC Ticker affichant le cours BTC/EUR et son historique](sample1-2026-12-04_15-57-46.png)

## Prérequis

- Windows
- SDK .NET 9
- Connexion Internet pour récupérer les cours auprès de Coinbase

## Construire et lancer

Depuis la racine du dépôt, dans PowerShell :

```powershell
dotnet restore .\BTCTicker.sln
dotnet build .\BTCTicker.sln
dotnet run --project .\BTCTicker\BTCTicker.csproj
```

## Fichiers de données

Les fichiers sont créés dans le même dossier que l’exécutable :

- `BTC-EUR.jsonl` : relevés récupérés lorsque la paire BTC/EUR est sélectionnée.
- `BTC-USD.jsonl` : relevés récupérés lorsque la paire BTC/DOL est sélectionnée.
- `settings.json` : paire, intervalle de rafraîchissement et langue sélectionnés.

Les fichiers `.jsonl` contiennent un objet JSON par ligne. Le dossier de l’application doit être accessible en écriture.

## English

BTC Ticker is a WPF desktop app that displays Bitcoin spot prices from Coinbase and their history.

### Features

- Choose **BTC/EUR** or **BTC/DOL**. BTC/DOL uses Coinbase’s **BTC-USD** market.
- Refresh every **1, 5, or 10 seconds**, or every **1 minute**. The default interval is one minute.
- User interface available in French, English, Spanish, and German.
- View the current price and a historical chart.
- Raw price samples are appended to a JSON Lines file for each pair. The app reloads the selected pair’s history at startup and when switching pairs. Chart points are aggregated to limit memory use; raw samples are retained.
- The selected pair, refresh interval, and language are saved between runs.

### Requirements

- Windows
- .NET 9 SDK
- Internet access to retrieve prices from Coinbase

### Build and run

From the repository root in PowerShell:

```powershell
dotnet restore .\BTCTicker.sln
dotnet build .\BTCTicker.sln
dotnet run --project .\BTCTicker\BTCTicker.csproj
```

### Data files

The files are stored next to the application executable:

- `BTC-EUR.jsonl`: samples collected while BTC/EUR is selected.
- `BTC-USD.jsonl`: samples collected while BTC/DOL is selected.
- `settings.json`: the selected pair, refresh interval, and language.

Each `.jsonl` file contains one JSON object per line. The application folder must be writable.
