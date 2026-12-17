import type { TaskParticipantInfo } from '../types/dashboard';

export function isSafeHttpUrl(url?: string | null): boolean {
  if (!url) {
    return false;
  }

  return /^https?:\/\//i.test(url.trim());
}

const PREFIX_PROHIBITION_REGEX =
  /(?:\b(?:do\s+not(?:\s+(?:use|select|pick|choose|allow|permit|enable|run))?|don't(?:\s+(?:use|select|pick|choose|allow|permit|enable|run))?|must\s+not\s+(?:use|select|pick|choose|allow|permit|enable|run)|should\s+not\s+(?:use|select|pick|choose|allow|permit|enable|run)|shouldn't\s+(?:use|select|pick|choose|allow|permit|enable|run)|never\s+(?:use|select|pick|choose|allow|permit|enable|run)|avoid)\b|\b(?:prohibited|banned|forbidden|disallowed)\b(?:\s+(?!writer\b|active\b|allowed\b|preferred\b)[a-z][a-z\-/]*){0,3}\s*[:\-\u2013\u2014])/gi;
const POSITIVE_OVERRIDE_REGEX = /\b(?:writer|active|allowed|preferred|use|prefer|instead)\b/i;
const PARENTHETICAL_OVERRIDE_REGEX =
  /\b(?:(?:writer|active|allowed|preferred)\s*:|use|prefer|instead|(?:is|are)\s+(?:active|allowed|preferred))\b/i;
