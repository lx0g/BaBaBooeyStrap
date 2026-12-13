import { useId, type ReactNode } from 'react';
import { AnimatePresence, motion } from 'framer-motion';
import { X } from 'lucide-react';
import type { AnimationIntensity, UiStyle } from '../bridge/types';
import { getSpringConfig } from '../skins/tokens';

interface SlideOverDrawerProps {
  open: boolean;
  onClose: () => void;
  title: string;
  subtitle?: string;
  skin: UiStyle;
  intensity: AnimationIntensity;
  widthClass?: string;
  children: ReactNode;
  footer?: ReactNode;
}

function showDrawer(element: HTMLDialogElement | null) {
  if (!element) return;
  element.showModal();
  return () => element.close();
}

export function SlideOverDrawer({
  open,
  onClose,
  title,
  subtitle,
  skin,
  intensity,
  widthClass = 'max-w-[680px]',
  children,
  footer,
}: SlideOverDrawerProps) {
  const titleId = useId();
  const spring = getSpringConfig(skin);
  const reduced = intensity === 'Reduced';

  return (
    <AnimatePresence>
      {open && (
        <dialog
          ref={showDrawer}
          aria-labelledby={titleId}
          aria-modal="true"
          className="fixed inset-0 m-0 h-full max-h-none w-full max-w-none border-0 bg-transparent p-0 text-inherit backdrop:bg-transparent open:flex open:justify-end"
          onCancel={(event) => {
            event.preventDefault();
            onClose();
          }}
        >
          <motion.div
            initial={{ opacity: 0 }}
            animate={{ opacity: 1 }}
            exit={{ opacity: 0 }}
            transition={{ duration: reduced ? 0.08 : 0.2 }}
            onClick={onClose}
            className="fixed inset-0 bg-black/55 backdrop-blur-sm"
          />
          <motion.aside
            initial={reduced ? { opacity: 0 } : { x: '100%', opacity: 0.5 }}
            animate={{ x: 0, opacity: 1 }}
            exit={reduced ? { opacity: 0 } : { x: '100%', opacity: 0.4 }}
            transition={reduced ? { duration: 0.08 } : spring}
            className={`relative z-10 flex h-full w-full flex-col border-l ${widthClass}`}
            style={{
              background: 'var(--ui-canvas-alt)',
              borderColor: 'var(--ui-border-strong)',
              boxShadow: '-24px 0 60px rgba(0, 0, 0, 0.55)',
            }}
          >
            <div
              className="flex items-start justify-between gap-4 border-b px-6 py-4"
              style={{ borderColor: 'var(--ui-border)' }}
            >
              <div>
                <h2 id={titleId} className="font-display text-lg font-bold tracking-tight text-[var(--ui-text)]">{title}</h2>
                {subtitle && <p className="mt-0.5 text-xs text-[var(--ui-text-muted)]">{subtitle}</p>}
              </div>
              <button
                type="button"
                onClick={onClose}
                className="ui-btn h-8 w-8 !p-0"
                aria-label="Close drawer"
              >
                <X className="h-4 w-4" />
              </button>
            </div>

            <div className="flex-1 overflow-y-auto px-6 py-5">{children}</div>

            {footer && (
              <div
                className="border-t px-6 py-3.5"
                style={{ borderColor: 'var(--ui-border)', background: 'var(--ui-surface)' }}
              >
                {footer}
              </div>
            )}
          </motion.aside>
        </dialog>
      )}
    </AnimatePresence>
  );
}
