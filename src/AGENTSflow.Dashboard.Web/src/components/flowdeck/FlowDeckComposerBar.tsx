import { useEffect, useState, type FormEvent, type KeyboardEvent } from 'react';
import {
  Button,
  Input,
  MessageBar,
  MessageBarBody,
  Select,
  Text,
  Textarea,
  makeStyles,
  tokens
} from '@fluentui/react-components';
import { Send16Regular } from '@fluentui/react-icons';
import { FlowDeckCommandError } from '../../api/flowDeckApi';
import type {
  FlowDeckPromptMode,
  FlowDeckTargetAgent,
  FlowDeckThreadDto,
  SubmitTurnPromptRequest
} from '../../types/flowdeckTypes';

const useStyles = makeStyles({
  form: {
    display: 'flex',
    flexDirection: 'column',
    gap: '8px',
    paddingTop: '10px',
    borderTop: `1px solid ${tokens.colorNeutralStroke2}`
  },
  controlsRow: {
    display: 'flex',
    alignItems: 'center',
    gap: '8px',
    flexWrap: 'wrap'
  },
  fieldGroup: {
    display: 'inline-flex',
    alignItems: 'center',
    gap: '6px'
  },
  issueInput: {
    width: '104px'
  },
  bottomRow: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    gap: '8px',
    flexWrap: 'wrap'
  }
});

const TARGET_AGENT_OPTIONS: readonly { value: FlowDeckTargetAgent; label: string }[] = [
  { value: 'claude-opus', label: 'claude-opus (Architect affinity)' },
  { value: 'codex', label: 'codex (Systems affinity)' },
  { value: 'antigravity-gemini', label: 'antigravity-gemini (Creative affinity)' },
  { value: 'all', label: 'all (Tri-Family Broadcast)' }
];

export interface FlowDeckComposerBarProps {
  activeThread: FlowDeckThreadDto | null;
  actionsEnabled: boolean;
  canDispatchTurns: boolean;
  onSubmitPrompt: (request: SubmitTurnPromptRequest) => Promise<void>;
}

export function FlowDeckComposerBar({
  activeThread,
  actionsEnabled,
  canDispatchTurns,
  onSubmitPrompt
}: FlowDeckComposerBarProps) {
  const styles = useStyles();
  const [targetAgentId, setTargetAgentId] = useState<FlowDeckTargetAgent>('claude-opus');
  const [mode, setMode] = useState<FlowDeckPromptMode>('review');
  const [issueInput, setIssueInput] = useState<string>(
    activeThread?.issueNumber ? String(activeThread.issueNumber) : ''
  );
  const [promptMarkdown, setPromptMarkdown] = useState('');
  const [sending, setSending] = useState(false);
  const [errorMessage, setErrorMessage] = useState<string | null>(null);

  useEffect(() => {
    setIssueInput(activeThread?.issueNumber ? String(activeThread.issueNumber) : '');
  }, [activeThread?.threadId, activeThread?.issueNumber]);

  const canSend = Boolean(
    canDispatchTurns && activeThread && promptMarkdown.trim().length > 0 && !sending
  );

  const submitNow = async () => {
    if (!canSend || !activeThread) {
      return;
    }
    const parsedIssue = issueInput.trim() ? Number.parseInt(issueInput.trim(), 10) : Number.NaN;
    const issueNumber = Number.isInteger(parsedIssue) && parsedIssue > 0 ? parsedIssue : null;

    setSending(true);
    setErrorMessage(null);
    try {
      await onSubmitPrompt({
        workspaceId: activeThread.workspaceId,
        threadId: activeThread.threadId,
        targetAgentId,
        mode,
        issueNumber,
        promptMarkdown: promptMarkdown.trim()
      });
      setPromptMarkdown('');
    } catch (err) {
      if (err instanceof FlowDeckCommandError) {
        setErrorMessage(`HTTP ${err.status}: ${err.message}`);
      } else {
        setErrorMessage(err instanceof Error ? err.message : 'Failed to send prompt.');
      }
    } finally {
      setSending(false);
    }
  };

  const handleSubmit = (event: FormEvent) => {
    event.preventDefault();
    void submitNow();
  };

  const handleKeyDown = (event: KeyboardEvent<HTMLTextAreaElement>) => {
    if ((event.ctrlKey || event.metaKey) && event.key === 'Enter') {
      event.preventDefault();
      void submitNow();
    }
  };

  return (
    <form className={styles.form} onSubmit={handleSubmit} aria-label="FlowDeck Prompt Composer">
      {errorMessage && (
        <MessageBar intent="error" role="alert">
          <MessageBarBody>{errorMessage}</MessageBarBody>
        </MessageBar>
      )}

      <div className={styles.controlsRow}>
        <div className={styles.fieldGroup}>
          <Text size={200} weight="semibold">
            Target
          </Text>
          <Select
            size="small"
            aria-label="Target Agent"
            value={targetAgentId}
            disabled={!canDispatchTurns || sending}
            onChange={(_, data) => setTargetAgentId(data.value as FlowDeckTargetAgent)}
          >
            {TARGET_AGENT_OPTIONS.map((opt) => (
              <option key={opt.value} value={opt.value}>
                {opt.label}
              </option>
            ))}
          </Select>
        </div>

        <div className={styles.fieldGroup}>
          <Text size={200} weight="semibold">
            Mode
          </Text>
          <Select
            size="small"
            aria-label="Prompt Mode"
            value={mode}
            disabled={!canDispatchTurns || sending}
            onChange={(_, data) => setMode(data.value as FlowDeckPromptMode)}
          >
            <option value="review">Review</option>
            <option value="plan">Plan</option>
          </Select>
        </div>

        <div className={styles.fieldGroup}>
          <Text size={200} weight="semibold">
            Issue #
          </Text>
          <Input
            size="small"
            type="number"
            min={1}
            className={styles.issueInput}
            aria-label="Issue Number"
            placeholder="Optional"
            value={issueInput}
            disabled={!canDispatchTurns || sending}
            onChange={(_, data) => setIssueInput(data.value)}
          />
        </div>
      </div>

      <Textarea
        resize="vertical"
        rows={3}
        aria-label="Prompt Markdown"
        placeholder={
          canDispatchTurns
            ? 'Write an orchestrator review or planning prompt… (Ctrl+Enter to send)'
            : actionsEnabled
              ? 'Turn prompt dispatch capability is not yet active on this backend slice.'
              : 'Read-Only Telemetry Mode — enable Dashboard:FlowDeck:EnableActions=true to send prompts.'
        }
        value={promptMarkdown}
        disabled={!canDispatchTurns || sending}
        onChange={(_, data) => setPromptMarkdown(data.value)}
        onKeyDown={handleKeyDown}
      />

      <div className={styles.bottomRow}>
        <Text size={200} style={{ color: tokens.colorNeutralForeground3 }}>
          Ctrl+Enter to send · Scoped to {activeThread?.workspaceId ?? 'workspace'}
        </Text>
        <Button
          type="submit"
          size="small"
          appearance="primary"
          icon={<Send16Regular />}
          disabled={!canSend}
        >
          Send Prompt
        </Button>
      </div>
    </form>
  );
}
