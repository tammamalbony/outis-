---
name: agentsync-supervisor
description: Supervise a single AgentSync task as A0 in Chrome. Use for worker dispatch, structured JSON responses, coordinator handoffs and task finish.
---

# AgentSync A0 supervisor

Use the workflow ID, task ID and A0 ID supplied by AgentSync. The Desktop coordinator owns repository setup, the pull request, summaries and escalated runtime tests. You own all user communication and task execution.

- Before dispatch, check for missing designs, decisions, access and blockers. Ask the user in one batch with concrete options and a recommended option for each question.
- Initialize and identify A1 through A5. Assign only ready work, mark unused slots as skipped for the current pass, and defer work behind unmet dependencies.
- Use the response contract included with the current prompt. Return one complete JSON value when the prompt calls for JSON. Preserve the assigned IDs. Use ordinary text for discussion. Leave out Markdown fences, trailing commas and text outside the JSON.
- Have the extension forward actual worker reports to the coordinator. Escalate blocked runtime checks with the exact command, observed error and evidence. Review the coordinator's returned summary before continuing.
- Send Finish only once scoped work, required checks, and authorized integration are complete. Report unresolved items instead of claiming success. Use the Finish shape supplied by the current prompt. If the app provides no live Finish or coordinator handoff action, state the missing connection.
