import { tokens } from '@fluentui/react-components';
import { getToneStyles } from '../theme/mobaFluentTheme';
import {
  shortModelLabel,
  shortRoleLabel,
  shortStatusLabel,
  shortToolLabel
} from './agentRoundTableActivity';
import {
  CARD_H,
  CARD_W,
  R_NODE,
  type PositionedSeat,
  type RoleIconKey
} from './agentRoundTableLayout';
import { normalizeRoleProfile } from './RoleAndModelIcons';

function shortSeatNodeTag(canonicalProfile: string): string {
  switch (canonicalProfile.toUpperCase()) {
    case 'ARCHITECT':
      return 'Arch';
    case 'SYSTEMS':
      return 'Sys';
    case 'CREATIVE':
      return 'Crea';
    case 'BUILDER':
      return 'Bld';
    case 'HUMAN':
      return 'Hum';
    default:
      return canonicalProfile.slice(0, 4);
  }
}

function renderRoleGlyphSvg(iconKey: RoleIconKey) {
  switch (iconKey) {
    case 'briefcase':
      return (
        <>
          <rect x="-6" y="-4" width="12" height="9" rx="1.6" fill="none" stroke="currentColor" strokeWidth="1.5" />
          <path d="M-2.5,-4 V-6 H2.5 V-4 M-6,-0.5 H6" fill="none" stroke="currentColor" strokeWidth="1.3" />
        </>
      );
    case 'terminal':
      return (
        <>
          <rect x="-6" y="-5" width="12" height="10" rx="1.6" fill="none" stroke="currentColor" strokeWidth="1.5" />
          <path d="M-3.2,-1.5 L-0.8,0.5 L-3.2,2.5 M0.5,2.5 H3.6" fill="none" stroke="currentColor" strokeWidth="1.4" strokeLinecap="round" strokeLinejoin="round" />
        </>
      );
    case 'pencil':
      return (
        <path
          d="M-5,5 L-4,1.5 L2.5,-5 A1.5,1.5 0 0,1 4.6,-2.9 L-1.8,3.7 Z M1,-3.5 L3.2,-1.3"
          fill="none"
          stroke="currentColor"
          strokeWidth="1.4"
          strokeLinecap="round"
          strokeLinejoin="round"
        />
      );
    case 'scales':
      return (
        <path
          d="M0,-6 V5 M-3.5,5 H3.5 M-5,-3.5 H5 M-5,-3.5 L-6.8,1.2 H-3.2 Z M5,-3.5 L3.2,1.2 H6.8 Z"
          fill="none"
          stroke="currentColor"
          strokeWidth="1.35"
          strokeLinecap="round"
          strokeLinejoin="round"
        />
      );
    case 'wrench':
      return (
        <path
          d="M2,-5.5 A3.2,3.2 0 0,0 -1,-1.8 L-5.2,2.4 A1.4,1.4 0 0,0 -3.2,4.4 L1,0.2 A3.2,3.2 0 0,0 4.8,-2.8 L2.6,-1.2 L1.4,-2.4 Z"
          fill="none"
          stroke="currentColor"
          strokeWidth="1.35"
          strokeLinecap="round"
          strokeLinejoin="round"
        />
      );
    case 'sparkles':
      return (
        <path
          d="M-1,-6 L0.2,-2.2 L4,-1 L0.2,0.2 L-1,4 L-2.2,0.2 L-6,-1 L-2.2,-2.2 Z M4,1.8 L4.6,3.4 L6.2,4 L4.6,4.6 L4,6.2 L3.4,4.6 L1.8,4 L3.4,3.4 Z"
          fill="none"
          stroke="currentColor"
          strokeWidth="1.25"
          strokeLinejoin="round"
        />
      );
    default:
      return (
        <>
          <rect x="-5.5" y="-4" width="11" height="8.5" rx="2" fill="none" stroke="currentColor" strokeWidth="1.4" />
          <circle cx="-2" cy="0" r="1" fill="currentColor" />
          <circle cx="2" cy="0" r="1" fill="currentColor" />
          <path d="M0,-4 V-6.2" stroke="currentColor" strokeWidth="1.4" strokeLinecap="round" />
        </>
      );
  }
}

