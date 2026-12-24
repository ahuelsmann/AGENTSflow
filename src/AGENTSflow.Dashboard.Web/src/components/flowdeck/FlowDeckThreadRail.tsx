import { useRef, type KeyboardEvent } from 'react';
import {
  Badge,
  Card,
  CounterBadge,
  Text,
  makeStyles,
  mergeClasses,
  tokens
} from '@fluentui/react-components';
import { ChatMultiple16Regular, ShieldTask16Regular } from '@fluentui/react-icons';
import { formatRelativeTimeEn } from '../../api/dashboardClient';
import { getStatusStyles } from '../../theme/mobaFluentTheme';
import type { FlowDeckThreadDto } from '../../types/flowdeckTypes';
import { formatWorkspaceDisplayName, type ProjectScopeInfo } from '../shared/projectScope';
import { ContextChip } from '../shared/ContextChip';

const useStyles = makeStyles({
  pane: {
    display: 'flex',
    flexDirection: 'column',
    gap: '10px',
    padding: '14px',
    backgroundColor: tokens.colorNeutralBackground1,
    border: `1px solid ${tokens.colorNeutralStroke2}`,
    height: '100%',
    minHeight: 0,
    '@media (max-width: 1199px)': {
      maxHeight: '520px'
    }
  },
  header: {
    display: 'flex',
    flexDirection: 'column',
    gap: '8px',
    paddingBottom: '8px',
    borderBottom: `1px solid ${tokens.colorNeutralStroke2}`
  },
  titleRow: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    gap: '8px',
    flexWrap: 'wrap'
  },
  headingGroup: {
    display: 'inline-flex',
    alignItems: 'center',
    gap: '6px'
  },
  heading: {
    margin: 0,
    fontSize: tokens.fontSizeBase400,
    fontWeight: tokens.fontWeightSemibold,
    color: tokens.colorNeutralForeground1
  },
  metaRow: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    gap: '6px',
    flexWrap: 'wrap'
  },
  list: {
    flex: '1 1 auto',
    minHeight: 0,
    display: 'flex',
    flexDirection: 'column',
    gap: '6px',
    overflowY: 'auto',
    paddingRight: '2px'
  },
  threadBtn: {
    appearance: 'none',
    width: '100%',
    textAlign: 'left',
    cursor: 'pointer',
    display: 'flex',
    flexDirection: 'column',
    gap: '6px',
    padding: '10px 12px',
    borderRadius: tokens.borderRadiusMedium,
    backgroundColor: tokens.colorNeutralBackground2,
    border: `1px solid ${tokens.colorNeutralStroke2}`,
    color: tokens.colorNeutralForeground1,
    fontFamily: 'inherit',
    transitionProperty: 'background-color, border-color',
    transitionDuration: '120ms',
    ':hover': {
      backgroundColor: tokens.colorNeutralBackground3
    },
    ':focus-visible': {
      outline: `2px solid ${tokens.colorStrokeFocus2}`,
      outlineOffset: '2px'
    }
  },
  threadBtnSelected: {
    backgroundColor: tokens.colorSubtleBackgroundSelected,
    border: `1px solid ${tokens.colorBrandStroke1}`
  },
  threadTop: {
    display: 'flex',
    alignItems: 'flex-start',
    justifyContent: 'space-between',
    gap: '8px'
  },
  threadTitle: {
    fontSize: tokens.fontSizeBase300,
    fontWeight: tokens.fontWeightSemibold,
    lineHeight: tokens.lineHeightBase300,
    wordBreak: 'break-word'
  },
  threadBadges: {
    display: 'flex',
    alignItems: 'center',
    gap: '6px',
    flexWrap: 'wrap'
  },
  empty: {
    fontSize: tokens.fontSizeBase200,
    color: tokens.colorNeutralForeground3,
    padding: '12px 4px'
  }
});

export interface FlowDeckThreadRailProps {
  threads: FlowDeckThreadDto[];
  selectedThreadId: string | null;
  onSelectThread: (threadId: string) => void;
  totalPendingApprovals: number;
  scope?: ProjectScopeInfo;
  selectedWorkspaceLabel: string;
  nowMs: number;
  isDark: boolean;
}

