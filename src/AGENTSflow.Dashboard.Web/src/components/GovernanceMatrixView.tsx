import { Fragment, useState } from 'react';
import {
  Badge,
  Button,
  Card,
  MessageBar,
  MessageBarBody,
  Table,
  TableBody,
  TableCell,
  TableHeader,
  TableHeaderCell,
  TableRow,
  Text,
  ToggleButton,
  tokens
} from '@fluentui/react-components';
import {
  ArrowRight16Regular,
  BranchRequest16Regular,
  CheckmarkCircle16Regular,
  ChevronDown16Regular,
  ChevronRight16Regular
} from '@fluentui/react-icons';
import { fetchRuleDiff } from '../api/dashboardClient';
import type {
  AgentSyncItem,
  ConfigDocsScope,
  GovernanceResponse,
  RuleDiffResponse
} from '../types/dashboard';
import { GlossaryTooltip } from './GlossaryTooltip';
import { useGovernanceMatrixStyles } from './governanceMatrixStyles';
import { GovernanceProfilesAndRolesSection } from './GovernanceProfilesAndRolesSection';
import { RuleDiffPreview, SyncBadge } from './GovernanceRuleDiffPreview';
import { ModelBadge, normalizeRoleProfile, ProfileBadge, RoleBadge } from './RoleAndModelIcons';
import { ContextChip } from './shared/ContextChip';

interface GovernanceMatrixViewProps {
  governance: GovernanceResponse;
  onlyDrift: boolean;
  onOnlyDriftChange: (value: boolean) => void;
  isDark: boolean;
  onOpenDoc?: (scope: ConfigDocsScope, relativePath: string) => void;
}

const GIT_STRATEGY_INVARIANTS = [
  {
    title: '1. Small Batches on main',
    detail: '1 worktree slice = 1 focused concern (~25 files / ~400 lines); no long-running branches.'
  },
  {
    title: '2. Worktree Isolation',
    detail: 'Every active slice runs in its own Git worktree; main stays clean at all times.'
  },
  {
    title: '3. Merge, Never Rebase',
    detail: 'BEHIND branches merge main in locally; shared branches are never rebased or force-pushed.'
  },
  {
    title: '4. One Writer · Area Locks · Code WIP <= 3',
    detail: 'Single writer per branch, non-overlapping locks, max 3 open code slices (Class L docs excluded).'
  },
  {
    title: '5. Verified Direct-to-Main Integration',
    detail: 'Integrated directly to main only after green CI/Release/lint gates, Sonar = 0, and non-writing Frontier PASS.'
  }
];

export function formatRoleTierLabel(tier: string | null | undefined): 'Core' | 'On-Demand' | 'Unknown' | null {
  const normalized = (tier ?? '').trim().toLowerCase();
  if (!normalized) {
    return null;
  }
  if (normalized === 'core') {
    return 'Core';
  }
  if (normalized === 'on-demand') {
    return 'On-Demand';
  }
  return 'Unknown';
}

const LEGACY_PROFILE_TOKENS: Record<string, string> = {
  Architect: 'P1',
  Systems: 'P2',
  Creative: 'P3',
  Builder: 'P4'
};

function matchesProfileFilter(profilesText: string | null | undefined, profileFilter: string): boolean {
  if (profileFilter === 'ALL') {
    return true;
  }
  const upper = (profilesText ?? '').toUpperCase();
  if (upper.includes(profileFilter.toUpperCase())) {
    return true;
  }
  const legacyToken = LEGACY_PROFILE_TOKENS[profileFilter];
  return legacyToken ? upper.includes(legacyToken) : false;
}

function rowKey(agent: AgentSyncItem): string {
  return `${agent.tool}::${agent.kind}::${agent.fileName}`;
}

