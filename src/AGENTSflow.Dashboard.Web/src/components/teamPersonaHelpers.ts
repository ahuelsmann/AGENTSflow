import type { MonitorInfo, TeamPersonaInfo } from '../types/dashboard';

export function resolveMonitorSeatKey(monitor: MonitorInfo): string | null {
  const id = monitor.id.trim().toLowerCase();
  if (id === 'codex-monitor') return 'codex';
  if (id === 'claude-monitor') return 'claude';
  if (id === 'antigravity-monitor') return 'gemini';
  if (id === 'antigravity-opus-head') return null;

  const displayLower = monitor.displayName.toLowerCase();
  if (displayLower.includes('fallback')) {
    return null;
  }

  const toolLower = monitor.tool.toLowerCase();
  const modelLower = (monitor.model ?? '').toLowerCase();
  if (toolLower.includes('codex') || modelLower.includes('gpt')) return 'codex';
  if (toolLower.includes('claude') || modelLower.includes('claude')) return 'claude';
  if (toolLower.includes('antigravity') || modelLower.includes('gemini')) return 'gemini';
  return null;
}

export function findMasterPersona(
  monitor: MonitorInfo,
  teamPersonas?: readonly TeamPersonaInfo[] | null
): TeamPersonaInfo | null {
  if (!teamPersonas || teamPersonas.length === 0) {
    return null;
  }

  const seatKey = resolveMonitorSeatKey(monitor);
  const monitorId = monitor.id.trim().toLowerCase();

  for (const persona of teamPersonas) {
    if ((persona.kind ?? 'master').trim().toLowerCase() !== 'master') {
      continue;
    }

    const key = persona.seatKey.trim().toLowerCase();
    if (key === monitorId || (seatKey !== null && key === seatKey)) {
      return persona;
    }
  }

  return null;
}

export function getAdvisoryPersonas(
  teamPersonas?: readonly TeamPersonaInfo[] | null
): TeamPersonaInfo[] {
  if (!teamPersonas || teamPersonas.length === 0) {
    return [];
  }

  return teamPersonas.filter(
    (persona) => (persona.kind ?? '').trim().toLowerCase() === 'advisory'
  );
}

export function isSafeHttpsUrl(rawUrl?: string | null): boolean {
  if (!rawUrl || !rawUrl.trim()) {
    return false;
  }

  try {
    const parsed = new URL(rawUrl.trim());
    return parsed.protocol === 'https:' && parsed.hostname.length > 0 && !parsed.username && !parsed.password;
  } catch {
    return false;
  }
}
