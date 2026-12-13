import { AnimatePresence, motion } from 'framer-motion';
import { ShieldCheck, Sparkles, X } from 'lucide-react';
import type { AnimationIntensity, UiStyle } from '../bridge/types';
import { getSpringConfig } from '../skins/tokens';

interface FastFlagCommitPillProps {
  stagedCount: number;
  skin: UiStyle;
  intensity: AnimationIntensity;
  isZh: boolean;
  onDiscard: () => void;
  onPreviewDiff: () => void;
  onCommit: () => void;
}

export function FastFlagCommitPill({
  stagedCount,
  skin,
  intensity,
  isZh,
  onDiscard,
  onPreviewDiff,
  onCommit,
}: FastFlagCommitPillProps) {
  const spring = getSpringConfig(skin);
  const reduced = intensity === 'Reduced';

  return (
    <AnimatePresence>
      {stagedCount > 0 && (
        <motion.div
          initial={reduced ? { opacity: 0 } : { opacity: 0, y: 28, scale: 0.94 }}
          animate={{ opacity: 1, y: 0, scale: 1 }}
          exit={reduced ? { opacity: 0 } : { opacity: 0, y: 24, scale: 0.94 }}
          transition={reduced ? { duration: 0.08 } : spring}
          className={`fixed ${
            skin === 'LiquidSpatial' ? 'bottom-24' : 'bottom-6'
          } left-1/2 z-[55] flex -translate-x-1/2 items-center gap-3 border px-4 py-2.5 shadow-2xl`}
          style={{
            background: 'var(--ui-surface-elevated)',
            borderColor: 'var(--ui-accent)',
            borderRadius: skin === 'AtelierEditorial' ? '2px' : '9999px',
            backdropFilter: 'blur(26px)',
            boxShadow: '0 20px 55px rgba(0, 0, 0, 0.65)',
          }}
        >
          <span
            className="flex h-6 w-6 items-center justify-center text-xs font-bold"
            style={{
              background: 'var(--ui-accent)',
              color: 'var(--ui-accent-ink)',
              borderRadius: skin === 'AtelierEditorial' ? '2px' : '9999px',
            }}
          >
            {stagedCount}
          </span>
          <span className="text-[13px] font-semibold text-[var(--ui-text)]">
            {isZh ? `已暫存 ${stagedCount} 項 FastFlags 變更` : `${stagedCount} staged FastFlag changes`}
          </span>

          <button type="button" onClick={onPreviewDiff} className="ui-btn !px-3 !py-1.5 !text-xs">
            <Sparkles className="h-3.5 w-3.5 text-[var(--ui-accent)]" />
            {isZh ? '預覽差異' : 'Preview Diff'}
          </button>

          <button type="button" onClick={onDiscard} className="ui-btn !px-3 !py-1.5 !text-xs">
            <X className="h-3.5 w-3.5" />
            {isZh ? '放棄' : 'Discard'}
          </button>

          <button type="button" onClick={onCommit} className="ui-btn ui-btn-primary !px-3.5 !py-1.5 !text-xs">
            <ShieldCheck className="h-3.5 w-3.5" />
            {isZh ? '建立快照並套用' : 'Snapshot & Apply'}
          </button>
        </motion.div>
      )}
    </AnimatePresence>
  );
}
