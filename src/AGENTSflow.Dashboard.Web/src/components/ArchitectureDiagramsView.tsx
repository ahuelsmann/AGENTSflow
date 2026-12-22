import { useState } from 'react';
import { Button, Card, Text, makeStyles, tokens } from '@fluentui/react-components';
import { ArrowRight16Regular, BranchFork16Regular } from '@fluentui/react-icons';
import type { DashboardSnapshot } from '../types/dashboard';
import { formatSubAgentCounts } from './ActiveAgentsStrip';
import { ArchitectureLifecycleAndBoundaryCards } from './ArchitectureBoundaryCards';
import {
  buildArchitectureDiagramModel,
  type LifecycleStageId,
  type TopologyNodeId
} from './architectureDiagramModel';
import { ArchitectureTopologyCard } from './ArchitectureTopologyCard';
import { ContextChip } from './shared/ContextChip';
import { StatusBadge } from './shared/StatusBadge';

const useStyles = makeStyles({
  root: {
    display: 'flex',
    flexDirection: 'column',
    gap: '10px'
  },
  introCard: {
    padding: '10px 14px',
    backgroundColor: tokens.colorNeutralBackground1,
    border: `1px solid ${tokens.colorNeutralStroke2}`
  },
  introRow: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    gap: '10px',
    flexWrap: 'wrap'
  },
  card: {
    padding: '12px 14px',
    gap: '8px',
    backgroundColor: tokens.colorNeutralBackground1,
    border: `1px solid ${tokens.colorNeutralStroke2}`
  },
  cardHeader: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    gap: '8px',
    flexWrap: 'wrap'
  },
  sectionTitle: {
    margin: 0,
    fontSize: tokens.fontSizeBase400,
    fontWeight: tokens.fontWeightSemibold,
    color: tokens.colorNeutralForeground1
  },
  svgWrap: {
    width: '100%',
    overflowX: 'auto'
  },
  detailBanner: {
    padding: '8px 12px',
    borderRadius: tokens.borderRadiusMedium,
    backgroundColor: tokens.colorNeutralBackground2,
    border: `1px solid ${tokens.colorNeutralStroke2}`,
    display: 'flex',
    flexDirection: 'column',
    gap: '2px'
  },
  bottomSplit: {
    display: 'grid',
    gridTemplateColumns: 'repeat(2, minmax(0, 1fr))',
    gap: '10px',
    '@media (max-width: 999px)': {
      gridTemplateColumns: 'minmax(0, 1fr)'
    }
  }
});

interface ArchitectureDiagramsViewProps {
  snapshot: DashboardSnapshot;
  isDark: boolean;
  onOpenLive: () => void;
  onOpenMatrix: () => void;
}

export function ArchitectureDiagramsView({
  snapshot,
  isDark,
  onOpenLive,
  onOpenMatrix
}: ArchitectureDiagramsViewProps) {
  const styles = useStyles();
  const [selectedTopology, setSelectedTopology] = useState<TopologyNodeId>('subagents');
  const [selectedStage, setSelectedStage] = useState<LifecycleStageId>('in-progress');

  const model = buildArchitectureDiagramModel(snapshot, isDark);
  const { summary, summaryTone } = model;

  return (
    <div className={styles.root}>
      {/* Overview header card */}
      <Card className={styles.introCard} appearance="filled">
        <div className={styles.introRow}>
          <div style={{ display: 'flex', alignItems: 'center', gap: 10, flexWrap: 'wrap' }}>
            <BranchFork16Regular aria-hidden="true" />
            <Text weight="semibold" size={400}>
              System Architecture, Agent Hierarchy &amp; Live Workflow Diagrams
            </Text>
            <StatusBadge tone={summaryTone}>
              <span className="tabular">
                {summary.standingMonitorsOnline}/{summary.standingMonitorsTotal} Monitors ·{' '}
                Sub-Agents: {formatSubAgentCounts(summary)}
              </span>
            </StatusBadge>
          </div>

          <div style={{ display: 'flex', alignItems: 'center', gap: 8, flexWrap: 'wrap' }}>
            <Text size={200} style={{ color: tokens.colorNeutralForeground2 }}>
              Click or focus any block in the diagrams below for plain-English context.
            </Text>
            <Button
              size="small"
              appearance="subtle"
              icon={<ArrowRight16Regular />}
              iconPosition="after"
              onClick={onOpenLive}
            >
              Back to Live
            </Button>
          </div>
        </div>
      </Card>

      {/* Multi-Project Architecture */}
      <Card className={styles.card} appearance="filled" aria-label="Multi-Project Architecture">
        <div className={styles.cardHeader}>
          <h2 className={styles.sectionTitle}>Multi-Project Architecture</h2>
          <div style={{ display: 'flex', gap: 8, flexWrap: 'wrap' }}>
            <ContextChip appearance="tint">SwarmBus v2.2</ContextChip>
            <ContextChip appearance="tint">
              {model.workspaceCount} Draggable Project {model.workspaceCount === 1 ? 'Workspace' : 'Workspaces'}
            </ContextChip>
          </div>
        </div>
        <ul
          aria-label="Virtual Project Master Pods and shared coordination layer"
          style={{
            margin: 0,
            padding: 0,
            listStyle: 'none',
            display: 'grid',
            gridTemplateColumns: 'repeat(auto-fit, minmax(240px, 1fr))',
            gap: 10
          }}
        >
          {model.multiProjectPodCards.map((node) => (
            <li
              key={node.name}
              style={{
                padding: '10px 12px',
                borderRadius: tokens.borderRadiusMedium,
                border: `1px solid ${tokens.colorNeutralStroke2}`,
                backgroundColor: tokens.colorNeutralBackground2
              }}
            >
              <Text weight="semibold" size={300} block>
                {node.name}
              </Text>
              <Text size={200} style={{ color: tokens.colorNeutralForeground2 }}>
                {node.body}
              </Text>
            </li>
          ))}
        </ul>
      </Card>

      <ArchitectureTopologyCard
        model={model}
        selectedTopology={selectedTopology}
        onSelectTopology={setSelectedTopology}
        isDark={isDark}
        styles={styles}
      />

      <ArchitectureLifecycleAndBoundaryCards
        model={model}
        selectedStage={selectedStage}
        onSelectStage={setSelectedStage}
        onOpenMatrix={onOpenMatrix}
        styles={styles}
      />
    </div>
  );
}
