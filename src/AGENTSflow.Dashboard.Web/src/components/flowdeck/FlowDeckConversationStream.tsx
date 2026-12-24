import {
  Accordion,
  AccordionHeader,
  AccordionItem,
  AccordionPanel,
  Badge,
  Card,
  MessageBar,
  MessageBarBody,
  Text,
  makeStyles,
  tokens
} from '@fluentui/react-components';
import {
  Bot16Regular,
  Chat16Regular,
  Code16Regular,
  Flash16Regular,
  LockClosed16Regular
} from '@fluentui/react-icons';
import { formatAbsoluteEn, formatRelativeTimeEn } from '../../api/dashboardClient';
import { getToneStyles } from '../../theme/mobaFluentTheme';
import type {
  FlowDeckStreamItem,
  FlowDeckThreadDto,
  ResolveApprovalRequest,
  SubmitTurnPromptRequest
} from '../../types/flowdeckTypes';
import { MarkdownReader } from '../MarkdownReader';
import { resolveToolTone } from '../RoleAndModelIcons';
import { formatWorkspaceDisplayName } from '../shared/projectScope';
import { FlowDeckApprovalCard } from './FlowDeckApprovalCard';
import { FlowDeckComposerBar } from './FlowDeckComposerBar';
import { ContextChip } from '../shared/ContextChip';

const useStyles = makeStyles({
  pane: {
    display: 'flex',
    flexDirection: 'column',
    gap: '12px',
    padding: '14px 16px',
    backgroundColor: tokens.colorNeutralBackground1,
    border: `1px solid ${tokens.colorNeutralStroke2}`,
    height: '100%',
    minHeight: 0,
    '@media (max-width: 1199px)': {
      minHeight: '460px',
      maxHeight: '620px'
    }
  },
  header: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    gap: '10px',
    flexWrap: 'wrap',
    paddingBottom: '8px',
    borderBottom: `1px solid ${tokens.colorNeutralStroke2}`
  },
  titleGroup: {
    display: 'flex',
    alignItems: 'center',
    gap: '8px',
    flexWrap: 'wrap'
  },
  title: {
    margin: 0,
    fontSize: tokens.fontSizeBase400,
    fontWeight: tokens.fontWeightSemibold,
    color: tokens.colorNeutralForeground1
  },
  stream: {
    flex: '1 1 auto',
    minHeight: 0,
    display: 'flex',
    flexDirection: 'column',
    gap: '10px',
    overflowY: 'auto',
    paddingRight: '4px'
  },
  itemCard: {
    display: 'flex',
    flexDirection: 'column',
    gap: '6px',
    padding: '10px 12px',
    borderRadius: tokens.borderRadiusMedium,
    backgroundColor: tokens.colorNeutralBackground2,
    border: `1px solid ${tokens.colorNeutralStroke2}`
  },
  itemTop: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    gap: '8px',
    flexWrap: 'wrap'
  },
  metaBadges: {
    display: 'inline-flex',
    alignItems: 'center',
    gap: '6px',
    flexWrap: 'wrap'
  },
  eventList: {
    display: 'flex',
    flexDirection: 'column',
    gap: '8px'
  },
  eventRow: {
    display: 'flex',
    flexDirection: 'column',
    gap: '4px',
    padding: '8px 10px',
    borderRadius: tokens.borderRadiusSmall,
    backgroundColor: tokens.colorNeutralBackground1,
    border: `1px solid ${tokens.colorNeutralStroke2}`
  },
  empty: {
    fontSize: tokens.fontSizeBase200,
    color: tokens.colorNeutralForeground3,
    padding: '16px 4px'
  }
});

export interface FlowDeckConversationStreamProps {
  activeThread: FlowDeckThreadDto | null;
  streamItems: FlowDeckStreamItem[];
  actionsEnabled: boolean;
  canResolveApprovals: boolean;
  canDispatchTurns: boolean;
  onResolveApproval: (request: ResolveApprovalRequest) => Promise<void>;
  onSubmitPrompt: (request: SubmitTurnPromptRequest) => Promise<void>;
  nowMs: number;
  isDark: boolean;
}

