import {
  Badge,
  MessageBar,
  MessageBarBody,
  Spinner,
  Text,
  tokens
} from '@fluentui/react-components';
import {
  CheckmarkCircle16Regular,
  Prohibited16Regular,
  Warning16Regular
} from '@fluentui/react-icons';
import { getToneStyles } from '../theme/mobaFluentTheme';
import type { RuleDiffResponse } from '../types/dashboard';
import { ContextChip } from './shared/ContextChip';

export interface GovernanceDiffStyles {
  diffContainer: string;
  diffHeader: string;
  diffScroll: string;
  diffLine: string;
}

export function RuleDiffPreview({
  diff,
  loading,
  error,
  isDark,
  styles
}: {
  diff?: RuleDiffResponse;
  loading: boolean;
  error?: string;
  isDark: boolean;
  styles: GovernanceDiffStyles;
}) {
  const greenStyles = getToneStyles('green', isDark);
  const redStyles = getToneStyles('red', isDark);

  if (loading) {
    return (
      <div style={{ padding: '12px' }}>
        <Spinner size="small" label="Loading read-only diff…" />
      </div>
    );
  }

  if (error) {
    return (
      <MessageBar intent="error" style={{ margin: '6px 0' }}>
        <MessageBarBody>{error}</MessageBarBody>
      </MessageBar>
    );
  }

  if (!diff) {
    return null;
  }

  return (
    <div className={styles.diffContainer} aria-label={`Read-only diff for ${diff.fileName}`}>
      <div className={styles.diffHeader}>
        <Text size={200} weight="semibold">
          Target (AGENTSflow) vs. Actual (Local)
        </Text>
        <div style={{ display: 'inline-flex', alignItems: 'center', gap: 6 }}>
          <Badge appearance="tint" color="success" shape="rounded" size="small" className="tabular">
            +{diff.addedLines} added
          </Badge>
          <Badge appearance="tint" color="danger" shape="rounded" size="small" className="tabular">
            -{diff.removedLines} removed
          </Badge>
          {diff.truncated && (
            <ContextChip appearance="outline" size="small">
              Truncated
            </ContextChip>
          )}
        </div>
      </div>

      {diff.lines.length === 0 ? (
        <div style={{ padding: '10px 12px', color: tokens.colorNeutralForeground2 }}>
          No textual line differences detected.
        </div>
      ) : (
        <div className={`${styles.diffScroll} mono`}>
          {diff.lines.map((line, index) => {
            const bg =
              line.kind === 'added'
                ? greenStyles.bg
                : line.kind === 'removed'
                  ? redStyles.bg
                  : line.kind === 'hunk'
                    ? tokens.colorNeutralBackground3
                    : 'transparent';
            const marker =
              line.kind === 'added'
                ? '+'
                : line.kind === 'removed'
                  ? '-'
                  : line.kind === 'hunk'
                    ? '@@'
                    : ' ';
            const fg =
              line.kind === 'added'
                ? greenStyles.fg
                : line.kind === 'removed'
                  ? redStyles.fg
                  : line.kind === 'hunk'
                    ? tokens.colorNeutralForeground2
                    : tokens.colorNeutralForeground1;

            return (
              <div
                key={`dl-${index}`}
                className={styles.diffLine}
                style={{ backgroundColor: bg, color: fg }}
              >
                <span className="tabular" style={{ color: tokens.colorNeutralForeground3 }}>
                  {line.targetLineNumber ?? ''}
                </span>
                <span className="tabular" style={{ color: tokens.colorNeutralForeground3 }}>
                  {line.actualLineNumber ?? ''}
                </span>
                <span>{marker}</span>
                <span>{line.text}</span>
              </div>
            );
          })}
        </div>
      )}
    </div>
  );
}

export function SyncBadge({ status }: { status: string }) {
  switch (status) {
    case 'synced':
      return (
        <Badge appearance="tint" color="success" shape="rounded" icon={<CheckmarkCircle16Regular />}>
          In Sync
        </Badge>
      );
    case 'drift':
      return (
        <Badge appearance="tint" color="warning" shape="rounded" icon={<Warning16Regular />}>
          Drift Detected
        </Badge>
      );
    default:
      return (
        <Badge appearance="tint" color="subtle" shape="rounded" icon={<Prohibited16Regular />}>
          Missing Source
        </Badge>
      );
  }
}
