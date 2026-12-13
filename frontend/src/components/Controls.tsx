import { useEffect, useRef, useState, type ReactNode } from 'react';
import { motion } from 'framer-motion';
import { ChevronDown } from 'lucide-react';
import type { AnimationIntensity, UiStyle } from '../bridge/types';
import { getSpringConfig } from '../skins/tokens';

interface SpringSwitchProps {
  checked: boolean;
  onChange: (next: boolean) => void;
  skin: UiStyle;
  intensity: AnimationIntensity;
  label?: string;
  description?: string;
  disabled?: boolean;
  className?: string;
}

export function SpringSwitch({
  checked,
  onChange,
  skin,
  intensity,
  label,
  description,
  disabled = false,
  className = '',
}: SpringSwitchProps) {
  const spring = getSpringConfig(skin);
  const reduced = intensity === 'Reduced';
  const isEditorial = skin === 'AtelierEditorial';

  return (
    <button
      type="button"
      role="switch"
      aria-checked={checked}
      disabled={disabled}
      onClick={() => !disabled && onChange(!checked)}
      className={`group flex w-full items-center justify-between gap-4 text-left transition-opacity ${
        disabled ? 'cursor-not-allowed opacity-45' : 'cursor-pointer'
      } ${className}`}
    >
      {(label || description) && (
        <div className="min-w-0 flex-1">
          {label && <div className="text-[13.5px] font-medium text-[var(--ui-text)]">{label}</div>}
          {description && <div className="mt-0.5 text-[11.5px] leading-snug text-[var(--ui-text-muted)]">{description}</div>}
        </div>
      )}
      <div
        className={`relative flex h-6 w-11 shrink-0 items-center px-0.5 transition-colors duration-200 ${
          isEditorial ? 'rounded-[2px] border' : 'rounded-full border'
        }`}
        style={{
          background: checked
            ? 'linear-gradient(135deg, var(--ui-accent), var(--ui-accent-2))'
            : 'var(--ui-surface-elevated)',
          borderColor: checked ? 'transparent' : 'var(--ui-border-strong)',
        }}
      >
        <motion.div
          layout
          transition={reduced ? { duration: 0.08 } : spring}
          className={`h-4 w-4 shadow-sm ${isEditorial ? 'rounded-[1px]' : 'rounded-full'}`}
          style={{
            marginLeft: checked ? '21px' : '2px',
            background: checked ? 'var(--ui-accent-ink)' : 'var(--ui-text-secondary)',
          }}
        />
      </div>
    </button>
  );
}

interface TactileSliderProps {
  value: number;
  min: number;
  max: number;
  step?: number;
  onChange: (value: number) => void;
  onCommit?: (value: number) => void;
  label: string;
  formatValue?: (value: number) => string;
  skin: UiStyle;
}

export function TactileSlider({
  value,
  min,
  max,
  step = 1,
  onChange,
  onCommit,
  label,
  formatValue,
  skin,
}: TactileSliderProps) {
  const [dragging, setDragging] = useState(false);
  const [draftValue, setDraftValue] = useState(value);
  const draftRef = useRef(value);
  draftRef.current = draftValue;

  useEffect(() => {
    if (!dragging) {
      setDraftValue(value);
    }
  }, [value, dragging]);

  useEffect(() => {
    if (!dragging) return;
    const finish = () => {
      setDragging(false);
      onCommit?.(draftRef.current);
    };
    window.addEventListener('pointerup', finish, { once: true });
    window.addEventListener('pointercancel', finish, { once: true });
    return () => {
      window.removeEventListener('pointerup', finish);
      window.removeEventListener('pointercancel', finish);
    };
  }, [dragging, onCommit]);

  const displayValue = dragging ? draftValue : value;
  const pct = max > min ? ((displayValue - min) / (max - min)) * 100 : 0;
  const display = formatValue ? formatValue(displayValue) : String(displayValue);

  return (
    <div className="w-full space-y-2">
      <div className="flex items-center justify-between gap-2">
        <span className="text-[13px] font-medium text-[var(--ui-text)]">{label}</span>
        <span
          className={`px-2 py-0.5 text-[11.5px] font-semibold font-mono-code transition-transform ${
            dragging ? 'scale-110' : ''
          } ${skin === 'AtelierEditorial' ? 'rounded-[2px]' : 'rounded-full'}`}
          style={{
            background: 'var(--ui-accent-soft)',
            color: 'var(--ui-accent)',
          }}
        >
          {display}
        </span>
      </div>
      <div className="relative flex h-6 items-center">
        <div
          className={`h-1.5 w-full overflow-hidden ${skin === 'AtelierEditorial' ? 'rounded-[1px]' : 'rounded-full'}`}
          style={{ background: 'var(--ui-surface-elevated)', border: '1px solid var(--ui-border)' }}
        >
          <div
            className="h-full"
            style={{
              width: `${Math.max(0, Math.min(100, pct))}%`,
              background: 'linear-gradient(90deg, var(--ui-accent), var(--ui-accent-2))',
            }}
          />
        </div>
        <input
          type="range"
          min={min}
          max={max}
          step={step}
          value={displayValue}
          onPointerDown={(e) => {
            setDragging(true);
            try { e.currentTarget.setPointerCapture(e.pointerId); } catch {}
          }}
          onPointerUp={(e) => {
            try { e.currentTarget.releasePointerCapture(e.pointerId); } catch {}
            const committed = Number((e.target as HTMLInputElement).value);
            setDragging(false);
            setDraftValue(committed);
            onCommit?.(committed);
          }}
          onPointerCancel={(e) => {
            const committed = Number((e.target as HTMLInputElement).value);
            setDragging(false);
            setDraftValue(committed);
            onCommit?.(committed);
          }}
          onKeyUp={(e) => {
            if (e.key === 'ArrowLeft' || e.key === 'ArrowRight' || e.key === 'ArrowUp' || e.key === 'ArrowDown') {
              const committed = Number((e.target as HTMLInputElement).value);
              setDraftValue(committed);
              onCommit?.(committed);
            }
          }}
          onChange={(e) => {
            const next = Number(e.target.value);
            setDraftValue(next);
            onChange(next);
          }}
          className="absolute inset-0 h-full w-full cursor-pointer opacity-0"
        />
        <div
          className={`pointer-events-none absolute h-4 w-4 -translate-x-1/2 border-2 transition-transform ${
            dragging ? 'scale-125' : ''
          } ${skin === 'AtelierEditorial' ? 'rounded-[2px]' : 'rounded-full'}`}
          style={{
            left: `${Math.max(0, Math.min(100, pct))}%`,
            background: 'var(--ui-surface-elevated)',
            borderColor: 'var(--ui-accent)',
            boxShadow: '0 2px 10px color-mix(in srgb, var(--ui-accent) 45%, transparent)',
          }}
        />
      </div>
    </div>
  );
}

