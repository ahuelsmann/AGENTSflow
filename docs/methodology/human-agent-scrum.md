# Human-Agent Micro-Scrum (Tailored Agility)

Traditional textbook Scrum was designed for two-week, human-only sprints with daily standup meetings and story-point estimation. In a **Human + Multi-Agent Swarm** workflow, two-week cycles are too slow, while unpaced continuous autonomy risks scope creep, premature half-baked previews, and visual or architectural drift.

**Human-Agent Micro-Scrum** keeps Scrum's core empirical loop — *transparency, inspection, and adaptation* — while stripping away human-only ceremony overhead and replacing it with deterministic agent tooling and clear human checkpoints.

---

## 1. Roles

| Role | Owner | Primary Responsibility |
| :--- | :--- | :--- |
| **Product Owner** | **Human Maintainer** | Owns product vision, domain taste, sprint goal prioritization, backlog order, Sprint Review acceptance, and the **Andon Cord** ([Maintainer Production-Stop Quality Gate](../quality-gates/human-production-stop-gate.md)). |
| **Scrum Master / Flow Steward** | **Orchestrator + `AGENTSflow`** | Protects sprint focus (`WIP <= 2`), routes mid-sprint ideas to the **Idea Backlog (`bus_ideas`)** instead of allowing scope creep, closes systemic toolchain or skill gaps, and enforces hygiene & handoff discipline. |
| **Cross-Functional Team** | **Multi-Model Swarm** (`Architect`, `Systems`, `Creative`, `Builder` + On-Demand Specialists) | Delivers small, verified vertical slices in isolated Git worktrees with mandatory **Cross-Family Review** and **Evidence Gates** before presenting any increment to the human. |

---

## 2. Cadence (Micro-Sprints, Zero Standup Overhead)

- **Sprint Horizon:** A **Micro-Sprint** targets **one clear goal** (1–3 well-scoped vertical slices), typically completed in **a few hours to one day** rather than two weeks.
- **No Daily Standup Meetings:** Live status, active locks, review claims, and handoffs are continuously visible asynchronously in the **AGENTSflow Dashboard** and **SwarmBus**.

---

## 3. The Four Lightweight Ceremonies

### 1) Micro-Sprint Planning (5 Minutes with the Human)
- Agree on **one Sprint Goal** and **1–3 concrete issues/slices**.
- Define the explicit **Definition of Done (DoD)** up front, including the required runtime evidence type (e.g., real in-engine renders/clips, deterministic replay test with zero outbound calls, or WCAG contrast verification).
- **Backlog Protection:** New ideas that spark mid-sprint are welcomed and immediately captured in the **Idea Parking Lot (`bus_ideas`) / Product Backlog** — they never derail an active slice.

### 2) Autonomous Focus Execution (Swarm)
- Work strictly in isolated Git worktrees with disjoint `SwarmBus` path locks and `WIP <= 2` active slices per project.
- **No Half-Baked Previews:** Intermediate or unverified outputs stay internal until every technical and craft gate passes:
  - Release build `0 errors / 0 warnings` and all automated tests green
  - Independent **Cross-Family Review** (`PASS`)
  - Domain evidence & internal Cold-Eye rubric (`>= 4/5` on every axis, **never** AI concept art as acceptance proof)

### 3) Evidence-Backed Sprint Review (Demo & Decision)
- Present **only finished, verified increments** backed by concrete runtime artifacts (in-engine renders/videos, live app captures, deterministic test/benchmark manifests) and 1-click PR links.
- The human Product Owner inspects the real increment and makes one of three clear calls:
  - **Accept** (merge and advance to the next Micro-Sprint)
  - **Adjust** (queue a clean follow-up slice in the backlog)
  - **Pull the Andon Cord** (halt production immediately per the [Maintainer Production-Stop Quality Gate](../quality-gates/human-production-stop-gate.md))

### 4) 3-Line Mini-Retrospective (Continuous Platform Upgrade)
After every completed Micro-Sprint — or immediately after a Production Stop — capture three concise answers:
1. **What worked well?** (keep and repeat)
2. **What was missing in the workshop?** (missing CLI tool, craft skill, validator, or rubric)
3. **Which single platform upgrade lands in `AGENTSflow` right now?** (upgrade the toolbox, skill set, or quality gate before starting the next sprint)

---

## Related Governance

- [AGENTSflow Manifesto](../../manifest.md)
- [Maintainer Production-Stop ("Andon Cord") Quality Gate](../quality-gates/human-production-stop-gate.md)
- [Creative & Cloud Toolbox Registry](../creative-and-cloud-toolbox.md)
- [Delivery Workflow](../delivery-workflow.md)
