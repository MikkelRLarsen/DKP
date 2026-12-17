# Lokal/prod-lignende Docker-opstart

## DNS

Peg følgende DNS-records til serverens offentlige IP:

- `wowforever.coffecottage.dk` → serverens IP
- `pgadmin.coffecottage.dk` → serverens IP, hvis pgAdmin skal være tilgængelig via Traefik

Port 80 og 443 skal være åbne udefra. Traefik henter TLS-certifikater via Let’s Encrypt.

## Konfiguration

Kopiér `.env.example` til `.env`, og indsæt rigtige passwords samt Discord Client ID/Secret. `.env` er ignoreret af Git og må ikke commit’es.

Discord OAuth redirect URI skal være:

`https://wowforever.coffecottage.dk/signin-discord`

## Start

```powershell
docker compose up -d --build
docker compose logs -f dkp
```

DKP findes på `https://wowforever.coffecottage.dk`. pgAdmin findes lokalt på `http://localhost:5050` og, hvis DNS er sat op, på `https://pgadmin.coffecottage.dk`.

Applikationen kører migrationer ved opstart. PostgreSQL-data, pgAdmin-data og Traefik-certifikater gemmes i Docker-volumes.

Watchtower opdaterer kun containere med Watchtower-label og bruger det angivne polling-interval.

## Lokal ngrok-test

Brug `docker-compose.ngrok.yml` som override sammen med hovedfilen:

```powershell
docker compose -f docker-compose.yml -f docker-compose.ngrok.yml up -d --build
docker compose -f docker-compose.yml -f docker-compose.ngrok.yml logs -f ngrok
```

Sæt `NGROK_URL` og `NGROK_AUTHTOKEN` i `.env`. Ngrok peger på DKP-containerens interne port 8080 og bruger derfor ikke Traefik i denne lokale test.

Tilføj derefter følgende Discord redirect URI for den valgte ngrok-host:

`https://<din-ngrok-host>/signin-discord`

## WoW Forever character import

Create a Battle.net Developer Portal client and register
`https://wowforever.blasterinos.dk/signin-battlenet-import`. For local HTTPS or ngrok, register the
same path on the exact origin you open in the browser.

Set `BATTLENET_CLIENT_ID` and `BATTLENET_CLIENT_SECRET` in the Compose `.env`. The game region
defaults to `eu` and can be set with `BATTLENET_REGION`. Outside Compose, set
`BattleNet:ClientId` and `BattleNet:ClientSecret` in Blazor User Secrets.

Start from **Import from Battle.net** on the dashboard or `/characters import` in Discord.
To find newly created characters, choose **Check for new characters** and authorize Battle.net again.
Set `DKP_PUBLIC_URL` if Discord should link to a different public HTTPS origin.

The private preview expires after 15 minutes. DKP revalidates imported character data with Blizzard.
If an imported character cannot be revalidated within 30 days, it expires from the character list.
DKP balances and history are tied to the member account.
