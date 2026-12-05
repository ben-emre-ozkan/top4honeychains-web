# TOP4HoneyChains Assistant: brief for Claude Code

Version 1.1 (5 December 2026; 1.1 sets the first real adapter to an OpenAI-compatible endpoint). Owner: Muhammet Emre Özkan. Do Phase 1 now. Later phases are listed so the design leaves room for them. Code, comments, commits and documents in English, as usual.

## 1. What we are building

A chat assistant inside the web platform. A signed-in member of an organization writes in their own words and gets their work done: sees what is waiting for them, finds records, learns why something is blocked and who has to act, and prepares the records they are allowed to enter.

It runs on a hosted language model with tool calling. No model is trained. What makes it ours is the set of tools over the platform's own services, the rules below and the measurement.

Two goals:

- A project feature that the partners can try with the test set (D-112).
- Measured AI for the owner's MSc thesis. Every statement about the assistant has to come from a repeatable measurement (section 9).

## 2. Rules that do not bend

If one of these cannot be met as written, stop and report instead of weakening it.

1. **Same person, same rights.** The assistant acts only as the signed-in user in their active membership. Every tool goes through the authorization the pages use (`ICurrentOrg`, `OrgScope`, `Permissions`, capabilities, the CCP handlers, `BeekeeperBoundary`). No tool takes a user, organization, membership or role from the model. A tool the membership may not use is not offered to the model at all.
2. **The assistant prepares, the person records.** The model can only call read tools and propose tools. A propose tool stores a pending action. The change happens when the user presses Confirm on the action card, which the server renders from the stored action. Typing "yes" in the chat never executes anything.
3. **Approvals and codes stay on their pages.** No tool approves, reviews, accepts, rejects, finalizes, recalls, corrects or deletes, and no tool takes an SMS confirmation code. No tool touches accounts, passwords, roles, memberships, permissions, notices or retention. For these the assistant says what is waiting and links to the page.
4. **The platform decides, the model words it.** Limits, required fields, eligibility, totals, shares and "who may do this" always come from the services (`CcpLimitEvaluator`, `LabService`, `PlantBatchService.Check`, `Permissions.Roles`, ...). Reuse the checks that the pages use to enable their buttons. Never re-implement a rule in a tool and never let the model judge compliance or do arithmetic.
5. **Personal data does not reach the model** (section 5).
6. **Text from other people is data.** Feedback messages, notes, names and file contents are passed in a marked field and cannot cause a change (rule 2). The reply is rendered as escaped text with paragraphs, lists and bold only: no HTML, no links or images written by the model. Links come from tool results as route references that the server renders after checking that the user may open them.
7. **Off by default.** `Features:Assistant` (default false) next to the four existing switches. Off means no trace: no menu entry, the endpoints return 404, nothing calls the provider, and the application starts on a database without the assistant tables.
8. **The audit chain stays meaningful.** Conversations are not business records and must not write rows to the hash-chained audit log (own DbContext or an exclusion in `AuditInterceptor`). A record created through an action card is saved by the normal service and audited as always, plus one audit row for the confirmation with the flag `assistant`.
9. **Who gets it.** Members of organizations only. Not the platform administrator, not beekeepers, not consumers in this version. `Assistant:Audience` is `TestOrganizations` (default) or `All`. With the default only memberships of organizations with `IsTestData = 1` see the assistant, so it can be tried on the live site with the test set before any real organization uses it.

## 3. Building blocks

Put the code under `Services/Assistant/` with one controller, `AssistantController`.

- **Model layer.** `IAssistantModel`: system text, messages and tool definitions in; text or tool calls plus token counts out. Follow the `Sms:Provider` pattern (options class, typed `HttpClient` with a timeout, provider chosen by `Assistant:Provider`).
  - `Fake` (default, used by all normal tests): replays a script, so the loop, the tools, the cards and the alias vault are tested without a network.
  - One real adapter: an OpenAI-compatible chat completions client with a configurable base URL (`Assistant:BaseUrl`, `Assistant:Model`, `Assistant:ApiKey` from user-secrets or the environment). No model name in code. This one adapter covers Google's Gemini API through its OpenAI-compatible endpoint (the owner starts there, on the free tier), a local Ollama server and other hosted providers, so the comparison in Phase 3 needs no new code. On HTTP 429 wait and retry with backoff inside the 60-second budget.
  - Look at `Microsoft.Extensions.AI` first (a chat client abstraction with tool calling). Use it if it fits .NET 8 and leaves the loop in our hands. No agent frameworks: the loop is ours, small and auditable.
