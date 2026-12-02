import { tokens } from '@fluentui/react-components';
import {
  getToneStyles,
  type StatusToneKey,
  type ToneStylePair
} from '../theme/mobaFluentTheme';
import { shortCenterSub } from './agentRoundTableActivity';
import {
  R_NODE,
  R_ORBIT,
  R_TABLE,
  TRIM_DIST,
  type PositionedSeat
} from './agentRoundTableLayout';

export { RoundTableSeatNode } from './AgentRoundTableSeatNode';

export function renderCenterTable(
  cx: number,
  cy: number,
  rTable: number,
  centerLabel: string,
  centerSub: string,
  centerStatus: string,
  centerToneStyles: ToneStylePair
) {
  const sub = shortCenterSub(centerSub);
  const badgeW = Math.min(rTable * 1.68, Math.max(68, centerStatus.length * 6.2 + 16));
  return (
    <>
      <circle
        cx={cx}
        cy={cy}
        r={rTable + 7}
        fill="none"
        stroke={tokens.colorNeutralStroke2}
        strokeWidth={1}
        opacity={0.75}
      />
      <circle
        cx={cx}
        cy={cy}
        r={rTable}
        fill={tokens.colorNeutralBackground1}
        stroke={centerToneStyles.solid}
        strokeWidth={2.2}
      />
      <circle
        cx={cx}
        cy={cy}
        r={rTable - 4}
        fill="none"
        stroke={centerToneStyles.border}
        strokeWidth={0.9}
      />
      <text
        x={cx}
        y={cy - 12}
        textAnchor="middle"
        fill={tokens.colorNeutralForeground1}
        fontSize={13.5}
        fontWeight={700}
        fontFamily="var(--fontFamilyMonospace, monospace)"
      >
        {centerLabel}
      </text>
      <text
        x={cx}
        y={cy + 3}
        textAnchor="middle"
        fill={tokens.colorNeutralForeground2}
        fontSize={11.5}
        fontWeight={500}
      >
        {sub}
      </text>
      <rect
        x={cx - badgeW / 2}
        y={cy + 12}
        width={badgeW}
        height={18}
        rx={9}
        fill={centerToneStyles.bg}
        stroke={centerToneStyles.solid}
        strokeWidth={1}
      />
      <text
        x={cx}
        y={cy + 25}
        textAnchor="middle"
        fill={centerToneStyles.fg}
        fontSize={11.5}
        fontWeight={600}
      >
        {centerStatus}
      </text>
    </>
  );
}

