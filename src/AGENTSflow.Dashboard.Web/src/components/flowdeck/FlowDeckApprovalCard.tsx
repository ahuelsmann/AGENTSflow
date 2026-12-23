import { useState } from 'react';
import {
  Badge,
  Button,
  Input,
  MessageBar,
  MessageBarBody,
  Text,
  makeStyles,
  tokens
} from '@fluentui/react-components';
import {
  CheckmarkCircle16Regular,
  DismissCircle16Regular,
  ShieldTask16Regular
} from '@fluentui/react-icons';
import { FlowDeckCommandError } from '../../api/flowDeckApi';
import { formatRelativeTimeEn } from '../../api/dashboardClient';
import { getStatusStyles, getToneStyles } from '../../theme/mobaFluentTheme';
import type {
  FlowDeckApprovalDecision,
  FlowDeckApprovalDto,
  ResolveApprovalRequest
} from '../../types/flowdeckTypes';
import { MarkdownReader } from '../MarkdownReader';
import { resolveToolTone } from '../RoleAndModelIcons';
import { ContextChip } from '../shared/ContextChip';

const useStyles = makeStyles({
  card: {
    display: 'flex',
    flexDirection: 'column',
    gap: '10px',
    padding: '12px 14px',
    borderRadius: tokens.borderRadiusMedium,
    backgroundColor: tokens.colorNeutralBackground2
  },
  topRow: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    gap: '8px',
    flexWrap: 'wrap'
  },
  metaGroup: {
    display: 'inline-flex',
    alignItems: 'center',
    gap: '6px',
    flexWrap: 'wrap'
  },
  title: {
    margin: 0,
    fontSize: tokens.fontSizeBase300,
    fontWeight: tokens.fontWeightSemibold,
    color: tokens.colorNeutralForeground1
  },
  summaryBox: {
    padding: '8px 10px',
    borderRadius: tokens.borderRadiusSmall,
    backgroundColor: tokens.colorNeutralBackground1,
    border: `1px solid ${tokens.colorNeutralStroke2}`
  },
  controlsRow: {
    display: 'flex',
    alignItems: 'center',
    gap: '8px',
    flexWrap: 'wrap'
  },
  noteInput: {
    flex: '1 1 220px'
  },
  actionBtns: {
    display: 'inline-flex',
    alignItems: 'center',
    gap: '6px'
  }
});

function formatApprovalKind(kind: string): string {
  switch (kind) {
    case 'plan_approval':
      return 'Plan Approval';
    case 'escalation':
      return 'Escalation';
    case 'permission_request':
      return 'Permission Request';
    case 'round_breaker':
      return 'Round Breaker';
    default:
      return kind.replace(/_/g, ' ');
  }
}

export interface FlowDeckApprovalCardProps {
  approval: FlowDeckApprovalDto;
  canResolveApprovals: boolean;
  onResolve: (request: ResolveApprovalRequest) => Promise<void>;
  nowMs: number;
  isDark: boolean;
}