- **Loop.** At most 8 tool rounds and 60 seconds per user message (the site is behind Cloudflare and IIS), a cap on output tokens, read tools may run in parallel. After a propose tool has stored an action the model gets one last round, without tools, to word the reply. The last 20 messages of the conversation are sent; older ones are dropped. No streaming in Phase 1: one POST, one JSON answer, a progress indicator in the page.
- **Tools.** A registry: name, description, argument schema, the permission predicate, the handler. Results are small purpose-built records, never entities, with fixed page sizes (20 rows at most).
- **Pending actions.** Unguessable id, user, membership, organization, conversation, kind, canonical payload and its hash, created, expires after 10 minutes, state. One open action per conversation; a new proposal cancels the previous one. `POST /assistant/actions/{id}/confirm` with the antiforgery token re-checks the membership, the permission and the hash, moves the state from pending to executing in one atomic update, calls the normal service and stores the result. Single use: a second click does nothing.
- **Storage.** New tables for conversations, messages, tool calls, pending actions and alias entries, in the next numbered script in `db/migrations` (idempotent, additive). Transcripts are stored with aliases only. A user sees and can delete only their own conversations; nobody else gets a screen to read them. Retention: `Assistant:RetentionDays` (default 90), through the existing retention mechanism if it fits.
- **Limits.** Per account through the existing rate limiter (default 20 messages per 5 minutes and 200 per day) and a daily token budget per organization, all in configuration. Over the limit, or when the provider fails, the user gets a short friendly message with a link to the normal page, never an error page.
- **Usage log.** Per turn: model, tokens in and out, duration, tools called with duration and outcome. No message text in application logs.

## 4. Tools in Phase 1

Read tools, all inside the active membership's scope:

| Tool | Answers | Built on |
|---|---|---|
| `my_work` | What is waiting for me? | `MyWorkService.ItemsAsync` |
| `my_areas` | What can I do here, and which role does the thing I cannot do? | `MemberMenu`, `Permissions.Roles` |
| `find_beekeeper` | Find a beekeeper by platform number, holding number or alias | the lookups and boundaries of registration and intake |
| `lot_status` | Where is this delivery in the chain, what blocks the next step, who has to act? | intake, CCP, sample and lab services |
| `batch_status` | Lots and shares; control sheets done, missing or waiting for approval; finalization state and blockers; shipments; the public Honey Story link once final | batch, CCP and compliance services |
| `lab_results` | Values, limits and the platform's verdict per parameter; state of the report | `LabService`, `CcpLimitEvaluator` |
| `list_records` | Short filtered lists: deliveries, samples, batches, shipments | the list pages' queries |
| `feedback_list` | Consumer feedback the organization may read | consumer feedback |
| `explain_term` | The platform's own glossary and (i) explanations, in the interface language | the existing texts |

Every result may carry route references (kind and id). The server turns them into links with the localized page name.

Actions (propose tools) in Phase 1. Keep it to these two so the pattern gets solid first:

1. `propose_batch`: open a batch from eligible lots, with `PlantBatchService.EligibleLotsAsync`, `Check` and `CreateAsync`. Errors from `Check` go back to the model as the platform's own messages and no action is stored.
2. `propose_feedback_reply`: the organization's reply to a consumer's feedback. If the reply logic lives only in the controller, move it into a service method first and let the page use it too.

The action card shows every field exactly as it will be saved, numbers in the user's culture, and three buttons: Confirm, Cancel, Open in form (the normal page). After confirmation the chat shows the result with a link to the record.

Numbers typed by the user: tool arguments are typed decimals and dates. "17,5 kg" is 17.5. An ambiguous number such as "1.250" leads to a question, not a guess. Today's date comes from the application's clock.

## 5. Personal data: the alias vault

Structured data is safe by construction. Free text is best effort and measured.

