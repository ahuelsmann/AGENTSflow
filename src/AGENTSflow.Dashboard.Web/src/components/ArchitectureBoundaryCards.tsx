import { Button, Card, Text, tokens } from '@fluentui/react-components';
import { ShieldCheckmark16Regular } from '@fluentui/react-icons';
import type {
  ArchitectureSectionStyles,
  buildArchitectureDiagramModel,
  LifecycleStageId
} from './architectureDiagramModel';
import { ContextChip } from './shared/ContextChip';
import { StatusBadge } from './shared/StatusBadge';

interface ArchitectureLifecycleAndBoundaryProps {
  model: ReturnType<typeof buildArchitectureDiagramModel>;
  selectedStage: LifecycleStageId;
  onSelectStage: (stage: LifecycleStageId) => void;
  onOpenMatrix: () => void;
  styles: ArchitectureSectionStyles;
}

export function ArchitectureLifecycleAndBoundaryCards({
  model,
  selectedStage,
  onSelectStage,
  onOpenMatrix,
  styles
}: ArchitectureLifecycleAndBoundaryProps) {
  const { lifecycleNodes, stageDetails, colors } = model;
  const {
    okColors,
    warnColors,
    dangerColors,
    neutralColors,
    p1Colors,
    p2Colors,
    p3Colors,
    p4Colors,
    triadColors
  } = colors;
  const activeStageInfo = stageDetails[selectedStage];

  return (
    <>
      {/* Diagram 2: End-to-End Task Lifecycle & Merge Gates */}
      <Card className={styles.card} appearance="filled">
        <div className={styles.cardHeader}>
          <h2 className={styles.sectionTitle}>
            2. End-to-End Task Lifecycle: From Maintainer Ready Trigger to Clean Merge
          </h2>
          <ContextChip appearance="outline">
            Workflow Order: Planned → Ready → In progress → In review → Done
          </ContextChip>
        </div>

        <div className={styles.svgWrap}>
          <svg
            viewBox="0 0 1160 124"
            width="100%"
            style={{ minWidth: 760, maxWidth: '100%', height: 'auto', display: 'block' }}
            role="group"
            aria-label="Task Lifecycle Diagram from Planned to Ready, In progress, In review, and Done"
          >
            {lifecycleNodes.map((node, idx) => {
              const isSelected = selectedStage === node.id;
              return (
                <g key={node.id}>
                  <g
                    role="button"
                    tabIndex={0}
                    aria-label={`Select lifecycle stage ${node.label}`}
                    aria-pressed={isSelected}
                    aria-controls="lifecycle-stage-details"
                    style={{ cursor: 'pointer' }}
                    onClick={() => onSelectStage(node.id)}
                    onKeyDown={(e) => {
                      if (e.key === 'Enter' || e.key === ' ') {
                        e.preventDefault();
                        onSelectStage(node.id);
                      }
                    }}
                  >
                    <rect
                      x={node.x}
                      y="12"
                      width="204"
                      height="94"
                      rx="8"
                      fill={node.colors.bg}
                      stroke={isSelected ? tokens.colorBrandForeground1 : node.colors.solid}
                      strokeWidth={isSelected ? 2.5 : 1.5}
                    />
                    <text x={node.x + 14} y="36" fill={node.colors.fg} fontSize="13" fontWeight="700">
                      {node.label}
                    </text>
                    <text x={node.x + 14} y="56" fill={tokens.colorNeutralForeground1} fontSize="11.5">
                      {node.sublabel}
                    </text>
                    <rect
                      x={node.x + 14}
                      y="70"
                      width="176"
                      height="22"
                      rx="11"
                      fill={tokens.colorNeutralBackground1}
                      stroke={node.colors.border}
                      strokeWidth="1"
                    />
                    <text x={node.x + 102} y="85" textAnchor="middle" fill={node.colors.fg} fontSize="11.5" fontWeight="600">
                      {node.count}
                    </text>
                  </g>

                  {idx < lifecycleNodes.length - 1 && (
                    <g>
                      <line
                        x1={node.x + 204}
                        y1="59"
                        x2={node.x + 222}
                        y2="59"
                        stroke={tokens.colorNeutralStroke1}
                        strokeWidth="2"
                      />
                      <polygon
                        points={`${node.x + 220},54 ${node.x + 220},64 ${node.x + 228},59`}
                        fill={tokens.colorNeutralStroke1}
                      />
                    </g>
                  )}
                </g>
              );
            })}
          </svg>
        </div>

        <div
          id="lifecycle-stage-details"
          className={styles.detailBanner}
          role="region"
          aria-label="Selected lifecycle stage details"
        >
          <div style={{ display: 'flex', alignItems: 'center', gap: 8, flexWrap: 'wrap' }}>
            <Text weight="semibold" size={300}>
              {activeStageInfo.title}
            </Text>
            <StatusBadge tone={activeStageInfo.tone} size="small">
              {activeStageInfo.countLabel}
            </StatusBadge>
          </div>
          <Text size={200} style={{ color: tokens.colorNeutralForeground2 }}>
            {activeStageInfo.body}
          </Text>
        </div>
      </Card>

      {/* Diagram 3: Color System & Security Boundary */}
      <div className={styles.bottomSplit}>
        <Card className={styles.card} appearance="filled">
          <div className={styles.cardHeader}>
            <h2 className={styles.sectionTitle}>3A. Orthogonal 2-Axis Color Architecture</h2>
            <Button size="small" appearance="subtle" onClick={onOpenMatrix}>
              View Governance Rules
            </Button>
          </div>

          <svg
            viewBox="0 0 480 175"
            width="100%"
            style={{ height: 'auto', display: 'block' }}
            role="img"
            aria-label="2-Axis Color Architecture separating AI Identity from Semantic Status"
          >
            <rect x="6" y="8" width="210" height="158" rx="8" fill={tokens.colorNeutralBackground2} stroke={tokens.colorNeutralStroke2} />
            <text x="18" y="28" fill={tokens.colorNeutralForeground1} fontSize="12" fontWeight="700">
              Axis 1 · AI Identity (WHO)
            </text>
            {[
              { y: 42, label: 'Systems · OpenAI / Codex (Teal)', c: p2Colors },
              { y: 66, label: 'Architect · Anthropic / Claude (Orange)', c: p1Colors },
              { y: 90, label: 'Creative · Google / Gemini (Blue)', c: p3Colors },
              { y: 114, label: 'Builder · Fast Slices (Pink + Flash)', c: p4Colors },
              { y: 138, label: 'Triad · Steering Council (Purple)', c: triadColors }
            ].map((row) => (
              <g key={row.label}>
                <circle cx="26" cy={row.y + 6} r="6" fill={row.c.solid} />
                <text x="38" y={row.y + 10} fill={row.c.fg} fontSize="11" fontWeight="600">
                  {row.label}
                </text>
              </g>
            ))}

            <rect x="226" y="8" width="248" height="158" rx="8" fill={tokens.colorNeutralBackground2} stroke={tokens.colorNeutralStroke2} />
            <text x="238" y="28" fill={tokens.colorNeutralForeground1} fontSize="12" fontWeight="700">
              Axis 2 · Status (STATE)
            </text>
            {[
              { y: 42, label: 'Green · Active / Healthy / Ready', c: okColors },
              { y: 66, label: 'Amber · Quota Pause / Pending / Drift', c: warnColors },
              { y: 90, label: 'Red · Blocked / Fail / Class H', c: dangerColors },
              { y: 114, label: 'Neutral · Chrome / Idle / Info', c: neutralColors }
            ].map((row) => (
              <g key={row.label}>
                <rect x="238" y={row.y} width="12" height="12" rx="3" fill={row.c.solid} />
                <text x="256" y={row.y + 10} fill={row.c.fg} fontSize="11" fontWeight="600">
                  {row.label}
                </text>
              </g>
            ))}
            <line x1="238" y1="132" x2="462" y2="132" stroke={tokens.colorNeutralStroke2} />
            <text x="238" y="150" fill={tokens.colorBrandForeground1} fontSize="10.5" fontWeight="700">
              Interaction Blue: Tabs, Links &amp; Focus Chrome
            </text>
          </svg>
        </Card>

        <Card className={styles.card} appearance="filled">
          <div className={styles.cardHeader}>
            <h2 className={styles.sectionTitle}>3B. Read-Only &amp; Privacy Boundary</h2>
            <StatusBadge tone="ok" icon={<ShieldCheckmark16Regular />}>
              Loopback Guarded
            </StatusBadge>
          </div>

          <svg
            viewBox="0 0 460 180"
            width="100%"
            style={{ height: 'auto', display: 'block' }}
            role="img"
            aria-label="Read-Only Dashboard Security and Privacy Boundary Diagram"
          >
            <rect x="6" y="12" width="140" height="154" rx="8" fill={tokens.colorNeutralBackground2} stroke={tokens.colorNeutralStroke2} />
            <text x="76" y="32" textAnchor="middle" fill={tokens.colorNeutralForeground1} fontSize="12" fontWeight="700">
              Live Sources
            </text>
            <text x="16" y="54" fill={p2Colors.fg} fontSize="11" fontWeight="600">
              Codex SQLite (ro)
            </text>
            <text x="16" y="74" fill={p1Colors.fg} fontSize="11" fontWeight="600">
              Claude Metadata
            </text>
            <text x="16" y="94" fill={p3Colors.fg} fontSize="11" fontWeight="600">
              Antigravity DB (ro)
            </text>
            <text x="16" y="114" fill={neutralColors.fg} fontSize="11">
              git + gh CLI
            </text>
            <text x="16" y="138" fill={dangerColors.fg} fontSize="11" fontWeight="600">
              Blocked: credentials,
            </text>
            <text x="16" y="153" fill={dangerColors.fg} fontSize="11" fontWeight="600">
              .env, keys, chat text
            </text>

            <line x1="146" y1="88" x2="166" y2="88" stroke={okColors.solid} strokeWidth="2" />
            <polygon points="164,83 164,93 172,88" fill={okColors.solid} />

            <rect x="172" y="12" width="144" height="154" rx="8" fill={okColors.bg} stroke={okColors.solid} strokeWidth="1.5" />
            <text x="244" y="32" textAnchor="middle" fill={okColors.fg} fontSize="12" fontWeight="700">
              ASP.NET Core API
            </text>
            <text x="182" y="58" fill={tokens.colorNeutralForeground1} fontSize="11">
              127.0.0.1 Loopback
            </text>
            <text x="182" y="78" fill={tokens.colorNeutralForeground1} fontSize="11">
              GET-Only (POST 403)
            </text>
            <text x="182" y="98" fill={tokens.colorNeutralForeground1} fontSize="11">
              PathWhitelistGuard
            </text>
            <text x="182" y="118" fill={tokens.colorNeutralForeground1} fontSize="11">
              Zero Duplication
            </text>

            <line x1="316" y1="88" x2="336" y2="88" stroke={okColors.solid} strokeWidth="2" />
            <polygon points="334,83 334,93 342,88" fill={okColors.solid} />

            <rect x="342" y="12" width="112" height="154" rx="8" fill={tokens.colorNeutralBackground2} stroke={tokens.colorNeutralStroke2} />
            <text x="398" y="32" textAnchor="middle" fill={tokens.colorNeutralForeground1} fontSize="12" fontWeight="700">
              React UI
            </text>
            <text x="352" y="60" fill={tokens.colorNeutralForeground2} fontSize="11">
              Fluent UI 2
            </text>
            <text x="352" y="80" fill={tokens.colorNeutralForeground2} fontSize="11">
              Light &amp; Dark AA
            </text>
            <text x="352" y="100" fill={tokens.colorNeutralForeground2} fontSize="11">
              15s Live Poll
            </text>
            <text x="352" y="120" fill={tokens.colorNeutralForeground2} fontSize="11">
              Zero Write UI
            </text>
          </svg>
        </Card>
      </div>
    </>
  );
}
