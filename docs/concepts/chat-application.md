# Chat application (`Ballware.Llm.App`)

A second host in the same solution: a Blazor Server chat UI around the same context/inference stack. It
shares the wiring layer (`Ballware.Llm.Hosting`) but exposes **no** API, **no** Swagger and **no** jobs.

## Host wiring

`src/Ballware.Llm.App/Program.cs` mirrors the Service's configuration order
(`appsettings.json` → `appsettings.{Environment}.json` → `appsettings.local.json` → environment
variables, `:12-16`), Serilog (`:18-23`), and Kestrel from the `Kestrel` section (`:25`).

`src/Ballware.Llm.App/Startup.cs`:

| Stage | Detail |
| --- | --- |
| Core wiring | `AddBallwareLlmCoreConfiguration` (`:96`), then `AddBallwareLlmClients`, `AddBallwareLlmDataStore`, `AddBallwareLlmSharedAuthorizationUtils`, `AddBallwareLlmMetadataAndStorageAdapters`, `AddBallwareLlmTools`, `AddBallwareLlmContextAndInference` (`:141-146`) |
| Browser auth | `Services.AddBallwareBrowserAuthorization(Configuration, sessionOptions)` (`:108`) — the whole cookie + OIDC stack lives in the external packages `Ballware.Shared.Web.Oidc` / `Ballware.Shared.Web.Session` `1.4.0-alpha.2` (`Ballware.Llm.App.csproj:15-16`); `MapInboundClaims = false`, `Prompt = "none"` (silent SSO) and a `RemoteFailure` handler that turns `login_required`/`interaction_required`/`consent_required` into a `/signin` fallback (`:110-117`, `HandleRemoteFailure` `:71-87`) |
| Session | `Session` section: cookie `.Ballware.Llm.Session`, cache key prefix `llm:session:`, 60 min expiry, default session cookie suppressed, data-protection purpose `Ballware.Llm.Session.ClaimsPrincipal` (`appsettings.json:41-48`, in-code fallbacks `Startup.cs:73-81`) |
| UI | `AddRazorComponents().AddInteractiveServerComponents(...)` with `MaximumReceiveMessageSize = 256 * 1024` for the Blazor circuit hub (`:131-133`), `AddDevExpressBlazor()` (`:149`), `AddDevExpressAI()` (`:150`); the Fluent theme is registered in `Components/App.razor:9` (`DxResourceManager.RegisterTheme(Themes.Fluent)`), which is what the chat page and its session sidebar render with |
| Framing | `ContentSecurity.FrameAncestors` (`appsettings.json:39`) normalized to a CSP frame-ancestors value (`Startup.cs:33, 35-65`), passed to `AddInteractiveServerRenderMode` (`:242-246`); when foreign origins are allowed, `Antiforgery.SuppressXFrameOptionsHeader = true` (`:135-139`) |
| Culture | `CurrentCulture`/`CurrentUICulture` forced to `de-DE` (`:222-227`) |
| Middleware order | `UseForwardedHeaders (XForwardedFor \| XForwardedProto)` → `UseRouting` → `UseBallwareWebSession` → `UseBallwareChallengeDifferentiation` → `UseAuthentication` → `UseBallwareSignInChallengeFallback` → `UseAuthorization` → `UseAntiforgery` → `UseStaticFiles` (`:205-220`) |
| Endpoints | exactly two: `app.MapGet("/signin", …)` (`:229-240`) and `app.MapRazorComponents<App>().AddInteractiveServerRenderMode(...)` (`:242-246`). No `MapControllers`, no `MapHub`, no Swagger |

The App warns at startup when `Authorization:PublicBaseUrl` is unset, because then the OIDC
`redirect_uri` is derived from the incoming request and **every** host the app is reached with must be
registered as a valid redirect URI for its callback path at the IdP (`:163-170`). The callback path is the
ASP.NET Core default `/signin-oidc` — the App never sets `CallbackPath`; `/signin` is the only literal
auth route (the interactive sign-in fallback), `/logout` and `/callback` do not appear. Sign-out/session
revocation is not implemented.

