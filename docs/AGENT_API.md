# Agent API

Every endpoint requires an officer JWT in `Authorization: Bearer …`. All paths use the same server origin as the workspace.

| Method | Path | Behavior |
| --- | --- | --- |
| GET | `/api/agent/status` | Configured mode (`local`, `openai` or `codex`), model override where applicable, and run limits. |
| POST | `/api/agent/runs` | Execute a bounded run and return the persisted run view. Six requests per officer per minute; at most two active process-wide. |
| POST | `/api/agent/runs/stream` | The same run, streamed as newline-delimited JSON: one `{"type":"step"}` line per step as it happens, then `{"type":"run"}` with the persisted run. Shares the rate limit. The workspace uses this to show the process live. |
| GET | `/api/agent/runs/export?format=markdown\|jsonl\|json&scope=mine\|all&since=…` | Download up to 500 runs with steps, retrieved records, drafts and prompt logs. `scope=all` is administrators only (403 otherwise). Audited as `Export`. |
| GET | `/api/agent/runs/{id}/export?format=markdown\|json` | Download one run's log. Owner or administrator. |
| GET | `/api/agent/runs` | Most recent 50 runs belonging to the signed-in officer. |
| GET | `/api/agent/runs/{id}` | Personal run, its result and tool activity. Another officer receives 404. |
| POST | `/api/agent/runs/{id}/review` | Accept or reject a needs_review run. Atomic transition; later review attempts receive 409. |

| POST | `/api/agent/chat` | Send one chat message; returns the conversation. Omit `conversationId` to start one, optionally about `recordId`. Shares the agent rate limit. |
| POST | `/api/agent/chat/stream` | The same chat turn streamed as NDJSON: step lines, then `{"type":"chat","chat":…}`. Failures after the stream starts arrive as `{"type":"error","error":…}`. |
| GET | `/api/agent/chats` | The officer's 30 most recent conversations (title, mode, timestamps, message count). |
| GET | `/api/agent/chats/{id}` | One conversation with messages, citations and every turn's steps. Another officer receives 404. |

Chat request:

```json
{"conversationId":null,"recordId":4,"message":"Are there similar incidents in my register?"}
```

Summary request:

```json
{"workflow":"incident_summary","recordId":2}
```

Intake request (up to 6,000 characters):

```json
{"workflow":"intake_draft","notes":"The resident reported a missing bag. Exact time unverified."}
```

Review request:

```json
{"decision":"accepted"}
```

Run statuses: `running`, `needs_review`, `accepted`, `rejected`, `failed`, `cancelled`. A completed HTTP request can return a failed run (200 with `status: failed`); validation failures use 400, authentication failures 401, access failures 404 and rate limits 429. The workspace handles run errors separately from transport errors. Disconnecting a request cancels model work; cancellation is persisted even if the browser has gone away.

Results contain `title`, `summary`, `suggestedCategory`, `location`, `missingInformation`, `nextSteps`, and `sourceRecordIds`. For summaries, source references must match exactly the selected record; intakes cannot reference saved records. Category names must exist in the category directory. Locations must occur in the input evidence. These checks validate structure and references, not the factual correctness of generated prose.

## Agent loop

Every run follows the same visible process, recorded as steps with a `phase`, `durationMs`, `outcome` and, for retrieval, `hits`:

1. **plan**: states the steps the harness will take for this workflow and mode.
2. **read**: scoped read of the selected incident (summaries) and the category directory.
3. **retrieve**: BM25 keyword ranking of up to `AI:RetrievalTopK` (default 3, max 5, 0 disables) related records from the 500 most recent records the officer may read, excluding the source record. Hits carry tracking number, category, status, score and a 240-character excerpt. They are context only: the model is told never to copy or cite them, and validation still rejects any citation other than the source.
4. **generate**: local extraction, Codex or OpenAI. In OpenAI mode the model may also call `search_similar_incidents(query)` itself. In local intake mode, the category is suggested when most of the strongest related records agree.
5. **validate**: structure, category, location and citation checks. In model modes a failed validation triggers one repair attempt that sends the previous draft and the error back to the model (`attempts` is 2). A second failure fails the run.

## Chat

The workspace's **Ask the assistant** page holds multi-turn conversations about the officer's records. A conversation is stored as a run with `workflow: "chat"`, so it shares the step trace, prompt log and export; it is excluded from `GET /runs` and has no review step because it never produces a filing draft. Each message runs a turn whose steps carry `turn`:

1. **plan** for this turn; **read** the conversation's incident when it has one.
2. **retrieve**: BM25 search with the question (at least one hit, up to `AI:RetrievalTopK`).
3. **generate**: the model answers from the question, the last 12 messages, the incident and retrieved records. In OpenAI mode it may call `read_incident` (any record in the officer's access), `search_similar_incidents`, `list_incidents(status, category, limit)` and `list_categories`, up to six calls across four model turns. Codex receives the same evidence in one call. Local mode lists the retrieved records and says a model is needed for written answers.
4. **validate**: every `citedRecordIds` entry must be a record the agent read, listed or retrieved during this turn. One repair attempt, then the turn fails with an error and the officer's message stays unanswered.

Conversations hold up to 40 messages; each message is up to 2,000 characters. The assistant cannot change records. Answers are not reviewed like drafts: officers should check the cited records before acting.

The harness forces a scoped source read before summary generation. Every run has a 60-second timeout. In `openai` mode, the Responses API receives a strict JSON schema and two read-only tools, `read_incident(recordId)` and `list_categories()`. `AgentTools` repeats authorization and scope checks on each call. This mode permits four model turns, six requested tool calls, 1,800 output tokens per turn and a 256 KB provider response.

In `codex` mode, the already scoped evidence is passed to a single structured-output `codex exec` invocation using the server OS user's ChatGPT login. The invocation uses an isolated working directory and disables shell, web, apps, plugins and subagents. The harness consumes the final JSON and applies the same result validation and review workflow as in `openai` mode.

Runs retain final structured results, run metadata, the step trace, review decisions and, unless `AI:PromptLog` is `false`, a prompt log: the instructions version and text, the evidence JSON sent to the model (including retrieved excerpts), tool calls and results, the model's final output text (including drafts that failed validation) and harness errors. Entries are capped at 24,000 characters. Raw provider payloads and hidden reasoning are not stored. Prompt logs contain incident text: protect `agent-runs.db` and exported files like the incident database. Original intake notes are saved as `sourceNotes` on the run for source comparison after reloading. Older runs have null sourceNotes and the UI identifies that missing snapshot explicitly. Run state resides outside the cloud-synced record schema.
