import { useId, useState } from 'react';
import { Badge, Text, makeStyles, tokens } from '@fluentui/react-components';
import { Bot16Regular } from '@fluentui/react-icons';
import { getToneStyles, type AccentTone } from '../theme/mobaFluentTheme';
import type { ActiveSubAgentInfo, MonitorInfo, TaskParticipantInfo } from '../types/dashboard';
import {
  resolveEffectiveParticipants,
  shortStatusLabel
} from './agentRoundTableActivity';
import { computeTableLayout, R_ORBIT, R_TABLE, SVG_W } from './agentRoundTableLayout';
import {
  renderCenterTable,
  RoundTableSeatNode,
  RoundTableSteeringSpokes,
  RoundTableWorkflowArcs
} from './AgentRoundTableSvgParts';
import { normalizeRoleProfile } from './RoleAndModelIcons';

export { isParticipantActivelyWorking } from './agentRoundTableActivity';

const useStyles = makeStyles({
  root: {
    display: 'flex',
    flexDirection: 'column',
    gap: '4px'
  },
  headerStrip: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'center',
    justifyContent: 'space-between',
    gap: '6px'
  },
  leftMeta: {
    display: 'inline-flex',
    flexWrap: 'wrap',
    alignItems: 'center',
    gap: '6px',
    fontSize: tokens.fontSizeBase200,
    fontWeight: tokens.fontWeightSemibold,
    color: tokens.colorNeutralForeground2
  },
  avatarStack: {
    display: 'inline-flex',
    flexWrap: 'wrap',
    alignItems: 'center',
    gap: '4px'
  },
  avatarDot: {
    display: 'inline-flex',
    alignItems: 'center',
    justifyContent: 'center',
    minWidth: '22px',
    width: 'auto',
    height: '20px',
    padding: '0 6px',
    borderRadius: tokens.borderRadiusCircular,
    fontSize: '10px',
    fontWeight: tokens.fontWeightBold,
    lineHeight: 1,
    whiteSpace: 'nowrap',
    flexShrink: 0,
    border: '2px solid'
  },
  svgContainer: {
    borderRadius: tokens.borderRadiusMedium,
    backgroundColor: tokens.colorNeutralBackground1,
    border: `1px solid ${tokens.colorNeutralStroke2}`,
    padding: '4px 8px'
  },
  emptyBar: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'center',
    justifyContent: 'space-between',
    gap: '8px',
    padding: '6px 10px',
    borderRadius: tokens.borderRadiusMedium,
    backgroundColor: tokens.colorNeutralBackground1,
    border: `1px dashed ${tokens.colorNeutralStroke2}`
  }
});

interface AgentRoundTableProps {
  centerLabel: string;
  centerSub: string;
  centerStatus: string;
  centerTone: AccentTone;
  isTerminal?: boolean;
  participants: TaskParticipantInfo[];
  activeSubAgents?: readonly ActiveSubAgentInfo[] | null;
  monitors?: readonly MonitorInfo[];
  isDark: boolean;
}

function resolveSubAgentTool(evidenceSource: string): string {
  const lower = evidenceSource.toLowerCase();
  if (lower.includes('codex') || lower.includes('gpt')) return 'ChatGPT Codex';
  if (lower.includes('claude') || lower.includes('opus')) return 'Claude Code';
  return 'Antigravity';
}

const PARTICIPANT_STATUS_PRIORITY: Record<string, number> = {
  blocked: 7,
  pass: 6,
  approved: 5,
  findings: 4,
  active: 3,
  implemented: 2,
  reviewed: 2,
  assigned: 1
};

function resolveParticipantStatusRank(status: string | null | undefined): number {
  return PARTICIPANT_STATUS_PRIORITY[(status ?? '').trim().toLowerCase()] ?? 0;
}

