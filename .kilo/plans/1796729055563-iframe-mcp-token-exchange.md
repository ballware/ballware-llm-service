# RFC-8693 Token Exchange für iframe-LLM-App (MCP-User-Delegation)

## Ziel / Kontext

Die Blazor-LLM-App (`src/Ballware.Llm.App`) läuft im iframe-Modus. Der Parent-App ruft
`/signon/{idToken}` (aus `Ballware.Shared.Web.Oidc/SignOnEndpointExtensions.cs`) auf, um die
Browser-Session aufzubauen. Bisher wird nur das `ClaimsPrincipal` persistiert — das Access-Token
geht verloren. `BallwareChatResponseProvider.GetUserAccessTokenAsync`
(`Chat/BallwareChatResponseProvider.cs:392`) liefert damit im iframe-Modus `null`, und
`AiInferenceEngine.StartChatAsync` sendet keinen `Authorization: Bearer`-Header an die MCP-Dienste
(`meta`, `generic`, beide `UserTokenDelegation: true`) → MCP-Aufrufe scheitern.

Keycloak-Constraints (verifiziert, Keycloak 26.8.2):

1. Standard Token Exchange akzeptiert nur `subject_token_type=urn:ietf:params:oauth:token-type:access_token` — **idToken nicht usable**.
2. **Public Clients** (`ballwareweb`) können keinen Exchange senden → confidential Client nötig.
3. Das `aud` des subject_tokens muss den aufrufenden Exchange-Client enthalten (Ausnahme: eigener Token).
4. `exp` des exchanged Tokens wird durch `exp` des subject_tokens gedeckelt (~5 min vs. 60-min-Session).

## Getroffene Entscheidungen

- `/signon` empfängt ein **Access-Token** statt eines idTokens (keine Abwärtskompatibilität; Document App wird später migriert).
- **RFC-8693 Exchange** über einen neuen confidential Client (empfohlener Name: `ballwarellm`), kein direktes Weiterleiten.
- **Exchange + Refresh**: Beim `/signon` sofort exchangeen; access- und refresh-Token werden in der Session abgelegt. Bei Ablauf refreshed die LLM-App selbstständig über den Client. Kein Re-Signon durch den Parent nötig.
- Ziel des exchanged Tokens: **Audience `ballwareweb`**, Scope **`openid`** (verifiziert: beide MCP-Services verlangen in `appsettings.local.json` `Authorization:Audience=ballwareweb` und `Mcp:RequiredMcpScope=openid`).
- Änderungsort Shared-Code: **ballware-shared-dotnet** (`Ballware.Shared.Web.Oidc`, `Ballware.Shared.Web.Session`).
- **Out of Scope**: `src/Ballware.Llm.Service` (API-Host) bleibt unverändert — er serviert keinen iframe-Chat.

## Datenfluss (Zielzustand)

```
Parent-App: GET /signon/{accessToken}?redirect=...   (accessToken: aud=ballwareweb, scope=openid)
  → SignOnEndpoint: JWT-Validierung (bestehende Optionen), SafeRedirect
  → Hook ISignOnTokenExchanger (implementiert von LLM-App):
      POST {authority}/protocol/openid-connect/token
        grant_type=urn:ietf:params:oauth:grant-type:token-exchange
        subject_token={accessToken}
        subject_token_type=urn:ietf:params:oauth:token-type:access_token
        audience=ballwareweb  (requested_token_type=access_token)
        + client_credentials (ballwarellm)
      → exchanged { access_token (exp ≤ subject), refresh_token }
  → ISessionTokenStore.Save(sessionId, accessToken, refreshToken)
Chat:
  GetUserAccessTokenAsync → SessionTokenStore
    → access_token abgelaufen/near-expiry → refresh (grant_type=refresh_token, client ballwarellm)
    → Access-Token an AiInferenceEngine.StartChatAsync(userAccessToken) → Bearer-Header an MCP
```

## Aufgaben

### 1. Keycloak-Realm (repo `ballware-docker-compose`, `realms/ballware-realm.tpl`)