export function FlowDeckThreadRail({
  threads,
  selectedThreadId,
  onSelectThread,
  totalPendingApprovals,
  scope,
  selectedWorkspaceLabel,
  nowMs,
  isDark
}: FlowDeckThreadRailProps) {
  const styles = useStyles();
  const buttonRefs = useRef<(HTMLButtonElement | null)[]>([]);
  const activeDotStyle = getStatusStyles('ok', isDark);
  const pendingBannerStyle = getStatusStyles(totalPendingApprovals > 0 ? 'warn' : 'neutral', isDark);

  const handleKeyDown = (event: KeyboardEvent<HTMLButtonElement>, index: number) => {
    if (threads.length === 0) {
      return;
    }
    let nextIndex: number | null = null;
    if (event.key === 'ArrowDown') {
      nextIndex = (index + 1) % threads.length;
    } else if (event.key === 'ArrowUp') {
      nextIndex = (index - 1 + threads.length) % threads.length;
    } else if (event.key === 'Home') {
      nextIndex = 0;
    } else if (event.key === 'End') {
      nextIndex = threads.length - 1;
    }

    if (nextIndex !== null) {
      event.preventDefault();
      const target = threads[nextIndex];
      onSelectThread(target.threadId);
      buttonRefs.current[nextIndex]?.focus();
    }
  };

  return (
    <aside aria-label="FlowDeck Thread Navigator">
      <Card className={styles.pane}>
        <div className={styles.header}>
          <div className={styles.titleRow}>
            <span className={styles.headingGroup}>
              <ChatMultiple16Regular aria-hidden="true" />
              <h2 className={styles.heading}>Threads</h2>
            </span>
            <ContextChip appearance="outline">
              {scope?.label ?? selectedWorkspaceLabel}
            </ContextChip>
          </div>

          <div className={styles.metaRow}>
            <span
              style={{
                display: 'inline-flex',
                alignItems: 'center',
                gap: 6,
                padding: '3px 8px',
                borderRadius: tokens.borderRadiusSmall,
                backgroundColor: pendingBannerStyle.bg,
                border: `1px solid ${pendingBannerStyle.border}`,
                color: pendingBannerStyle.fg,
                fontSize: tokens.fontSizeBase200,
                fontWeight: tokens.fontWeightSemibold
              }}
              aria-label={`Pending Approvals: ${totalPendingApprovals}`}
            >
              <ShieldTask16Regular aria-hidden="true" />
              <span>Pending Approvals</span>
              <CounterBadge
                count={totalPendingApprovals}
                showZero
                color={totalPendingApprovals > 0 ? 'important' : 'informative'}
                size="small"
              />
            </span>
          </div>
        </div>

        {threads.length === 0 ? (
          <Text className={styles.empty}>No orchestrator threads in this workspace scope.</Text>
        ) : (
          <div className={styles.list} role="listbox" aria-label="Conversation threads">
            {threads.map((thread, idx) => {
              const isSelected = thread.threadId === selectedThreadId;
              const hasAnySelected = threads.some((t) => t.threadId === selectedThreadId);
              const tabStop = isSelected || (!hasAnySelected && idx === 0) ? 0 : -1;
              const isActive = thread.status === 'active';
              const unread = thread.unreadCount ?? 0;
              const pending = thread.pendingApprovalCount ?? 0;

              return (
                <button
                  key={thread.threadId}
                  ref={(el) => {
                    buttonRefs.current[idx] = el;
                  }}
                  type="button"
                  role="option"
                  tabIndex={tabStop}
                  aria-selected={isSelected}
                  aria-current={isSelected ? 'true' : undefined}
                  className={mergeClasses(
                    styles.threadBtn,
                    isSelected && styles.threadBtnSelected
                  )}
                  onClick={() => onSelectThread(thread.threadId)}
                  onKeyDown={(e) => handleKeyDown(e, idx)}
                >
                  <div className={styles.threadTop}>
                    <span className={styles.threadTitle}>{thread.title}</span>
                    {isActive && (
                      <span
                        className="pulse-dot"
                        style={{ color: activeDotStyle.solid, marginTop: 5 }}
                        title="Active thread"
                        aria-label="Active"
                      />
                    )}
                  </div>

                  <div className={styles.threadBadges}>
                    <ContextChip appearance="outline" size="small">
                      {formatWorkspaceDisplayName(thread.workspaceId)}
                    </ContextChip>
                    {thread.issueNumber ? (
                      <Badge appearance="tint" color="subtle" size="small" className="mono">
                        #{thread.issueNumber}
                      </Badge>
                    ) : null}
                    {pending > 0 ? (
                      <Badge appearance="tint" color="warning" size="small">
                        {pending} Approval{pending === 1 ? '' : 's'}
                      </Badge>
                    ) : null}
                    {unread > 0 ? (
                      <Badge appearance="tint" color="warning" size="small">
                        {unread} Unread
                      </Badge>
                    ) : null}
                    <Text
                      size={100}
                      className="tabular"
                      style={{ color: tokens.colorNeutralForeground3, marginLeft: 'auto' }}
                    >
                      {formatRelativeTimeEn(thread.updatedAtUtc, nowMs)}
                    </Text>
                  </div>
                </button>
              );
            })}
          </div>
        )}
      </Card>
    </aside>
  );
}