const NEGATION_PREFIX_REGEX = /\b(?:not|never|no\s+longer|isn't|aren't|wasn't|weren't)\s*$/i;
const NEGATABLE_PROHIBITION_WORD_REGEX = /^(?:prohibited|banned|forbidden|disallowed)$/i;
const COMMA_CONTINUATION_REGEX =
  /^\s*[`*]*\s*(?:which|strictly|is|are|must\s+not|should\s+not|shouldn't|never|do\s+not(?:\s+use)?|don't(?:\s+use)?|avoid|prohibited|banned|forbidden|disallowed|(?:not|no\s+longer)\s+(?:allowed|permitted))\b/i;
const COMMA_ASIDE_REGEX =
  /^\s*(?:although|though|even\s+though|while|however|nonetheless|admittedly|unfortunately|deprecated|legacy|formerly|despite|in\s+spite\s+of|regardless\s+of|notwithstanding)\b[^,.;:|()[\]\r\n]{0,60},/i;
const COORDINATED_LIST_AND_OR_REGEX =
  /\b(?:and|or)\b(?=[^.;:|()[\]\r\n]*\b(?:prohibited|banned|forbidden|must\s+not|should\s+not|shouldn't|never|do\s+not(?:\s+use)?|don't(?:\s+use)?|avoid|disallowed|(?:not|no\s+longer)\s+(?:allowed|permitted))\b)/i;
const DISALLOWED_LIST_ITEM_TOKEN_REGEX =
  /[:;()[\]]|\b(?:is|are|was|were|be|use|uses|prefer|prefers|writer|active|allowed|preferred|whereas|while|but)\b/i;
const CONTRAST_CONJUNCTION_REGEX = /\b(?:whereas|while|although|though|but|unless|except)\b/i;
const POSTFIX_PROHIBITION_REGEX =
  /\b(?:prohibited|banned|forbidden|must\s+not|should\s+not|shouldn't|never|do\s+not(?:\s+(?:use|select|pick|choose|allow|permit|enable|run))?|don't(?:\s+(?:use|select|pick|choose|allow|permit|enable|run))?|avoid|disallowed|(?:not|no\s+longer)\s+(?:allowed|permitted))\b/gi;

function findModelClauseBounds(
  text: string,
  matchIndex: number,
  matchLength: number
): [number, number, number, number] {
  let left = matchIndex;
  let right = matchIndex + matchLength;

  while (true) {
    let probeLeft = left - 1;
    while (probeLeft >= 0 && /[\s`*]/.test(text[probeLeft])) {
      probeLeft -= 1;
    }

    let probeRight = right;
    while (probeRight < text.length && /[\s`*]/.test(text[probeRight])) {
      probeRight += 1;
    }

    if (
      probeLeft >= 0 &&
      probeRight < text.length &&
      ((text[probeLeft] === '(' && text[probeRight] === ')') ||
        (text[probeLeft] === '[' && text[probeRight] === ']'))
    ) {
      left = probeLeft;
      right = probeRight + 1;
      continue;
    }

    break;
  }

  let start = 0;
  for (let i = left - 1; i >= 0; i -= 1) {
    const ch = text[i];
    if (
      ch === ';' ||
      ch === '|' ||
      ch === '\r' ||
      ch === '\n' ||
      ch === '(' ||
      ch === '[' ||
      (ch === '.' && (i + 1 >= text.length || /\s/.test(text[i + 1])))
    ) {
      start = i + 1;
      break;
    }
  }

  let end = text.length;
  let depth = 0;
  for (let i = right; i < text.length; i += 1) {
    const ch = text[i];
    if (ch === '(' || ch === '[') {
      depth += 1;
      continue;
    }

    if (ch === ')' || ch === ']') {
      if (depth > 0) {
        depth -= 1;
        continue;
      }

      end = i;
      break;
    }

    if (
      depth === 0 &&
      (ch === ';' ||
        ch === '|' ||
        ch === '\r' ||
        ch === '\n' ||
        (ch === '.' && (i + 1 >= text.length || /\s/.test(text[i + 1]))))
    ) {
      end = i;
      break;
    }
  }

  return [start, end, left, right];
}

const NEGATION_PREFIX_WORD_REGEX = /^(?:prohibited|banned|forbidden|disallowed)\b/i;

function hasPrefixProhibition(before: string): boolean {
  PREFIX_PROHIBITION_REGEX.lastIndex = 0;
  const matches: RegExpExecArray[] = [];
  let current: RegExpExecArray | null = PREFIX_PROHIBITION_REGEX.exec(before);
  while (current !== null) {
    matches.push(current);
    current = PREFIX_PROHIBITION_REGEX.exec(before);
  }

  for (let i = matches.length - 1; i >= 0; i -= 1) {
    const match = matches[i];
    if (
      NEGATION_PREFIX_WORD_REGEX.test(match[0]) &&
      NEGATION_PREFIX_REGEX.test(before.slice(0, match.index))
    ) {
      continue;
    }

    const tail = before.slice(match.index + match[0].length);
    return !POSITIVE_OVERRIDE_REGEX.test(tail);
  }

  return false;
}

function findOuterClauseStart(text: string, openParenIndex: number): number {
  for (let i = openParenIndex - 1; i >= 0; i -= 1) {
    const ch = text[i];
    if (
      ch === ';' ||
      ch === '|' ||
      ch === '\r' ||
      ch === '\n' ||
      ch === '(' ||
      ch === '[' ||
      (ch === '.' && (i + 1 >= text.length || /\s/.test(text[i + 1])))
    ) {
      return i + 1;
    }
  }

  return 0;
}

function hasParentheticalSiblingProhibition(before: string): boolean {
  let segment = before;
  const contrastGlobal = new RegExp(CONTRAST_CONJUNCTION_REGEX.source, 'gi');
  let contrastMatch: RegExpExecArray | null = contrastGlobal.exec(segment);
  let lastContrastEnd = 0;
  while (contrastMatch !== null) {
    lastContrastEnd = contrastMatch.index + contrastMatch[0].length;
    contrastMatch = contrastGlobal.exec(segment);
  }
  if (lastContrastEnd > 0) {
    segment = segment.slice(lastContrastEnd);
  }

  POSTFIX_PROHIBITION_REGEX.lastIndex = 0;
  let lastActiveMatch: RegExpExecArray | null = null;
  let match: RegExpExecArray | null = POSTFIX_PROHIBITION_REGEX.exec(segment);
  while (match !== null) {
    if (
      NEGATABLE_PROHIBITION_WORD_REGEX.test(match[0]) &&
      NEGATION_PREFIX_REGEX.test(segment.slice(0, match.index))
    ) {
      match = POSTFIX_PROHIBITION_REGEX.exec(segment);
      continue;
    }

    lastActiveMatch = match;
    match = POSTFIX_PROHIBITION_REGEX.exec(segment);
  }

  if (!lastActiveMatch) {
    return false;
  }

  const tail = segment.slice(lastActiveMatch.index + lastActiveMatch[0].length);
  return !PARENTHETICAL_OVERRIDE_REGEX.test(tail);
}

function hasEnclosingParentheticalPrefixProhibition(text: string, clauseStart: number): boolean {
  let probeStart = clauseStart;
  while (probeStart > 0 && (text[probeStart - 1] === '(' || text[probeStart - 1] === '[')) {
    const outerBoundary = findOuterClauseStart(text, probeStart - 1);
    const outerBefore = text.slice(outerBoundary, probeStart - 1);
    if (hasPrefixProhibition(outerBefore)) {
      return true;
    }

    if (POSITIVE_OVERRIDE_REGEX.test(outerBefore)) {
      return false;
    }

    probeStart = outerBoundary;
  }

  return false;
}

function hasPostfixProhibition(after: string): boolean {
  POSTFIX_PROHIBITION_REGEX.lastIndex = 0;
  let match: RegExpExecArray | null = POSTFIX_PROHIBITION_REGEX.exec(after);
  while (match !== null) {
    if (
      NEGATABLE_PROHIBITION_WORD_REGEX.test(match[0]) &&
      NEGATION_PREFIX_REGEX.test(after.slice(0, match.index))
    ) {
      match = POSTFIX_PROHIBITION_REGEX.exec(after);
      continue;
    }

    return true;
  }

  return false;
}

function isCoordinatedSubjectListContinuation(rest: string): boolean {
  const match = COORDINATED_LIST_AND_OR_REGEX.exec(rest);
  if (!match) {
    return false;
  }

  return !DISALLOWED_LIST_ITEM_TOKEN_REGEX.test(rest.slice(0, match.index));
}

function sliceAfterToContrast(after: string): string {
  let depth = 0;
  let cut = after.length;
  for (let i = 0; i < after.length; i += 1) {
    const ch = after[i];
    if (ch === '(' || ch === '[') {
      depth += 1;
      continue;
    }
    if (ch === ')' || ch === ']') {
      if (depth > 0) {
        depth -= 1;
      }
      continue;
    }
    if (depth === 0 && ch === ',') {
      const rest = after.slice(i + 1);
      if (!COMMA_CONTINUATION_REGEX.test(rest) && !isCoordinatedSubjectListContinuation(rest)) {
        const asideMatch = COMMA_ASIDE_REGEX.exec(rest);
        if (asideMatch) {
          const remainingAfterAside = rest.slice(asideMatch[0].length);
          if (COMMA_CONTINUATION_REGEX.test(remainingAfterAside)) {
            return sliceAfterToContrast(`${after.slice(0, i)},${remainingAfterAside}`);
          }
        }
        cut = i;
        break;
      }
    }
  }

  const sliced = after.slice(0, cut);
  const contrastMatch = CONTRAST_CONJUNCTION_REGEX.exec(sliced);
  return contrastMatch ? sliced.slice(0, contrastMatch.index) : sliced;
}

export function sanitizeKanbanWriterText(raw: string): string {
  return raw
    .replace(/Gemini 4 Argon/gi, 'Gemini 4 Neon')
    .replace(/Gemini 4 Carbon/gi, 'Gemini 4 Neon')
    .replace(
      /(?<![a-z0-9-])(?:Orchestrator\s*\(Neon\)|Gemini 4 Neon|gemini-pro-orchestrator-neon|gemini-4-neon|gemini-4-carbon-medium|gemini-4-carbon)(?![a-z0-9-])/gi,
      'Gemini 4 Neon'
    )
    .replace(/(?:Claude Fable 5\.2(?![0-9])|claude-fable-5-2(?![0-9]))/gi, (match, offset: number, full: string) => {
      const [start, end, left, right] = findModelClauseBounds(full, offset, match.length);
      const before = full.slice(start, left);
      if (hasPrefixProhibition(before)) {
        return match;
      }
      if (left < offset && hasParentheticalSiblingProhibition(before)) {
        return match;
      }
      if (!POSITIVE_OVERRIDE_REGEX.test(before) && hasEnclosingParentheticalPrefixProhibition(full, start)) {
        return match;
      }
      const after = sliceAfterToContrast(full.slice(right, end));
      return hasPostfixProhibition(after) ? match : 'Claude Sonnet 5.5';
    });
}

export function normalizeIssueParticipants(
  participants: TaskParticipantInfo[]
): TaskParticipantInfo[] {
  return participants.map((participant) => {
    if (
      participant.evidenceSource?.startsWith('Kanban') &&
      /^gemini 4 (?:argon|carbon)$/i.test(participant.model ?? '')
    ) {
      return { ...participant, model: 'Gemini 4 Neon' };
    }
    return participant;
  });
}