function mergeParticipantsWithSubAgents(
  participants: TaskParticipantInfo[],
  activeSubAgents: readonly ActiveSubAgentInfo[] | null | undefined,
  isTerminal: boolean
): { merged: TaskParticipantInfo[]; liveSubAgentIndices: Set<number> } {
  const normalizedParticipants: TaskParticipantInfo[] = [];
  for (const participant of participants) {
    const normalized: TaskParticipantInfo = {
      ...participant,
      profile: normalizeRoleProfile(participant.profile)
    };
    const existingIndex = normalizedParticipants.findIndex(
      (existing) =>
        existing.agent.toLowerCase() === normalized.agent.toLowerCase() &&
        existing.role.toLowerCase() === normalized.role.toLowerCase() &&
        existing.profile.toLowerCase() === normalized.profile.toLowerCase() &&
        existing.model.toLowerCase() === normalized.model.toLowerCase()
    );
    if (existingIndex < 0) {
      normalizedParticipants.push(normalized);
      continue;
    }

    const existing = normalizedParticipants[existingIndex];
    if (resolveParticipantStatusRank(normalized.status) >= resolveParticipantStatusRank(existing.status)) {
      normalizedParticipants[existingIndex] = {
        ...existing,
        ...normalized
      };
    }
  }

  if (isTerminal || !activeSubAgents || activeSubAgents.length === 0) {
    return { merged: normalizedParticipants, liveSubAgentIndices: new Set() };
  }

  const merged = [...normalizedParticipants];
  const liveIndices = new Set<number>();

  for (const sub of activeSubAgents) {
    const roleLabel = sub.role && sub.role !== 'Subagent' ? sub.role : 'Subagent';
    const candidateAgent = sub.shortId || sub.conversationId;
    const normalizedSubProfile = normalizeRoleProfile(sub.profile);
    const subStatus = sub.status || 'Active';
    const isLiveActiveSub = subStatus.trim().toLowerCase() !== 'recent';
    const duplicateIndex = merged.findIndex(
      (p) =>
        p.agent.toLowerCase() === candidateAgent.toLowerCase() &&
        p.profile.toLowerCase() === normalizedSubProfile.toLowerCase() &&
        p.model.toLowerCase() === sub.model.toLowerCase()
    );
    if (duplicateIndex >= 0) {
      merged[duplicateIndex] = {
        ...merged[duplicateIndex],
        status: subStatus,
        evidenceSource: sub.evidenceSource || merged[duplicateIndex].evidenceSource
      };
      if (isLiveActiveSub) {
        liveIndices.add(duplicateIndex);
      }
      continue;
    }

    const entry: TaskParticipantInfo = {
      agent: candidateAgent,
      tool: resolveSubAgentTool(sub.evidenceSource),
      role: roleLabel,
      profile: normalizedSubProfile,
      model: sub.model,
      status: subStatus,
      evidenceSource: sub.evidenceSource
    };
    if (isLiveActiveSub) {
      liveIndices.add(merged.length);
    }
    merged.push(entry);
  }

  return { merged, liveSubAgentIndices: liveIndices };
}

