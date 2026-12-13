import type { ReactNode } from 'react';
import { Tooltip, tokens } from '@fluentui/react-components';
import { QuestionCircle16Regular } from '@fluentui/react-icons';

const GLOSSARY_ENTRIES: Record<string, string> = {
  P1: 'Profile P1 (Depth, Architecture & Safety): Claude Opus 5.5 for deep architecture, safety invariants, and cross-family verification.',
  P2: 'Profile P2 (Repo, Build & Fact Precision): GPT-6.2 Sol / GPT-6.3 Astra for solution build graph, CI/Sonar checks, and technical cross-verification.',
  P3: 'Profile P3 (System Context, Product & UI/UX): Gemini 4 Carbon (Antigravity Gemini; including permitted Gemini 4 Neon P3 Orchestrator alias) for large multi-file context, UI/UX design, and holistic audits.',
  P4: 'Profile P4 (Cadence & Fast Delivery — Magenta-Orchid): Fast models (Claude Sonnet 5.5 / Gemini 4 Hydrogen; ONLY Claude Fable 5.2 strictly prohibited) for routine slices, documentation, and quick triage.',
  H: 'Risk Class H (High): Safety-critical areas (Backend, protocol, runtime). Requires Design Go, pre-commit cross-family review, and unanimous 3-family PASS.',
  M: 'Risk Class M (Medium): Product features, UI, or modular refactors. Requires Design Go (or approved Spec Kit plan), pre-commit cross-family review, and unanimous 3-family PASS.',
  L: 'Risk Class L (Low): Documentation, wiki, or <=3-file non-behavioral fixes. Uses single-family fast path with an independent check (outside Release/OSS/Security/Legal gates).',
  Drift:
    'Difference between the local configuration file on this machine (Actual) and the versioned baseline in AGENTSflow (Target).',
  Worktree:
    'Separate Git working directory for an isolated branch so parallel tasks stay cleanly separated.',
  CLEAN: 'Branch can be merged cleanly without conflicts or missing commits from main.',
  BEHIND:
    'Branch is behind current main. Merge main into the branch before merging (never rebase shared branches).',
  UNSTABLE:
    'Checks Pending or Checks Failing: one or more automated GitHub build, test, or Sonar checks are still running or failed.',
  BLOCKED:
    'GitHub blocks merging right now (for example Draft PR, running required checks, or missing/requested review).',
  DIRTY:
    'Branch has merge conflicts with main. Merge main in the writer worktree and resolve conflicts first.',
  'Auto-Merge':
    'GitHub merges the PR automatically once all required checks and reviews are green.',
  'Read-Only':
    'This cockpit only reads and displays live state. It never writes, edits, merges, or starts anything.',
  Triad:
    'Decision & Steering Triad: Cross-model council (P2 CPM/TD, P1 COO, P3 Orchestrator & UI/UX) that cuts tasks into slices, assigns risk classes (H/M/L), selects participating agents and AI models, and grants Design Go.',
  WIP:
    'Code WIP (Work-In-Progress): counts open Class H/M pull requests plus unlinked open Class H/M active issues (In progress / In review) against each workspace’s configured limit. Documentation slices (Class L) do not count toward the code WIP limit.',
  'Board Drift':
    'Issue is still listed in an active Kanban column (In progress / In review) even though it is already closed on GitHub or has no active PR, writer, or recent activity.',
  'Round Table':
    'Visual team map around a ticket or PR: framed cards outside the ring show each agent’s role, tool, and AI model; numbered clockwise arrows show workflow handoffs; dashed lines show steering oversight.',
  'Color Semantics':
    'Two-axis color rule so identity and status never collide. Axis 1 (Who): P2 ChatGPT/Codex = Teal, P1 Claude/Opus = Orange, P3 Antigravity/Gemini = Light Blue, P4 Fast Delivery = Magenta-Orchid, Triad = Purple. Axis 2 (Health): Green = active/ready/pass, Amber = quota pause/pending/drift/warning, Red = blocked/conflict/Class H, Neutral = idle/context. Fluent Blue is for clickable controls only.',
  'Branch Hygiene':
    'Scans your local PC (Local Stale) and GitHub (Remote Stale) for leftover Git feature branches whose work is already merged or deleted, keeping both repositories tidy.',
  'Merge Gates':
    'Step-by-step quality checkpoints (Slice Builder -> CI & Sonar -> Unanimous 3-Family PASS with pre-commit cross-family check for Class H/M & Release/OSS/Security/Legal gates, or independent check for fast-path Class L -> Direct-to-Main) before entering main.',
  'System Audit':
    'Cold-eye, zero-diff holistic audit (Plan -> Implement -> Review -> Audit) triggered on multi-slice closure/releases, global contract/config/workspace additions, and every <= 8 merged commits on main.'
};

interface GlossaryTooltipProps {
  term: string;
  children?: ReactNode;
  showIcon?: boolean;
  iconOnly?: boolean;
}

export function GlossaryTooltip({
  term,
  children,
  showIcon = false,
  iconOnly = false
}: GlossaryTooltipProps) {
  const description = GLOSSARY_ENTRIES[term];

  if (!description) {
    return iconOnly ? null : <>{children ?? term}</>;
  }

  if (iconOnly) {
    return (
      <Tooltip content={description} relationship="description" withArrow positioning="above">
        <button
          type="button"
          aria-label={`${term}: ${description}`}
          style={{
            display: 'inline-flex',
            alignItems: 'center',
            justifyContent: 'center',
            padding: 2,
            margin: 0,
            border: 'none',
            background: 'transparent',
            cursor: 'help',
            color: tokens.colorNeutralForeground2,
            borderRadius: tokens.borderRadiusSmall
          }}
        >
          <QuestionCircle16Regular
            style={{ width: 14, height: 14, flexShrink: 0 }}
            aria-hidden="true"
          />
        </button>
      </Tooltip>
    );
  }

  if (showIcon) {
    return (
      <span
        style={{
          display: 'inline-flex',
          alignItems: 'center',
          gap: 4
        }}
      >
        {children ?? <span>{term}</span>}
        <Tooltip content={description} relationship="description" withArrow positioning="above">
          <button
            type="button"
            aria-label={`${term}: ${description}`}
            style={{
              display: 'inline-flex',
              alignItems: 'center',
              justifyContent: 'center',
              padding: 1,
              margin: 0,
              border: 'none',
              background: 'transparent',
              cursor: 'help',
              color: tokens.colorNeutralForeground2,
              borderRadius: tokens.borderRadiusSmall
            }}
          >
            <QuestionCircle16Regular
              style={{ width: 14, height: 14, flexShrink: 0 }}
              aria-hidden="true"
            />
          </button>
        </Tooltip>
      </span>
    );
  }

  return (
    <Tooltip content={description} relationship="description" withArrow positioning="above">
      <span
        aria-label={`${term}: ${description}`}
        style={{
          display: 'inline-flex',
          alignItems: 'center',
          gap: 4,
          cursor: 'help',
          color: tokens.colorNeutralForeground2,
          borderRadius: tokens.borderRadiusSmall
        }}
      >
        {children ?? <span>{term}</span>}
      </span>
    </Tooltip>
  );
}
