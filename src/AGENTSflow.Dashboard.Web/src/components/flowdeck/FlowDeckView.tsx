import { useCallback, useEffect, useMemo, useState } from 'react';
import { MessageBar, MessageBarBody, makeStyles } from '@fluentui/react-components';
import {
  fetchFlowDeckLogSources,
  fetchFlowDeckOverview,
  fetchFlowDeckSession,
  fetchFlowDeckThreadEvents,
  resolveFlowDeckApproval,
  submitFlowDeckTurnPrompt
} from '../../api/flowDeckApi';
import type { DashboardSnapshot, WorkspaceScope } from '../../types/dashboard';
import type {
  FlowDeckEventDto,
  FlowDeckLogSourceDto,
  FlowDeckOverviewDto,
  FlowDeckSessionDto,
  ResolveApprovalRequest,
  SubmitTurnPromptRequest
} from '../../types/flowdeckTypes';
import { scopeLabel, type ProjectScopeInfo } from '../shared/projectScope';
import { FlowDeckConversationStream } from './FlowDeckConversationStream';
import { FlowDeckInspectorPane } from './FlowDeckInspectorPane';
import {
  buildThreadStreamItems,
  mergeThreadsWithSwarmBus,
  synthesizeOverviewFromSnapshot
} from './flowDeckSynthesis';
import { FlowDeckThreadRail } from './FlowDeckThreadRail';

const useStyles = makeStyles({
  wrapper: {
    display: 'flex',
    flexDirection: 'column',
    gap: '12px'
  },
  cockpitGrid: {
    display: 'grid',
    gridTemplateColumns: '280px minmax(0, 1fr) 340px',
    gap: '12px',
    alignItems: 'stretch',
    height: 'min(calc(100vh - 148px), 860px)',
    minHeight: '460px',
    '& > *': {
      minHeight: 0
    },
    '@media (max-width: 1199px)': {
      gridTemplateColumns: '260px minmax(0, 1fr)',
      height: 'auto',
      minHeight: 'auto'
    },
    '@media (max-width: 859px)': {
      gridTemplateColumns: 'minmax(0, 1fr)'
    }
  }
});

export interface FlowDeckViewProps {
  snapshot: DashboardSnapshot;
  selectedWorkspace: WorkspaceScope;
  scope?: ProjectScopeInfo;
  nowMs: number;
  isDark: boolean;
}