1. Neuen confidential Client `ballwarellm` anlegen:
   - `clientCredentials` grant, secret (Platzhalter im Template, konsistent mit ml/meta/generic/renderern),
   - Service-Account mit Realm-Rolle `token-exchange` (existiert bereits, wie bei `service-account-reporting`),
   - Advanced: **„Allow refresh token in Standard Token Exchange“** aktivieren.
2. Audience-Mapper des Clients `ballwareweb` erweitern: `included.custom.audience` muss zusätzlich **`ballwarellm`** enthalten (Constraint 3: subject_token muss den aufrufenden Exchange-Client im `aud` haben). Bestehender Eintrag `ballwareweb` bleibt.
3. Kein neuer Scope nötig (`openid` ist Default-Scope des Realms).

### 2. ballware-shared-dotnet — Session-Token-Store

In `src/Ballware.Shared.Web.Session`:

1. Neues Interface `ISessionTokenStore` (`SaveAsync(sessionId, SessionTokens, ct)`, `GetAsync(sessionId, ct)`), Record `SessionTokens { AccessToken, RefreshToken }`.
2. Implementierung analog `SessionPrincipalProvider`: Serialisierung mit `DataProtector` im selben `IDistributedCache` (Key z. B. `{SessionCacheKeyPrefix}tokens:{sessionId}`), TTL an `SessionCacheDuration` koppieren.
3. Registrierung in `AddBallwareWebSession`; Optionen in `SessionPrincipalOptions`/`WebSessionOptions` ggf. um Token-Konfiguration ergänzen.

### 3. ballware-shared-dotnet — Signon-Endpunkt auf Access-Token + Exchange-Hook

In `src/Ballware.Shared.Web.Oidc`:

1. `SignOnEndpointExtensions`: Route/Parameter von `idToken` auf **accessToken** umstellen (Name z. B. `/signon/{accessToken}`). JWT-Validierung unverändert (gleiche `TokenValidationParameters`, `ValidAudience = ClientId`), `IsSafeRedirect`-Prüfung bleibt.
2. Neues optionales Interface `ISignOnTokenExchanger` mit `Task<SessionTokens?> ExchangeAsync(string accessToken, CancellationToken ct)`.
3. Nach erfolgreicher Validierung: wenn `ISignOnTokenExchanger` registriert → exchangeen und `ISessionTokenStore` befüllen; Fehler beim Exchange loggen und Signon **nicht** abbrechen (Chat kann ohne MCP-Zugriff weiterlaufen). Wenn kein Hook registriert (z. B. Document App unmigriert) → nur Principal speichern (bestehendes Verhalten minus idToken-Semantik).
4. Optional: rohes accessToken als Claim/Property mitführen, damit der Hook ohne Extra-Store auskommt — **empfohlen**: Hook bekommt accessToken direkt übergeben, kein Claim im Principal (Token gehört nicht in Claims).

### 4. ballware-llm-service — Exchange-Service und Wiring

1. Neue Optionen, z. B. `TokenExchangeOptions { Authority, ClientId, ClientSecret, Audience = "ballwareweb", RequestedScope = "openid" }`, Sektion `TokenExchange` in `appsettings.json` (+ `appsettings.local.json`).
2. Neuer Service (z. B. `src/Ballware.Llm.App/Auth/TokenExchangeService.cs`): HttpClient-basierter RFC-8693-Aufruf (Duende `IAccessTokenManagement` unterstützt Standard-Token-Exchange nicht nativ) inkl. Refresh-Methode. Fehlerbehandlung: 4xx/5xx des Token-Endpunkts werfen typisierte Exception, niemals Secrets loggen.
3. `ISignOnTokenExchanger`-Implementierung in der App, die `TokenExchangeService` nutzt und das Ergebnis über `ISessionTokenStore` speichert (bzw. der Endpoint speichert über das Hook-Ergebnis — eine Variante wählen und konsistent halten).
4. `BallwareChatResponseProvider.GetUserAccessTokenAsync` umbauen:
   - Token aus `ISessionTokenStore` laden (fallback: `httpContext.GetTokenAsync("access_token")` für Cookie-Login-Flow unverändert lassen),
   - bei Ablauf (mit Sicherheitspuffer, z. B. 60 s) oder 401-Antwort des MCP: Refresh via `TokenExchangeService`, Ergebnis zurückschreiben,
   - kein Token in Session → `null` (bestehendes Verhalten).
