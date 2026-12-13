import type { ReactNode } from 'react';
import { motion } from 'framer-motion';
import {
  Activity,
  Command,
  Compass,
  Layers,
  Minus,
  Palette,
  Settings,
  Square,
  Users,
  X,
} from 'lucide-react';
import type { AnimationIntensity, AppStateSnapshotDto, UiStyle, WorkspaceId } from '../bridge/types';
import { getSpringConfig } from './tokens';

export interface ShellProps {
  workspace: WorkspaceId;
  onSelectWorkspace: (ws: WorkspaceId) => void;
  onOpenCommandPalette: () => void;
  onCycleSkin: () => void;
  onWindowAction: (action: 'drag' | 'minimize' | 'toggleMaximize' | 'close') => void;
  state: AppStateSnapshotDto;
  isZh: boolean;
  children: ReactNode;
}

const NAV_ITEMS: { id: WorkspaceId; labelZh: string; labelEn: string; num: string }[] = [
  { id: 'Home', labelZh: '啟動樞紐', labelEn: 'Command Hub', num: '01' },
  { id: 'Accounts', labelZh: '多帳號', labelEn: 'Accounts', num: '02' },
  { id: 'Studio', labelZh: '工作室', labelEn: 'Studio', num: '03' },
  { id: 'Companion', labelZh: '遊戲輔助', labelEn: 'Companion', num: '04' },
  { id: 'Settings', labelZh: '系統設定', labelEn: 'Settings', num: '05' },
];

export function renderNavIcon(id: WorkspaceId, className = 'h-[18px] w-[18px]') {
  switch (id) {
    case 'Home':
      return <Compass className={className} />;
    case 'Accounts':
      return <Users className={className} />;
    case 'Studio':
      return <Layers className={className} />;
    case 'Companion':
      return <Activity className={className} />;
    case 'Settings':
      return <Settings className={className} />;
  }
}

