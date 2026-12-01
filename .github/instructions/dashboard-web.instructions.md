---
description: 'React, Fluent Design 2, accessibility and dashboard tests.'
applyTo: 'dashboard/src/AGENTSflow.Dashboard.Web/**,src/AGENTSflow.Dashboard.Web/**'
---

# Dashboard Web

- Build React views with Fluent UI v9 components, Fluent Design 2 tokens and the shared dashboard theme.
  Use compact, full-width layouts with flat surfaces, consistent spacing and simple separators. Avoid nested card borders.
- Preserve landmarks, logical keyboard order and visible focus. Label inputs and give icon-only controls
  accessible names. Pair state colors with meaningful text or labels.
- Exercise user-visible behavior in Vitest and Testing Library. Query by role and accessible name, stub
  API and SignalR boundaries, and verify loading, empty and error states when touched.
- Run the web test and production build commands in [AGENTS.md](../../AGENTS.md#net-and-web-commands).