export function RoundTableWorkflowArcs({
  cx,
  cy,
  workflowSeats,
  focusKey,
  liveWorkingByKey,
  markerPrefix,
  isDark
}: {
  cx: number;
  cy: number;
  workflowSeats: PositionedSeat[];
  focusKey: string | null;
  liveWorkingByKey: ReadonlyMap<string, boolean>;
  markerPrefix: string;
  isDark: boolean;
}) {
  const deltaTheta = 2 * Math.asin(TRIM_DIST / (2 * R_ORBIT));

  return (
    <>
      {workflowSeats.map((from, idx) => {
        if (idx >= workflowSeats.length - 1) {
          return null;
        }
        const to = workflowSeats[idx + 1];
        const a1 = from.rad;
        let a2 = to.rad;
        while (a2 <= a1) {
          a2 += Math.PI * 2;
        }
        const span = a2 - a1 - 2 * deltaTheta;
        if (span <= 0.05) {
          return null;
        }

        const startRad = a1 + deltaTheta;
        const endRad = a2 - deltaTheta;
        const sx = cx + R_ORBIT * Math.cos(startRad);
        const sy = cy + R_ORBIT * Math.sin(startRad);
        const ex = cx + R_ORBIT * Math.cos(endRad);
        const ey = cy + R_ORBIT * Math.sin(endRad);
        const largeArc = span > Math.PI ? 1 : 0;

        const isRelated = !focusKey || focusKey === from.key || focusKey === to.key;
        const isFlowActive =
          (liveWorkingByKey.get(from.key) ?? false) ||
          (liveWorkingByKey.get(to.key) ?? false);
        const edgeToneKey: StatusToneKey =
          to.statusTone === 'red' || to.statusTone === 'gold'
            ? to.statusTone
            : to.statusTone === 'neutral'
              ? 'neutral'
              : from.statusTone === 'green' && to.statusTone === 'green'
                ? 'green'
                : 'gold';
        const strokeColor =
          edgeToneKey === 'neutral'
            ? tokens.colorNeutralForeground3
            : getToneStyles(edgeToneKey, isDark).solid;

        return (
          <path
            key={`edge-${from.key}-${to.key}`}
            className={isFlowActive ? 'roundtable-flow-active' : undefined}
            data-flow-active={isFlowActive ? 'true' : 'false'}
            d={`M ${sx.toFixed(1)} ${sy.toFixed(1)} A ${R_ORBIT} ${R_ORBIT} 0 ${largeArc} 1 ${ex.toFixed(1)} ${ey.toFixed(1)}`}
            fill="none"
            stroke={strokeColor}
            strokeWidth={isRelated && focusKey ? 2.4 : 1.8}
            strokeLinecap="round"
            strokeDasharray={
              isFlowActive
                ? to.statusDashed
                  ? '4 4'
                  : '5 3'
                : to.statusDashed
                  ? '4 4'
                  : undefined
            }
            markerEnd={`url(#${markerPrefix}-arrow-${edgeToneKey})`}
            opacity={focusKey ? (isRelated ? 1 : 0.22) : to.statusDashed ? 0.68 : 0.9}
          />
        );
      })}
    </>
  );
}

export function RoundTableSteeringSpokes({
  cx,
  cy,
  seats,
  focusKey,
  liveWorkingByKey,
  markerPrefix,
  isDark
}: {
  cx: number;
  cy: number;
  seats: PositionedSeat[];
  focusKey: string | null;
  liveWorkingByKey: ReadonlyMap<string, boolean>;
  markerPrefix: string;
  isDark: boolean;
}) {
  return (
    <>
      {seats
        .filter((s) => s.spokeToCenter)
        .map((seat) => {
          const dist = Math.hypot(cx - seat.x, cy - seat.y);
          if (dist <= R_TABLE + R_NODE + 12) {
            return null;
          }
          const dx = (cx - seat.x) / dist;
          const dy = (cy - seat.y) / dist;
          const sx = seat.x + (R_NODE + 5) * dx;
          const sy = seat.y + (R_NODE + 5) * dy;
          const ex = cx - (R_TABLE + 6) * dx;
          const ey = cy - (R_TABLE + 6) * dy;
          const isRelated = !focusKey || focusKey === seat.key;
          const isFlowActive = liveWorkingByKey.get(seat.key) ?? false;
          const strokeTone: StatusToneKey = seat.statusTone;
          const strokeColor =
            strokeTone === 'neutral'
              ? tokens.colorNeutralForeground3
              : getToneStyles(strokeTone, isDark).solid;

          return (
            <line
              key={`spoke-${seat.key}`}
              className={isFlowActive ? 'roundtable-flow-active' : undefined}
              data-flow-active={isFlowActive ? 'true' : 'false'}
              x1={sx.toFixed(1)}
              y1={sy.toFixed(1)}
              x2={ex.toFixed(1)}
              y2={ey.toFixed(1)}
              stroke={strokeColor}
              strokeWidth={isRelated && focusKey ? 2.1 : 1.5}
              strokeDasharray={
                isFlowActive
                  ? seat.isSteering
                    ? '4 4'
                    : '5 3'
                  : seat.isSteering
                    ? '4 3'
                    : undefined
              }
              markerEnd={`url(#${markerPrefix}-arrow-${strokeTone})`}
              opacity={focusKey ? (isRelated ? 0.95 : 0.2) : 0.82}
            />
          );
        })}
    </>
  );
}