export function ObsidianFlowShell({
  workspace,
  onSelectWorkspace,
  onOpenCommandPalette,
  onCycleSkin,
  onWindowAction,
  state,
  isZh,
  children,
}: ShellProps) {
  const spring = getSpringConfig('ObsidianFlow');
  const intensity: AnimationIntensity = state.appearance.animationIntensity;
  const reduced = intensity === 'Reduced';
  const runningCount = state.multiInstance.runningInstances.length;

  return (
    <div className="relative z-10 flex h-full w-full p-3 gap-3">
      {/* Floating Obsidian Smoked Glass Left Rail */}
      <aside
        className="flex w-[76px] shrink-0 flex-col items-center justify-between border py-3.5"
        style={{
          background: 'var(--ui-surface)',
          borderColor: 'var(--ui-border)',
          borderRadius: '20px',
          backdropFilter: 'var(--ui-blur)',
          boxShadow: 'var(--ui-shadow-card)',
        }}
      >
        <div
          onMouseDown={(e) => {
            if (e.button === 0) onWindowAction('drag');
          }}
          className="flex h-11 w-11 cursor-grab items-center justify-center rounded-2xl active:cursor-grabbing"
          style={{
            background: 'linear-gradient(135deg, var(--ui-accent), var(--ui-accent-2))',
            color: 'var(--ui-accent-ink)',
            boxShadow: '0 8px 24px -4px color-mix(in srgb, var(--ui-accent) 60%, transparent)',
          }}
          title="BaBaBooeyStrap 2.0"
        >
          <span className="font-display text-base font-black tracking-tight">B2</span>
        </div>

        <nav className="flex w-full flex-col items-center gap-2 px-2">
          {NAV_ITEMS.map((item) => {
            const active = workspace === item.id;
            const label = isZh ? item.labelZh : item.labelEn;
            return (
              <button
                key={item.id}
                type="button"
                onClick={() => onSelectWorkspace(item.id)}
                title={label}
                className="group relative flex h-12 w-full cursor-pointer flex-col items-center justify-center rounded-2xl transition-colors"
                style={{
                  color: active ? 'var(--ui-text)' : 'var(--ui-text-muted)',
                }}
              >
                {active && (
                  <motion.div
                    layoutId="obsidian-nav-pill"
                    transition={reduced ? { duration: 0.08 } : spring}
                    className="absolute inset-0 rounded-2xl border"
                    style={{
                      background: 'var(--ui-accent-soft)',
                      borderColor: 'var(--ui-border-strong)',
                    }}
                  />
                )}
                {active && (
                  <motion.span
                    layoutId="obsidian-nav-glow"
                    transition={reduced ? { duration: 0.08 } : spring}
                    className="absolute left-0 h-5 w-[3px] rounded-r-full"
                    style={{ background: 'var(--ui-accent)' }}
                  />
                )}
                <span className="relative z-10">{renderNavIcon(item.id, 'h-[19px] w-[19px]')}</span>
                <span className="relative z-10 mt-0.5 max-w-[60px] truncate text-[9.5px] font-semibold">
                  {label}
                </span>
              </button>
            );
          })}
        </nav>

        <button
          type="button"
          onClick={onCycleSkin}
          title={isZh ? '切換介面風格' : 'Cycle UI Skin'}
          className="flex h-10 w-10 cursor-pointer items-center justify-center rounded-xl border transition-transform hover:scale-105 active:scale-95"
          style={{
            background: 'var(--ui-surface-elevated)',
            borderColor: 'var(--ui-border)',
            color: 'var(--ui-accent)',
          }}
        >
          <Palette className="h-4 w-4" />
        </button>
      </aside>

      {/* Main Column */}
      <div className="flex min-w-0 flex-1 flex-col gap-3">
        {/* Draggable Top Command Bar */}
        <header
          onMouseDown={(e) => {
            if (e.button === 0 && (e.target as HTMLElement).closest('button') == null) {
              onWindowAction('drag');
            }
          }}
          onDoubleClick={(e) => {
            if ((e.target as HTMLElement).closest('button') == null) {
              onWindowAction('toggleMaximize');
            }
          }}
          className="flex h-12 shrink-0 items-center justify-between gap-3 border px-4"
          style={{
            background: 'var(--ui-surface)',
            borderColor: 'var(--ui-border)',
            borderRadius: '16px',
            backdropFilter: 'var(--ui-blur)',
          }}
        >
          <div className="flex items-center gap-3">
            <span className="font-display text-sm font-bold tracking-tight text-[var(--ui-text)]">
              BaBaBooeyStrap
            </span>
            <span
              className="rounded-full px-2 py-0.5 font-mono-code text-[10.5px] font-semibold"
              style={{ background: 'var(--ui-accent-soft)', color: 'var(--ui-accent)' }}
            >
              {isZh ? '流動黑曜石 · 2.0' : 'OBSIDIAN FLOW · 2.0'}
            </span>
            {runningCount > 0 && (
              <span
                className="flex items-center gap-1.5 rounded-full px-2.5 py-0.5 text-[11px] font-semibold"
                style={{ background: 'rgba(52,211,153,0.14)', color: 'var(--ui-success)' }}
              >
                <span className="h-1.5 w-1.5 animate-pulse rounded-full bg-[var(--ui-success)]" />
                {runningCount} {isZh ? '個實例運行中' : 'Active'}
              </span>
            )}
          </div>

          <div className="flex items-center gap-2">
            <button
              type="button"
              onClick={onOpenCommandPalette}
              className="flex cursor-pointer items-center gap-2 rounded-full border px-3 py-1.5 text-xs text-[var(--ui-text-secondary)] transition-colors hover:border-[var(--ui-accent)] hover:text-[var(--ui-text)]"
              style={{ background: 'var(--ui-surface-elevated)', borderColor: 'var(--ui-border)' }}
            >
              <Command className="h-3.5 w-3.5 text-[var(--ui-accent)]" />
              <span className="hidden sm:inline">{isZh ? '搜尋指令…' : 'Quick Command…'}</span>
              <kbd className="rounded bg-black/20 px-1.5 py-0.5 font-mono-code text-[10px]">Ctrl+K</kbd>
            </button>

            <div className="ml-1 flex items-center gap-1">
              <button
                type="button"
                onClick={() => onWindowAction('minimize')}
                className="flex h-7 w-7 cursor-pointer items-center justify-center rounded-lg text-[var(--ui-text-muted)] hover:bg-[var(--ui-surface-hover)] hover:text-[var(--ui-text)]"
                aria-label="Minimize"
              >
                <Minus className="h-3.5 w-3.5" />
              </button>
              <button
                type="button"
                onClick={() => onWindowAction('toggleMaximize')}
                className="flex h-7 w-7 cursor-pointer items-center justify-center rounded-lg text-[var(--ui-text-muted)] hover:bg-[var(--ui-surface-hover)] hover:text-[var(--ui-text)]"
                aria-label="Maximize"
              >
                <Square className="h-3 w-3" />
              </button>
              <button
                type="button"
                onClick={() => onWindowAction('close')}
                className="flex h-7 w-7 cursor-pointer items-center justify-center rounded-lg text-[var(--ui-text-muted)] hover:bg-rose-500/80 hover:text-white"
                aria-label="Close"
              >
                <X className="h-3.5 w-3.5" />
              </button>
            </div>
          </div>
        </header>

        {/* Scrollable Stage */}
        <main className="relative min-h-0 flex-1 overflow-y-auto pr-1">{children}</main>
      </div>
    </div>
  );
}