export function FlowDeckApprovalCard({
  approval,
  canResolveApprovals,
  onResolve,
  nowMs,
  isDark
}: FlowDeckApprovalCardProps) {
  const styles = useStyles();
  const [note, setNote] = useState('');
  const [submitting, setSubmitting] = useState<FlowDeckApprovalDecision | null>(null);
  const [errorBanner, setErrorBanner] = useState<{ status?: number; message: string } | null>(null);

  const isPending = approval.status === 'pending';
  const statusKey =
    approval.status === 'approved'
      ? 'ok'
      : approval.status === 'rejected'
        ? 'danger'
        : isPending
          ? 'warn'
          : 'neutral';
  const borderStatus = getStatusStyles(statusKey, isDark);
  const requesterTone = getToneStyles(resolveToolTone(approval.requestedBy), isDark);

  const handleDecision = async (decision: FlowDeckApprovalDecision) => {
    setSubmitting(decision);
    setErrorBanner(null);
    try {
      await onResolve({
        approvalId: approval.approvalId,
        expectedVersion: approval.version,
        expectedSubjectRef: approval.subjectRef,
        decision,
        note: note.trim()
      });
      setNote('');
    } catch (err) {
      if (err instanceof FlowDeckCommandError) {
        setErrorBanner({ status: err.status, message: err.message });
      } else {
        const msg = err instanceof Error ? err.message : 'Unable to submit approval decision.';
        setErrorBanner({ message: msg });
      }
    } finally {
      setSubmitting(null);
    }
  };

  const canAct = canResolveApprovals && isPending && submitting === null;

  return (
    <article
      className={styles.card}
      style={{ border: `1px solid ${borderStatus.border}` }}
      aria-label={`${formatApprovalKind(approval.kind)} card ${approval.approvalId}`}
    >
      <div className={styles.topRow}>
        <div className={styles.metaGroup}>
          <ShieldTask16Regular style={{ color: borderStatus.fg }} aria-hidden="true" />
          <Badge appearance="tint" color={isPending ? 'warning' : 'subtle'}>
            {formatApprovalKind(approval.kind)}
          </Badge>
          <span
            style={{
              display: 'inline-flex',
              alignItems: 'center',
              padding: '2px 8px',
              borderRadius: tokens.borderRadiusSmall,
              backgroundColor: requesterTone.bg,
              border: `1px solid ${requesterTone.border}`,
              color: requesterTone.fg,
              fontSize: tokens.fontSizeBase200,
              fontWeight: tokens.fontWeightSemibold
            }}
          >
            {approval.requestedBy}
          </span>
          <ContextChip appearance="outline" className="mono" title="Subject Git Ref / SHA">
            {approval.subjectRef}
          </ContextChip>
          <ContextChip appearance="outline" className="mono">
            v{approval.version}
          </ContextChip>
        </div>

        <div className={styles.metaGroup}>
          <Badge
            appearance="tint"
            color={
              approval.status === 'approved'
                ? 'success'
                : approval.status === 'rejected'
                  ? 'danger'
                  : isPending
                    ? 'warning'
                    : 'subtle'
            }
          >
            {approval.status}
          </Badge>
          <Text size={200} className="tabular" style={{ color: tokens.colorNeutralForeground3 }}>
            {formatRelativeTimeEn(approval.createdAtUtc, nowMs)}
          </Text>
        </div>
      </div>

      {approval.title ? <h3 className={styles.title}>{approval.title}</h3> : null}

      <div className={styles.summaryBox}>
        <MarkdownReader content={approval.summaryMarkdown || '_No summary provided._'} />
      </div>

      {errorBanner && (
        <MessageBar
          intent={errorBanner.status === 409 || errorBanner.status === 410 ? 'warning' : 'error'}
          role="alert"
        >
          <MessageBarBody>
            {errorBanner.status ? `HTTP ${errorBanner.status}: ` : ''}
            {errorBanner.message}
          </MessageBarBody>
        </MessageBar>
      )}

      {isPending ? (
        <div className={styles.controlsRow}>
          <Input
            size="small"
            className={styles.noteInput}
            value={note}
            onChange={(_, data) => setNote(data.value)}
            placeholder="Optional decision note…"
            aria-label={`Decision note for ${approval.approvalId}`}
            disabled={!canAct}
          />
          <div className={styles.actionBtns}>
            <Button
              size="small"
              appearance="primary"
              icon={<CheckmarkCircle16Regular />}
              disabled={!canAct}
              onClick={() => void handleDecision('approved')}
            >
              Approve
            </Button>
            <Button
              size="small"
              appearance="secondary"
              icon={<DismissCircle16Regular />}
              disabled={!canAct}
              onClick={() => void handleDecision('rejected')}
            >
              Reject
            </Button>
          </div>
        </div>
      ) : approval.decisionNote ? (
        <Text size={200} style={{ color: tokens.colorNeutralForeground2 }}>
          Note: {approval.decisionNote}
        </Text>
      ) : null}
    </article>
  );
}
