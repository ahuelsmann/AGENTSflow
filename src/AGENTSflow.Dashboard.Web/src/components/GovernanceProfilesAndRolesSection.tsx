import { Fragment } from 'react';
import {
  Badge,
  Card,
  Table,
  TableBody,
  TableCell,
  TableHeader,
  TableHeaderCell,
  TableRow,
  Text,
  tokens
} from '@fluentui/react-components';
import type {
  CapabilityProfileInfo,
  RiskClassInfo,
  RoleDefinitionInfo,
  SkillInfo
} from '../types/dashboard';
import { GlossaryTooltip } from './GlossaryTooltip';
import { formatRoleTierLabel } from './GovernanceMatrixView';
import { ModelBadge, ProfileBadge, RoleBadge } from './RoleAndModelIcons';
import { ContextChip } from './shared/ContextChip';

export interface GovernanceTablesStyles {
  stack: string;
  card: string;
  cardHeader: string;
  title: string;
  tableScroll: string;
  split: string;
  skillList: string;
  skillRow: string;
  tableCell: string;
  wrapPill: string;
  riskCellStack: string;
}

interface GovernanceProfilesAndRolesSectionProps {
  profiles: CapabilityProfileInfo[];
  filteredRoles: RoleDefinitionInfo[];
  filteredRiskClasses: RiskClassInfo[];
  skills: SkillInfo[];
  isDark: boolean;
  styles: GovernanceTablesStyles;
}