## Routes

| Route | Behavior | Source |
| --- | --- | --- |
| `/chat/{contextIdentifier}/{sessionId?}` | `[Authorize]` interactive chat page: resolves tenant/user claims, loads the `context` row via `IContextRepository.GetByIdentifierAsync`, loads the user's sessions of that context for the sidebar, resumes `sessionId` when present, pre-loads the welcome message, initializes the chat scope, renders `DxAIChat` | `Components/Pages/Chat.razor:2, 42-110, 284-363` |
| `/chat/{contextIdentifier}` | same without a session: a fresh, not-yet-persisted conversation | `Chat.razor:2` |
| `/chat` (parameter absent) | rejected — the chat is never rendered | `Chat.razor:1, 299-303` |
| `/chat/{ctx}/{not-a-uuid}` or a session of another user/context | `Unterhaltung nicht verfügbar.` and no chat | `Chat.razor:331-351` |
| `/signin` | interactive sign-in fallback: accepts a **local-relative** `returnUrl` only (rejects `//` and `..`), then challenges the OpenID Connect scheme with `prompt=login` and that return URL; reached from the `RemoteFailure` handler when silent sign-in fails (`login_required` etc.) | `Startup.cs:71-87, 89-92, 229-240` |
| `/_blazor` | Blazor Server circuit hub only (SignalR is not used for LLM traffic) | `Startup.cs:107-109` |
| anything else | "not found" content; there is no index page (`Index.razor` absent) | `Components/Routes.razor:11-15` |

UI text is currently **German** (`lang="de"`, `Components/App.razor:2`; validation strings in
`Chat.razor:29, 301-349` and `Routes.razor:5-7`).

## How it reaches the model

Not through `Ballware.Llm.Service`, not through the SignalR chat hub, and not through HTTP at all: the App
uses the in-process `IInferenceEngine`, which talks to the configured OpenAI-compatible endpoint.

| Step | Source |
| --- | --- |
| `DxAIChat` is bound to a keyed `IChatResponseProvider` | `Startup.cs:132-134` (key `"ballware-chat"`, `BallwareChatScope.cs:7`), `Chat.razor:104-110, 260` |
| The provider injects `IInferenceEngine`, `IModelContextProvider`, `IPrincipalUtils`, `AuthenticationStateProvider`, `IHttpContextAccessor`, `ISessionTokenStore`, `ISessionTokenRefresher`, `WebSessionOptions`, `IChatSessionRepository`, `IOptions<ChatSessionOptions>` | `Chat/BallwareChatResponseProvider.cs:30-43` |
| Session created once per chat scope. **New conversation:** the welcome message is seeded as an assistant message into `InitialHistory`. **Resumed conversation:** the last `Chat:MaxHistoryMessages` persisted messages are loaded into `InitialHistory` instead, and the welcome message is neither replayed nor persisted | `BallwareChatResponseProvider.cs:198-258`, esp. `:210-255` |
| Only the last user message is sent as the prompt | `BallwareChatResponseProvider.cs:368-399` |
| Streaming consumed from `IChatSession.PromptStreamingAsync` and re-emitted as DevExpress chat updates | `BallwareChatResponseProvider.cs:128-196` |
| The actual HTTP hop is the OpenAI client inside `AiInferenceEngine` | `src/Ballware.Llm.Inference.OpenAi/Internal/AiInferenceEngine.cs:14-17, 24-45` |
| The user's access token is forwarded for MCP delegation — resolved from the session token store, refreshed near expiry, `GetTokenAsync` as fallback (see [Delegated user token for MCP](#delegated-user-token-for-mcp)) | `BallwareChatResponseProvider.cs:210, 401-455` |

## Delegated user token for MCP

