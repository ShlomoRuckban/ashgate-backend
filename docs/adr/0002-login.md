# 0002: Login: dev login now, Steam login later

Date: 2026-12-12. Status: Proposed. SR hasn't accepted its choices yet, in particular the player-chosen name on the first Steam login, the 503 when Steam can't be reached, and never merging dev accounts automatically. Steam login is not wired yet; there is no Steam code.

## Context

Players log in through the game client. During development there is a name-only dev login (`POST /auth/dev-login`, M7.1b). The real login will be the player's Steam account (`backend.md`, "Owns"). This ADR fixes how the Steam login will work, so the account and session code built now doesn't have to change when it's wired.

## What exists now (M7.1b)

- `POST /auth/dev-login` with a name. It is on only when `Auth:DevLogin:Enabled` is true (default false; `appsettings.Development.json` sets it to true). When off it returns 404.
- Accounts have a name (3 to 16 characters, ASCII letters, digits and `_`, unique ignoring case).
- Every login returns an opaque session token: 32 random bytes, base64url. Only its SHA-256 is stored, with an expiry (`Auth:SessionLifetime`, default 7 days). The client sends it as `Authorization: Bearer <token>`. `POST /auth/logout` revokes it.

Steam login reuses the session part unchanged. Only the step that decides *which account* is logging in differs.

## Decision: Steam login

### How the ticket is checked

1. The game client calls `ISteamUser::GetAuthTicketForWebApi("ashgate-backend")` and waits for the `GetTicketForWebApiResponse_t` callback. `GetAuthSessionTicket` shouldn't be used: the `ISteamUser` docs reportedly say its tickets don't work with `AuthenticateUserTicket` (unverified, see "Check when Steam is wired").
2. The client hex-encodes the ticket bytes and sends them to a new endpoint, `POST /auth/steam-login` with `{ "ticket": "<hex>" }`. The client never sends its SteamID; the backend wouldn't trust it anyway.
3. The backend calls `ISteamUserAuth/AuthenticateUserTicket/v1` with:
   - `key`: the Web API key from configuration (`Auth:Steam:WebApiKey`, never committed, like the connection string)
   - `appid`: `Auth:Steam:AppId`
   - `ticket`: the hex string
   - `identity`: `ashgate-backend`, the same string the client used. Steam then rejects tickets made for another service.
4. If Steam says the ticket is valid, the response carries the player's SteamID64. If Steam rejects the ticket, the backend returns 401. If Steam can't be reached or times out, it returns 503. It never falls back to dev login.
5. The backend finds or creates the account for that SteamID64 and returns a session token, exactly like dev login. That includes the ban check (added 2026-12-30): a banned account gets the same 403 problem with the ban's end and reason, and no session.

The call happens only on the backend, because it needs the secret key. Steam's docs say the call must come from a secure server, never from clients. Tickets are never stored. After a successful login the client cancels its ticket (`CancelAuthTicket`).

### Live sessions per account

Each login cleans up only that account's expired and revoked sessions, and there is no rate limit. Many logins in a row can pile up live sessions. The Steam login task caps live sessions per account (for example, revoke the oldest past a configured maximum) before Steam login goes live.

### Accounts keyed by SteamID64

- `Accounts` gets a nullable `SteamId` column (bigint) with a unique index. Steam accounts are found by `SteamId`, never by name.
- A Steam account still needs a name that follows the account name rules, because names are how accounts are listed and shown. On the first Steam login the client also sends the name the player picks. If it's taken or breaks the rules, the backend returns 400 and creates nothing. Later logins ignore the name. Steam persona names aren't used: they change, repeat between players and don't follow the rules.

### Admin bootstrap

- Name-based bootstrap (`Auth:BootstrapAdmins`, M7.2) is only safe with dev login, which is off by default and only on developer PCs. With Steam login, names are first come, first served: whoever first claims a listed name would become Admin.
- So when Steam login is wired, bootstrap keys on SteamID64 (for example `Auth:BootstrapAdminSteamIds`), and name-based bootstrap must not apply to Steam accounts. Nothing is built for this now.

### What happens to dev accounts

- Dev accounts are accounts with no `SteamId`. They stay as they are and keep working wherever dev login is on.
- Dev login stays off outside Development, so a production database never gets dev accounts.
- A dev account is never merged into a Steam account automatically: typing a name proves nothing. If moving a dev account's characters to a Steam account is ever needed, it's an Admin-only action decided then.
- When Steam login works, `Auth:DevLogin:Enabled` stays true only on developer PCs and test setups.

## What's free and what needs SR's own App ID

The Steam Direct fee is $100 per App ID (money rule: SR decides when to pay).

Free, without an App ID of our own:
- Spacewar, App ID 480, is Valve's public test app. With `steam_appid.txt` set to 480 and Steam running, the Steamworks SDK works in the game client, including `GetAuthTicketForWebApi`. This is common knowledge among Steamworks developers but wasn't stated on the Steamworks pages read for this ADR. Check it when wiring.
- Possibly a standard Steam Web API key. Steam's docs say user keys need only "a Steam account and the domain name that will be associated with this key". But Valve reportedly doesn't let limited Steam accounts (no purchases yet) register a key, and unlocking the account means spending money in the Steam store. Unverified: Valve's limited-account page didn't load when checked. The `ISteamUserAuth` page says `AuthenticateUserTicket` "is also available for games servers via the https://api.steampowered.com/ domain using a Web API user authentication key", rate limited. Whether that accepts tickets for App ID 480 is untested.
- Everything on our side: the endpoint, the account lookup, sessions, and tests with a fake Steam API.

Needs SR's own App ID (the fee):
- A publisher Web API key. The `ISteamUserAuth` page says `AuthenticateUserTicket` on `partner.steam-api.com` "requires a publisher API key". Publisher keys are created in a Steamworks partner account, which needs an App ID.
- Tickets for Ashgate's own App ID, ownership checks, and anything shown on a Steam store page.

If the free user-key path doesn't accept App ID 480 tickets, Steam login can't be tested end to end until SR pays. Then the wiring task stops and asks SR, and dev login stays the way in.

## Check when Steam is wired

The task that wires Steam checks each of these before relying on it:
- The exact response fields of `AuthenticateUserTicket` beyond the SteamID (for example `ownersteamid`, `vacbanned`, `publisherbanned`), against a real response.
- Whether a Web API ticket can be used more than once.
- That `GetAuthSessionTicket` tickets really don't work with `AuthenticateUserTicket` (that point came from a summary of the `ISteamUser` page, not the page text).
- That the Steamworks SDK works with App ID 480 and produces Web API tickets.
- Whether SR's Steam account can register a user Web API key. **Money rule:** if it's a limited account and a store purchase would be needed, stop and ask SR first.
- Whether a user key on `api.steampowered.com` verifies App ID 480 tickets.

## Consequences

- The session code built in M7.1b doesn't change for Steam. Steam adds one endpoint, one column, one outgoing HTTP call, a cap on live sessions per account, and SteamID64-based Admin bootstrap.
- Tests for Steam login replace the Steam call with a fake, so CI never needs a key or network access to Steam.
- The backend gets its first secret beyond the connection string (`Auth:Steam:WebApiKey`). It goes in the ignored local settings file, like the connection string.

Sources: Steamworks docs "User Authentication and Ownership" (`partner.steamgames.com/doc/features/auth`), "ISteamUserAuth" (`/doc/webapi/ISteamUserAuth`), "Web API Overview: Authentication" (`/doc/webapi_overview/auth`) and "ISteamUser" (`/doc/api/ISteamUser`), read 2026-12-12.