5. DI-Wiring in `Startup.cs` (`app.MapBallwareSignOnEndpoint()` bleibt, Hook + Store registrieren).

### 5. Konfiguration / Deployment

- `TokenExchange`-Sektion in `src/Ballware.Llm.App/appsettings.json` (Production-Werte als Platzhalter) und `appsettings.local.json` (lokaler Realm `https://identity.ballware.de/realms/ballware`).
- Client-Secret `ballwarellm` im Realm-Template + Secret-Store/-Umgebung der App hinterlegen (nicht im Klartext committen).

## Risiken / Hinweise

- **Document App**: `/signon`-Unterschiede brechen die unmmigrierte Document App, sobald das Shared-Package aktualisiert wird → Shared-Release erst nach Abstimmung mit Document-App-Migration oder Loslassen des Hooks (kein Hook = Principal-Only, aber accessToken-Semantik ändert sich trotzdem: Parent muss Access-Token senden). In der PR/Doku explizit vermerken.
- **Scope-Verhalten des exchanged Tokens**: Bei Keycloak können Scopes des exchanged Tokens vom Subject-Token bzw. Client-Service-Account abweichen. Der Integrationstest muss prüfen, dass `scope`-Claim `openid` enthält; Fallback: expliziter Scope-Mapper oder `requested_scope`-Parameter bzw. Scope-Zuordnung am Exchange-Client.
- **exp-Capping** gilt nur für den exchanged Access-Token; der Refresh-Token muss die 60-min-Session abdecken (Client-/Realm-Einstellungen prüfen).
- **Nebeneffekt Constraint 3**: Das Hinzufügen von `ballwarellm` zum `aud` von `ballwareweb`-Tokens ist harmlos (aud-Prüfung der MCP-Services akzeptiert `ballwareweb` weiter), aber im Realm-Diff dokumentieren.

## Validierung

1. **Unit**: `TokenExchangeService` (Request-Shape, Fehlerpfade), `SessionTokenStore` (Round-Trip, TTL), Signon-Endpunkt (Validierung + Hook-Aufruf, Fehler beim Exchange ⇒ Signon erfolgreich ohne Tokens).
2. **Integration (lokaler Realm)**:
   - `ballwarellm`-Client existiert, Exchange-Grant liefert Token mit `aud=ballwareweb`, `scope` enthält `openid`;
   - Refresh nach Ablauf des Access-Tokens funktioniert;
   - MCP-Aufruf mit exchanged Token wird von `ballware-meta-service`/`ballware-generic-service` akzeptiert.
3. **Manuell (iframe)**: Parent-App ruft `/signon/{accessToken}?redirect=...` auf → Chat-Session entsteht → erste Chat-Anfrage erreicht `meta`-Agent (Bearer-Header sichtbar in Service-Logs) → nach Token-Ablauf (Warten oder `accessToken`-Lifetime reduzieren) refreshed die App transparent und MCP funktioniert weiterhin.
4. **Regression**: Cookie-Login-Flow (direkter OIDC-Login ohne iframe) unverändert — `GetUserAccessTokenAsync`-Fallback greift; `dotnet build` + bestehende Tests in allen drei Repos.

## Offene Punkte (bei Implementation klären, blockieren nicht)

- Endgültiger Name des Exchange-Clients (`ballwarellm` als Vorschlag).
- Ob der Hook das Speichern übernimmt oder der Endpoint (eine Variante wählen).
- Genaue Refresh-Schwelle (Vorschlag: 60 s vor `exp`) und Refresh-Fehlerpfad (Session → 401 an Chat → Parent-Hinweis).