The MCP services (`meta`, `generic`) run with `UserTokenDelegation` and expect the caller's own access
token (`Authorization: Bearer …` with audience `ballwareweb` and scope `openid`). The App therefore
authenticates users as its **own OIDC client** `llm` (`Authorization:ClientId`) — a confidential client
whose secret comes from `appsettings.local.json` or environment variables (`Authorization:ClientSecret`) —
instead of handing a token over from a parent app:

1. The `[Authorize]` challenge on `/chat/{ctx}` goes to the OpenID Connect scheme with `Prompt = "none"`
   (`Startup.cs:110-117`): when the user already has a Keycloak SSO session (e.g. from ballwareweb), the
   authorization request completes **silently** — no login page, even inside an iframe. The callback
   (`/signin-oidc`) exchanges the code with the client secret; the package's `OnTokenValidated` handler
   (`Ballware.Shared.Web.Session` `1.4.0-alpha.2`) stores the principal **and** the access + refresh token
   per browser session (`ISessionTokenStore`, data-protection protected).
2. Without an SSO session Keycloak answers `error=login_required` (or `interaction_required` /
   `consent_required`). The app's `RemoteFailure` handler (`HandleRemoteFailure`, `Startup.cs:71-87`)
   redirects to `/signin?returnUrl=…`; that endpoint challenges again with `prompt=login`
   (`Startup.cs:229-240`), which shows the Keycloak login page. Only local-relative return URLs are
   accepted (`IsLocalRedirect`, `:89-92`); a request that is itself `/signin` never re-triggers the
   fallback (loop guard).
