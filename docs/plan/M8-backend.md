# M8: Backend

Goal: the two backend additions the game's M8 (Online) asked for: a server-side check of a joining player, and account bans. The game's side: `ashgate-game/docs/plan/M8-online.md`, "Backend requests" (BE-1 and BE-3), used by its tasks M8.2f and M8.8c. SR approved building both on 2026-12-30.

Same workflow as M7 (`CLAUDE.md`): one task = one PR into `dev`. Steam login (issue #31) isn't part of this plan.

## Order

```
BE-1 (#29) ── BE-3 (#30)
```

BE-3 comes second because a banned account must also be refused by BE-1's check. The task ids are the game plan's.

## BE-1: Player verification for game servers

Issue: #29  
Depends on: none  
Gate: none

Today the town checks a joining player by calling the player endpoints with the player's own session token.

Decided (SR, 2026-12-30):
- The client keeps handing its session token to the game server, and the server asks the backend about it with its server key. There is no separate join ticket and no new client endpoint.
- A game server may read the account id, name and role for a valid session token, and the owner's account id on character reads. It gets no list or search of accounts.

Endpoints (additive to contract `v1`):
- `POST /auth/session-check`, game servers only: body `{ "token": "<session token>" }`. Returns 200 with `{ accountId, name, role }`. A token that is malformed, unknown, expired or revoked is a 404 problem, so it can't be mistaken for a refused server key (401). A bad body is a 400 problem. The token goes in the body, never in the URL, and is never logged or echoed.
- `CharacterResponse` gains `accountId`, the owner. Players see it too, but only on their own characters, where it is their own id.

Acceptance:
- A server checks a live session token and gets the account's id, name and current role; a role change shows in the next check.
- Malformed, unknown, expired and logged-out tokens each give 404; a missing or null token, or a bad body, gives 400. No answer contains the token.
- Without auth or with a wrong server key the check gives 401, with a player session 403; it is server-only in the allowlist test.
- The check doesn't change the session: the player can still use it afterwards, and its expiry doesn't move.
- A server's read of a character gives its owner's `accountId`, equal to the one the check gives for the owner's token and different from another player's.
- The contract is updated, additively.

## BE-3: Account bans

Issue: #30  
Depends on: BE-1  
Gate: none

Decided (SR, 2026-12-30):
- A Moderator's or Admin's own client bans and unbans, with its own session; the backend checks the role. Game servers can't ban. The rule on client writes (`CLAUDE.md`, `backend.md`) gains this write.
- A Moderator may ban and unban Player accounts only. An Admin may ban and unban any account except an Admin's.

What it covers:
- A ban is for an account, until a time or for good, with an optional reason, who set it and when.
- The account is named by one of its characters, because that is the name a Moderator sees in the game, and Moderators can't list accounts.
- While banned, login and BE-1's check answer a 403 problem with the end time and the reason, so a ban can't be mistaken for a bad session. Every player endpoint answers 401, as for a revoked session; the login that follows says why. When the ban ends or is lifted, the account can log in again.
- A banned account can't be made Admin (409, or by the dev login's bootstrap), since nobody can unban an Admin.
- Known limit: an account is found only by a character it has now. A player who deletes the character first can't be banned by that name (404), and if someone else has taken the freed name, the ban would hit them.
- Every ban stays stored as the account's ban history (SR, 2026-12-31): who set it, when, until when and why, and when and by whom it was lifted or replaced. At most one ban an account is open. No endpoint reads the history yet.
- Any Moderator may lift or replace a ban on a Player, also one an Admin set (SR, 2026-12-31).

Endpoints (additive to contract `v1`):
- `PUT /accounts/bans/{characterName}`: body `{ "until": <time or null>, "reason": <text or null> }`. `until` must be present, with a time zone, and null means for good; `reason` may be left out, at most 200 characters. Returns 200 with `{ characterName, until, reason }`, which tells a Moderator nothing else about the account.
- `DELETE /accounts/bans/{characterName}`: 204, or a 404 problem when the account isn't banned.
- `POST /auth/dev-login` and `POST /auth/session-check` gain the 403 problem (`bannedUntil`, `reason`).

Acceptance:
- A Moderator bans a Player until a time and for good; login and the session check refuse it at once with the end time and the reason, and `GET /accounts/me` with a live session gives 401.
- After the end time passes, and after an unban, the account can log in and pass the check again.
- Role rules: a Player, a Dev and a game server can't ban or unban; a Moderator can't ban or unban a Moderator, Dev or Admin; an Admin can, except an Admin. A refused call changes nothing.
- A banned account can't be made Admin, by a role change or by the bootstrap; other role changes still work.
- A replaced, lifted or run-out ban stays in the history with who set it and who closed it.
- Banning again replaces the ban. Unknown character, end time not in the future, too long a reason and a bad body each give their own error and change nothing.
- The new writes are in the client-write allowlist test; the contract is updated.
