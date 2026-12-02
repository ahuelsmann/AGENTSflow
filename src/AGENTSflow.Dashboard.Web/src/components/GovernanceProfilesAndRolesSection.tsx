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
import { ModelBadge, ProfileBadge, RoleBadge } from './RoleAndModelIcons';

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
  return (
    <>
      {/* Capability Profiles (P1-P4) & Model Mapping */}
      <Card
        className={styles.card}
        appearance="filled"
        aria-label="Capability Profiles and Model Mapping"
      >
        <div className={styles.cardHeader}>
          <h2 className={styles.title}>Capability Profiles (P1–P4) &amp; Model Mapping</h2>
        </div>

        <div className={styles.tableScroll}>
          <Table size="small" aria-label="Capability profiles table">
            <TableHeader>
              <TableRow>
                <TableHeaderCell style={{ width: '10%' }}>Profile</TableHeaderCell>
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
          </div>

          <div className={styles.tableScroll}>
            <Table size="small" aria-label="Roles matrix table">
              <TableHeader>
                <TableRow>
                  <TableHeaderCell style={{ width: '26%' }}>Role</TableHeaderCell>
                  <TableHeaderCell style={{ width: '22%' }}>Profile</TableHeaderCell>
                  <TableHeaderCell style={{ width: '52%' }}>Responsibility</TableHeaderCell>
                </TableRow>
              </TableHeader>
              <TableBody>
                {filteredRoles.map((role) => (
                  <TableRow key={role.role}>
                    <TableCell className={styles.tableCell}>
                      <RoleBadge role={role.role} isDark={isDark} compact />
                    </TableCell>
                    <TableCell className={styles.tableCell}>
                      <span className={styles.wrapPill}>{role.profiles}</span>
                    </TableCell>
                    <TableCell className={styles.tableCell}>{role.responsibility}</TableCell>
                  </TableRow>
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