export function GovernanceProfilesAndRolesSection({
  profiles,
  filteredRoles,
  filteredRiskClasses,
  skills,
  isDark,
  styles
}: GovernanceProfilesAndRolesSectionProps) {
  const coreRoles = filteredRoles.filter((r) => (r.tier ?? '').toLowerCase() === 'core');
  const onDemandRoles = filteredRoles.filter((r) => (r.tier ?? '').toLowerCase() === 'on-demand');
  const otherRoles = filteredRoles.filter((r) => {
    const t = (r.tier ?? '').toLowerCase();
    return t !== 'core' && t !== 'on-demand';
  });
  const roleGroups = [
    ...(coreRoles.length > 0 ? [{ key: 'core', label: 'Core Roles (Daily)', roles: coreRoles }] : []),
    ...(onDemandRoles.length > 0
      ? [{ key: 'on-demand', label: 'On-Demand Gate Specialists', roles: onDemandRoles }]
      : []),
    ...(otherRoles.length > 0
      ? [
          {
            key: 'other',
            label: coreRoles.length > 0 || onDemandRoles.length > 0 ? 'Other / Unclassified Roles' : '',
            roles: otherRoles
          }
        ]
      : [])
  ];
  const coreCount = coreRoles.length;
  const onDemandCount = onDemandRoles.length;

  return (
    <>
      {/* Canonical Roles (Architect, Systems, Creative, Builder) & Model Affinity */}
      <Card
        className={styles.card}
        appearance="filled"
        aria-label="Role Profiles and Model Affinity"
      >
        <div className={styles.cardHeader}>
          <h2 className={styles.title}>
            Role Profiles (Architect · Systems · Creative · Builder) &amp; Model Affinity
          </h2>
        </div>

        <div className={styles.tableScroll}>
          <Table size="small" aria-label="Role profiles table">
            <TableHeader>
              <TableRow>
                <TableHeaderCell style={{ width: '10%' }}>Role</TableHeaderCell>
                <TableHeaderCell style={{ width: '22%' }}>Name</TableHeaderCell>
                <TableHeaderCell style={{ width: '30%' }}>Active Models &amp; Clients</TableHeaderCell>
                <TableHeaderCell style={{ width: '38%' }}>Strengths &amp; Typical Assignments</TableHeaderCell>
              </TableRow>
            </TableHeader>
            <TableBody>
              {profiles.map((p) => (
                <TableRow key={p.profile}>
                  <TableCell className={styles.tableCell}>
                    <GlossaryTooltip term={p.profile} showIcon>
                      <ProfileBadge profile={p.profile} isDark={isDark} />
                    </GlossaryTooltip>
                  </TableCell>
                  <TableCell className={styles.tableCell}>
                    <Text weight="semibold">{p.name}</Text>
                  </TableCell>
                  <TableCell className={styles.tableCell}>
                    <ModelBadge model={p.models} isDark={isDark} mono wrap />
                  </TableCell>
                  <TableCell className={styles.tableCell}>{p.strengths}</TableCell>
                </TableRow>
              ))}
            </TableBody>
          </Table>
        </div>
      </Card>

      {/* Bottom Split: Roles vs. Risk Classes + Skills */}
      <div className={styles.split}>
        <Card className={styles.card} appearance="filled" aria-label="Roles and Responsibilities">
          <div className={styles.cardHeader}>
            <h2 className={styles.title}>Roles &amp; Responsibilities</h2>
            {(coreCount > 0 || onDemandCount > 0) && (
              <div style={{ display: 'flex', flexWrap: 'wrap', gap: 6 }}>
                <Badge appearance="tint" color="subtle" shape="rounded">
                  Smart 4+4 Multi-Model
                </Badge>
                <Badge appearance="tint" color="subtle" shape="rounded">
                  <span className="tabular">{coreCount} Core</span>
                </Badge>
                <ContextChip appearance="outline">
                  <span className="tabular">{onDemandCount} On-Demand</span>
                </ContextChip>
              </div>
            )}
          </div>

          <div className={styles.tableScroll}>
            <Table size="small" aria-label="Roles matrix table">
              <TableHeader>
                <TableRow>
                  <TableHeaderCell style={{ width: '22%' }}>Role</TableHeaderCell>
                  <TableHeaderCell style={{ width: '16%' }}>Tier &amp; Profile</TableHeaderCell>
                  <TableHeaderCell style={{ width: '26%' }}>Eligible Models (&gt;= 2)</TableHeaderCell>
                  <TableHeaderCell style={{ width: '36%' }}>Responsibility</TableHeaderCell>
                </TableRow>
              </TableHeader>
              <TableBody>
                {roleGroups.map((group) => (
                  <Fragment key={group.key}>
                    {group.label && (
                      <TableRow>
                        <TableCell colSpan={4} className={styles.tableCell}>
                          <Text size={200} weight="semibold" style={{ color: tokens.colorNeutralForeground2 }}>
                            {group.label} ({group.roles.length})
                          </Text>
                        </TableCell>
                      </TableRow>
                    )}
                    {group.roles.map((role) => {
                      const tierLabel = formatRoleTierLabel(role.tier);
                      return (
                        <TableRow key={role.role}>
                          <TableCell className={styles.tableCell}>
                            <RoleBadge role={role.role} isDark={isDark} compact />
                          </TableCell>
                          <TableCell className={styles.tableCell}>
                            <div style={{ display: 'flex', flexDirection: 'column', alignItems: 'flex-start', gap: 4 }}>
                              {tierLabel && (
                                <ContextChip appearance="outline" size="small">
                                  {tierLabel}
                                </ContextChip>
                              )}
                              <span className={styles.wrapPill}>{role.profiles}</span>
                            </div>
                          </TableCell>
                          <TableCell className={styles.tableCell}>
                            {role.eligibleModels && role.eligibleModels.length > 0 ? (
                              <div style={{ display: 'flex', flexWrap: 'wrap', gap: 4 }}>
                                {role.eligibleModels.map((model, idx) => (
                                  <ModelBadge key={`${model}-${idx}`} model={model} isDark={isDark} mono={false} />
                                ))}
                              </div>
                            ) : (
                              <Text size={200} style={{ color: tokens.colorNeutralForeground2 }}>
                                –
                              </Text>
                            )}
                          </TableCell>
                          <TableCell className={styles.tableCell}>{role.responsibility}</TableCell>
                        </TableRow>
                      );
                    })}
                  </Fragment>
                ))}
              </TableBody>
            </Table>
          </div>
        </Card>

        <div className={styles.stack}>
          <Card className={styles.card} appearance="filled" aria-label="Risk Classes H M L">
            <div className={styles.cardHeader}>
              <h2 className={styles.title}>Risk Classes (H / M / L)</h2>
            </div>

            <div className={styles.tableScroll}>
              <Table size="small" aria-label="Risk classes table">
                <TableHeader>
                  <TableRow>
                    <TableHeaderCell>Class</TableHeaderCell>
                    <TableHeaderCell>Domain &amp; Repo Scope</TableHeaderCell>
                    <TableHeaderCell>Team &amp; Review Rule</TableHeaderCell>
                  </TableRow>
                </TableHeader>
                <TableBody>
                  {filteredRiskClasses.map((rc) => (
                    <TableRow key={rc.code}>
                      <TableCell className={styles.tableCell}>
                        <div className={styles.riskCellStack}>
                          <GlossaryTooltip term={rc.code} showIcon>
                            <Badge
                              appearance="outline"
                              color={
                                rc.code === 'H'
                                  ? 'danger'
                                  : rc.code === 'M'
                                    ? 'warning'
                                    : 'success'
                              }
                              shape="rounded"
                            >
                              Class {rc.code}
                            </Badge>
                          </GlossaryTooltip>
                          <Text size={200} style={{ color: tokens.colorNeutralForeground2 }}>
                            {rc.name}
                          </Text>
                        </div>
                      </TableCell>
                      <TableCell className={styles.tableCell}>{rc.areas}</TableCell>
                      <TableCell className={styles.tableCell}>{rc.requiredDiversity}</TableCell>
                    </TableRow>
                  ))}
                </TableBody>
              </Table>
            </div>
          </Card>

          <Card className={styles.card} appearance="filled" aria-label="Versioned Skills in AGENTSflow">
            <div className={styles.cardHeader}>
              <h2 className={styles.title}>Skills ({skills.length})</h2>
            </div>

            <div className={styles.skillList}>
              {skills.map((skill) => (
                <div key={skill.name} className={styles.skillRow}>
                  <div style={{ display: 'flex', flexDirection: 'column', gap: 2, minWidth: 0 }}>
                    <Text weight="semibold" size={200}>
                      {skill.name}
                    </Text>
                    <Text size={200} style={{ color: tokens.colorNeutralForeground2 }}>
                      {skill.description}
                    </Text>
                  </div>
                  <span className={`${styles.wrapPill} mono`}>{skill.relativePath}</span>
                </div>
              ))}
            </div>
          </Card>
        </div>
      </div>
    </>
  );
}
