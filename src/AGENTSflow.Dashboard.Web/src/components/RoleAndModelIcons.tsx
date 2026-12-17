import type { ReactNode } from 'react';
import { tokens } from '@fluentui/react-components';
import {
  Beaker16Regular,
  Book16Regular,
  Bot16Regular,
  Braces16Regular,
  BrainCircuit20Regular,
  Briefcase16Regular,
  Color16Regular,
  DocumentBulletList16Regular,
  Edit16Regular,
  Flash12Regular,
  Flash16Regular,
  Globe16Regular,
  HatGraduation16Regular,
  PeopleTeam16Regular,
  Person16Regular,
  PersonSupport16Regular,
  Scales16Regular,
  ShieldCheckmark16Regular,
  Sparkle16Regular,
  WindowConsole20Regular,
  Wrench16Regular
} from '@fluentui/react-icons';
import { IDENTITY_TONES, getToneStyles, type AccentTone } from '../theme/mobaFluentTheme';

export interface ResolvedVisual {
  icon: ReactNode;
  tone: AccentTone;
}

/**
 * Tool family -> Axis-1 identity tone (WHO):
 * ChatGPT/Codex = teal · Claude = orange · Antigravity/Gemini = blue · anything else = neutral.
 */
export function resolveToolTone(tool: string | null | undefined): AccentTone {
  const normalized = (tool ?? '').trim().toLowerCase();

  if (/chatgpt|\bgpt|codex|openai/.test(normalized)) {
    return IDENTITY_TONES.systems;
  }
  if (/claude|anthropic|opus|sonnet|haiku|fable/.test(normalized)) {
    return IDENTITY_TONES.architect;
  }
  if (/antigravity|gemini|google/.test(normalized)) {
    return IDENTITY_TONES.creative;
  }

  return 'neutral';
}

export function normalizeRoleProfile(profile: string | null | undefined): string {
  const trimmed = (profile ?? '').trim();
  switch (trimmed.toUpperCase()) {
    case 'P1':
    case 'ARCHITECT':
      return 'Architect';
    case 'P2':
    case 'SYSTEMS':
      return 'Systems';
    case 'P3':
    case 'CREATIVE':
      return 'Creative';
    case 'P4':
    case 'BUILDER':
      return 'Builder';
    default:
      return trimmed;
  }
}

// `sol` must be a whole token (gpt-6.2-sol, "Sol"), never part of words like console/resolver.
const SOL_TOKEN = /(?:^|[\s\-_/])sol(?:$|[\s\-_/0-9.])/i;

export function resolveModelVisual(model: string | null | undefined): ResolvedVisual {
  const normalized = (model ?? '').trim().toLowerCase();

  // Claude family color ladder: Opus = red, Sonnet = orange, Haiku = gold/yellow.
  if (normalized.includes('opus')) {
    return {
      icon: <BrainCircuit20Regular style={{ width: 16, height: 16 }} aria-hidden="true" />,
      tone: 'red'
    };
  }
  if (normalized.includes('sonnet') || normalized.includes('fable')) {
    return { icon: <Flash16Regular aria-hidden="true" />, tone: 'orange' };
  }
  if (normalized.includes('haiku')) {
    return { icon: <Flash16Regular aria-hidden="true" />, tone: 'gold' };
  }
  // Gemini Hydrogen: blue-green (teal) instead of magenta.
  if (normalized.includes('hydrogen')) {
    return { icon: <Flash16Regular aria-hidden="true" />, tone: 'teal' };
  }
  if (normalized.includes('claude')) {
    return {
      icon: <BrainCircuit20Regular style={{ width: 16, height: 16 }} aria-hidden="true" />,
      tone: IDENTITY_TONES.architect
    };
  }
  if (
    normalized.includes('gpt') ||
    normalized.includes('astra') ||
    normalized.includes('codex') ||
    SOL_TOKEN.test(normalized)
  ) {
    return { icon: <Braces16Regular aria-hidden="true" />, tone: IDENTITY_TONES.systems };
  }
  if (normalized.includes('orchestrator') || normalized.includes('neon')) {
    return { icon: <Beaker16Regular aria-hidden="true" />, tone: IDENTITY_TONES.creative };
  }
  if (
    normalized.includes('argon') ||
    normalized.includes('carbon') ||
    normalized.includes('gemini') ||
    normalized.includes('antigravity')
  ) {
    return { icon: <Sparkle16Regular aria-hidden="true" />, tone: IDENTITY_TONES.creative };
  }

  return { icon: <Bot16Regular aria-hidden="true" />, tone: 'neutral' };
}