3. On the first chat turn, `BallwareChatResponseProvider.GetUserAccessTokenAsync`
   (`Chat/BallwareChatResponseProvider.cs:401-436`) reads the session id from the session cookie, loads the
   tokens from the store, and refreshes via `ISessionTokenRefresher.RefreshAsync` when the access token is
   within 60 seconds of expiry (`IsAccessTokenExpiring`, `:438-455`) **and** a refresh token was stored,
   writing the result back to the store. `SessionTokenRefresher` (`Auth/SessionTokenRefresher.cs`) calls
   Keycloak's token endpoint with `grant_type=refresh_token`, authenticated via HTTP Basic
   (`llm:<client secret>`); a response without `refresh_token` keeps the previously stored one.
   A failed refresh degrades to `null` for the current turn (no delegated token): a terminal
   `invalid_grant` (the identity-provider session behind the refresh token ended, e.g. "Session not
   active" after logout or SSO expiry) is logged once at information level, the session is added
   to the `TerminatedSessionRegistry` so subsequent requests skip the doomed retry, **and the chat UI
   immediately triggers re-authentication**: `BallwareChatScope.ReauthenticationRequired` makes
   `Chat.razor` navigate to `/signin?returnUrl=<current chat page>` (force-load), which challenges
   with `prompt=login` and returns to the chat after sign-in — the conversation is restored from the
   persisted history. Transient errors keep the previous error logging and are retried with the next
   request.
4. Fallback: sessions without stored tokens keep the previous behaviour —
   `httpContext.GetTokenAsync("access_token")`.

> The tokens belong to the App's **own online session** (`sid` of the `llm` login), so the
> `refresh_token` grant works — unlike an RFC 8693 exchange, whose requested token is capped by the
> subject token's offline session and expiry. The audience mapper on the `llm` client adds `ballwareweb`
> to the token's `aud`, satisfying the MCP services' audience check.

## Session persistence

Conversations are stored in the shared Postgres database (`chat_session` + `chat_message`,
[data-model.md](data-model.md)) through `IChatSessionRepository` — the App reaches the repository
directly, no HTTP hop, and **no rights check**: the App path is gated by the owner filter only.

| Moment | Behaviour | Source |
| --- | --- | --- |
| first user turn | `CreateAsync(tenantId, userId, contextIdentifier, AutoTitle(prompt))` — the title is the first question truncated to 100 characters (fallback `Unterhaltung`) | `BallwareChatResponseProvider.cs:260-288`, `AutoTitle` `:340-357` |
| after each completed turn | `AppendMessagesAsync` with the user prompt, one `tool` row per completed tool-call exchange (serialized payload, see *Tool-call persistence and replay* below) and the concatenated streamed assistant text; `sequence` continues at `MAX(sequence) + 1` | `BallwareChatResponseProvider.cs:303-352` |
| cancelled turn | the partial assistant text is persisted **only if** tokens were already streamed (that is what the user saw) | `BallwareChatResponseProvider.cs:166-171, 330-339` |
| failed turn | the user message is persisted, the assistant message is not — matching the error update shown in the UI; completed tool exchanges are still persisted (the calls really happened) | `BallwareChatResponseProvider.cs:187-197, 319-339` |
| persistence failure | logged, never breaks the stream; the chat continues ephemerally for that turn | `BallwareChatResponseProvider.cs:341-351` |
| resume | `Chat.razor` validates the session (`ByIdForUserAsync`), maps messages through `ChatHistoryMapper.ToUiMessages` (tool rows become function-call sections) for `DxAIChat.LoadMessages`, and sets `ChatScope.SessionId`; `ConversationId` becomes the session uuid | `Chat.razor:541-545, 618`, `BallwareChatScope.cs:13-16, 44-48` |

Sidebar (own sessions of the current context) is built with DevExpress Blazor components so it matches the
ballware front-end styling: a `DxButton` (`ButtonRenderStyle.Primary`) for **Neue Unterhaltung**, and a
`DxListBox<ChatSession, Guid>` (`KeyFieldName`/`ValueFieldName` = `Id`, `TextFieldName` = `Title`,
`SelectionMode.Single`, `ShowSearchBox`) for the list — the active session is the list box selection,
`EmptyDataAreaTemplate` covers the empty state, and `ItemDisplayTemplate` renders title + last-change stamp
with `DxButton` (`ButtonRenderStyle.Link`) actions **Umbenennen** / **Löschen**. Renaming is inline in the
item (`DxTextBox` + Speichern/Abbrechen `DxButton`s → `RenameAsync`); deleting asks first through
`IDialogService.ConfirmAsync` (`MessageBoxRenderStyle.Danger`) with a `DxDialogProvider` on the page, then
`DeleteForUserAsync`. Action buttons wrap their clicks in `@onclick:stopPropagation` so they do not select
the item, and `ItemClick` is what opens a session (`Chat.razor:42-114, 383-512`). The list uses the theme's
own selection/hover styling (`.dxbl-list-box-item-selected`); only its default 200px cap is overridden so it
fills the sidebar (`Chat.razor:155-160`), and the sidebar border uses the theme token
`--dxds-color-border-neutral-subdued-rest` instead of a hard-coded color.

Session switching navigates with `forceLoad: true`, which rebuilds the circuit and therefore the scoped
`BallwareChatResponseProvider` — a stale in-memory `chatSession` cannot leak across sessions
(`Chat.razor:426-434, 436-466`).

`ChatHub` and `POST /ai/v1/chat/completions` are **not** persisted: they stay ephemeral by design
(see [../api/signalr-chat-hub.md](../api/signalr-chat-hub.md)).

Multi-turn: stateful per chat scope (the `IChatSession` history), with `ConversationId` regenerated on
reset/initialize and set to the session uuid when a session is resumed (`BallwareChatScope.cs:11-12, 33-51`);
it remains a UI-level id, while `chat_session.uuid` is the server-side identity. The history also carries
structured tool-call entries (see *Tool-call persistence and replay*), so follow-up turns see the exchanges
the model already made.

## Message rendering (Markdown)

Assistant messages — live-streamed answers, the welcome message and resumed history alike — are rendered
as **Markdown**: `DxAIChat` is configured with `ResponseContentFormat.Markdown` and a custom
`MessageContentTemplate` (`Chat.razor:115-145`) that runs assistant text through `ChatMarkdown.ToHtml`
(`src/Ballware.Llm.App/Chat/ChatMarkdown.cs`). The conversion is a two-layer defense against XSS:

1. **Markdig** (pipeline `DisableHtml` + `UsePipeTables` + `UseAutoLinks` +
   `UseSoftlineBreakAsHardlineBreak`): raw HTML in model output is escaped and shown as text instead of
   being interpreted; tables, auto-linked bare URLs and chat-style line breaks are supported.
2. **HtmlSanitizer** (`Ganss.Xss`): sanitizes the generated HTML as defense in depth — safe tag/attribute
   subset only, unsafe URI schemes (e.g. `javascript:`) rejected; a fresh instance per call (not
   thread-safe).

User and other non-assistant messages keep plain-text rendering with preserved line breaks
(`.chat-message-plain`). Styling for headings, lists, code blocks, tables and blockquotes is scoped under
`.llm-chat .chat-message-markdown` in `Chat.razor`; headings stay near body size (h1 `1.25em` down to
h4–h6 `1em`) so model-generated Markdown does not outweigh the compact chat bubbles. Persistence is unaffected: `chat_message.content`
still stores the raw Markdown text, and rendering happens uniformly on display. Unit tests for the
conversion and its security properties live in `test/Ballware.Llm.App.Tests/ChatMarkdownTests.cs`.

## Reasoning and tool calls

With `UseFunctionInvocation` enabled, the inference client emits more than text: tool call requests
(`FunctionCallContent`), tool results (`FunctionResultContent`) and — for reasoning-capable backends —
reasoning deltas (`TextReasoningContent`). `IChatSession` exposes this via `PromptStreamingUpdatesAsync`
(`src/Ballware.Llm.Inference/IChatSession.cs`); the text-only `PromptStreamingAsync` is a projection onto
the text deltas, so the SignalR hub and the OpenAI-compatible endpoint in `Ballware.Llm.Api` are unchanged.

`BallwareChatResponseProvider.StreamTurnAsync` normalizes every update with `ChatUpdateNormalizer`
(`src/Ballware.Llm.App/Chat/ChatUpdateNormalizer.cs`) before handing it to `DxAIChat`:

- **Role normalization:** updates are forced to the `Assistant` role, because `DxAIChat` starts a new
  message bubble whenever the role changes between updates — without normalization, tool calls and
  results would split the answer into separate bubbles and detach them from the function-call section.
- **Tool calls:** `IncludeFunctionCallInfo="true"` makes `DxAIChat` pair `FunctionCallContent` with
  `FunctionResultContent` (`AIChatToolCallHelper.ExtractToolCalls`) and render them as a collapsible
  function-call section (tool name, arguments, result) below the message.
- **Reasoning:** `TextReasoningContent` items are concatenated per message (`ExtractReasoning`) and
  rendered above the answer text, itself as Markdown. The section reuses the **same DevExpress
  accordion component and styling** as the function-call expander (`DxAccordion` with the
  `dxbl-chatui-function-call-expander` class, header "Reasoning" + chevron, mirroring
  `DxAIChatMessage.ToolCallDetailsSection`), so both collapsible sections look identical.

Whether reasoning content actually arrives depends on the backend: the OpenAI adapter
(`Microsoft.Extensions.AI.OpenAI`) maps a `reasoning_content` field of chat completion responses and
stream deltas to `TextReasoningContent`, but plain OpenAI chat completions do not emit it and some Ollama
versions name the streaming field differently — when nothing arrives, nothing is rendered.

### Tool-call persistence and replay

Completed tool-call exchanges are persisted as additional `chat_message` rows with `role = 'tool'`;
the `content` column holds the serialized `ToolCallPayload`
(`src/Ballware.Llm.App/Chat/ToolCallPayload.cs`): call id, tool name, arguments, result and exception
message. One row per exchange keeps request and result atomic — both the UI and the LLM replay need
them together. **No schema migration is required** (`role` is a varchar, `content` a text column);
reasoning stays ephemeral by design (it is neither stored nor replayed).

`ToolCallExchangeTracker` (`src/Ballware.Llm.Inference/ToolCallExchangeTracker.cs`) pairs
`FunctionCallContent` with `FunctionResultContent` by call id while the stream runs; only *completed*
exchanges are reported — a request without a result (e.g. from a cancelled turn) is not persisted,
because replaying an unpaired call would produce a malformed tool-calling conversation. Both consumers
use the same tracker: the App tracks in `TurnState` and persists
(`BallwareChatResponseProvider.cs:319-328`), and the OpenAI adapter's `AiChatSession` tracks to
complete its in-memory history, so follow-up turns **within** a session see the exchanges too.

Replay works on two levels. The inference contract carries structured content
(`Ballware.Llm.Inference.ChatMessage.Contents`): `ChatHistoryMapper.ToInferenceHistory`
(`src/Ballware.Llm.App/Chat/ChatHistoryMapper.cs`) expands each persisted tool row into an assistant
entry holding the `FunctionCallContent` plus a tool entry holding the `FunctionResultContent` (the
Microsoft.Extensions.AI wire format), and `AiChatSession.BuildMessages` maps them onto `AiChatMessage`
items — the model sees what it already looked up. For the UI, `ChatHistoryMapper.ToUiMessages` merges
consecutive tool rows with the following assistant answer into a single `BlazorChatMessage` whose
`FunctionCalls` list is filled directly (DX's `AIChatToolCallHelper` is internal), so a resumed session
renders the function-call accordion exactly like the live stream. Malformed tool rows are skipped
instead of breaking history loading. Unit tests: `ToolCallExchangeTrackerTests`, `ToolCallPayloadTests`
and `ChatHistoryMapperTests` (`test/Ballware.Llm.App.Tests/`); normalization tests live in
`ChatUpdateNormalizerTests.cs`.

## Configuration

`src/Ballware.Llm.App/appsettings.json` (tracked) supplies: `Kestrel.Endpoints.Http.Url = "http://+:3004"`
(`:5`) with request-size limits (`:9-10`), `ContentSecurity.FrameAncestors` (`:39`), `Session` (`:41-48`),
`Authorization` (`Authority`, `Audience = ballwareweb`, `ClientId = llm`, `RequiredUserScope = mlApi`,
`UserScopePolicyName = mlApi`, `ServiceScopePolicyName = serviceApi`, `RequireHttpsMetadata`) (`:49-57`),
`Llm.Provider = postgres` / `Llm.AutoMigrations = false` (`:58-61`), `Inference` and `Embedding`
(`Endpoint`, `ApiKey`, `Model`) (`:66-75`), `MetaClient` / `StorageClient` (`ServiceUrl`,
`CredentialIdentifier`) (`:76-83`), `ConnectionStrings.LlmStorageConnection` (`:84-86`), `AllowedHosts` (`:87`).

`Chat` configures session handling (`:62-65`, bound in `Startup.cs:152`): `MaxHistoryMessages` (how many
persisted messages are replayed into `ChatContextOptions.InitialHistory` on resume, default `50`) and
`SessionListLimit` (how many own sessions the sidebar lists, default `50`). Both fall back to those
defaults in code (`Chat/ChatSessionOptions.cs`), so existing deployments keep working without the section.
Replaying 50 messages plus a large system prompt can exceed a context's `num_ctx`; that surfaces as the
existing context-length error, and is tunable through `Chat:MaxHistoryMessages`.

Not present in the tracked file (so they must come from `appsettings.local.json` or environment
variables): `Authorization:ClientSecret` — the confidential client `llm` secret, required for the OIDC
code exchange and the refresh grant (see [Delegated user token for MCP](#delegated-user-token-for-mcp)) —,
`Authorization:PublicBaseUrl` for deployments behind a public host (see above), `ServiceCredentials`
(referenced by `MetaClient.CredentialIdentifier` / `StorageClient.CredentialIdentifier`), `Context`,
`Chunking`, `Cors` (therefore **no CORS policy** is registered for the App), `Mcp` (so no MCP agents),
`Authorization:TenantClaim`/`UserIdClaim`/`RightClaim` (defaults `tenant`/`sub`/`right`,
`src/Ballware.Llm.Hosting/Configuration/LlmAuthorizationClaimsOptions.cs:5-9`), `DetailedErrors` (falls
back to `IsDevelopment`, `Startup.cs:129`).

`appsettings.Development.json` is declared in `Ballware.Llm.App.csproj:30-32` but **does not exist** in
the project. Secrets (client secrets, API keys, the database password) live only in the git-ignored
`appsettings.local.json` and are not reproduced here.

## Differences vs. `Ballware.Llm.Service`

| Aspect | `Ballware.Llm.App` | `Ballware.Llm.Service` |
| --- | --- | --- |
| Authentication | cookie + OIDC browser sign-in as the confidential client `llm` (`AddBallwareBrowserAuthorization`, `Startup.cs:108`) | JWT bearer only (`Service/Startup.cs:71-103`) |
| Policies in code | none — scope/policy names are consumed by the external Oidc package from config (`appsettings.json:53-55`) | `mlApi` + `serviceApi` built in code (`Service/Startup.cs:105-119`) |
| HTTP API | none | 71 paths + SignalR hub |
| Swagger | absent | `llm` + empty `service` |
| SignalR | Blazor circuit only | `ChatHub` at `/ai/hubs/chat` |
| Quartz jobs | none | 5 job keys |
| Docling / ingestion | not referenced | `DoclingOptions` + ingestion + `Docling.Client` |
| Job adapters | not registered | `IJobMetadataProvider`, `IJobFileStorageAdapter` |
| CORS | not registered | `app.UseCors()` (`Service/Startup.cs:238`) |
| JSON naming | not configured | PascalCase (`Service/Startup.cs:121-129`) |
| Culture | forced `de-DE` | not configured |
| Kestrel | `http://+:3004` | Development `http://localhost:5006` |
| Project references | only `Ballware.Llm.Hosting` (`Ballware.Llm.App.csproj:23`); transitively Api, Context, Data*, Embedding*, Inference*, Metadata, Tools* — **not** Service, Jobs, Ingestion, Docling.Client | all of them (`Ballware.Llm.Service.csproj:53-67`) |
| DevExpress packages | `DevExpress.AIIntegration.Blazor.Chat`, `DevExpress.Blazor`, `DevExpress.Blazor.Themes.Fluent` `26.1.6` (`:12-14`) | none |

## Deployment

`src/Ballware.Llm.App/Dockerfile`: `aspnet:10.0` base, `sdk:10.0` build/publish stages, `USER app`,
`ENTRYPOINT ["dotnet", "Ballware.Llm.App.dll"]` (`:1, 14, 50-55`); build args `GITHUB_USERNAME`,
`GITHUB_PAT`, `DEVEXPRESS_NUGETFEED`, `DEVEXPRESS_LICENSE` with hard guards on the DevExpress ones
(`:3-8`); the DevExpress license is written to `$HOME/.config/DevExpress/` (`:43`). CI builds it as
`ghcr.io/ballware/ballware-llm-app:<semver>` plus `stable`/`latest`
(`.github/workflows/publish-packages.yml:126-140`).

> Port inconsistency: the Dockerfile declares `EXPOSE 5000` / `EXPOSE 5001` (`:11-12`) while the app
> listens on `3004` (`appsettings.json:5`). Publish the container with an explicit mapping to `3004`.

## Related pages

- [architecture.md](architecture.md) — shared wiring
- [rag-context-and-tools.md](rag-context-and-tools.md) — the context/inference stack the App uses
- [../api/signalr-chat-hub.md](../api/signalr-chat-hub.md) — the Service's interactive alternative
