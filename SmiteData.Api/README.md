# SmiteData.Api

This is the ASP.NET version of the SMITE data collection. It talks to the Hi-Rez API, puts everything in the
SQLite database and gives the overlay endpoints to pull from. It replaces `SMITE.py`, `db.py` and the
collection parts of `SMITE_dat.py`.

## Setup

Put your keys in user secrets (in VS: right click the project > Manage User Secrets):

```bash
cd SmiteData.Api
dotnet user-secrets set "Smite:DevId" "<your dev id>"
dotnet user-secrets set "Smite:AuthKey" "<your auth key>"
```

To use the old database with all the data already in it, change this in `appsettings.json`:

```json
"Database": { "Path": "D:\\SMIT_DB\\SMITE.db" }
```

Back it up first. The first time it opens the old DB it switches it to WAL mode, adds an index on
`matchIds(date, ID)`, makes the new tables and fixes the gods table (the old python code had id and name
backwards). Nothing else in the old tables gets touched.

Run it with F5 in VS (make sure SmiteData.Api is the startup project) or:

```bash
dotnet run --project SmiteData.Api
```

Swagger is at `http://localhost:5080/swagger`. There's also requests in `SmiteData.Api.http`.

## Nightly collection

The limit is 7500 requests a day and it resets at 00:00 UTC. At 23:00 UTC it wakes up and uses whatever is
left before the reset:

1. Asks the server how many requests I already used today (`getdataused`)
2. Refreshes gods and items (2 requests)
3. Finds new match ids with `getmatchidsbyqueue` for each queue and each finished hour over the last couple
   days. Each hour only gets pulled once. This part can only use 30% of the requests
4. Spends the rest on `getmatchdetailsbatch`, 10 matches a call, newest first. Matches that come back empty
   get tried 3 times max and then skipped
5. Stops 2 min before the reset and always leaves 50 requests for testing / the overlay

It runs 3 calls at a time max with 250ms between them so we're not spamming their servers. All the threads
share one session and it gets renewed every 14 min. If 10 calls fail in a row the run stops.

If the app starts up during the window (like after a reboot at 23:20) it just starts right away. You can also
kick off a run whenever with `POST /api/collection/run?maxRequests=20`. Always set maxRequests when testing
or it will use up everything you have left.

All of these numbers are in `appsettings.json`.

## Endpoints

| Endpoint | Requests | What |
|---|---|---|
| `GET /api/status` | 0 | requests left, session, current/last/next run |
| `GET /api/stats` | 0 | row counts and how many matches still need details |
| `GET /api/gods`, `/api/gods/{id}` | 0 | from the DB |
| `GET /api/items`, `/api/items/{itemId}`, `/api/items/by-icon/{iconId}` | 0 | from the DB, by-icon is for the overlay |
| `GET /api/matches/{matchId}` | 0 | saved player rows for a match |
| `POST /api/collection/run?maxRequests=&refreshStatic=` | a lot | start a run now |
| `GET /api/collection/runs` | 0 | past runs |
| `POST /api/collection/refresh-static` | 2 | pull gods and items |
| `POST /api/collection/sync-usage` | 1 | ask the server how many requests are used |
| `GET /api/live/...` | 1 each | straight to Hi-Rez: player search/status/history/god ranks, live match, match details, recommended items, patch, server status |

## Data

The old tables (`gods`, `items`, `matchIds`, `matchInfo`) are the same so the old and new data line up for
the AI. `Win_Status` is still 1/0.

One change from the python version: private players (`ActivePlayerId = 0`) get saved now. Their gods and
items are still real data and dropping them left some teams with less than 5 players.

New tables: `match_id_slices`, `match_fetch_status`, `api_usage`, `collection_runs`. The old `sessions` table
isn't used anymore, sessions just live in memory.

## SMITE 2

SMITE 2 has its own tables (`smite2_*`) in the same DB. Where the data comes from is behind
`ISmite2DataSource` so I can swap in the smite2.live API once I have it. Right now the source is `"none"` so
syncing is off, but you can still push data in with the endpoints below.

When the API is ready:
1. Make a class that implements `ISmite2DataSource` and maps their json into the types in
   `Smite2/Smite2Models.cs`. Put their raw json in `RawJson` so nothing gets lost
2. Add it in `Program.cs` (there's a TODO there) and set `"Smite2": { "Source": "<name>" }`. Keys go in user
   secrets same as SMITE 1
3. Set `Smite2:SyncIntervalMinutes` to have it sync on its own, or hit `POST /api/smite2/sync`

| Endpoint | What |
|---|---|
| `GET /api/smite2/status` | source, last sync, counts |
| `GET /api/smite2/gods`, `/items`, `/matches/{matchId}` | from the DB |
| `POST /api/smite2/sync?maxMatches=` | pull new matches from the source |
| `POST /api/smite2/matches?source=overlay` | push matches in yourself, sending the same match again replaces it |
| `POST /api/smite2/gods`, `/items` | push gods / items in yourself |

Example match for the push endpoint. `won` is optional, it gets worked out from `winningTeam`:

```json
[{ "matchId": "abc123", "winningTeam": 2, "mode": "Conquest",
   "players": [ { "team": 1, "godId": "zeus", "itemIds": ["book", "staff"], "relicIds": ["blink"] },
                { "team": 2, "godId": "ymir", "itemIds": ["breastplate"] } ] }]
```