export function AtelierEditorialShell({
  workspace,
  onSelectWorkspace,
  onOpenCommandPalette,
  onCycleSkin,
  onWindowAction,
  state,
  isZh,
  children,
}: ShellProps) {
  const spring = getSpringConfig('AtelierEditorial');
  const reduced = state.appearance.animationIntensity === 'Reduced';
  const runningCount = state.multiInstance.runningInstances.length;
  const activeMeta = NAV_ITEMS.find((n) => n.id === workspace) ?? NAV_ITEMS[0];

  return (
    <div className="relative z-10 flex h-full w-full">
      {/* Asymmetric Swiss Architectural Index Rail */}
      <aside
        className="flex w-[224px] shrink-0 flex-col justify-between border-r"
        style={{
          background: 'var(--ui-surface)',
          borderColor: 'var(--ui-border)',
          backdropFilter: 'var(--ui-blur)',
        }}
      >
        <div>
          <div
            onMouseDown={(e) => {
              if (e.button === 0) onWindowAction('drag');
            }}
            className="cursor-grab border-b px-5 py-5 active:cursor-grabbing"
            style={{ borderColor: 'var(--ui-border)' }}
          >
            <div className="font-mono-code text-[10px] font-bold tracking-[0.22em] text-[var(--ui-accent)]">
              BABABOOEYSTRAP // V2.0
            </div>
            <div className="mt-1 font-display text-2xl font-black tracking-tight text-[var(--ui-text)]">
              ATELIER
            </div>
          </div>

          <nav className="flex flex-col">
            {NAV_ITEMS.map((item) => {
              const active = workspace === item.id;
              const label = isZh ? item.labelZh : item.labelEn;
              return (
                <button
                  key={item.id}
                  type="button"
                  onClick={() => onSelectWorkspace(item.id)}
                  className="relative flex cursor-pointer items-center justify-between border-b px-5 py-3.5 text-left transition-colors hover:bg-[var(--ui-surface-hover)]"
                  style={{
                    borderColor: 'var(--ui-border)',
                    color: active ? 'var(--ui-accent-ink)' : 'var(--ui-text-secondary)',
                  }}
                >
                  {active && (
                    <motion.div
                      layoutId="editorial-active-block"
                      transition={reduced ? { duration: 0.08 } : spring}
                      className="absolute inset-0"
                      style={{ background: 'var(--ui-accent)' }}
                    />
                  )}
                  <div className="relative z-10 flex items-baseline gap-3">
                    <span className="font-mono-code text-xs font-bold opacity-80">{item.num}</span>
                    <span className="text-[13.5px] font-bold tracking-wide uppercase">{label}</span>
                  </div>
                  <span className="relative z-10">{renderNavIcon(item.id, 'h-4 w-4')}</span>
                </button>
              );
            })}
          </nav>
        </div>

        {/* Bottom Architectural Telemetry Matrix */}
        <div className="border-t p-4 font-mono-code text-[10.5px]" style={{ borderColor: 'var(--ui-border)' }}>
          <div className="flex items-center justify-between text-[var(--ui-text-muted)]">
            <span>{isZh ? '多開鎖' : 'MUTEX'}</span>
            <span style={{ color: state.multiInstance.ownsMutex ? 'var(--ui-success)' : 'var(--ui-warning)' }}>
              {state.multiInstance.ownsMutex ? (isZh ? '已就緒' : 'LOCKED_OK') : (isZh ? '待命' : 'STANDBY')}
            </span>
          </div>
          <div className="mt-1 flex items-center justify-between text-[var(--ui-text-muted)]">
            <span>{isZh ? '實例數' : 'INSTANCES'}</span>
            <span className="text-[var(--ui-text)]">{String(runningCount).padStart(2, '0')}</span>
          </div>
          <div className="mt-1 flex items-center justify-between text-[var(--ui-text-muted)]">
            <span>{isZh ? '旗標數' : 'FFLAGS'}</span>
            <span className="text-[var(--ui-text)]">{String(state.studio.fastFlagCount).padStart(2, '0')}</span>
          </div>
          <button
            type="button"
            onClick={onCycleSkin}
            className="mt-3 flex w-full cursor-pointer items-center justify-between border px-3 py-2 text-[11px] font-bold uppercase tracking-wider text-[var(--ui-text)] hover:border-[var(--ui-accent)]"
            style={{ borderColor: 'var(--ui-border-strong)', background: 'var(--ui-surface-elevated)' }}
          >
            <span>{isZh ? '切換建築風格' : 'SWITCH SKIN'}</span>
            <Palette className="h-3.5 w-3.5 text-[var(--ui-accent)]" />
          </button>
        </div>
      </aside>

      {/* Main Architectural Canvas */}
      <div className="flex min-w-0 flex-1 flex-col">
        <header
          onMouseDown={(e) => {
            if (e.button === 0 && (e.target as HTMLElement).closest('button') == null) {
              onWindowAction('drag');
            }
          }}
          onDoubleClick={(e) => {
            if ((e.target as HTMLElement).closest('button') == null) {
              onWindowAction('toggleMaximize');
            }
          }}
          className="flex h-14 shrink-0 items-center justify-between border-b px-6"
          style={{
            background: 'var(--ui-surface)',
            borderColor: 'var(--ui-border)',
            backdropFilter: 'var(--ui-blur)',
          }}
        >
          <div className="flex items-baseline gap-3">
            <span className="font-mono-code text-xs font-bold text-[var(--ui-accent)]">{activeMeta.num} /</span>
            <h1 className="font-display text-lg font-black tracking-tight uppercase text-[var(--ui-text)]">
              {isZh ? activeMeta.labelZh : activeMeta.labelEn}
            </h1>
          </div>

          <div className="flex items-center gap-2">
            <button
              type="button"
              onClick={onOpenCommandPalette}
              className="flex cursor-pointer items-center gap-2 border px-3 py-1.5 font-mono-code text-[11px] font-semibold text-[var(--ui-text-secondary)] hover:border-[var(--ui-accent)] hover:text-[var(--ui-text)]"
              style={{ borderColor: 'var(--ui-border-strong)', background: 'var(--ui-surface-elevated)' }}
            >
              <Command className="h-3.5 w-3.5 text-[var(--ui-accent)]" />
              <span>CTRL+K</span>
            </button>
            <button
              type="button"
              onClick={() => onWindowAction('minimize')}
              className="flex h-8 w-8 cursor-pointer items-center justify-center border text-[var(--ui-text-muted)] hover:text-[var(--ui-text)]"
              style={{ borderColor: 'var(--ui-border)' }}
              aria-label="Minimize"
            >
              <Minus className="h-3.5 w-3.5" />
            </button>
            <button
              type="button"
              onClick={() => onWindowAction('toggleMaximize')}
              className="flex h-8 w-8 cursor-pointer items-center justify-center border text-[var(--ui-text-muted)] hover:text-[var(--ui-text)]"
              style={{ borderColor: 'var(--ui-border)' }}
              aria-label="Maximize"
            >
              <Square className="h-3 w-3" />
            </button>
            <button
              type="button"
              onClick={() => onWindowAction('close')}
              className="flex h-8 w-8 cursor-pointer items-center justify-center border text-[var(--ui-text-muted)] hover:bg-rose-600 hover:text-white"
              style={{ borderColor: 'var(--ui-border)' }}
              aria-label="Close"
            >
              <X className="h-3.5 w-3.5" />
            </button>
          </div>
        </header>

        <main className="relative min-h-0 flex-1 overflow-y-auto p-6">{children}</main>
      </div>
    </div>
  );
}