export function AgentRoundTable({
  centerLabel,
  centerSub,
  centerStatus,
  centerTone,
  isTerminal = false,
  participants,
  activeSubAgents,
  monitors,
  isDark
}: AgentRoundTableProps) {
  const styles = useStyles();
  const markerPrefix = useId().replace(/:/g, '');
  const [selectedKey, setSelectedKey] = useState<string | null>(null);
  const [hoveredKey, setHoveredKey] = useState<string | null>(null);

  const { merged, liveSubAgentIndices } = mergeParticipantsWithSubAgents(
    participants,
    activeSubAgents,
    isTerminal
  );
  const { effectiveParticipants, liveWorkingIndices } = resolveEffectiveParticipants(
    merged,
    liveSubAgentIndices,
    monitors,
    centerStatus,
    isTerminal
  );
  const countLabel =
    effectiveParticipants.length === 1 ? '1 Agent' : `${effectiveParticipants.length} Agents`;
  const centerToneStyles = getToneStyles(centerTone, isDark);

  if (effectiveParticipants.length === 0) {
    return (
      <div
        className={styles.emptyBar}
        role="img"
        aria-label={`Round table of 0 Agents for ${centerLabel}`}
      >
        <span className={styles.leftMeta}>
          <Bot16Regular aria-hidden="true" />
          <Badge appearance="tint" color="subtle" shape="rounded" size="small" className="tabular">
            0 Agents
          </Badge>
          <Text size={200} weight="semibold" style={{ color: tokens.colorNeutralForeground1 }}>
            Awaiting Agent Assignment
          </Text>
          <Text size={200} style={{ color: tokens.colorNeutralForeground2 }}>
            · No agent evidence recorded yet
          </Text>
        </span>
        <Text size={200} className="tabular" style={{ color: tokens.colorNeutralForeground2 }}>
          {centerSub} · {centerStatus}
        </Text>
      </div>
    );
  }

  const { cx, cy, viewHeight, maxHeight, seats } = computeTableLayout(
    effectiveParticipants,
    liveWorkingIndices
  );
  const workflowSeats = seats.filter((s) => !s.isSteering);
  const liveWorkingByKey = new Map<string, boolean>(
    seats.map((seat) => [seat.key, seat.isLiveWorking])
  );
  const activeCount = seats.filter((seat) => seat.isLiveWorking).length;
  const assignedCount = seats.filter(
    (seat) => !seat.isLiveWorking && shortStatusLabel(seat.participant.status).toLowerCase() === 'assigned'
  ).length;
  const focusKey = hoveredKey ?? selectedKey;

  return (
    <div className={styles.root}>
      <div className={styles.headerStrip}>
        <div className={styles.leftMeta}>
          <Bot16Regular aria-hidden="true" />
          <span>Participating Agents</span>
          <Badge appearance="tint" color="subtle" shape="rounded" size="small" className="tabular">
            {countLabel}
          </Badge>
          {activeCount > 0 && (
            <Badge appearance="tint" color="success" shape="rounded" size="small" className="tabular">
              <span style={{ display: 'inline-flex', alignItems: 'center', gap: '4px' }}>
                <span className="pulse-dot" style={{ width: '6px', height: '6px' }} aria-hidden="true" />
                <span>{activeCount} Active</span>
              </span>
            </Badge>
          )}
          {assignedCount > 0 && (
            <Badge appearance="tint" color="subtle" shape="rounded" size="small" className="tabular">
              {assignedCount} Assigned
            </Badge>
          )}
          <span className={styles.avatarStack} aria-hidden="true">
            {seats.map((seat) => {
              const pStyles = getToneStyles(seat.identityTone, isDark);
              return (
                <span
                  key={seat.key}
                  className={styles.avatarDot}
                  title={`${seat.participant.profile} · ${seat.participant.role} · ${seat.participant.model} · ${seat.participant.status}`}
                  style={{
                    backgroundColor: tokens.colorNeutralBackground1,
                    borderColor: pStyles.solid,
                    color: pStyles.fg
                  }}
                >
                  {seat.participant.profile}
                </span>
              );
            })}
          </span>
        </div>
      </div>

      <div className={styles.svgContainer}>
        <svg
          viewBox={`0 0 ${SVG_W} ${viewHeight}`}
          style={{ width: '100%', height: 'auto', maxHeight, display: 'block' }}
          role="img"
          aria-label={`Round table of ${countLabel} for ${centerLabel}`}
        >
          <defs>
            {(['green', 'gold', 'red', 'neutral'] as const).map((toneKey) => (
              <marker
                key={toneKey}
                id={`${markerPrefix}-arrow-${toneKey}`}
                viewBox="0 0 10 10"
                refX="7"
                refY="5"
                markerWidth="6"
                markerHeight="6"
                orient="auto"
              >
                <path
                  d="M 1 1.5 L 9 5 L 1 8.5 z"
                  fill={
                    toneKey === 'neutral'
                      ? tokens.colorNeutralForeground3
                      : getToneStyles(toneKey, isDark).solid
                  }
                />
              </marker>
            ))}
          </defs>

          {seats.length >= 2 && (
            <circle
              cx={cx}
              cy={cy}
              r={R_ORBIT}
              fill="none"
              stroke={tokens.colorNeutralStroke2}
              strokeWidth={1}
              strokeDasharray="2 4"
              opacity={0.65}
            />
          )}

          <RoundTableWorkflowArcs
            cx={cx}
            cy={cy}
            workflowSeats={workflowSeats}
            focusKey={focusKey}
            liveWorkingByKey={liveWorkingByKey}
            markerPrefix={markerPrefix}
            isDark={isDark}
          />

          <RoundTableSteeringSpokes
            cx={cx}
            cy={cy}
            seats={seats}
            focusKey={focusKey}
            liveWorkingByKey={liveWorkingByKey}
            markerPrefix={markerPrefix}
            isDark={isDark}
          />

          {renderCenterTable(cx, cy, R_TABLE, centerLabel, centerSub, centerStatus, centerToneStyles)}

          {seats.map((seat) => (
            <RoundTableSeatNode
              key={seat.key}
              seat={seat}
              isFocused={focusKey === seat.key}
              isSelected={selectedKey === seat.key}
              isLiveWorking={seat.isLiveWorking}
              isDark={isDark}
              onHover={setHoveredKey}
              onLeave={() => setHoveredKey(null)}
              onBlurKey={(key) => setHoveredKey((prev) => (prev === key ? null : prev))}
              onToggleSelect={(key) => setSelectedKey((prev) => (prev === key ? null : key))}
            />
          ))}
        </svg>
      </div>
    </div>
  );
}