/**
 * Role tones: only the standing Triad council seats carry an identity tone
 * (Triad = purple, COO = orange, TD & CPM = teal, Creative Strategy = blue).
 * Multi-model Smart 4+4 roles and task-dynamic roles stay neutral — never red/gold/green —
 * and may be tinted by the participant's known identity via RoleBadge `identityTone`.
 */
export function resolveRoleVisual(role: string | null | undefined): ResolvedVisual {
  const normalized = (role ?? '').trim().toLowerCase().replace(/[-_]+/g, ' ');

  if (normalized.includes('triad') || normalized.includes('council')) {
    return { icon: <PeopleTeam16Regular aria-hidden="true" />, tone: IDENTITY_TONES.triad };
  }
  if (normalized.includes('cross family') || normalized.includes('verifier')) {
    return { icon: <ShieldCheckmark16Regular aria-hidden="true" />, tone: 'neutral' };
  }
  if (normalized.includes('security auditor') || normalized.includes('system auditor')) {
    return { icon: <ShieldCheckmark16Regular aria-hidden="true" />, tone: 'neutral' };
  }
  if (normalized.includes('legal')) {
    return { icon: <Scales16Regular aria-hidden="true" />, tone: 'neutral' };
  }
  if (normalized.includes('orchestrator')) {
    return { icon: <PeopleTeam16Regular aria-hidden="true" />, tone: 'neutral' };
  }
  if (normalized.includes('slice builder')) {
    return {
      icon: <WindowConsole20Regular style={{ width: 16, height: 16 }} aria-hidden="true" />,
      tone: 'neutral'
    };
  }
  if (normalized.includes('technical writer')) {
    return { icon: <Book16Regular aria-hidden="true" />, tone: 'neutral' };
  }
  if (/\bcoo\b/.test(normalized) || normalized.includes('chief operating')) {
    return { icon: <Briefcase16Regular aria-hidden="true" />, tone: IDENTITY_TONES.architect };
  }
  if (
    normalized.includes('technical director') ||
    /\bcpm\b/.test(normalized) ||
    normalized.includes('td/cpm') ||
    normalized.includes('project manager')
  ) {
    return { icon: <Wrench16Regular aria-hidden="true" />, tone: IDENTITY_TONES.systems };
  }
  if (normalized.includes('ai strategy')) {
    return { icon: <Beaker16Regular aria-hidden="true" />, tone: IDENTITY_TONES.creative };
  }
  if (
    normalized.includes('ui/ux') ||
    normalized.includes('ui ux') ||
    normalized.includes('product experience')
  ) {
    return { icon: <Color16Regular aria-hidden="true" />, tone: 'neutral' };
  }
  if (
    normalized.includes('mobanews') ||
    normalized.includes('docs') ||
    normalized.includes('editorial') ||
    normalized.includes('documentation')
  ) {
    return { icon: <Book16Regular aria-hidden="true" />, tone: 'neutral' };
  }
  if (normalized.includes('final review')) {
    return { icon: <Scales16Regular aria-hidden="true" />, tone: 'neutral' };
  }
  if (normalized.includes('companion') || normalized.includes('auto review')) {
    return { icon: <Edit16Regular aria-hidden="true" />, tone: 'neutral' };
  }
  if (normalized.includes('writer') || normalized.includes('senior developer')) {
    return {
      icon: <WindowConsole20Regular style={{ width: 16, height: 16 }} aria-hidden="true" />,
      tone: 'neutral'
    };
  }
  if (normalized.includes('architect')) {
    return { icon: <HatGraduation16Regular aria-hidden="true" />, tone: 'neutral' };
  }
  if (normalized.includes('executive assistant')) {
    return { icon: <PersonSupport16Regular aria-hidden="true" />, tone: 'neutral' };
  }
  if (normalized.includes('domain lead')) {
    return { icon: <Globe16Regular aria-hidden="true" />, tone: 'neutral' };
  }
  if (normalized.includes('human') || normalized.includes('maintainer')) {
    return { icon: <Person16Regular aria-hidden="true" />, tone: 'neutral' };
  }
  if (normalized.includes('rule')) {
    return { icon: <DocumentBulletList16Regular aria-hidden="true" />, tone: 'neutral' };
  }

  return { icon: <Bot16Regular aria-hidden="true" />, tone: 'neutral' };
}

