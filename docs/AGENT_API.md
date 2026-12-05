# Agent API

Every endpoint requires an officer JWT in `Authorization: Bearer …`. All paths use the same server origin as the workspace.

| Method | Path | Behavior |
| --- | --- | --- |
| GET | `/api/agent/status` | Configured mode (`local`, `openai` or `codex`), model override where applicable, and run limits. |
| POST | `/api/agent/runs` | Execute a bounded run and return the persisted run view. Six requests per officer per minute; at most two active process-wide. |
| GET | `/api/agent/runs` | Most recent 50 runs belonging to the signed-in officer. |
| GET | `/api/agent/runs/{id}` | Personal run, its result and tool activity. Another officer receives 404. |
| POST | `/api/agent/runs/{id}/review` | Accept or reject a needs_review run. Atomic transition; later review attempts receive 409. |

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

The harness forces a scoped source read before summary generation. Every run has a 60-second timeout. In `openai` mode, the Responses API receives a strict JSON schema and two read-only tools, `read_incident(recordId)` and `list_categories()`. `AgentTools` repeats authorization and scope checks on each call. This mode permits four model turns, six requested tool calls, 1,800 output tokens per turn and a 256 KB provider response.

In `codex` mode, the already scoped evidence is passed to a single structured-output `codex exec` invocation using the server OS user's ChatGPT login. The invocation uses an isolated working directory and disables shell, web, apps, plugins and subagents. The harness consumes the final JSON and applies the same result validation and review workflow as in `openai` mode.

Audit entries retain only final structured results, run metadata, concise tool activity and review decisions. Raw model responses and hidden reasoning are not stored. Original intake notes are saved as `sourceNotes` on the run for source comparison after reloading. Older runs have null sourceNotes and the UI identifies that missing snapshot explicitly. Run state resides outside the cloud-synced record schema.
