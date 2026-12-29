import type { ReactNode } from 'react';
import { Tooltip, tokens } from '@fluentui/react-components';
import { QuestionCircle16Regular } from '@fluentui/react-icons';

const ARCHITECT_DESC =
  'Role Architect (Architecture, Security, Concurrency & Invariants): High-depth Frontier models across any of the 3 families (Anthropic affinity: Claude Opus 5.6; OpenAI: GPT-6.2 Sol; Google: Gemini 4 Neon) for architecture, safety invariants, and final verification.';
const SYSTEMS_DESC =
  'Role Systems (Build-Graph, Protocols, Specs, Migrations & Technical Integration): Frontier models across any of the 3 families (OpenAI default: GPT-6.2 Sol, plus GPT-6.3 Astra for 3D graphics/shaders/animation consultation; Anthropic: Claude Opus 5.6; Google: Gemini 4 Neon) for solution build graphs, CI/Sonar checks, and cross-verification.';
const CREATIVE_DESC =
  'Role Creative (UI/UX, Accessibility Gate, 3D/Visuals, User/Player Perspective & Holistic Audit): Frontier models across any of the 3 families (Google affinity: Gemini 4 Neon; Anthropic: Claude Opus 5.6; OpenAI: GPT-6.2 Sol) for large context, UI/UX design, and holistic audits.';
const BUILDER_DESC =
  'Role Builder (Fast, Efficient Slice Implementation, Tests & Routine): Workhorse models (Gemini 4 Hydrogen, Claude Sonnet 5.6; ONLY Claude Fable 5.2 strictly prohibited) for focused TDD slices and routine work — never gives final sign-off on Class M/H gates.';

const GLOSSARY_ENTRIES: Record<string, string> = {
  Architect: ARCHITECT_DESC,
  Systems: SYSTEMS_DESC,
  Creative: CREATIVE_DESC,
  Builder: BUILDER_DESC,
  P1: ARCHITECT_DESC,
  P2: SYSTEMS_DESC,
  P3: CREATIVE_DESC,
  P4: BUILDER_DESC,
  H: 'Risk Class H (High): Safety-critical areas (Backend, protocol, runtime). Requires Design Go, pre-commit cross-family review, and PASS from all eligible non-writing Frontier families.',
  M: 'Risk Class M (Medium): Product features, UI, or modular refactors. Requires Design Go (or approved Spec Kit plan), pre-commit cross-family review, and PASS from all eligible non-writing Frontier families.',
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
    'Decision & Steering Triad: Cross-model council (Systems, Architect, Creative across OpenAI, Anthropic, and Google) that cuts tasks into slices, assigns risk classes (H/M/L), staffs roles flexibly by affinity + quota posture, and grants Design Go.',
  WIP:
    'Code WIP (Work-In-Progress): counts open Class H/M pull requests plus unlinked open Class H/M active issues (In progress / In review) against each workspace’s configured limit. Documentation slices (Class L) do not count toward the code WIP limit.',
  'Board Drift':
    'Issue is still listed in an active Kanban column (In progress / In review) even though it is already closed on GitHub or has no active PR, writer, or recent activity.',
  'Round Table':
    'Visual team map around a ticket or PR: framed cards outside the ring show each agent’s role, tool, and AI model; numbered clockwise arrows show workflow handoffs; dashed lines show steering oversight.',
  'Color Semantics':
    'Two-axis color rule so identity and status never collide. Axis 1 (Who): Systems/Codex = Teal, Architect/Claude = Orange, Creative/Gemini = Light Blue, Builder Fast Delivery = Magenta-Orchid, Triad = Purple. Axis 2 (Health): Green = active/ready/pass, Amber = quota pause/pending/drift/warning, Red = blocked/conflict/Class H, Neutral = idle/context. Fluent Blue is for clickable controls only.',
  'Branch Hygiene':
    'Scans your local PC (Local Stale) and GitHub (Remote Stale) for leftover Git feature branches whose work is already merged or deleted, keeping both repositories tidy.',
  'Merge Gates':
    'Step-by-step quality checkpoints (Slice Builder -> CI & Sonar -> PASS from every eligible non-writing Frontier family where the model family that wrote any part of the change never gives its final verdict -> Direct-to-Main) before entering main.',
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
