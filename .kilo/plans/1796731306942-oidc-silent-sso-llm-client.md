# Umbau: Eigenständiger OIDC-Client `llm` mit Silent-SSO (statt RFC-8693-Exchange)

Ersetzt den Exchange-Teil aus `.kilo/plans/1796729055563-iframe-mcp-token-exchange.md`.

## Ziel / Kontext

Der RFC-8693-Exchange kann die LLM-App nicht betreiben: Der Subject-Token hängt an einer Offline-User-Session
(ballwareweb requestet `offline_access`), und Keycloak lehnt `requested_token_type=refresh_token` für
Offline-Subject-Sessions bedingungslos ab („creating a new session is needed"); zusätzlich wird `exp` des
exchanged Tokens auf das `exp` des Subject-Tokens gedeckelt (~30 min). Es gibt damit weder Refresh noch
lebensdauerklares Token.

Entschieden (Nutzer): Die LLM-App authentifiziert sich **selbst** als eigenständiger OIDC-Client `llm`
(Authorization-Code-Flow). Im iframe nutzt sie die bestehende Keycloak-SSO-Session über `prompt=none`
(still); ohne SSO-Session greift ein interaktiver Fallback. Die App erhält damit eigene Tokens
(`azp=llm`, `aud⊇ballwareweb` über Audience-Mapper, `scope⊇openid`) **und** einen funktionierenden
`refresh_token`-Grant (eigene Online-Session, kein Exchange-Guard). Kein Exchange, kein `/signon`-Handoff.

## Verifizierter Mechanismus (Belege)

- ASP.NET Core `OpenIdConnectHandler`: `Prompt = properties.GetParameter<string>(OpenIdConnectParameterNames.Prompt) ?? Options.Prompt`
  → per-request Prompt-Override über `AuthenticationProperties.Items["prompt"]`; `Options.Prompt = "none"` +
  Fallback-Challenge mit `prompt=login` ist damit ohne zweite Schemes möglich.
- Keycloak-SSO: Ein Authorization-Request mit Existing-Session authentifiziert still (keine Login-Seite);
  `prompt=none` macht eine fehlende Session zu `error=login_required`, das der Handler über das
  `AuthenticationFailed`-Event an die App reicht (`HandleRequestResult.Fail(OpenIdConnectProtocolException, properties)`).
- Live-Realm ist bereits vorbereitet: Client `llm` existiert, Audience-Mapper `ballwareweb` am Client `llm`
  ist gesetzt, `llm` steht im `aud` der ballwareweb-Tokens (für den Exchange nötig, im neuen Flow harmloses Relikt).
- Frontend ruft den LLM-`/signon`-Endpunkt **nicht** auf: `BALLWARE_AI_SIGNON_URL` ist in
  `ballware-angular/apps/webclient/__.env.{local,netcup}` nur ein ungenutzter Placeholder
  (`TODO-LLM-HOST`). Der iframe-Integration liegt gar nicht erst zugrunde → `/signon` kann gefahrlos entfernt werden.
- `appsettings.local.json` ist gitignored (`.gitignore:434`, `:494`); lokale NuGet-Quelle
  `../ballware-shared-dotnet/nupkgs` (`nuget.config`).

## Getroffene Entscheidungen

1. Client `llm` bleibt **confidential** (Secret aus gitignoreter `appsettings.local.json`/Env). Kein PKCE:
   Der manuelle Refresh-Service braucht das Secret, nicht den flüchtigen Code-Verifier.
2. `Prompt = "none"` **konditionslos**; bei `login_required`/`interaction_required`/`consent_required`
   (und nur wenn die Anfrage nicht selbst `/signin` ist → Loop-Guard) Redirect auf
   `/signin?returnUrl=…` → dort Challenge mit `Items["prompt"] = "login"`.
3. Tokens werden im OIDC-Callback der **Shared-Pakete** pro Session über `ISessionTokenStore` abgelegt
   (Shared-Änderung, neue Version `1.4.0-alpha.2`). Kein `SaveTokens`/Cookie-Token-Mechanik.
4. Refresh: neuer App-Service `ISessionTokenRefresher` (`grant_type=refresh_token`, Basic-Auth aus
   `BrowserAuthorizationOptions`) ersetzt `ITokenExchangeService`/`TokenExchangeService`.
5. `/signon`-Mapping und `ISignOnTokenExchanger`-Registrierung entfallen in der App. Das Shared-Interface
   und der Endpunkt bleiben für die (später migrierende) Document App bestehen.
6. `BrowserAuthorizationOptions` bekommt `ClientSecret` (additiv; `null` = bisheriges Verhalten für andere Konsumenten).
7. Kein `offline_access` am Client `llm` (Online-Session genügt; das 60-min-Chat-Cache braucht keine 30-Tage-Tokens).
8. Realm-Template (`ballware-docker-compose`) wird auf den Client `llm` ausgerichtet; Exchange-Artefakte
   (Service-Account, `token-exchange`-Rollen-Mapping, ballwareweb-Mapper „Audience (LLM Token Exchange)",
   `standard.token.exchange.*`-Attribute) entfallen.

## Datenfluss (Zielzustand, iframe)

```
Parent bettet iframe src=https://llm.ballware.de/chat/{ctx}   (kein /signon-Call mehr nötig)
  → [Authorize]-Challenge → OIDC-Redirect (client llm, prompt=none,
      redirect_uri = PublicBaseUrl + /signin-oidc)
  → Keycloak: SSO-Session vorhanden → stiller 302 mit code (keine Login-Seite)
      (fehlende SSO-Session → error=login_required → App-Redirect /signin?returnUrl → prompt=login → Login-Seite)
  → Callback /signin-oidc: Code-Exchange (client secret) →
      access_token (azp=llm, aud⊇ballwareweb, scope⊇openid) + refresh_token
  → OnTokenValidated (Shared): StorePrincipalAsync → sessionId;
      ISessionTokenStore.Save(sessionId, SessionTokens)
  → Redirect auf returnUrl (/chat/{ctx})
Chat-Turn:
  GetUserAccessTokenAsync → Session-Store → bei Expiry < 60 s + RefreshToken vorhanden →
  ISessionTokenRefresher.RefreshAsync → Rückschreiben in den Store
  → Bearer-Header an MCP-Dienste (meta/generic verlangen aud=ballwareweb + scope=openid ✓)
```

## Aufgaben

### 1. ballware-shared-dotnet (→ `1.4.0-alpha.2`)

1. `Configuration/BrowserAuthorizationOptions.cs`: neues `public string? ClientSecret { get; set; }`.
2. `BrowserAuthorizationExtensions.AddBrowserAuthentication`: `openIdConnectOptions.ClientSecret = options.ClientSecret;`
   (statt hartcodiert `null`, `:71`); `BrowserAuthorizationOptionsConfigurator` kopiert `ClientSecret`.
3. `OpenIdConnectSessionOptionsExtensions.RegisterBallwareWebSessionTokenHandling`:
   - `sessionId = await sessionProvider.StorePrincipalAsync(...)` — Rückwert capturing statt Verwerfen,
   - danach: wenn `context.TokenEndpointResponse?.AccessToken != null` und `ISessionTokenStore` registriert →
     `SaveAsync(sessionId, new SessionTokens(accessToken, refreshToken))`.
4. Tests: `test/Ballware.Shared.Web.Session.Tests` erweitern (Tokens bei vorhandenem TokenEndpointResponse
   gespeichert; kein Speichern ohne Tokens/ohne Store); `Ballware.Shared.Web.Oidc.Tests` muss grün bleiben.
   Beide Testprojekte laufen.
5. Packen: `DOTNET_ROLL_FORWARD=Major dotnet pack …` **je Projekt einzeln** (erst `Ballware.Shared.Web.Session`,
   dann `Ballware.Shared.Web.Oidc`) → `nupkgs/` mit `1.4.0-alpha.2`.

### 2. ballware-llm-service

1. `Ballware.Llm.App.csproj`: `Ballware.Shared.Web.Oidc` + `Ballware.Shared.Web.Session` → `1.4.0-alpha.2`.
2. Löschen in `src/Ballware.Llm.App/Auth/`: `ITokenExchangeService.cs`, `TokenExchangeService.cs`,
   `TokenExchangeException.cs`, `TokenExchangeOptions.cs`, `SignOnTokenExchanger.cs`.
3. Neu in `Auth/`: `ISessionTokenRefresher.cs` (`Task<SessionTokens> RefreshAsync(string refreshToken, CancellationToken = default)`),
   `SessionTokenRefresher.cs` (POST `{Authority}/protocol/openid-connect/token`, `grant_type=refresh_token`,
   Basic-Auth `ClientId:ClientSecret` aus `BrowserAuthorizationOptions`; typisierter Fehler
   `TokenRequestException(errorCode, errorDescription)`; wenn die Antwort kein `refresh_token` enthält,
   das bisherige behalten), secrets niemals loggen.
4. `Chat/BallwareChatResponseProvider.cs`: Injection `ITokenExchangeService` → `ISessionTokenRefresher`
   (`:39`, Refresh-Aufruf `:420`, Log-Texte); übrige Logik unverändert (Store-Read, 60-s-Schwelle,
   `GetTokenAsync`-Fallback `:435`).
5. `Startup.cs`:
   - Entfernen: `TokenExchangeOptions`-Registrierung (`:89-91`), `AddHttpClient<ITokenExchangeService,…>` (`:93-101`),
     `ISignOnTokenExchanger` (`:103`), `app.MapBallwareSignOnEndpoint()` (`:205`).
   - Hinzufügen: `AddHttpClient<ISessionTokenRefresher, SessionTokenRefresher>` (mit dem bisherigen
     DEBUG-Zertifikats-Callback).
   - Vorhandenes `Configure<OpenIdConnectOptions>` (`:85-87`, läuft nach `AddBallwareBrowserAuthorization`)
     erweitern: `MapInboundClaims = false` (bestehen), `Prompt = "none"`,
     `Events.AuthenticationFailed`: bei `OpenIdConnectProtocolException` mit
     `ProtocolMessage.Error ∈ {login_required, interaction_required, consent_required}` und
     `Request.Path != "/signin"` → `HandleResponse()` + Redirect auf `/signin?returnUrl={Uri.EscapeDataString(context.Properties?.RedirectUri ?? "/")}`.
   - Neuer Endpoint `MapGet("/signin", …)`: `returnUrl` aus Query, nur lokal-relativ zulassen
     (`/`-Präfix, nicht `//`, kein `..` — einfache eigene Prüfung), dann
     `ChallengeAsync(OpenIdConnectDefaults.AuthenticationScheme, properties)` mit
     `properties.RedirectUri = returnUrl` und `properties.Items["prompt"] = "login"`.
6. `appsettings.json`: `Authorization:ClientId` → `"llm"`; `TokenExchange`-Sektion (`:60-66`) **komplett entfernen**
   (enthält aktuell noch das Live-Secret im getrackten File → raus!); `SignOnAllowedHosts`/
   `SignOnAllowedRedirectPathPrefixes` entfernen (app hat keinen Signon-Endpunkt mehr). `Audience`,
   `RequiredUserScope`/Policies bleiben (Package-Optionen, für die App folgenlos).
7. `src/Ballware.Llm.App/appsettings.local.json` anlegen (gitignored, **nicht committen**) mit
   `Authorization:ClientSecret` = Secret des Clients `llm` (steht bisher im getrackten appsettings.json).
8. Doku:
   - `docs/concepts/chat-application.md`: Abschnitt „Delegated user token for MCP" neu schreiben
     (eigener OIDC-Client, Silent-SSO + `/signin`-Fallback, Token-Speicherung im Shared-Callback,
     Refresh über `refresh_token`-Grant; Exchange-Beschreibung + „Breaking change for un-migrated
     sign-on clients"-Hinweis für diese App streichen — der Shared-Package-Vermerk zur accessToken-Semantik
     bleibt korrekt), Routes-Tabelle (signon-Zeile → `/signin`-Zeile), Inject-Liste (`:54`),
     Configuration-Abschnitt (`:144-168`).
   - `docs/concepts/tenancy-and-authorization.md:12`: Satz „obtains delegated tokens via RFC-8693 token
     exchange at sign-on" auf den neuen Mechanismus umformulieren.

### 3. ballware-docker-compose (Realm-Template)

Nur `realms/ballware-realm.tpl` anfassen (fremde, committete Working-Tree-Änderungen des Repos nicht zurückdrehen):

1. Client-Block `ballwarellm` (`:622-664`) durch Client `llm` ersetzen:
   `clientId: "llm"`, `name: "Ballware LLM App"`, `standardFlowEnabled: true`,
   `redirectUris: ["https://llm.ballware.de/signin-oidc", "http://localhost:3004/signin-oidc"]`
   (**öffentlichen Host mit dem Nutzer bestätigen**), `secret: "${LLM_CLIENT_SECRET}"`,
   Audience-Mapper `included.custom.audience: "ballwareweb"` (`access.token.claim: "true"`),
   `standard.token.exchange.*`-Attribute entfernen.
2. Entfernen: Service-Account-Benutzer `service-account-ballwarellm` (`:477-487`), dessen
   `token-exchange`-Rollen-Mapping (`"ballwarellm": []` bei `:362`), ballwareweb-Mapper
   „Audience (LLM Token Exchange)" (`:712-724`).

### 4. Live-Realm (Nutzer — hier kein Admin-Zugang)

Client `llm` in der Admin-Console: **Standard-Flow aktivieren** (`standardFlowEnabled`), Redirect-URIs
(exakter öffentlicher Host + `/signin-oidc`, plus Dev-URL) eintragen. Audience-Mapper + Secret sind bereits
gesetzt. Optional: Exchange-Attribute und den `llm`-Eintrag im ballwareweb-`aud` entfernen (harmlos).

### 5. Follow-up (ballware-angular, eigenes Repo — hier nicht umgesetzt)

LLM-Chat-iframe direkt auf `/chat/{contextIdentifier}` verdrahten (kein `/signon`-Call nötig, Silent-SSO
übernimmt die Session); `BALLWARE_AI_SIGNON_URL` ist ungenutzter Placeholder → aufräumen/umbenennen.
Document-App-Migration bleibt separates Thema.

## Risiken / Hinweise

- **X-Frame-Options/CSP an Keycloak-Endpoints** (auth + Login-Seite) im iframe: **nicht verifiziert**.
  Falls Keycloak Framing verweigert, ist Silent-SSO im iframe kaputt → sofort nach dem Build im Browser
  prüfen (DevTools); ggf. Muss der Redirect stattdessen top-level laufen. Haupt empirisches Risiko.
- **Redirect-URI muss exakt zur IdP-Registrierung passen.** `Authorization:PublicBaseUrl` ist aktuell nicht
  gesetzt (redirect_uri wird aus dem Host der Anfrage abgeleitet); in Prod sollte die öffentliche Basis-URL
  gesetzt werden. Abweichung → PAR-400 → `SignInChallengeFallbackMiddleware` → 401 + Log.
- **Refresh vs. SSO-Session**: Online-Session idle 1 h / max 10 h. Längere Chat-Sessions degradieren nach
  fehlgeschlagenem Refresh ohne Delegation (Reload stellt her, falls SSO-Session lebt). Accepted.
- **Dev (localhost:3004-iframe ↔ identity.ballware.de)**: cross-site → SSO-Cookie ggf. nicht gesendet →
  `login_required` → Login-Seite im iframe (funktioniert, wenn Keycloak-Cookie SameSite=None). Silent-SSO
  lässt sich erst same-site (`*.ballware.de`) verlässlich verifizieren.
- **`/signon`-Entfernung**: kein bekannter Caller (Frontend-Placeholder ungenutzt) — safe.
- **CI**: lokaler NuGet-Feed fehlt in CI (siehe `nuget.config`); `1.4.0-alpha.2` muss wie alpha.1 publiziert
  werden, sonst schlägt Restore in CI fehl. GitVersion lokal nicht lauffähig (bekannt).

## Validierung

1. `dotnet build` über die Solution (0 Fehler; nur vorbestehende NuGet-Advisory-Warnings),
   Shared-Tests (`Ballware.Shared.Web.Session.Tests`, `Ballware.Shared.Web.Oidc.Tests`) grün,
   llm-Tests (`Ballware.Llm.Data.Ef.Tests` 8, `Ballware.Llm.Ingestion.Docling.Tests` 3) grün.
2. Manuell (nach Live-Realm-Konfiguration durch den Nutzer):
   - `/chat/{ctx}` mit vorhandener ballwareweb-SSO-Session öffnen → stille Redirect-Kette → Session;
     gespeicherte Tokens dekodieren: `azp=llm`, `aud⊇ballwareweb`, `scope⊇openid`, `sid` gesetzt.
   - Chat-Turn → Bearer-Header in den meta/generic-Service-Logs sichtbar.
   - Refresh: `accessTokenLifespan` im Realm kurz setzen → zweiter Turn triggert `refresh_token`-Grant
     (funktioniert jetzt — eigene Online-Session, kein Offline-Guard).
   - Fallback: Keycloak-SSO-Cookie löschen → `/chat` → `login_required` → `/signin` → Login-Seite →
     Login → Session entsteht.
3. iframe: auf einer same-site-Testseite (oder Prod) einbetten → in den DevTools die
   X-Frame-Options/CSP-Header der Keycloak-Antworten prüfen → stille SSO schließt im iframe ab.

## Offene Punkte

- Exakter öffentlicher Host für die Redirect-URI (Annahme `https://llm.ballware.de` — mit Nutzer bestätigen).
- Empirischer X-Frame-Options-Check (Validierung 3).
- Ob die `llm`-Einträge im Live-`aud` der ballwareweb-Tokens aufgeräumt werden (harmlos; Template entfernt sie).