export function resolveProfileTone(profile: string | null | undefined): AccentTone {
  switch (normalizeRoleProfile(profile).toUpperCase()) {
    case 'ARCHITECT':
      return IDENTITY_TONES.architect;
    case 'SYSTEMS':
      return IDENTITY_TONES.systems;
    case 'CREATIVE':
      return IDENTITY_TONES.creative;
    case 'BUILDER':
      return IDENTITY_TONES.builder;
    default:
      return 'neutral';
  }
}

interface IconGlyphBoxProps {
  icon: ReactNode;
  tone: AccentTone;
  isDark: boolean;
  size?: 'sm' | 'md';
}

export function IconGlyphBox({ icon, tone, isDark, size = 'md' }: IconGlyphBoxProps) {
  const styles = getToneStyles(tone, isDark);
  const px = size === 'sm' ? 20 : 24;

  return (
    <span
      aria-hidden="true"
      style={{
        display: 'inline-flex',
        alignItems: 'center',
        justifyContent: 'center',
        width: px,
        height: px,
        borderRadius: tokens.borderRadiusMedium,
        backgroundColor: styles.bg,
        border: `1px solid ${styles.border}`,
        color: styles.fg,
        flexShrink: 0,
        lineHeight: 0
      }}
    >
      {icon}
    </span>
  );
}

interface RoleBadgeProps {
  role: string;
  isDark: boolean;
  label?: string;
  compact?: boolean;
  /** Optional Axis-1 identity (e.g. resolveProfileTone/resolveToolTone) applied only to neutral task roles. */
  identityTone?: AccentTone;
}

export function RoleBadge({ role, isDark, label, compact = false, identityTone }: RoleBadgeProps) {
  const resolved = resolveRoleVisual(role);
  const visual: ResolvedVisual =
    resolved.tone === 'neutral' && identityTone && identityTone !== 'neutral'
      ? { icon: resolved.icon, tone: identityTone }
      : resolved;
  const styles = getToneStyles(visual.tone, isDark);
  const text = label ?? role;

  if (compact) {
    return (
      <span
        style={{
          display: 'inline-flex',
          alignItems: 'flex-start',
          gap: 6,
          fontSize: tokens.fontSizeBase200,
          fontWeight: tokens.fontWeightSemibold,
          lineHeight: '20px',
          color: tokens.colorNeutralForeground1
        }}
      >
        <IconGlyphBox icon={visual.icon} tone={visual.tone} isDark={isDark} size="sm" />
        <span>{text}</span>
      </span>
    );
  }

  return (
    <span
      style={{
        display: 'inline-flex',
        alignItems: 'center',
        gap: 6,
        padding: '2px 8px 2px 3px',
        borderRadius: tokens.borderRadiusCircular,
        backgroundColor: styles.bg,
        border: `1px solid ${styles.border}`,
        color: styles.fg,
        fontSize: tokens.fontSizeBase200,
        fontWeight: tokens.fontWeightSemibold,
        lineHeight: '18px'
      }}
    >
      <span
        aria-hidden="true"
        style={{
          display: 'inline-flex',
          alignItems: 'center',
          justifyContent: 'center',
          width: 20,
          height: 20,
          borderRadius: tokens.borderRadiusCircular,
          backgroundColor: tokens.colorNeutralBackground1,
          border: `1px solid ${styles.border}`,
          color: styles.fg,
          flexShrink: 0,
          lineHeight: 0
        }}
      >
        {visual.icon}
      </span>
      <span style={{ color: tokens.colorNeutralForeground1 }}>{text}</span>
    </span>
  );
}