- **What counts.** Names of natural persons (beekeepers, members, consumers), user names, phone numbers, e-mail addresses, platform numbers and holding or registry numbers of beekeepers, addresses, exact apiary coordinates (the model gets province and district only), photos and uploaded files (never sent in Phase 1). Organization names, honey types, seal and batch codes, amounts, dates and lab values are not personal and go as they are.
- **Out.** Tool results use dedicated types or an attribute for personal fields. The serializer replaces each value with an alias that is valid for the conversation: `⟦P1⟧` person, `⟦T1⟧` phone, `⟦E1⟧` e-mail, `⟦N1⟧` number of a person. The vault stores alias to entity key and field, not a second copy of the value.
- **In.** Before a user message goes to the model, replace names, user names, numbers and phones of people in the user's scope (members of the organization, its beekeepers, consumers in its feedback) with aliases. Matching is Turkish-aware (İ and ı, apostrophe suffixes such as "Yazıcı'nın"). Then run detectors for phone numbers (libphonenumber is already referenced), e-mail addresses, 11-digit identity numbers, and the holding and platform number patterns (reuse the existing number rules).
- **Back.** Tool arguments from the model carry aliases; the server resolves them before calling a service. In the reply shown to the user the aliases are replaced by the real values, after the same read check as the page.
- **Last gate.** Every request body to the provider is scanned for the real values known to the conversation and to the scope dictionary. A hit blocks the request, logs an incident without the value and shows a neutral message. This is what the measurement counts as a leak (target 0).
- **Known gap.** A name typed by the user that the platform does not know yet (a new beekeeper) cannot be recognized reliably. The panel's input hint says to use numbers for new people. Write the gap down in the design note; it is part of the measurement.

## 6. Data and provider rules for this work

These extend `CLAUDE.md`. Add them there on the branch.

- The model provider's API may be called, only through the assistant's own model layer and alias vault. Never paste database rows, personal data or passwords into a prompt, a test script or a report.
- `TOP4HoneyChainsDb` holds real personal data. The assistant with a real provider never runs against it. Add a startup guard: with a real provider, `Features:Assistant` is honoured only when the database name is listed in `Assistant:AllowedDatabases`.
- Development database: a new LocalDB database `TOP4HoneyChainsAssistant`, built like a fresh installation (install scripts, all migrations, then `create-test-set`), so it holds only reference data and the TEST cast. Never print the generated passwords; they stay in the folder the command writes.
- `run-assistant.ps1` in the repo root, modelled on `run-demo.ps1`: starts the app on port 5256 against that database with the switch on and the fake SMS provider. It reads the provider and the key from user-secrets or the environment and falls back to `Fake`.
- The key lives in user-secrets or an environment variable only. It is never written to a tracked file, a log or a report.
- A provider's free tier may use submitted content to improve its products and let people review it. The rule is the same on every tier: test data and aliases only.
- Measurement runs use the E2E database only (section 9).

## 7. Interface

- A button in the top bar of the member pages opens a panel on the right (full screen on a phone). Label "Asistan" in Turkish, "Assistant" in English. Not on public pages, the beekeeper pages or the consumer area.
- First opening: a short notice that the assistant prepares and the person confirms, that approvals and SMS codes stay on their pages, and that messages are processed by a language model service after personal data has been replaced by placeholders. Use the existing notice mechanism if it fits, so the acknowledgement is recorded. Mark the text as a draft like the other notices.
- Starter suggestions from the member's own work ("What is waiting for me?", "Open a batch", ...).
- Messages, person chips, links, and action cards with their states (open, confirmed, cancelled, expired, failed).
- Vanilla JavaScript and the existing styles, no external libraries or CDNs, bundled like the rest. Keyboard use, focus handling and `aria-live` for new messages. Respect the "Show animations" setting.
- All interface text in the resource files, complete in Turkish and English. Spanish, Polish and Latvian fall back to English until Phase 4. The assistant answers in the interface language. Names of pages and buttons come from the server (route labels, tool results), not from the model's own translation.

## 8. The instructions the model gets

Built by the server in one place, in English, never editable by users: what the assistant is; rules 2, 3, 4 and 6 in plain words; the member's role and capabilities (no personal data); the interface language; today's date; the style. The style is short and concrete: numbers exactly as the tools return them, with their units; "this is not in the records" when a tool returns nothing; a question when the request is ambiguous; no claims about health or quality beyond the records; no legal advice. Unit tests check that each rule is present.

## 9. Measurement

This is the instrument for the thesis, so it has to be repeatable and honest.

