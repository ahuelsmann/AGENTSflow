import type { CSSProperties, ReactNode } from 'react';
import { Badge, tokens, type BadgeProps } from '@fluentui/react-components';

export interface ContextChipProps {
  children: ReactNode;
  icon?: BadgeProps['icon'];
  mono?: boolean;
  appearance?: 'outline' | 'tint';
  size?: 'tiny' | 'extra-small' | 'small' | 'medium' | 'large' | 'extra-large';
  className?: string;
  title?: string;
  style?: CSSProperties;
}

/**
 * Neutral chrome/context tag (repository, read-only bind mode, board column, PR kind)
 * kept strictly on neutral/subtle tones instead of Fluent brand blue, with explicit WCAG AA
 * foreground/border tokens in both Light and Dark themes.
 */
export function ContextChip({
  children,
  icon,
  mono = false,
  appearance = 'outline',
  size = 'medium',
  className,
  title,
  style
}: ContextChipProps) {
  const combinedClass = [mono ? 'mono' : '', className ?? ''].filter(Boolean).join(' ') || undefined;
  const contrastStyle: CSSProperties = {
    color: tokens.colorNeutralForeground1,
    ...(appearance === 'outline' ? { borderColor: tokens.colorNeutralStroke1 } : {}),
    ...style
  };

  return (
    <Badge
      appearance={appearance}
      color="subtle"
      shape="rounded"
      size={size}
      icon={icon}
      className={combinedClass}
      title={title}
      style={contrastStyle}
    >
      {children}
    </Badge>
  );
}