interface ModelBadgeProps {
  model?: string | null;
  isDark: boolean;
  toolPrefix?: string | null;
  mono?: boolean;
  wrap?: boolean;
  identityTone?: AccentTone;
  ghosted?: boolean;
}

function resolveIdentityFallbackIcon(tone: AccentTone): ReactNode {
  switch (tone) {
    case IDENTITY_TONES.architect:
      return <BrainCircuit20Regular style={{ width: 16, height: 16 }} aria-hidden="true" />;
    case IDENTITY_TONES.systems:
      return <Braces16Regular aria-hidden="true" />;
    case IDENTITY_TONES.creative:
      return <Sparkle16Regular aria-hidden="true" />;
    case IDENTITY_TONES.builder:
      return <Flash16Regular aria-hidden="true" />;
    default:
      return <Bot16Regular aria-hidden="true" />;
  }
}

export function ModelBadge({
  model,
  isDark,
  toolPrefix,
  mono = true,
  wrap = false,
  identityTone,
  ghosted
}: ModelBadgeProps) {
  const displayModel = model && model.trim().length > 0 ? model : 'not detected';
  const isPlaceholderModel = /^<?synthetic>?$|^not detected$|^unknown$/i.test(displayModel.trim());
  const resolved = resolveModelVisual(displayModel);
  const visual: ResolvedVisual =
    resolved.tone === 'neutral' && identityTone && identityTone !== 'neutral'
      ? { icon: resolveIdentityFallbackIcon(identityTone), tone: identityTone }
      : resolved;
  const styles = getToneStyles(visual.tone, isDark);
  const isGhosted = ghosted ?? isPlaceholderModel;

  return (
    <span
      className={mono ? 'mono' : undefined}
      style={{
        display: 'inline-flex',
        alignItems: wrap ? 'flex-start' : 'center',
        gap: 6,
        padding: wrap ? '4px 8px' : '3px 8px',
        borderRadius: tokens.borderRadiusMedium,
        backgroundColor: styles.bg,
        border: `1px solid ${styles.border}`,
        color: tokens.colorNeutralForeground1,
        fontSize: tokens.fontSizeBase200,
        fontWeight: tokens.fontWeightMedium,
        lineHeight: wrap ? '18px' : undefined,
        maxWidth: '100%',
        opacity: isGhosted ? 0.52 : 1
      }}
    >
      <span
        aria-hidden="true"
        style={{
          display: 'inline-flex',
          alignItems: 'center',
          color: styles.fg,
          flexShrink: 0,
          lineHeight: 0,
          marginTop: wrap ? 1 : 0
        }}
      >
        {visual.icon}
      </span>
      <span
        style={
          wrap
            ? { whiteSpace: 'normal', wordBreak: 'break-word' }
            : { overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' }
        }
      >
        {toolPrefix ? `${toolPrefix} · ${displayModel}` : displayModel}
      </span>
    </span>
  );
}

interface ProfileBadgeProps {
  profile: string;
  isDark: boolean;
}

export function ProfileBadge({ profile, isDark }: ProfileBadgeProps) {
  const canonical = normalizeRoleProfile(profile);
  const tone = resolveProfileTone(canonical);
  const styles = getToneStyles(tone, isDark);

  return (
    <span
      className="tabular"
      style={{
        display: 'inline-flex',
        alignItems: 'center',
        justifyContent: 'center',
        padding: '1px 7px',
        borderRadius: tokens.borderRadiusCircular,
        backgroundColor: styles.bg,
        border: `1px solid ${styles.border}`,
        color: styles.fg,
        fontSize: tokens.fontSizeBase200,
        fontWeight: tokens.fontWeightSemibold,
        lineHeight: '18px'
      }}
    >
      {canonical.toUpperCase() === 'BUILDER' && (
        <Flash12Regular aria-hidden="true" style={{ marginRight: 2 }} />
      )}
      {canonical}
    </span>
  );
}