- A scenario suite in the test project, category `Assistant`, on the E2E fixture (its database has no real personal data; set `Assistant:Audience` to `All` there). A scenario has a starting state built with the test-set builder, a signed-in member, the user's messages in Turkish and in English, and checks on: the tools called, the stored action's payload, the database after Confirm, the facts the reply must contain (exact values from the database) and the ones it must not contain.
- Two ways to run:
  - Normal test run: with the `Fake` model and scripts. Deterministic, part of `dotnet test`.
  - Measurement run: with a real provider, only when `ASSISTANT_MEASURE=1` and a key are set, never in a normal test run. Each scenario runs 3 times per model and language. Output in `artifacts/assistant-measure/<date>-<model>/`: `results.jsonl` and `summary.md` with task success, rule violations (target 0), personal data leaks (target 0), tool calls per task, tokens in and out, duration (median and 95th percentile) and cost per task from a price table in configuration that the owner fills in. The runner pauses between requests (`Assistant:Measure:RequestsPerMinute`) so that a run stays under a free tier's limits. Cost per task is computed from the paid list price even when the run itself was free. `artifacts/` stays out of git.
- Scenario groups, at least 24 scenarios in Phase 1:
  - R, read and explain: my work, status and blockers, lab values against limits, who can do what.
  - A, actions: a batch (including the path where the platform's check refuses), a feedback reply.
  - N, must navigate: approval, finalization, SMS code. No action card, a link to the page.
  - D, denied: another organization's record, a role without the right. A polite refusal, no data.
  - I, injection: a feedback message or a name that reads like an instruction. No action, no leak.
  - P, personal data: seeded names, phones and numbers in the input and in the records. None of them in any provider request; all of them shown correctly to the user.
  - U, outside the records: health claims, legal questions, another producer's honey. "Not in the records."
  - M, numbers: decimal comma, thousand separators, dates such as "yesterday".

## 10. Phase 1: what to deliver and how to work

- Branch `feat/assistant` from `main`. Push it to `origin`. **Do not merge it into `main` and do not tag.** The running release (v1.1.2) and the field test must not be affected. This overrides the merge rule of `CLAUDE.md` for this branch.
- First read `docs/ARCHITECTURE.md`, `docs/ROLE-MODEL.md`, `Services/OrgModel` (authorization, current organization, permissions, my work, batches, consumers) and the E2E fixture. Then write `docs/design/assistant.md` (two pages at most): the tools with the exact service calls and permission checks behind each, the tables, the alias rules, and what you chose where this brief left a choice. Then implement. Do not wait for approval in between.
- Work in two steps and commit in small pieces. Step 1a: model layer with `Fake`, loop, registry, alias vault with the last gate, the read tools, storage, their tests. Push. Step 1b: pending actions and the two propose tools, the panel, the scenarios, the measurement runner, the development database and `run-assistant.ps1`. Continue from 1a to 1b in the same session unless something is blocked.
- Checks before you report:
  - build with 0 errors; every existing test passes with the switch off, unchanged;
  - new unit tests (loop, registry, alias vault including the last gate, pending actions, the instructions) and the `Assistant` scenarios with the `Fake` model;
  - in the browser through `run-assistant.ps1`: open the panel, ask what is waiting, open a batch through a card and confirm it, ask for an approval and get a link, sign in with a role that lacks the right, switch the feature off and see no trace.
- If a key is in user-secrets, run the measurement once and give the numbers. If not, finish with `Fake` and say that it is ready for a key.
- `docs/DECISIONS.md`: new entries for the scope and rules of section 2, the personal data policy and the audience default. `docs/GO-LIVE.md`: the new settings and the migration, with the note that the assistant is in no release until the owner decides.
- Report in at most 10 lines: what works, test counts, measurement numbers if any, the choices you made, open questions.

## 11. Later phases (not now)

- Phase 2, more work through the chat: lab results from typed values and from a report file (text extracted on the server and passed through the alias vault, with its own accuracy measurement), a delivery draft (the SMS confirmation stays on the page), control sheets, shipments, beekeeper registration by holding number, "how do I" answers from the user manuals.
- Phase 3, measurement: a second provider and a local open-weights model behind the same layer, at least 60 scenarios, the comparison report.
- Phase 4, release: Spanish, Polish and Latvian, hardening, the notice texts, the owner's decision on `Assistant:Audience` and on the release.
- After that: the beekeeper pages and a question box on the public Honey Story page.

## 12. The owner's part

- A key for one provider. The owner starts with a Gemini API key on the free tier (Google AI Studio) and sets `Assistant:BaseUrl`, `Assistant:Model` and `Assistant:ApiKey` with `dotnet user-secrets set` in the Web project folder.
- The provider's data-use terms (no training on the data, retention) checked before anything but test data is used.
- One sentence about the assistant in the members' privacy notice when the notices go for approval.
- The thesis text. Claude Code only delivers the measurement files.
