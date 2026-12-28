import { BORDER_ALPHA, TINT_ALPHA } from './mobaFluentTheme';

export const PERSONA_ACCENT_KEYS = [
  'crimson',
  'indigo',
  'violet',
  'teal',
  'amber',
  'emerald',
  'sky',
  'cyan',
  'orange',
  'blue'
] as const;

export type PersonaAccentKey = (typeof PERSONA_ACCENT_KEYS)[number];

export interface PersonaAccentTokens {
  topBorder: string;
  badgeBg: string;
  badgeFg: string;
  badgeBorder: string;
}

function hexToRgba(hex: string, alpha: number): string {
  const h = hex.replace('#', '');
  const r = parseInt(h.slice(0, 2), 16);
  const g = parseInt(h.slice(2, 4), 16);
  const b = parseInt(h.slice(4, 6), 16);
  return `rgba(${r}, ${g}, ${b}, ${alpha})`;
}

function makeAccent(fg: string): PersonaAccentTokens {
  return {
    topBorder: fg,
    badgeFg: fg,
    badgeBg: hexToRgba(fg, TINT_ALPHA),
    badgeBorder: hexToRgba(fg, BORDER_ALPHA)
  };
}

/**
 * Accessible Light-mode persona accents.
 * Every token meets WCAG AA text contrast (>= 4.5:1) for badgeFg on badgeBg over all Light surfaces,
 * and >= 3.0:1 UI contrast for topBorder against all Light surfaces.
 */
export const LIGHT_PERSONA_ACCENTS: Record<PersonaAccentKey, PersonaAccentTokens> = {
  crimson: makeAccent('#B10E1C'),
  indigo: makeAccent('#3F3FA8'),
  violet: makeAccent('#6B3FA0'),
  teal: makeAccent('#00695C'),
  amber: makeAccent('#7F5200'),
  emerald: makeAccent('#0C6938'),
  sky: makeAccent('#035E8C'),
  cyan: makeAccent('#006478'),
  orange: makeAccent('#9C3C07'),
  blue: makeAccent('#0A5AAA')
};

/**
 * Accessible Dark-mode persona accents.
 * Every token meets WCAG AA text contrast (>= 4.5:1) for badgeFg on badgeBg over all Dark surfaces,
 * and >= 3.0:1 UI contrast for topBorder against all Dark surfaces.
 */
export const DARK_PERSONA_ACCENTS: Record<PersonaAccentKey, PersonaAccentTokens> = {
  crimson: makeAccent('#FF7F8B'),
  indigo: makeAccent('#9BA5FF'),
  violet: makeAccent('#BA95FF'),
  teal: makeAccent('#2DD4C0'),
  amber: makeAccent('#FFCB3D'),
  emerald: makeAccent('#4ADE80'),
  sky: makeAccent('#5CC8FF'),
  cyan: makeAccent('#38D9E8'),
  orange: makeAccent('#FF9A52'),
  blue: makeAccent('#62B8FF')
};

const VALID_ACCENT_SET = new Set<string>(PERSONA_ACCENT_KEYS);

const CATEGORY_FALLBACK_ACCENTS: Record<string, PersonaAccentKey> = {
  governance: 'indigo',
  'game design': 'violet',
  engineering: 'teal',
  advisory: 'violet'
};

export function normalizePersonaAccentKey(
  rawAccent: string | null | undefined,
  categoryFallback?: string | null
): PersonaAccentKey {
  const normalized = rawAccent?.trim().toLowerCase();
  if (normalized && VALID_ACCENT_SET.has(normalized)) {
    return normalized as PersonaAccentKey;
  }

  const categoryKey = categoryFallback?.trim().toLowerCase() ?? '';
  return CATEGORY_FALLBACK_ACCENTS[categoryKey] ?? 'blue';
}

export function getPersonaAccentTokens(key: PersonaAccentKey, isDark: boolean): PersonaAccentTokens {
  return isDark ? DARK_PERSONA_ACCENTS[key] : LIGHT_PERSONA_ACCENTS[key];
}

export function resolvePersonaAccent(
  rawAccent: string | null | undefined,
  categoryFallback: string | null | undefined,
  isDark: boolean
): { key: PersonaAccentKey; tokens: PersonaAccentTokens } {
  const key = normalizePersonaAccentKey(rawAccent, categoryFallback);
  return {
    key,
    tokens: getPersonaAccentTokens(key, isDark)
  };
}
