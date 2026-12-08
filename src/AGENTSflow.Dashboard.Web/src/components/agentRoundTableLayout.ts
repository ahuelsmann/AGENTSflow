import type { AccentTone, StatusToneKey } from '../theme/mobaFluentTheme';
import type { TaskParticipantInfo } from '../types/dashboard';
import {
  resolveParticipantStatusTone,
  resolveSeatIdentityTone
} from './agentRoundTableActivity';

export type RoleIconKey =
  | 'briefcase'
  | 'terminal'
  | 'pencil'
  | 'scales'
  | 'wrench'
  | 'sparkles'
  | 'bot';
export type CardPlacementSide = 'top' | 'bottom' | 'left' | 'right';

export interface PositionedSeat {
  key: string;
  participant: TaskParticipantInfo;
  isSteering: boolean;
  spokeToCenter: boolean;
  workflowStep: number | null;
  identityTone: AccentTone;
  angleDeg: number;
  rad: number;
  x: number;
  y: number;
  cardSide: CardPlacementSide;
  cardX: number;
  cardY: number;
  connectorX1: number;
  connectorY1: number;
  connectorX2: number;
  connectorY2: number;
  statusTone: StatusToneKey;
  statusDashed: boolean;
  isLiveWorking: boolean;
  iconKey: RoleIconKey;
}

export interface LayoutConfig {
  cx: number;
  cy: number;
  viewHeight: number;
  maxHeight: number;
  seats: PositionedSeat[];
}

export const SVG_W = 1080;
export const CARD_W = 340;
export const CARD_H = 56;
export const R_TABLE = 58;
export const R_ORBIT = 98;
export const R_NODE = 22;
export const TRIM_DIST = R_NODE + 6;

function roleSortWeight(participant: TaskParticipantInfo): {
  weight: number;
  isSteering: boolean;
  spokeToCenter: boolean;
  iconKey: RoleIconKey;
} {
  const role = participant.role.toLowerCase();
  if (role.includes('coo') || role.includes('chief operating')) {
    return { weight: 0, isSteering: true, spokeToCenter: true, iconKey: 'briefcase' };
  }
  if (role.includes('ai strategy')) {
    return { weight: 1, isSteering: true, spokeToCenter: true, iconKey: 'sparkles' };
  }
  if (role.includes('ui/ux') || role.includes('ui ux') || role.includes('product experience')) {
    return { weight: 2, isSteering: false, spokeToCenter: true, iconKey: 'sparkles' };
  }
  if (role.includes('writer') || role.includes('senior developer')) {
    return { weight: 3, isSteering: false, spokeToCenter: false, iconKey: 'terminal' };
  }
  if (role.includes('companion') || role.includes('auto-review')) {
    return { weight: 4, isSteering: false, spokeToCenter: false, iconKey: 'pencil' };
  }
  if (role.includes('final review')) {
    return { weight: 5, isSteering: false, spokeToCenter: false, iconKey: 'scales' };
  }
  if (role.includes('cross-family') || role.includes('verifier')) {
    return { weight: 6, isSteering: false, spokeToCenter: false, iconKey: 'wrench' };
  }
  return { weight: 7, isSteering: false, spokeToCenter: false, iconKey: 'bot' };
}

function relaxVerticalSideCards(sideSeats: PositionedSeat[], viewHeight: number) {
  if (sideSeats.length === 0) return;

  const sorted = [...sideSeats].sort((a, b) => a.cardY - b.cardY);
  const minY = 6;
  const maxY = viewHeight - CARD_H - 6;
  const minGap = 6;
  const step = CARD_H + minGap;

  for (let i = 0; i < sorted.length; i++) {
    const floorY = i === 0 ? minY : sorted[i - 1].cardY + step;
    sorted[i].cardY = Math.max(sorted[i].cardY, floorY);
  }

  for (let i = sorted.length - 1; i >= 0; i--) {
    const ceilY = i === sorted.length - 1 ? maxY : sorted[i + 1].cardY - step;
    sorted[i].cardY = Math.min(sorted[i].cardY, ceilY);
  }
}

function resolveVerticalMetrics(count: number): {
  cy: number;
  viewHeight: number;
  maxHeight: number;
} {
  if (count === 1) {
    return { cy: 64, viewHeight: 128, maxHeight: 136 };
  }
  if (count === 2) {
    return { cy: 110, viewHeight: 220, maxHeight: 216 };
  }
  if (count === 3) {
    return { cy: 192, viewHeight: 308, maxHeight: 304 };
  }
  return { cy: 192, viewHeight: 392, maxHeight: 386 };
}