export function FlowDeckConversationStream({
  activeThread,
  streamItems,
  actionsEnabled,
  canResolveApprovals,
  canDispatchTurns,
  onResolveApproval,
  onSubmitPrompt,
  nowMs,
  isDark
}: FlowDeckConversationStreamProps) {
  const styles = useStyles();
  const defaultOpenEvents = streamItems
    .filter((i) => i.itemType === 'event_group')
    .map((i) => i.id);

  return (
    <section aria-label="Orchestrator Conversation Stream">
      <Card className={styles.pane}>
        <div className={styles.header}>
          <div className={styles.titleGroup}>
            <Bot16Regular aria-hidden="true" />
            <h2 className={styles.title}>
              {activeThread?.title ?? 'Orchestrator Stream'}
            </h2>
            {activeThread ? (
              <ContextChip appearance="outline">
                {formatWorkspaceDisplayName(activeThread.workspaceId)}
              </ContextChip>
            ) : null}
            {activeThread?.issueNumber ? (
              <Badge appearance="tint" color="subtle" className="mono">
                Issue #{activeThread.issueNumber}
              </Badge>
            ) : null}
          </div>

          {actionsEnabled ? (
            <Badge appearance="tint" color="success" icon={<Flash16Regular />}>
              Live Command Mode
            </Badge>
          ) : (
            <ContextChip appearance="outline" icon={<LockClosed16Regular />}>
              Read-Only Telemetry
            </ContextChip>
          )}
        </div>

        {!actionsEnabled && (
          <MessageBar intent="info" aria-label="FlowDeck Read-Only Telemetry Notice">
            <MessageBarBody>
              Read-Only Telemetry Mode · Set Dashboard:FlowDeck:EnableActions=true to unlock prompts &amp; approvals
            </MessageBarBody>
          </MessageBar>
        )}

        <div className={styles.stream} role="log" aria-label="Thread activity stream">
          {streamItems.length === 0 ? (
            <Text className={styles.empty}>
              No turns, approvals, or SwarmBus messages recorded for this thread yet.
            </Text>
          ) : (
            streamItems.map((item) => {
              if (item.itemType === 'approval') {
                return (
                  <FlowDeckApprovalCard
                    key={item.id}
                    approval={item.approval}
                    canResolveApprovals={canResolveApprovals}
                    onResolve={onResolveApproval}
                    nowMs={nowMs}
                    isDark={isDark}
                  />
                );
              }

              if (item.itemType === 'turn') {
                const { turn } = item;
                const senderTone = getToneStyles(resolveToolTone(turn.sender), isDark);
                return (
                  <article key={item.id} className={styles.itemCard} aria-label={`Turn ${turn.turnId}`}>
                    <div className={styles.itemTop}>
                      <span className={styles.metaBadges}>
                        <span
                          style={{
                            padding: '2px 8px',
                            borderRadius: tokens.borderRadiusSmall,
                            backgroundColor: senderTone.bg,
                            border: `1px solid ${senderTone.border}`,
                            color: senderTone.fg,
                            fontSize: tokens.fontSizeBase200,
                            fontWeight: tokens.fontWeightSemibold
                          }}
                        >
                          {turn.sender}
                        </span>
                        {turn.targetAgentId ? (
                          <ContextChip appearance="outline">
                            → {turn.targetAgentId}
                          </ContextChip>
                        ) : null}
                        {turn.mode ? (
                          <Badge appearance="tint" color="subtle">
                            {turn.mode}
                          </Badge>
                        ) : null}
                        {turn.issueNumber ? (
                          <Badge appearance="tint" color="subtle" className="mono">
                            #{turn.issueNumber}
                          </Badge>
                        ) : null}
                      </span>
                      <Text
                        size={200}
                        className="tabular"
                        style={{ color: tokens.colorNeutralForeground3 }}
                        title={formatAbsoluteEn(turn.createdAtUtc)}
                      >
                        {formatRelativeTimeEn(turn.createdAtUtc, nowMs)}
                      </Text>
                    </div>
                    <MarkdownReader content={turn.contentMarkdown} />
                  </article>
                );
              }

              if (item.itemType === 'bus_message') {
                const { message } = item;
                return (
                  <article key={item.id} className={styles.itemCard} aria-label={`SwarmBus message ${message.id}`}>
                    <div className={styles.itemTop}>
                      <span className={styles.metaBadges}>
                        <Chat16Regular aria-hidden="true" />
                        <Text size={200} weight="semibold">
                          #{message.id} · {message.sender} → {message.recipient}
                        </Text>
                        <ContextChip appearance="outline">
                          {message.topic}
                        </ContextChip>
                        <Badge
                          appearance="tint"
                          color={message.status === 'unread' ? 'warning' : 'success'}
                        >
                          {message.status === 'acked' ? 'confirmed' : message.status}
                        </Badge>
                      </span>
                      <Text
                        size={200}
                        className="tabular"
                        style={{ color: tokens.colorNeutralForeground3 }}
                        title={formatAbsoluteEn(message.createdAtUtc)}
                      >
                        {formatRelativeTimeEn(message.createdAtUtc, nowMs)}
                      </Text>
                    </div>
                    <MarkdownReader content={message.body} />
                  </article>
                );
              }

              const uniqueTypes = Array.from(new Set(item.events.map((e) => e.eventType))).join(', ');
              return (
                <div key={item.id} className={styles.itemCard}>
                  <Accordion collapsible multiple defaultOpenItems={defaultOpenEvents}>
                    <AccordionItem value={item.id}>
                      <AccordionHeader icon={<Code16Regular />}>
                        <span className={styles.metaBadges}>
                          <Text size={200} weight="semibold">
                            {item.events.length} Agent Event{item.events.length === 1 ? '' : 's'}
                          </Text>
                          <ContextChip appearance="outline" className="mono">
                            {uniqueTypes}
                          </ContextChip>
                        </span>
                      </AccordionHeader>
                      <AccordionPanel>
                        <div className={styles.eventList}>
                          {item.events.map((ev) => (
                            <div key={ev.seq} className={styles.eventRow}>
                              <div className={styles.itemTop}>
                                <span className={styles.metaBadges}>
                                  <ContextChip appearance="outline" className="mono">
                                    #{ev.seq}
                                  </ContextChip>
                                  <Badge appearance="tint" color="subtle" className="mono">
                                    {ev.eventType}
                                  </Badge>
                                  <Text size={200} weight="semibold">
                                    {ev.title}
                                  </Text>
                                </span>
                                {ev.agentId ? (
                                  <Text size={200} style={{ color: tokens.colorNeutralForeground3 }}>
                                    {ev.agentId}
                                  </Text>
                                ) : null}
                              </div>
                              {ev.detailMarkdown ? (
                                <MarkdownReader content={ev.detailMarkdown} />
                              ) : null}
                            </div>
                          ))}
                        </div>
                      </AccordionPanel>
                    </AccordionItem>
                  </Accordion>
                </div>
              );
            })
          )}
        </div>

        <FlowDeckComposerBar
          activeThread={activeThread}
          actionsEnabled={actionsEnabled}
          canDispatchTurns={canDispatchTurns}
          onSubmitPrompt={onSubmitPrompt}
        />
      </Card>
    </section>
  );
}
