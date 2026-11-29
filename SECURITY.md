# Security Policy

## Supported versions

Only the latest commit on `main` receives security fixes. AGENTSflow has no long-term support branches.

## Reporting a vulnerability

Please **do not** open a public issue, discussion, or pull request for security problems.

Use GitHub private vulnerability reporting instead: open the repository's **Security** tab and choose **Report a vulnerability**.

If the **Report a vulnerability** button is missing (for example because Private Vulnerability Reporting is not enabled on a fork or mirror), contact the repository maintainer privately through the contact options on their GitHub profile and ask them to open a draft security advisory for you. Do not include exploit details in that first contact; share them once a private channel is established.

Include:

- affected component (dashboard API, web cockpit, SwarmBus, MCP server, scripts, or presets),
- steps to reproduce or a minimal proof of concept,
- the impact you observed and any suggested mitigation.

You can expect an acknowledgement within 7 days. Once a fix is verified it lands on `main` and the advisory is published with credit to the reporter unless you prefer to stay anonymous.

## Scope and design assumptions

AGENTSflow is a local, single-user developer tool. Reports are especially welcome for:

- the dashboard or wake adapters binding to, or accepting traffic from, anything other than loopback (`127.0.0.1`, `localhost`, `[::1]`),
- path traversal, reparse-point or symlink escapes out of configured repository roots and worktrees,
- secrets, tokens, or personal data leaking into logs, the SwarmBus database, presets, or API responses,
- lock or review-claim bypasses that let an agent edit outside its claimed scope.

Out of scope: issues that require an attacker who already has full control of the local user account, and vulnerabilities in the third-party AI tools that AGENTSflow orchestrates (report those to their vendors).

## Handling secrets

Configuration files must reference secrets and machine-specific values through `${ENV_VAR}` placeholders only. Keep your personal `swarm.config.json` out of version control; it is ignored by the repository's `.gitignore`.
