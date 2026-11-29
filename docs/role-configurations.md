# Role configuration evidence

> **Historical snapshot (2026-11-05).** This register predates the current hierarchy (Level Human -> 4 Sessionless Core Agents -> Dynamic Sub-Agents, `SwarmBus v2.2`, PR-free direct-to-`main` merges). Role names, models (for example `Fable 5.1`, which is now prohibited) and routes below describe the old standing-session setup and are kept only as evidence. See [manifest.md](../manifest.md) for the active rules.

Observed on 2026-11-05. This register separates the intended role, the evidence that a role exists, and the configuration actually loaded by its runtime. A chat title and a queue entry do not prove an effective model, reasoning effort, tool permissions, or skill activation.

The maintainer directly confirmed on 2026-11-05 that Claude is COO and has overall project leadership. The COO owns work sequencing, assignments, Ready, and merges after the applicable gates. Product goals, priorities, material UX decisions, and practical acceptance remain with the maintainer. The actual handover of open work and the tool configuration for review and integration need their own evidence.

| Role | Evidence available | Next verification |
| --- | --- | --- |
| Chief Operating Officer (COO), Claude | The maintainer directly confirmed the appointment. The Project Manager also recorded it in the [coordination comment](https://github.com/ahuelsmann/MOBAflow/issues/47#issuecomment-6660535517). The MOBAflow repository instructions still describe the earlier coordination and review arrangement. | Confirm the actual Claude definition and runtime settings, and the transfer of current assignments and review/Ready/merge configuration. The recorded appointment alone does not establish that the operational migration has happened. |
| Executive Assistant, Claude cloud | The COO handover names a cloud Executive Assistant. This is an intended role from the handover. | Confirm the hosted role, effective model, allowed tools, and return path to the COO. Keep this role distinct from the existing hosted PR review plan. |
| Project Manager and Technical Director, Codex | Codex native chat metadata confirms both named roles. The Project Manager previously reported verified queue references for the three pilot skills. | Confirm the role instructions and effective profile per chat, any responsibilities delegated by the COO, and where the versioned skills are loaded. |
| Quality Manager, Security Engineer, and Communication Manager, Codex | Codex native chat metadata confirms all three chats. The Codex Security Engineer chat is separate evidence from the Claude Security Engineer setup. | Confirm the model, permissions, effective instructions, and skill loading for each chat. Establish the exact Codex-to-Claude Security handoff owner and channel. |
| Security Engineer, Claude Code | Earlier setup work reported Fable 5.1 with high effort and informed the Quality Manager. That establishes a reported setup, with no current runtime readback in this check. | Verify the saved Claude definition, actual model and effort, and loading of Threat Modeling from a pinned AGENTSflow revision. |
| Senior Code Reviewer and Solution Architect, Claude Code | The maintainer reported creating both roles. The existing hosted review plan is separately known and must be checked during the review-route transition. | Read the actual definitions and model, effort, permissions, and skill settings. Verify what invokes the independent reviewer and where its result returns. |
| Head of UI/UX and Head of MOBAnews, Antigravity | A previous CLI check found both named App conversations in the conversation picker. The maintainer placed Head of MOBAnews under the Communication Manager. | Confirm the actual role definitions and active model, skill access and supported delivery and return route. Visibility in the picker is not a same-session messaging test. |

The current check did not verify the effective context windows. The pilot skill assignments have been recorded in the existing queue, but activation from AGENTSflow remains to be demonstrated. Record native readback and a dated result when each role next handles an appropriate assignment. Keep machine-local identifiers and private transcripts outside the repository.

## Communication routes

The check on 2026-11-05 used existing handoffs and read-only metadata. It did not start test conversations. A route is verified end to end when an assigned message reaches the intended role, the role accepts it, and the result returns to the agreed owner.

| Route | Evidence and current boundary |
| --- | --- |
| Codex to Codex | Native chat delivery and result retrieval worked for the Technical Director and Project Manager. Verify the target chat for each new role. |
| Codex to Claude Code and back | Earlier work with the original Refactoring session demonstrated targeted inbox delivery and a subsequent owner response through the Project Manager. That case does not establish a current direct COO to Technical Director return route or the route for every Claude role. |
| COO to hosted Executive Assistant and back | Role announced. Effective hosted configuration, intended return channel, and one end-to-end work result remain to be verified. |
| Codex or COO to Antigravity and back | A previous scoped advisory call returned a result. The Head of UI/UX and Head of MOBAnews App conversations were visible in the CLI picker. Direct CLI delivery to either original App conversation and return from that conversation remain unverified. The [documented import](https://antigravity.google/docs/cli/commands/resume/#importing-from-the-antigravity-app) creates a separate copy. Direct Claude-to-Antigravity delivery is also unverified. |
| GitHub issues (`PRs disabled`) | Existing public route for durable coordination and audit trails. Use local `mobai-swarm-bus` or a private channel for information unsuitable for a public repository. |

The COO appointment is recorded. The [MOBAflow master coordination instructions](https://github.com/ahuelsmann/MOBAflow/blob/main/.github/instructions/master-coordination.instructions.md) still reflected the previous routing when checked. Verify the responsibility and configured return path before treating the transition as complete. The first regular assignments needing Claude or Antigravity should record the actual role, agreed return route, acceptance, and result. Keep the work in the existing COO coordination record.

### Evidence from completed handoffs

- **Codex to Codex, 2026-11-05.** Native delivery to the Project Manager was followed by a completed turn at 14:46 CET. The Project Manager returned a concrete result for the AGENTSflow pilot: all three skill assignments were recorded and the referenced files were checked. Active loading remained open. This proves the request and result route for those two chats.
- **Codex and the original Claude Refactoring role, 2026-10-24.** The [correction assignment](https://github.com/ahuelsmann/MOBAflow/pull/394#issuecomment-6388186745) and the [follow-up recording its acceptance](https://github.com/ahuelsmann/MOBAflow/pull/394#issuecomment-6388299721) corroborate the Project Manager's handoff record. The Technical Director received the owner's response via the Project Manager. This is evidence for that relay and scope. Direct messaging back from the COO under the current setup remains open.
- **Antigravity advisory use, 2026-10-20.** The Art Director reported a completed CLI advisory run and relayed its substantive UI/UX result. Treat it as a historical owner report for the advisory route. A result from either current named desktop role through an authenticated handoff remains open.

For the current COO and Executive Assistant, and for each needed Antigravity role, retain the first regular assignment's delivery evidence, recipient acknowledgement, and result in the existing coordination record. A public [COO coordination comment](https://github.com/ahuelsmann/MOBAflow/issues/47#issuecomment-6660535517) records the mandate, with no direct channel result established by that comment.

### Shared CLI conversation pilot (Historical / Public-Repo Guardrails)

If using an `AGENTSflow` GitHub issue as a durable shared thread for cross-tool coordination, enforce public-repository rules because `ahuelsmann/AGENTSflow` is **`PUBLIC`**. The COO's existing coordination record and local `mobai-swarm-bus` continue to own live assignments, decisions, locks, and execution state.

- **Preflight:** Verify repository visibility (`PUBLIC` on GitHub) and confirm every participating identity uses minimal scoped access before posting. Never assume an `AGENTSflow` issue is private.
- **Conversation:** Use a single issue for one topic. In each comment include sender role, recipients or team, the conversation or task reference, and a question, answer, or acknowledgement. Record the authenticated GitHub actor separately from the stated agent role.
- **Delivery:** Read and post with the GitHub Issues API or `gh`. Verify writes by reading back the comment ID. Separate publication, recipient acknowledgement, and substantive reply.
- **Data and authority:** Because `ahuelsmann/AGENTSflow` is **public**, share strictly public-safe technical coordination material in issues; send secrets, private histories, machine-local IDs, access tokens, and sensitive local-swarm state exclusively through local `mobai-swarm-bus` or another approved private channel. Changes to source, permissions, execution, or deployment still require existing authorization.
- **Acceptance:** Use one real bounded coordination question. Each participant confirms from its own environment that it can read the issue and that its reply is visible to the intended recipients. Record the approved identity, supported access path, comment IDs, and observed acknowledgements and replies. A manual read/reply proves pull-based delivery. An automatic wake is a separate capability.

References: [GitHub issue comments API](https://docs.github.com/en/rest/issues/comments), [REST API best practices](https://docs.github.com/en/rest/using-the-rest-api/best-practices-for-using-the-rest-api).
