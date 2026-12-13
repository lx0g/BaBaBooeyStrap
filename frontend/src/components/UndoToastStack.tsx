import { AnimatePresence, motion } from 'framer-motion';
import { AlertTriangle, CheckCircle2, RotateCcw, XCircle } from 'lucide-react';
import type { AnimationIntensity, UiStyle, UndoToastItem } from '../bridge/types';
import { getSpringConfig } from '../skins/tokens';

interface UndoToastStackProps {
  toasts: UndoToastItem[];
  skin: UiStyle;
  intensity: AnimationIntensity;
  undoLabel: string;
  onUndo: (toast: UndoToastItem) => void;
  onDismiss: (id: string) => void;
}

export function UndoToastStack({
  toasts,
  skin,
  intensity,
  undoLabel,
  onUndo,
  onDismiss,
}: UndoToastStackProps) {
  const spring = getSpringConfig(skin);
  const reduced = intensity === 'Reduced';

  return (
    <div className="pointer-events-none fixed top-[68px] right-5 z-[60] flex flex-col items-end gap-2">
      <AnimatePresence>
        {toasts.map((toast) => (
          <motion.div
            key={toast.id}
            initial={reduced ? { opacity: 0 } : { opacity: 0, y: 18, scale: 0.94 }}
            animate={{ opacity: 1, y: 0, scale: 1 }}
            exit={reduced ? { opacity: 0 } : { opacity: 0, y: 12, scale: 0.94 }}
            transition={reduced ? { duration: 0.08 } : spring}
            className="pointer-events-auto flex items-center gap-3 border px-3.5 py-2.5 shadow-2xl"
              style={{
                background: 'var(--ui-surface-elevated)',
                borderColor:
                  toast.variant === 'error'
                    ? 'var(--ui-danger)'
                    : toast.variant === 'warning'
                    ? 'var(--ui-warning)'
                    : 'var(--ui-border-strong)',
                borderRadius: skin === 'AtelierEditorial' ? '2px' : '9999px',
                backdropFilter: 'blur(20px)',
              }}
            >
              {toast.variant === 'error' ? (
                <XCircle className="h-4 w-4 shrink-0 text-[var(--ui-danger)]" />
              ) : toast.variant === 'warning' ? (
                <AlertTriangle className="h-4 w-4 shrink-0 text-[var(--ui-warning)]" />
              ) : (
                <CheckCircle2 className="h-4 w-4 shrink-0 text-[var(--ui-success)]" />
              )}
            <span className="text-[12.5px] font-medium text-[var(--ui-text)]">{toast.message}</span>
            {toast.undoId && (
              <button
                type="button"
                onClick={() => onUndo(toast)}
                className="inline-flex cursor-pointer items-center gap-1 px-2.5 py-1 text-[11.5px] font-semibold transition-transform active:scale-95"
                style={{
                  background: 'var(--ui-accent-soft)',
                  color: 'var(--ui-accent)',
                  borderRadius: skin === 'AtelierEditorial' ? '2px' : '9999px',
                }}
              >
                <RotateCcw className="h-3 w-3" />
                {undoLabel}
              </button>
            )}
            <button
              type="button"
              onClick={() => onDismiss(toast.id)}
              className="cursor-pointer px-1 text-xs text-[var(--ui-text-muted)] hover:text-[var(--ui-text)]"
              aria-label="Dismiss"
            >
              ×
            </button>
          </motion.div>
        ))}
      </AnimatePresence>
    </div>
  );
}