export function FlowDeckView({
  snapshot,
  selectedWorkspace,
  scope,
  nowMs,
  isDark
}: FlowDeckViewProps) {
  const styles = useStyles();
  const [session, setSession] = useState<FlowDeckSessionDto>({
    actionsEnabled: false,
    token: null,
    canResolveApprovals: false,
    canDispatchTurns: false
  });
  const [overview, setOverview] = useState<FlowDeckOverviewDto>(() =>
    synthesizeOverviewFromSnapshot(snapshot, selectedWorkspace)
  );
  const [threadEvents, setThreadEvents] = useState<FlowDeckEventDto[]>([]);
  const [logSources, setLogSources] = useState<FlowDeckLogSourceDto[]>([]);
  const [selectedThreadId, setSelectedThreadId] = useState<string | null>(null);
  const [loadError, setLoadError] = useState<string | null>(null);

  const loadCockpitData = useCallback(
    async (signal?: AbortSignal) => {
      try {
        const [sessionRes, overviewRes, logsRes] = await Promise.all([
          fetchFlowDeckSession(signal),
          fetchFlowDeckOverview(selectedWorkspace, snapshot, signal),
          fetchFlowDeckLogSources(signal)
        ]);
        if (signal?.aborted) {
          return;
        }
        setSession(sessionRes);
        setOverview(overviewRes);
        setLogSources(logsRes.sources);
        setLoadError(null);
      } catch (err) {
        if (!signal?.aborted) {
          setLoadError(
            err instanceof Error ? err.message : 'Unable to load FlowDeck orchestrator telemetry.'
          );
          setOverview(synthesizeOverviewFromSnapshot(snapshot, selectedWorkspace));
        }
      }
    },
    [selectedWorkspace, snapshot]
  );

  useEffect(() => {
    const controller = new AbortController();
    void loadCockpitData(controller.signal);
    return () => controller.abort();
  }, [loadCockpitData]);

  const mergedThreads = useMemo(
    () => mergeThreadsWithSwarmBus(overview, snapshot, selectedWorkspace),
    [overview, snapshot, selectedWorkspace]
  );

  const activeThread = useMemo(() => {
    if (mergedThreads.length === 0) {
      return null;
    }
    if (selectedThreadId) {
      const found = mergedThreads.find((t) => t.threadId === selectedThreadId);
      if (found) {
        return found;
      }
    }
    return mergedThreads[0];
  }, [mergedThreads, selectedThreadId]);

  useEffect(() => {
    if (!activeThread || activeThread.synthetic || activeThread.threadId.startsWith('synth:')) {
      setThreadEvents([]);
      return undefined;
    }
    const controller = new AbortController();
    void fetchFlowDeckThreadEvents(activeThread.threadId, 0, controller.signal)
      .then((res) => {
        if (!controller.signal.aborted) {
          setThreadEvents(res.events);
        }
      })
      .catch(() => {
        if (!controller.signal.aborted) {
          setThreadEvents([]);
        }
      });
    return () => controller.abort();
  }, [activeThread]);

  const totalPendingApprovals = useMemo(
    () => overview.approvals.filter((a) => a.status === 'pending').length,
    [overview.approvals]
  );

  const streamItems = useMemo(
    () =>
      buildThreadStreamItems(
        activeThread,
        overview.turns,
        overview.approvals,
        threadEvents,
        snapshot.swarmBus?.recentMessages ?? []
      ),
    [activeThread, overview.turns, overview.approvals, threadEvents, snapshot.swarmBus]
  );

  const handleResolveApproval = useCallback(
    async (request: ResolveApprovalRequest) => {
      const updated = await resolveFlowDeckApproval(session, request);
      setOverview((prev) => ({
        ...prev,
        approvals: prev.approvals.map((item) =>
          item.approvalId === request.approvalId
            ? updated ?? {
                ...item,
                status: request.decision,
                decisionNote: request.note || null,
                version: item.version + 1,
                resolvedAtUtc: new Date().toISOString()
              }
            : item
        )
      }));
    },
    [session]
  );

  const handleSubmitPrompt = useCallback(
    async (request: SubmitTurnPromptRequest) => {
      const created = await submitFlowDeckTurnPrompt(session, request);
      const nextTurn = created ?? {
        turnId: `local-${Date.now()}`,
        threadId: request.threadId,
        workspaceId: request.workspaceId,
        sender: 'operator',
        targetAgentId: request.targetAgentId,
        role: 'operator',
        mode: request.mode,
        issueNumber: request.issueNumber,
        contentMarkdown: request.promptMarkdown,
        status: 'queued',
        createdAtUtc: new Date().toISOString()
      };
      setOverview((prev) => ({
        ...prev,
        turns: [...prev.turns, nextTurn]
      }));
    },
    [session]
  );

  const selectedWorkspaceLabel = scopeLabel(selectedWorkspace, snapshot.availableWorkspaces);

  return (
    <div className={styles.wrapper} role="region" aria-label="FlowDeck Orchestrator Cockpit">
      {loadError && (
        <MessageBar intent="warning" role="alert">
          <MessageBarBody>{loadError}</MessageBarBody>
        </MessageBar>
      )}

      <div className={styles.cockpitGrid}>
        <FlowDeckThreadRail
          threads={mergedThreads}
          selectedThreadId={activeThread?.threadId ?? null}
          onSelectThread={setSelectedThreadId}
          totalPendingApprovals={totalPendingApprovals}
          scope={scope}
          selectedWorkspaceLabel={selectedWorkspaceLabel}
          nowMs={nowMs}
          isDark={isDark}
        />

        <FlowDeckConversationStream
          activeThread={activeThread}
          streamItems={streamItems}
          actionsEnabled={Boolean(session.actionsEnabled && session.token)}
          canResolveApprovals={Boolean(
            session.actionsEnabled && session.token && session.canResolveApprovals
          )}
          canDispatchTurns={Boolean(
            session.actionsEnabled && session.token && session.canDispatchTurns
          )}
          onResolveApproval={handleResolveApproval}
          onSubmitPrompt={handleSubmitPrompt}
          nowMs={nowMs}
          isDark={isDark}
        />

        <FlowDeckInspectorPane
          snapshot={snapshot}
          selectedWorkspace={selectedWorkspace}
          logSources={logSources}
          nowMs={nowMs}
          isDark={isDark}
        />
      </div>
    </div>
  );
}
