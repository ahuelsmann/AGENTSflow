# Maintainer Production-Stop ("Andon Cord") Quality Gate

Automated builds, unit tests, and telemetry gates catch technical regressions, but they cannot replace human judgment on holistic product quality, visual cohesion, or domain fit. When autonomous work drifts away from the target vision or reveals a systemic toolchain gap, **the human maintainer halting production is a first-class quality gate** — not an exception.

## Core Principle

> **Sometimes the human must pull the cord.** Continuing to iterate with an under-equipped toolchain or without clear craft standards compounds drift and wastes compute. Stopping early, diagnosing the systemic gap, and upgrading the engineering platform first is the fastest path to sustainable quality.

## Mandatory 4-Step Protocol

When a maintainer issues an explicit production stop (for example *"pause project"*, *"stop work until further notice"*, or an equivalent halt):

1. **Immediate Autonomous Freeze**
   - Halt all active builds, asset generation, preview pushes, and automated Kanban transitions for the paused workspace immediately.
   - Broadcast a `high`-priority pause notice on `SwarmBus` so every agent family respects the freeze without drift.
   - Terminate or stop any paid or remote compute sessions (such as GPU runtimes) associated with the paused work.

2. **Preserve Safe State (Zero Destructive Cleanup)**
   - Keep existing committed branches and artifacts intact so prior work remains auditable and recoverable.
   - Do not force-push, rebase, or delete unmerged worktrees without explicit maintainer approval.

3. **Systemic Root-Cause Retrospective**
   - Review the timeline of feedback and artifacts to separate **symptom** (e.g., an individual broken asset or layout) from **systemic cause** (e.g., missing authoring tools, absent domain craft skills, premature half-baked previews, or mid-wave scope creep).
   - Capture concrete platform upgrades (missing CLI tools, craft skills, objective verification gates, WIP limits) in the `AGENTSflow` masterplan rather than patching symptoms ad hoc.

4. **Explicit Re-Entry Gate**
   - Prove the upgraded toolchain and craft gates on a small, isolated reference pilot first (using real runtime evidence — never concept art or mockups as acceptance proof).
   - Resume the paused project **only** after an explicit maintainer `Go`.

## Related Governance

- [AGENTSflow Manifesto](../../manifest.md)
- [Creative & Cloud Toolbox Registry](../creative-and-cloud-toolbox.md)
- [AGENTSflow Changelog](../../CHANGELOG.md)