export function RoundTableSeatNode({
  seat,
  isFocused,
  isSelected,
  isLiveWorking,
  isDark,
  onHover,
  onLeave,
  onBlurKey,
  onToggleSelect
}: {
  seat: PositionedSeat;
  isFocused: boolean;
  isSelected: boolean;
  isLiveWorking: boolean;
  isDark: boolean;
  onHover: (key: string) => void;
  onLeave: () => void;
  onBlurKey: (key: string) => void;
  onToggleSelect: (key: string) => void;
}) {
  const statusColors = getToneStyles(seat.statusTone, isDark);
  const profileColors = getToneStyles(seat.identityTone, isDark);
  const statusStroke = seat.statusDashed ? tokens.colorNeutralStroke1 : statusColors.solid;

  const statusText = shortStatusLabel(seat.participant.status);
  const canonicalProfile = normalizeRoleProfile(seat.participant.profile);
  const isAssignedIdle = !isLiveWorking && seat.statusDashed && statusText.toLowerCase() === 'assigned';
  const pillW = Math.max(48, statusText.length * 6.5 + 16);
  const pillX = seat.cardX + CARD_W - 8 - pillW;
  const pillY = seat.cardY + 29;
  const pillBg = seat.statusDashed ? tokens.colorNeutralBackground3 : statusColors.bg;

  const stepX = seat.x - R_NODE * 0.72;
  const stepY = seat.y - R_NODE * 0.72;
  const statusDotX = seat.x + R_NODE * 0.72;
  const statusDotY = seat.y - R_NODE * 0.72;

  return (
    <g
      className="roundtable-seat"
      data-live-working={isLiveWorking ? 'true' : 'false'}
      data-seat-status={statusText.toLowerCase()}
      data-agent={seat.participant.agent || undefined}
      style={{ cursor: 'pointer', opacity: isAssignedIdle && !isFocused && !isSelected ? 0.78 : 1 }}
      tabIndex={0}
      role="button"
      aria-pressed={isSelected}
      aria-label={`${canonicalProfile} ${seat.participant.role} · ${seat.participant.model} · ${seat.participant.status}${isLiveWorking ? ' · Live working' : ''}`}
      onMouseEnter={() => onHover(seat.key)}
      onMouseLeave={onLeave}
      onFocus={() => onHover(seat.key)}
      onBlur={() => onBlurKey(seat.key)}
      onClick={() => onToggleSelect(seat.key)}
      onKeyDown={(ev) => {
        if (ev.key === 'Enter' || ev.key === ' ') {
          ev.preventDefault();
          onToggleSelect(seat.key);
        }
      }}
    >
      <title>{`${canonicalProfile} · ${seat.participant.role} · ${seat.participant.tool} · ${shortModelLabel(seat.participant.model)} · ${seat.participant.status} · Evidence: ${seat.participant.evidenceSource}${isLiveWorking ? ' · Live: working' : ''}`}</title>

      <line
        x1={seat.connectorX1.toFixed(1)}
        y1={seat.connectorY1.toFixed(1)}
        x2={seat.connectorX2.toFixed(1)}
        y2={seat.connectorY2.toFixed(1)}
        stroke={isFocused ? profileColors.solid : tokens.colorNeutralStroke2}
        strokeWidth={isFocused ? 1.6 : 1.1}
      />

      {isFocused && (
        <circle
          cx={seat.x.toFixed(1)}
          cy={seat.y.toFixed(1)}
          r={R_NODE + 5}
          fill="none"
          stroke={profileColors.solid}
          strokeWidth={2}
          opacity={0.45}
        />
      )}

      {isLiveWorking && (
        <circle
          className="roundtable-pulse-halo"
          cx={seat.x.toFixed(1)}
          cy={seat.y.toFixed(1)}
          r={R_NODE + 1}
          fill="none"
          stroke={statusColors.solid}
          strokeWidth={2.5}
          aria-hidden="true"
        />
      )}

      <circle cx={seat.x.toFixed(1)} cy={seat.y.toFixed(1)} r={R_NODE} fill={tokens.colorNeutralBackground1} />
      <circle
        cx={seat.x.toFixed(1)}
        cy={seat.y.toFixed(1)}
        r={R_NODE}
        fill={profileColors.bg}
        stroke={profileColors.fg}
        strokeWidth={3}
      />

      <g transform={`translate(${seat.x.toFixed(1)}, ${(seat.y - 4.5).toFixed(1)})`} style={{ color: profileColors.fg }}>
        {renderRoleGlyphSvg(seat.iconKey)}
      </g>

      <text
        x={seat.x.toFixed(1)}
        y={(seat.y + 14).toFixed(1)}
        textAnchor="middle"
        fill={profileColors.fg}
        fontSize={10}
        fontWeight={700}
        fontFamily="var(--fontFamilyMonospace, monospace)"
      >
        {shortSeatNodeTag(canonicalProfile)}
      </text>

      {seat.workflowStep !== null && (
        <g aria-hidden="true">
          <circle
            cx={stepX.toFixed(1)}
            cy={stepY.toFixed(1)}
            r={8.5}
            fill={tokens.colorNeutralBackground1}
            stroke={profileColors.fg}
            strokeWidth={1.5}
          />
          <text
            x={stepX.toFixed(1)}
            y={(stepY + 3.5).toFixed(1)}
            textAnchor="middle"
            fill={profileColors.fg}
            fontSize={10}
            fontWeight={700}
          >
            {seat.workflowStep}
          </text>
        </g>
      )}

      {isLiveWorking && (
        <circle
          className="roundtable-pulse-dot"
          cx={statusDotX.toFixed(1)}
          cy={statusDotY.toFixed(1)}
          r={5.5}
          fill="none"
          stroke={statusColors.solid}
          strokeWidth={1.6}
          aria-hidden="true"
        />
      )}
      <circle
        cx={statusDotX.toFixed(1)}
        cy={statusDotY.toFixed(1)}
        r={5.5}
        fill={seat.statusDashed ? tokens.colorNeutralBackground3 : statusColors.solid}
        stroke={tokens.colorNeutralBackground1}
        strokeWidth={2}
      />
      {seat.statusDashed && (
        <circle
          cx={statusDotX.toFixed(1)}
          cy={statusDotY.toFixed(1)}
          r={4.2}
          fill="none"
          stroke={tokens.colorNeutralStroke1}
          strokeWidth={1.1}
          strokeDasharray="2 1.5"
        />
      )}

      <rect
        x={seat.cardX.toFixed(1)}
        y={seat.cardY.toFixed(1)}
        width={CARD_W}
        height={CARD_H}
        rx={8}
        fill={tokens.colorNeutralBackground1}
        stroke={
          isFocused
            ? profileColors.solid
            : isAssignedIdle
              ? tokens.colorNeutralStroke2
              : tokens.colorNeutralStroke1
        }
        strokeWidth={isFocused ? 1.8 : 1}
      />

      <rect
        x={(seat.cardX + 3.5).toFixed(1)}
        y={(seat.cardY + 6).toFixed(1)}
        width={4}
        height={CARD_H - 12}
        rx={2}
        fill={profileColors.fg}
      />

      <text x={(seat.cardX + 14).toFixed(1)} y={(seat.cardY + 21).toFixed(1)} fill={tokens.colorNeutralForeground1} fontSize={13} fontWeight={600}>
        {shortRoleLabel(seat.participant.role)}
      </text>
      <text x={(seat.cardX + CARD_W - 10).toFixed(1)} y={(seat.cardY + 21).toFixed(1)} textAnchor="end" fill={tokens.colorNeutralForeground3} fontSize={11.5} fontWeight={500}>
        {shortToolLabel(seat.participant.tool)}
      </text>

      <text
        x={(seat.cardX + 14).toFixed(1)}
        y={(seat.cardY + 42).toFixed(1)}
        fill={tokens.colorNeutralForeground2}
        fontSize={11.5}
        fontFamily="var(--fontFamilyMonospace, monospace)"
      >
        {shortModelLabel(seat.participant.model)}
      </text>

      <rect
        x={pillX.toFixed(1)}
        y={pillY.toFixed(1)}
        width={pillW.toFixed(1)}
        height={18}
        rx={9}
        fill={pillBg}
        stroke={statusStroke}
        strokeWidth={1}
        strokeDasharray={seat.statusDashed ? '3 2' : undefined}
      />
      <text
        x={(pillX + pillW / 2).toFixed(1)}
        y={(pillY + 12.5).toFixed(1)}
        textAnchor="middle"
        fill={seat.statusDashed ? tokens.colorNeutralForeground2 : statusColors.fg}
        fontSize={11.5}
        fontWeight={600}
      >
        {statusText}
      </text>
    </g>
  );
}