export function LiquidSpatialShell({
  workspace,
  onSelectWorkspace,
  onOpenCommandPalette,
  onCycleSkin,
  onWindowAction,
  state,
  isZh,
  children,
}: ShellProps) {
  const spring = getSpringConfig('LiquidSpatial');
  const reduced = state.appearance.animationIntensity === 'Reduced';
  const runningCount = state.multiInstance.runningInstances.length;

  return (
    <div className="relative z-10 flex h-full w-full flex-col">
      {/* Top Floating Dynamic Island Header */}
      <div
        onMouseDown={(e) => {
          if (e.button === 0 && (e.target as HTMLElement).closest('button') == null) {
            onWindowAction('drag');
          }
        }}
        onDoubleClick={(e) => {
          if ((e.target as HTMLElement).closest('button') == null) {
            onWindowAction('toggleMaximize');
          }
        }}
        className="flex shrink-0 items-center justify-center px-5 pt-3 pb-1"
      >
        <div
          className="flex w-full max-w-[1160px] items-center justify-between gap-4 rounded-full border px-4 py-2"
          style={{
            background: 'var(--ui-surface)',
            borderColor: 'var(--ui-border)',
            backdropFilter: 'var(--ui-blur)',
            boxShadow: 'var(--ui-shadow-card)',
          }}
        >
          <div className="flex items-center gap-3">
            <span
              className="flex h-7 w-7 items-center justify-center rounded-full text-xs font-black"
              style={{
                background: 'linear-gradient(135deg, var(--ui-accent), var(--ui-accent-2))',
                color: 'var(--ui-accent-ink)',
              }}
            >
              B2
            </span>
            <span className="font-display text-sm font-bold text-[var(--ui-text)]">BaBaBooeyStrap</span>
            <span className="hidden text-xs text-[var(--ui-text-muted)] md:inline">
              {isZh ? '· 空間 2.0' : '· Spatial 2.0'}
            </span>
          </div>

          {/* Center Live Island Telemetry */}
          <div
            className="hidden items-center gap-3 rounded-full border px-3.5 py-1 text-[11.5px] sm:flex"
            style={{ background: 'var(--ui-surface-elevated)', borderColor: 'var(--ui-border)' }}
          >
            <span className="flex items-center gap-1.5 font-medium text-[var(--ui-text)]">
              <span
                className="h-2 w-2 rounded-full"
                style={{ background: runningCount > 0 ? 'var(--ui-success)' : 'var(--ui-accent)' }}
              />
              {runningCount > 0
                ? `${runningCount} ${isZh ? '個遊戲運行中' : 'Running'}`
                : isZh
                ? '系統就緒'
                : 'System Ready'}
            </span>
            {state.companion.snapshot.estimatedPingMs != null && (
              <span className="font-mono-code text-[var(--ui-accent)]">
                {state.companion.snapshot.estimatedPingMs} ms
              </span>
            )}
          </div>

          <div className="flex items-center gap-1.5">
            <button
              type="button"
              onClick={onOpenCommandPalette}
              className="flex cursor-pointer items-center gap-1.5 rounded-full border px-3 py-1 text-xs font-medium text-[var(--ui-text-secondary)] hover:border-[var(--ui-accent)] hover:text-[var(--ui-text)]"
              style={{ background: 'var(--ui-surface-elevated)', borderColor: 'var(--ui-border)' }}
            >
              <Command className="h-3 w-3 text-[var(--ui-accent)]" />
              <span>Ctrl+K</span>
            </button>
            <button
              type="button"
              onClick={onCycleSkin}
              title={isZh ? '切換介面風格' : 'Switch UI Skin'}
              className="flex h-7 w-7 cursor-pointer items-center justify-center rounded-full border text-[var(--ui-accent)] hover:scale-105"
              style={{ background: 'var(--ui-surface-elevated)', borderColor: 'var(--ui-border)' }}
            >
              <Palette className="h-3.5 w-3.5" />
            </button>
            <button
              type="button"
              onClick={() => onWindowAction('minimize')}
              className="flex h-7 w-7 cursor-pointer items-center justify-center rounded-full text-[var(--ui-text-muted)] hover:bg-[var(--ui-surface-hover)] hover:text-[var(--ui-text)]"
              aria-label="Minimize"
            >
              <Minus className="h-3.5 w-3.5" />
            </button>
            <button
              type="button"
              onClick={() => onWindowAction('toggleMaximize')}
              className="flex h-7 w-7 cursor-pointer items-center justify-center rounded-full text-[var(--ui-text-muted)] hover:bg-[var(--ui-surface-hover)] hover:text-[var(--ui-text)]"
              aria-label="Maximize"
            >
              <Square className="h-3 w-3" />
            </button>
            <button
              type="button"
              onClick={() => onWindowAction('close')}
              className="flex h-7 w-7 cursor-pointer items-center justify-center rounded-full text-[var(--ui-text-muted)] hover:bg-rose-500/85 hover:text-white"
              aria-label="Close"
            >
              <X className="h-3.5 w-3.5" />
            </button>
          </div>
        </div>
      </div>

      {/* Spacious Full-Canvas Stage */}
      <main className="relative min-h-0 flex-1 overflow-y-auto px-6 pt-4 pb-28">
        <div className="mx-auto max-w-[1160px]">{children}</div>
      </main>

      {/* Floating Bottom Magnetic Capsule Dock */}
      <div className="pointer-events-none fixed inset-x-0 bottom-4 z-40 flex justify-center px-4">
        <nav
          className="pointer-events-auto flex items-center gap-1.5 rounded-full border p-1.5"
          style={{
            background: 'var(--ui-surface)',
            borderColor: 'var(--ui-border-strong)',
            backdropFilter: 'var(--ui-blur)',
            boxShadow: '0 22px 55px rgba(0,0,0,0.58)',
          }}
        >
          {NAV_ITEMS.map((item) => {
            const active = workspace === item.id;
            const label = isZh ? item.labelZh : item.labelEn;
            return (
              <motion.button
                key={item.id}
                type="button"
                whileHover={reduced ? undefined : { scale: 1.07, y: -2 }}
                whileTap={reduced ? undefined : { scale: 0.96 }}
                transition={spring}
                onClick={() => onSelectWorkspace(item.id)}
                className="relative flex cursor-pointer items-center gap-2 rounded-full px-4 py-2 text-[12.5px] font-semibold"
                style={{
                  color: active ? 'var(--ui-accent-ink)' : 'var(--ui-text-secondary)',
                }}
              >
                {active && (
                  <motion.span
                    layoutId="spatial-dock-pill"
                    transition={reduced ? { duration: 0.08 } : spring}
                    className="absolute inset-0 rounded-full"
                    style={{
                      background: 'linear-gradient(135deg, var(--ui-accent), var(--ui-accent-2))',
                      boxShadow: '0 8px 24px -4px color-mix(in srgb, var(--ui-accent) 55%, transparent)',
                    }}
                  />
                )}
                <span className="relative z-10">{renderNavIcon(item.id, 'h-4 w-4')}</span>
                <span className="relative z-10">{label}</span>
              </motion.button>
            );
          })}
        </nav>
      </div>
    </div>
  );
}

export const UI_SKIN_ORDER: UiStyle[] = ['ObsidianFlow', 'AtelierEditorial', 'LiquidSpatial'];
