import { useState } from 'react';
import { Gamepad2, User } from 'lucide-react';

interface TargetThumbnailProps {
  thumbnailUrl?: string | null;
  isUserTarget: boolean;
  size?: 'sm' | 'md';
  alt?: string;
}

export function TargetThumbnail({ thumbnailUrl, isUserTarget, size = 'md', alt = '' }: TargetThumbnailProps) {
  const [failedImageUrl, setFailedImageUrl] = useState<string | null>(null);
  const small = size === 'sm';
  const shape = isUserTarget ? 'rounded-full' : small ? 'rounded' : 'rounded-[var(--ui-radius-control)]';
  const Icon = isUserTarget ? User : Gamepad2;

  return (
    <span
      className={`inline-flex shrink-0 items-center justify-center overflow-hidden border border-[var(--ui-border)] bg-[var(--ui-accent-soft)] text-[var(--ui-accent)] ${small ? 'h-5 w-5' : 'h-10 w-10'} ${shape}`}
    >
      {thumbnailUrl && failedImageUrl !== thumbnailUrl ? (
        <img
          key={thumbnailUrl}
          src={thumbnailUrl}
          alt={alt}
          className="h-full w-full object-cover"
          onError={() => setFailedImageUrl(thumbnailUrl)}
        />
      ) : (
        <Icon className={small ? 'h-3 w-3' : 'h-5 w-5'} aria-hidden="true" />
      )}
    </span>
  );
}