interface SegmentedPillItem<T extends string> {
  value: T;
  label: string;
}

export function SegmentedPills<T extends string>({
  items,
  value,
  onChange,
  skin,
  layoutId,
}: {
  items: SegmentedPillItem<T>[];
  value: T;
  onChange: (next: T) => void;
  skin: UiStyle;
  layoutId: string;
}) {
  const spring = getSpringConfig(skin);
  return (
    <div
      className={`inline-flex flex-wrap items-center gap-1 p-1 ${
        skin === 'AtelierEditorial' ? 'rounded-[2px]' : 'rounded-full'
      }`}
      style={{ background: 'var(--ui-surface-elevated)', border: '1px solid var(--ui-border)' }}
    >
      {items.map((item) => {
        const active = item.value === value;
        return (
          <button
            key={item.value}
            type="button"
            role="tab"
            aria-selected={active}
            data-pill-value={item.value}
            onClick={() => onChange(item.value)}
            className={`relative z-10 cursor-pointer px-3 py-1.5 text-[12px] font-semibold transition-colors ${
              skin === 'AtelierEditorial' ? 'rounded-[1px]' : 'rounded-full'
            }`}
            style={{ color: active ? 'var(--ui-accent-ink)' : 'var(--ui-text-secondary)' }}
          >
            {active && (
              <motion.span
                layoutId={layoutId}
                transition={spring}
                className={`pointer-events-none absolute inset-0 ${skin === 'AtelierEditorial' ? 'rounded-[1px]' : 'rounded-full'}`}
                style={{
                  background: 'linear-gradient(135deg, var(--ui-accent), var(--ui-accent-2))',
                }}
              />
            )}
            <span className="relative z-10">{item.label}</span>
          </button>
        );
      })}
    </div>
  );
}

export function CollapsibleSection({
  title,
  subtitle,
  defaultOpen = false,
  skin,
  children,
}: {
  title: string;
  subtitle?: string;
  defaultOpen?: boolean;
  skin: UiStyle;
  children: ReactNode;
}) {
  const [open, setOpen] = useState(defaultOpen);
  return (
    <div
      className="border"
      style={{
        borderRadius: skin === 'AtelierEditorial' ? '2px' : 'var(--ui-radius-control)',
        borderColor: 'var(--ui-border)',
        background: 'var(--ui-surface-elevated)',
      }}
    >
      <button
        type="button"
        onClick={() => setOpen((o) => !o)}
        className="flex w-full cursor-pointer items-center justify-between gap-3 px-4 py-3 text-left"
      >
        <div className="min-w-0">
          <div className="text-xs font-bold text-[var(--ui-text)]">{title}</div>
          {subtitle && <div className="mt-0.5 text-[11px] text-[var(--ui-text-muted)]">{subtitle}</div>}
        </div>
        <ChevronDown
          className={`h-4 w-4 shrink-0 text-[var(--ui-text-muted)] transition-transform ${open ? 'rotate-180' : ''}`}
        />
      </button>
      {open && (
        <div className="border-t px-4 py-3.5" style={{ borderColor: 'var(--ui-border)' }}>
          {children}
        </div>
      )}
    </div>
  );
}