export function GovernanceMatrixView({
  governance,
  onlyDrift,
  onOnlyDriftChange,
  isDark,
  onOpenDoc
}: GovernanceMatrixViewProps) {
  const styles = useGovernanceMatrixStyles();
  const [profileFilter, setProfileFilter] = useState<string>('ALL');
  const [tierFilter, setTierFilter] = useState<string>('ALL');
  const [riskFilter, setRiskFilter] = useState<string>('ALL');

  const [expandedKey, setExpandedKey] = useState<string | null>(null);
  const [diffCache, setDiffCache] = useState<Record<string, RuleDiffResponse>>({});
  const [loadingKey, setLoadingKey] = useState<string | null>(null);
  const [diffError, setDiffError] = useState<Record<string, string>>({});

  const driftTotal = governance.driftCount + governance.missingCount;

  const roleProfilesById = new Map<string, string>();
  for (const role of governance.roles) {
    const match = /\(([^)]+)\)\s*$/.exec(role.role);
    if (match?.[1]) {
      roleProfilesById.set(match[1].trim().toLowerCase(), role.profiles);
    }
  }

  const filteredAgents = governance.agents.filter((agent) => {
    if (onlyDrift && agent.syncStatus === 'synced') {
      return false;
    }
    if (profileFilter !== 'ALL') {
      const mappedProfiles = roleProfilesById.get(agent.name.trim().toLowerCase());
      const profileMatches = mappedProfiles !== undefined
        ? matchesProfileFilter(mappedProfiles, profileFilter)
        : normalizeRoleProfile(agent.profileHint) === profileFilter;
      if (!profileMatches) {
        return false;
      }
    }
    if (tierFilter !== 'ALL' && (agent.tier ?? '').toLowerCase() !== tierFilter) {
      return false;
    }
    return true;
  });

  const filteredRoles = governance.roles.filter((role) => {
    if (!matchesProfileFilter(role.profiles, profileFilter)) {
      return false;
    }
    if (tierFilter !== 'ALL' && (role.tier ?? '').toLowerCase() !== tierFilter) {
      return false;
    }
    return true;
  });

  const filteredRiskClasses = governance.riskClasses.filter((rc) => {
    if (riskFilter === 'ALL') {
      return true;
    }
    return rc.code.toUpperCase() === riskFilter;
  });

  const handleToggleDiff = async (agent: AgentSyncItem) => {
    const key = rowKey(agent);
    if (expandedKey === key) {
      setExpandedKey(null);
      return;
    }

    setExpandedKey(key);
    if (diffCache[key]) {
      return;
    }

    setLoadingKey(key);
    setDiffError((prev) => {
      const copy = { ...prev };
      delete copy[key];
      return copy;
    });

    try {
      const diff = await fetchRuleDiff(agent.tool, agent.kind, agent.fileName);
      setDiffCache((prev) => ({ ...prev, [key]: diff }));
    } catch (err) {
      const msg = err instanceof Error ? err.message : 'Unable to load diff.';
      setDiffError((prev) => ({ ...prev, [key]: msg }));
    } finally {
      setLoadingKey(null);
    }
  };

  return (
    <div className={styles.stack}>
      {/* Git & Delivery Strategy Reference */}
      <Card className={styles.card} appearance="filled" aria-label="Git and Delivery Strategy">
        <div className={styles.cardHeader}>
          <div className={styles.titleGroup}>
            <BranchRequest16Regular aria-hidden="true" />
            <h2 className={styles.title}>Git &amp; Delivery Strategy</h2>
            <Badge appearance="tint" color="subtle" shape="rounded">
              Workspace Invariants
            </Badge>
          </div>

          {onOpenDoc && (
            <div style={{ display: 'flex', flexWrap: 'wrap', gap: 6 }}>
              <Button
                size="small"
                appearance="subtle"
                icon={<ArrowRight16Regular />}
                iconPosition="after"
                onClick={() => onOpenDoc('agentsflow', 'manifest.md')}
              >
                Manifest
              </Button>
              <Button
                size="small"
                appearance="subtle"
                icon={<ArrowRight16Regular />}
                iconPosition="after"
                onClick={() => onOpenDoc('agentsflow', 'docs/delivery-workflow.md')}
              >
                Delivery Workflow
              </Button>
            </div>
          )}
        </div>

        <div className={styles.strategyGrid}>
          {GIT_STRATEGY_INVARIANTS.map((item) => (
            <div key={item.title} className={styles.strategyTile}>
              <Text weight="semibold" size={200}>
                {item.title}
              </Text>
              <Text size={200} style={{ color: tokens.colorNeutralForeground2 }}>
                {item.detail}
              </Text>
            </div>
          ))}
        </div>
      </Card>

      {driftTotal === 0 ? (
        <MessageBar intent="success">
          <MessageBarBody>
            <strong>In Sync:</strong> All {governance.syncedCount} local agents and rules match the
            AGENTSflow target baseline.
          </MessageBarBody>
        </MessageBar>
      ) : (
        <MessageBar intent="warning">
          <MessageBarBody>
            <strong>Drift Detected:</strong> {governance.driftCount} drift(s) and{' '}
            {governance.missingCount} missing mapping(s) between local machine (Actual) and AGENTSflow
            (Target).
          </MessageBarBody>
        </MessageBar>
      )}

      {/* Filter Bar */}
      <div className={styles.filterBar} role="region" aria-label="Matrix filters">
        <div className={styles.filterGroup}>
          <Text size={200} weight="semibold" style={{ color: tokens.colorNeutralForeground2 }}>
            Role:
          </Text>
          {['ALL', 'Architect', 'Systems', 'Creative', 'Builder'].map((p) => (
            <ToggleButton
              key={p}
              size="small"
              appearance={profileFilter === p ? 'primary' : 'subtle'}
              checked={profileFilter === p}
              onClick={() => setProfileFilter(p)}
            >
              {p === 'ALL' ? 'All' : p}
            </ToggleButton>
          ))}
        </div>

        <div className={styles.filterGroup}>
          <Text size={200} weight="semibold" style={{ color: tokens.colorNeutralForeground2 }}>
            Tier:
          </Text>
          {[
            { id: 'ALL', label: 'All' },
            { id: 'core', label: 'Core' },
            { id: 'on-demand', label: 'On-Demand' }
          ].map((t) => (
            <ToggleButton
              key={t.id}
              size="small"
              appearance={tierFilter === t.id ? 'primary' : 'subtle'}
              checked={tierFilter === t.id}
              onClick={() => setTierFilter(t.id)}
            >
              {t.label}
            </ToggleButton>
          ))}
        </div>

        <div className={styles.filterGroup}>
          <Text size={200} weight="semibold" style={{ color: tokens.colorNeutralForeground2 }}>
            Risk Class:
          </Text>
          {['ALL', 'H', 'M', 'L'].map((r) => (
            <ToggleButton
              key={r}
              size="small"
              appearance={riskFilter === r ? 'primary' : 'subtle'}
              checked={riskFilter === r}
              onClick={() => setRiskFilter(r)}
            >
              {r === 'ALL' ? 'All' : `Class ${r}`}
            </ToggleButton>
          ))}
        </div>

        <ToggleButton
          size="small"
          appearance={onlyDrift ? 'primary' : 'subtle'}
          checked={onlyDrift}
          onClick={() => onOnlyDriftChange(!onlyDrift)}
        >
          <span className="tabular">Drift Only ({driftTotal})</span>
        </ToggleButton>
      </div>

      {/* Rules State · Actual vs. Target */}
      <Card className={styles.card} appearance="filled" aria-label="Rules State Actual vs Target">
        <div className={styles.cardHeader}>
          <div className={styles.titleGroup}>
            <h2 className={styles.title}>Rules State · Actual vs. Target</h2>
            <GlossaryTooltip term="Drift" iconOnly />
          </div>
          <Badge appearance="tint" color="subtle" shape="rounded">
            <span className="tabular">
              {filteredAgents.length === 1 ? '1 Entry' : `${filteredAgents.length} Entries`}
            </span>
          </Badge>
        </div>

        {filteredAgents.length === 0 ? (
          <div className={styles.emptyState}>
            <CheckmarkCircle16Regular style={{ width: 22, height: 22 }} aria-hidden="true" />
            <Text weight="semibold">No matching entries for active filters</Text>
            <Text size={200}>
              All local rules match AGENTSflow or matching rows are hidden by current filters.
            </Text>
          </div>
        ) : (
          <div className={styles.tableScroll}>
            <Table size="small" aria-label="Agent and rule sync table">
              <TableHeader>
                <TableRow>
                  <TableHeaderCell style={{ width: '34%' }}>Name &amp; File</TableHeaderCell>
                  <TableHeaderCell style={{ width: '14%' }}>Tool / Type</TableHeaderCell>
                  <TableHeaderCell style={{ width: '10%' }}>Profile</TableHeaderCell>
                  <TableHeaderCell style={{ width: '22%' }}>Sync Status</TableHeaderCell>
                  <TableHeaderCell style={{ width: '20%' }}>Hashes (Actual / Target)</TableHeaderCell>
                </TableRow>
              </TableHeader>
              <TableBody>
                {filteredAgents.map((agent) => {
                  const key = rowKey(agent);
                  const isExpanded = expandedKey === key;
                  const cachedDiff = diffCache[key];
                  const rowError = diffError[key];

                  return (
                    <Fragment key={key}>
                      <TableRow>
                        <TableCell className={styles.tableCell}>
                          <div style={{ display: 'flex', flexDirection: 'column', gap: 4 }}>
                            <div style={{ display: 'flex', flexWrap: 'wrap', alignItems: 'center', gap: 6 }}>
                              <RoleBadge
                                role={agent.kind === 'rule' ? 'rule' : agent.name}
                                label={agent.name}
                                isDark={isDark}
                                compact
                              />
                              {formatRoleTierLabel(agent.tier) && (
                                <ContextChip appearance="outline" size="small">
                                  {formatRoleTierLabel(agent.tier)}
                                </ContextChip>
                              )}
                            </div>
                            <Text size={200} className="mono" style={{ color: tokens.colorNeutralForeground2 }}>
                              {agent.fileName}
                            </Text>
                            {agent.eligibleModels && agent.eligibleModels.length > 0 && (
                              <div style={{ display: 'flex', flexWrap: 'wrap', gap: 4 }}>
                                {agent.eligibleModels.map((model, idx) => (
                                  <ModelBadge key={`${model}-${idx}`} model={model} isDark={isDark} mono={false} />
                                ))}
                              </div>
                            )}
                            {agent.description && (
                              <Text size={200} style={{ color: tokens.colorNeutralForeground2 }}>
                                {agent.description}
                              </Text>
                            )}
                          </div>
                        </TableCell>
                        <TableCell className={styles.tableCell}>
                          <div>{agent.tool}</div>
                          <Text size={200} style={{ color: tokens.colorNeutralForeground2 }}>
                            {agent.kind === 'rule' ? 'Rule' : 'Agent'}
                          </Text>
                        </TableCell>
                        <TableCell className={styles.tableCell}>
                          {agent.profileHint ? (
                            <GlossaryTooltip term={agent.profileHint}>
                              <ProfileBadge profile={agent.profileHint} isDark={isDark} />
                            </GlossaryTooltip>
                          ) : (
                            '–'
                          )}
                        </TableCell>
                        <TableCell className={styles.tableCell}>
                          <div
                            style={{
                              display: 'flex',
                              flexDirection: 'column',
                              gap: 4,
                              alignItems: 'flex-start'
                            }}
                          >
                            <SyncBadge status={agent.syncStatus} />
                            {agent.driftSummary && (
                              <Text size={200} style={{ color: tokens.colorNeutralForeground2 }}>
                                {agent.driftSummary}
                              </Text>
                            )}
                            {agent.syncStatus !== 'synced' && (
                              <Button
                                size="small"
                                appearance="subtle"
                                icon={isExpanded ? <ChevronDown16Regular /> : <ChevronRight16Regular />}
                                onClick={() => void handleToggleDiff(agent)}
                              >
                                {isExpanded ? 'Hide Diff' : 'Show Diff'}
                              </Button>
                            )}
                          </div>
                        </TableCell>
                        <TableCell className={`${styles.tableCell} mono`}>
                          <div>Actual: {agent.localHash ?? '–'}</div>
                          <div>Target: {agent.repoHash ?? '–'}</div>
                        </TableCell>
                      </TableRow>

                      {isExpanded && (
                        <TableRow>
                          <TableCell colSpan={5}>
                            <RuleDiffPreview
                              diff={cachedDiff}
                              loading={loadingKey === key}
                              error={rowError}
                              isDark={isDark}
                              styles={styles}
                            />
                          </TableCell>
                        </TableRow>
                      )}
                    </Fragment>
                  );
                })}
              </TableBody>
            </Table>
          </div>
        )}
      </Card>

      <GovernanceProfilesAndRolesSection
        profiles={governance.profiles}
        filteredRoles={filteredRoles}
        filteredRiskClasses={filteredRiskClasses}
        skills={governance.skills}
        isDark={isDark}
        styles={styles}
      />
    </div>
  );
}