export function computeTableLayout(
  participants: TaskParticipantInfo[],
  liveWorkingIndices?: ReadonlySet<number>
): LayoutConfig {
  const ordered = [...participants]
    .map((p, origIndex) => ({ participant: p, origIndex, meta: roleSortWeight(p) }))
    .sort((a, b) => a.meta.weight - b.meta.weight || a.origIndex - b.origIndex);

  const count = ordered.length;
  const cx = count === 1 ? 330 : 540;
  const { cy, viewHeight, maxHeight } = resolveVerticalMetrics(count);

  let stepCounter = 0;

  const seats: PositionedSeat[] = ordered.map((entry, idx) => {
    const angleDeg =
      count === 1
        ? 0
        : count === 2
          ? idx === 0
            ? 180
            : 360
          : -90 + (360 * idx) / count;
    const rad = (angleDeg * Math.PI) / 180;
    const x = count === 1 ? 470 : cx + R_ORBIT * Math.cos(rad);
    const y = count === 1 ? cy : cy + R_ORBIT * Math.sin(rad);

    const isLiveWorking = liveWorkingIndices?.has(entry.origIndex) ?? false;
    const { tone, dashed } = resolveParticipantStatusTone(entry.participant.status, isLiveWorking);
    const identityTone = resolveSeatIdentityTone(entry.participant);
    const workflowStep = entry.meta.isSteering ? null : ++stepCounter;
    const key = `${entry.participant.role}-${entry.participant.tool}-${entry.participant.profile}-${idx}`;

    let cardSide: CardPlacementSide;
    let cardX: number;
    let cardY: number;

    if (count === 1) {
      cardSide = 'right';
      cardX = 516;
      cardY = cy - CARD_H / 2;
    } else if (count === 2) {
      if (Math.cos(rad) < 0) {
        cardSide = 'left';
        cardX = 56;
        cardY = cy - CARD_H / 2;
      } else {
        cardSide = 'right';
        cardX = 684;
        cardY = cy - CARD_H / 2;
      }
    } else if (Math.sin(rad) < -0.82) {
      cardSide = 'top';
      cardX = Math.max(16, Math.min(SVG_W - CARD_W - 16, x - CARD_W / 2));
      cardY = Math.max(5, y - R_NODE - 10 - CARD_H);
    } else if (count >= 4 && Math.sin(rad) > 0.82) {
      cardSide = 'bottom';
      cardX = Math.max(16, Math.min(SVG_W - CARD_W - 16, x - CARD_W / 2));
      cardY = Math.min(viewHeight - CARD_H - 5, y + R_NODE + 10);
    } else if (Math.cos(rad) >= 0) {
      cardSide = 'right';
      cardX = Math.max(x + R_NODE + 18, cx + R_ORBIT + 24);
      cardY = y - CARD_H / 2;
    } else {
      cardSide = 'left';
      cardX = Math.min(x - R_NODE - 18, cx - R_ORBIT - 24) - CARD_W;
      cardY = y - CARD_H / 2;
    }

    return {
      key,
      participant: entry.participant,
      isSteering: entry.meta.isSteering,
      spokeToCenter: count === 1 ? true : entry.meta.spokeToCenter,
      workflowStep,
      identityTone,
      angleDeg,
      rad,
      x,
      y,
      cardSide,
      cardX,
      cardY,
      connectorX1: x,
      connectorY1: y,
      connectorX2: x,
      connectorY2: y,
      statusTone: tone,
      statusDashed: dashed,
      isLiveWorking,
      iconKey: entry.meta.iconKey
    };
  });

  if (count >= 4) {
    relaxVerticalSideCards(
      seats.filter((s) => s.cardSide === 'left'),
      viewHeight
    );
    relaxVerticalSideCards(
      seats.filter((s) => s.cardSide === 'right'),
      viewHeight
    );
  }

  for (const seat of seats) {
    if (seat.cardSide === 'top') {
      seat.connectorX1 = seat.x;
      seat.connectorY1 = seat.y - R_NODE;
      seat.connectorX2 = seat.x;
      seat.connectorY2 = seat.cardY + CARD_H;
    } else if (seat.cardSide === 'bottom') {
      seat.connectorX1 = seat.x;
      seat.connectorY1 = seat.y + R_NODE;
      seat.connectorX2 = seat.x;
      seat.connectorY2 = seat.cardY;
    } else if (seat.cardSide === 'right') {
      seat.connectorX1 = seat.x + R_NODE;
      seat.connectorY1 = seat.y;
      seat.connectorX2 = seat.cardX;
      seat.connectorY2 = seat.cardY + CARD_H / 2;
    } else {
      seat.connectorX1 = seat.x - R_NODE;
      seat.connectorY1 = seat.y;
      seat.connectorX2 = seat.cardX + CARD_W;
      seat.connectorY2 = seat.cardY + CARD_H / 2;
    }
  }

  return { cx, cy, viewHeight, maxHeight, seats };
}
