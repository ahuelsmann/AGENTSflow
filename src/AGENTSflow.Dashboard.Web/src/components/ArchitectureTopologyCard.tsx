import type { KeyboardEvent } from 'react';
import { Card, Text, tokens } from '@fluentui/react-components';
import { getStatusStyles } from '../theme/mobaFluentTheme';
import {
  stateLabelShort,
  stateToStatusKey,
  type ArchitectureSectionStyles,
  type buildArchitectureDiagramModel,
  type TopologyNodeId
} from './architectureDiagramModel';
import { ContextChip } from './shared/ContextChip';
import { StatusBadge } from './shared/StatusBadge';

function activateOnEnterOrSpace(e: KeyboardEvent<SVGGElement>, onActivate: () => void) {
  if (e.key === 'Enter' || e.key === ' ') {
    e.preventDefault();
    onActivate();
  }
}

interface ArchitectureTopologyCardProps {
  model: ReturnType<typeof buildArchitectureDiagramModel>;
  selectedTopology: TopologyNodeId;
  onSelectTopology: (node: TopologyNodeId) => void;
  isDark: boolean;
  styles: ArchitectureSectionStyles;
}

export function ArchitectureTopologyCard({
  model,
  selectedTopology,
  onSelectTopology,
  isDark,
  styles
}: ArchitectureTopologyCardProps) {
  const {
    summary,
    codeWipCount,
    codeWipLimit,
    isCodeWipExceeded,
    workspaces,
    workspaceCount,
    participantSeatCount,
    worktreeCount,
    monitorBoxes,
    topologyDetails,
    colors
  } = model;
  const { warnColors, dangerColors, neutralColors, p4Colors, triadColors } = colors;
  const activeTopoInfo = topologyDetails[selectedTopology];
  const workspaceNoun = workspaceCount === 1 ? 'Workspace' : 'Workspaces';

  return (
    <Card className={styles.card} appearance="filled">
      <div className={styles.cardHeader}>
        <h2 className={styles.sectionTitle}>
          1. Core Council: 4 Sessionless Lead Agents → Parallel/Sequential Sub-Tasks (3 Families) → {workspaceCount} Project {workspaceNoun}
        </h2>
        <div style={{ display: 'flex', gap: 8, flexWrap: 'wrap' }}>
          <ContextChip appearance="tint">
            Council: GPT-6.2 Sol (Systems) → Opus 5.5 (Architect) → Opus 5.5 Fallback (Architect) → Gemini 4 Carbon (Creative)
          </ContextChip>
          <StatusBadge
            tone={summary.activeSubAgentsTotal > 0 ? 'warn' : 'neutral'}
            title="Antigravity uses live RUNNING status; Codex (3m) and Claude (2m mtime + busy sessions) reflect recent sub-agent activity"
          >
            <span className="tabular">Live/Recent Sub-Agents: {summary.activeSubAgentsTotal}</span>
          </StatusBadge>
        </div>
      </div>

      <div className={styles.svgWrap}>
        <svg
          viewBox="0 0 1160 316"
          width="100%"
          style={{ minWidth: 760, maxWidth: '100%', height: 'auto', display: 'block' }}
          role="group"
          aria-label={`Interactive Swarm Topology Diagram connecting Maintainer, Core Council, 4 Sessionless Lead Agents, Parallel and Sequential Sub-Tasks across 3 model families, and ${workspaceCount} Project ${workspaceNoun}`}
        >
          <defs>
            <clipPath id="topo-clip-triad">
              <rect x="220" y="64" width="720" height="36" rx="6" />
            </clipPath>
            {monitorBoxes.map((box) => (
              <clipPath key={`clip-${box.id}`} id={`topo-clip-${box.id}`}>
                <rect x={box.x} y="120" width="260" height="70" rx="6" />
              </clipPath>
            ))}
            <clipPath id="topo-clip-subagents">
              <rect x="24" y="208" width="1112" height="48" rx="6" />
            </clipPath>
          </defs>

          <line x1="580" y1="44" x2="580" y2="58" stroke={tokens.colorNeutralStroke1} strokeWidth="1.5" />
          <polygon points="576,57 584,57 580,63" fill={tokens.colorNeutralStroke1} />

          <line x1="580" y1="100" x2="580" y2="110" stroke={triadColors.solid} strokeWidth="1.5" />
          <line x1="154" y1="110" x2="1006" y2="110" stroke={triadColors.solid} strokeWidth="1.5" />
          {monitorBoxes.map((box) => (
            <line
              key={`bus-${box.id}`}
              x1={box.cx}
              y1="110"
              x2={box.cx}
              y2="120"
              stroke={box.identityColors.solid}
              strokeWidth="1.5"
            />
          ))}

          {monitorBoxes.map((box) => (
            <g key={`down-${box.id}`}>
              <line x1={box.cx} y1="190" x2={box.cx} y2="202" stroke={box.identityColors.solid} strokeWidth="1.5" />
              <polygon
                points={`${box.cx - 4},201 ${box.cx + 4},201 ${box.cx},207`}
                fill={box.identityColors.solid}
              />
            </g>
          ))}

          <line x1="580" y1="256" x2="580" y2="268" stroke={tokens.colorNeutralStroke1} strokeWidth="1.5" />
          <polygon points="576,267 584,267 580,273" fill={tokens.colorNeutralStroke1} />

          {/* Layer 1: Maintainer */}
          <g
            role="button"
            tabIndex={0}
            aria-label="Select Maintainer layer"
            aria-pressed={selectedTopology === 'maintainer'}
            aria-controls="topology-node-details"
            style={{ cursor: 'pointer' }}
            onClick={() => onSelectTopology('maintainer')}
            onKeyDown={(e) => activateOnEnterOrSpace(e, () => onSelectTopology('maintainer'))}
          >
            <rect
              x="310"
              y="8"
              width="540"
              height="36"
              rx="6"
              fill={tokens.colorNeutralBackground2}
              stroke={selectedTopology === 'maintainer' ? tokens.colorBrandForeground1 : tokens.colorNeutralStroke2}
              strokeWidth={selectedTopology === 'maintainer' ? 2 : 1}
            />
            <text x="580" y="24" textAnchor="middle" fill={tokens.colorNeutralForeground1} fontSize="13" fontWeight="700">
              Human Maintainer (Andreas)
            </text>
            <text x="580" y="38" textAnchor="middle" fill={tokens.colorNeutralForeground2} fontSize="11.5">
              Product Goals · Ready Trigger · Escalations
            </text>
          </g>

          {/* Layer 2A: Decision & Steering Triad */}
          <g
            role="button"
            tabIndex={0}
            aria-label="Select Core Council layer"
            aria-pressed={selectedTopology === 'triad'}
            aria-controls="topology-node-details"
            style={{ cursor: 'pointer' }}
            onClick={() => onSelectTopology('triad')}
            onKeyDown={(e) => activateOnEnterOrSpace(e, () => onSelectTopology('triad'))}
          >
            <rect
              x="220"
              y="64"
              width="720"
              height="36"
              rx="6"
              fill={triadColors.bg}
              stroke={selectedTopology === 'triad' ? tokens.colorBrandForeground1 : triadColors.border}
              strokeWidth={selectedTopology === 'triad' ? 2 : 1}
            />
            <rect x="220" y="64" width="720" height="3" fill={triadColors.solid} clipPath="url(#topo-clip-triad)" />
            <text x="238" y="86" fill={triadColors.fg} fontSize="13" fontWeight="700">
              Core Council · Sessionless
            </text>
            <text x="436" y="86" fill={tokens.colorNeutralForeground2} fontSize="11.5">
              Omni-Entry · Sub-Tasks · OpenAI + Claude + Gemini
            </text>
            <rect
              x="808"
              y="72"
              width="116"
              height="20"
              rx="10"
              fill={isCodeWipExceeded ? dangerColors.bg : triadColors.bg}
              stroke={isCodeWipExceeded ? dangerColors.border : triadColors.border}
              strokeWidth="1"
            />
            <text
              x="866"
              y="86"
              textAnchor="middle"
              fill={isCodeWipExceeded ? dangerColors.fg : triadColors.fg}
              fontSize="11.5"
              fontWeight="600"
            >
              Code WIP {codeWipCount}/{codeWipLimit}
            </text>
          </g>

          {/* Layer 2B: 4 Master / Root Head Sessions */}
          {monitorBoxes.map((box) => {
            const stKey = stateToStatusKey(box.monitor?.state ?? 'offline');
            const stColors = getStatusStyles(stKey, isDark);
            const subCount = box.monitor?.activeSubAgentCount ?? 0;
            const isSelected = selectedTopology === box.id;

            return (
              <g
                key={box.id}
                role="button"
                tabIndex={0}
                aria-label={`Select ${box.title}`}
                aria-pressed={isSelected}
                aria-controls="topology-node-details"
                style={{ cursor: 'pointer' }}
                onClick={() => onSelectTopology(box.id)}
                onKeyDown={(e) => activateOnEnterOrSpace(e, () => onSelectTopology(box.id))}
              >
                <rect
                  x={box.x}
                  y="120"
                  width="260"
                  height="70"
                  rx="6"
                  fill={box.identityColors.bg}
                  stroke={isSelected ? tokens.colorBrandForeground1 : box.identityColors.border}
                  strokeWidth={isSelected ? 2 : 1}
                />
                <rect x={box.x} y="120" width="260" height="3" fill={box.identityColors.solid} clipPath={`url(#topo-clip-${box.id})`} />
                <text x={box.x + 12} y="138" fill={box.identityColors.fg} fontSize="12" fontWeight="700">
                  {box.title}
                </text>
                <text x={box.x + 12} y="154" fill={tokens.colorNeutralForeground2} fontSize="11">
                  {box.profile.split(' · ')[0]} · {box.subtitle}
                </text>

                <rect x={box.x + 12} y="163" width="108" height="20" rx="10" fill={stColors.bg} stroke={stColors.border} strokeWidth="1" />
                <circle cx={box.x + 22} cy="173" r="3.5" fill={stColors.solid} />
                <text x={box.x + 30} y="177" fill={stColors.fg} fontSize="11" fontWeight="600">
                  {stateLabelShort(box.monitor?.state ?? 'offline')}
                </text>

                <g>
                  <rect
                    x={box.x + 128}
                    y="163"
                    width="120"
                    height="20"
                    rx="10"
                    fill={subCount > 0 ? box.identityColors.bg : neutralColors.bg}
                    stroke={subCount > 0 ? box.identityColors.border : neutralColors.border}
                    strokeWidth="1"
                  />
                  <text
                    x={box.x + 188}
                    y="177"
                    textAnchor="middle"
                    fill={subCount > 0 ? box.identityColors.fg : neutralColors.fg}
                    fontSize="11"
                    fontWeight="600"
                  >
                    Sub-agents: {subCount}
                  </text>
                </g>
              </g>
            );
          })}

          {/* Layer 3: Ephemeral Sub-Agent Pool */}
          <g
            role="button"
            tabIndex={0}
            aria-label="Select Ephemeral Sub-Agents layer"
            aria-pressed={selectedTopology === 'subagents'}
            aria-controls="topology-node-details"
            style={{ cursor: 'pointer' }}
            onClick={() => onSelectTopology('subagents')}
            onKeyDown={(e) => activateOnEnterOrSpace(e, () => onSelectTopology('subagents'))}
          >
            <rect
              x="24"
              y="208"
              width="1112"
              height="48"
              rx="6"
              fill={summary.activeSubAgentsTotal > 0 ? warnColors.bg : tokens.colorNeutralBackground2}
              stroke={
                selectedTopology === 'subagents'
                  ? tokens.colorBrandForeground1
                  : summary.activeSubAgentsTotal > 0
                    ? warnColors.border
                    : tokens.colorNeutralStroke2
              }
              strokeWidth={selectedTopology === 'subagents' ? 2 : 1}
            />
            <rect
              x="24"
              y="208"
              width="3"
              height="48"
              fill={summary.activeSubAgentsTotal > 0 ? warnColors.solid : p4Colors.solid}
              clipPath="url(#topo-clip-subagents)"
            />
            <text x="42" y="227" fill={tokens.colorNeutralForeground1} fontSize="13" fontWeight="700">
              Ephemeral Task &amp; Slice Sub-Agents (Isolated Worktrees)
            </text>
            <rect
              x="836"
              y="212"
              width="140"
              height="21"
              rx="10.5"
              fill={summary.activeSubAgentsTotal > 0 ? warnColors.bg : neutralColors.bg}
              stroke={summary.activeSubAgentsTotal > 0 ? warnColors.border : neutralColors.border}
              strokeWidth="1"
            />
            <text
              x="906"
              y="226.5"
              textAnchor="middle"
              fill={summary.activeSubAgentsTotal > 0 ? warnColors.fg : neutralColors.fg}
              fontSize="11.5"
              fontWeight="600"
            >
              Live/Recent: {summary.activeSubAgentsTotal}
            </text>
            <rect x="984" y="212" width="140" height="21" rx="10.5" fill={neutralColors.bg} stroke={neutralColors.border} strokeWidth="1" />
            <text x="1054" y="226.5" textAnchor="middle" fill={neutralColors.fg} fontSize="11.5" fontWeight="600">
              Pipeline Seats: {participantSeatCount}
            </text>
            <text x="42" y="246" fill={tokens.colorNeutralForeground2} fontSize="11.5">
              Architect / Systems / Creative (3 Families) · Independent X-Family Final ·
            </text>
            <circle cx="510" cy="242" r="4" fill={p4Colors.solid} />
            <text x="519" y="246" fill={p4Colors.fg} fontSize="11.5" fontWeight="600">
              Builder Fast Slices (Hydrogen / Sonnet 5.5 / Astra)
            </text>
          </g>

          {/* Layer 4: Output Repos */}
          <g
            role="button"
            tabIndex={0}
            aria-label="Select Delivery Repositories layer"
            aria-pressed={selectedTopology === 'delivery'}
            aria-controls="topology-node-details"
            style={{ cursor: 'pointer' }}
            onClick={() => onSelectTopology('delivery')}
            onKeyDown={(e) => activateOnEnterOrSpace(e, () => onSelectTopology('delivery'))}
          >
            <rect
              x="24"
              y="274"
              width="1112"
              height="34"
              rx="6"
              fill={tokens.colorNeutralBackground3}
              stroke={selectedTopology === 'delivery' ? tokens.colorBrandForeground1 : tokens.colorNeutralStroke2}
              strokeWidth={selectedTopology === 'delivery' ? 2 : 1}
            />
            <text x="580" y="295" textAnchor="middle" fill={tokens.colorNeutralForeground1} fontSize="12" fontWeight="600">
              Live Source of Truth: {workspaceCount} Project {workspaceNoun} ({worktreeCount} Worktrees) · GitHub Project Kanban
            </text>
          </g>
        </svg>
      </div>

      <div style={{ display: 'flex', flexWrap: 'wrap', alignItems: 'center', gap: 6 }}>
        <Text size={200} style={{ color: tokens.colorNeutralForeground2 }}>
          Configured Workspaces:
        </Text>
        {workspaces.map((ws) => (
          <ContextChip key={ws.id} appearance="tint" size="small">
            {ws.boardSuffix ? `${ws.displayName} ${ws.boardSuffix}` : ws.displayName}
          </ContextChip>
        ))}
      </div>

      <div
        id="topology-node-details"
        className={styles.detailBanner}
        role="region"
        aria-label="Selected topology node details"
      >
        <div style={{ display: 'flex', alignItems: 'center', gap: 8, flexWrap: 'wrap' }}>
          <Text weight="semibold" size={300}>
            {activeTopoInfo.title}
          </Text>
          <StatusBadge tone={activeTopoInfo.tone} size="small">
            {activeTopoInfo.badge}
          </StatusBadge>
        </div>
        <Text size={200} style={{ color: tokens.colorNeutralForeground2 }}>
          {activeTopoInfo.body}
        </Text>
      </div>
    </Card>
  );
}
