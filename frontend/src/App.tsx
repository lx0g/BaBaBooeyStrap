import { useCallback, useEffect, useMemo, useState } from 'react';
import { AnimatePresence, motion } from 'framer-motion';
import type {
  AppBootstrapDto,
  AppStateSnapshotDto,
  CompanionHudSnapshotDto,
  PatchSettingsResult,
  SessionTimerDto,
  UiStyle,
  UndoToastItem,
  WorkspaceId,
} from './bridge/types';
import { rpc } from './bridge/rpc';
import { t } from './bridge/i18n';
import { applyTokensToCssVars, buildSkinTokens, getSpringConfig, resolveIsLight } from './skins/tokens';
import { AmbientCanvas } from './skins/AmbientCanvas';
import {
  AtelierEditorialShell,
  LiquidSpatialShell,
  ObsidianFlowShell,
  UI_SKIN_ORDER,
} from './skins/Shells';
import { CommandPalette } from './components/CommandPalette';
import { UndoToastStack } from './components/UndoToastStack';
import { OnboardingOverlay } from './components/OnboardingOverlay';
import { CommandHubView } from './workspaces/CommandHubView';
import { AccountsView } from './workspaces/AccountsView';
import { StudioView } from './workspaces/StudioView';
import { CompanionView } from './workspaces/CompanionView';
import { SystemSettingsView } from './workspaces/SystemSettingsView';

export function App() {
  const [bootstrap, setBootstrap] = useState<AppBootstrapDto | null>(null);
  const [state, setState] = useState<AppStateSnapshotDto | null>(null);
  const [strings, setStrings] = useState<Record<string, string>>({});
  const [needsOnboarding, setNeedsOnboarding] = useState(false);
  const [workspace, setWorkspace] = useState<WorkspaceId>('Home');
  const [paletteOpen, setPaletteOpen] = useState(false);
  const [toasts, setToasts] = useState<UndoToastItem[]>([]);
  const [igniteTick, setIgniteTick] = useState(0);
  const [morphKey, setMorphKey] = useState(0);

  const [bootFailed, setBootFailed] = useState(false);
  const [bootAttempt, setBootAttempt] = useState(0);

  useEffect(() => {
    let active = true;
    setBootFailed(false);
    void rpc.invoke<AppBootstrapDto>('app.getBootstrap').then((boot) => {
      if (!active) return;
      if (!boot?.state?.appearance) throw new Error('Invalid bootstrap response');
      setBootstrap(boot);
      setState(boot.state);
      setStrings(boot.strings || {});
      setNeedsOnboarding(boot.needsOnboarding);
      void rpc.invoke('ui:ready').catch(() => {});
    }).catch(() => {
      if (active) setBootFailed(true);
    });
    return () => { active = false; };
  }, [bootAttempt]);

  useEffect(() => {
    const unsubStatus = rpc.subscribe('status:changed', () => {
      void rpc.invoke<AppStateSnapshotDto>('app.getState').then(setState).catch(() => {});
    });
    const unsubInstances = rpc.subscribe('instances:updated', () => {
      void rpc.invoke<AppStateSnapshotDto>('app.getState').then(setState).catch(() => {});
    });
    const unsubState = rpc.subscribe('state:sync', (payload) => {
      if (payload && typeof payload === 'object') {
        setState(payload as AppStateSnapshotDto);
      }
    });
    const unsubHud = rpc.subscribe('hud:snapshot', (payload) => {
      if (payload && typeof payload === 'object') {
        setState((prev) =>
          prev
            ? { ...prev, companion: { ...prev.companion, snapshot: payload as CompanionHudSnapshotDto } }
            : prev
        );
      }
    });
    const unsubTimers = rpc.subscribe('companion:timers', (payload) => {
      if (Array.isArray(payload)) {
        setState((prev) =>
          prev
            ? { ...prev, companion: { ...prev.companion, timers: payload as SessionTimerDto[] } }
            : prev
        );
      }
    });

    return () => {
      unsubStatus();
      unsubInstances();
      unsubState();
      unsubHud();
      unsubTimers();
    };
  }, []);

  // Global Ctrl+K shortcut
  useEffect(() => {
    const onKeyDown = (e: KeyboardEvent) => {
      if (document.querySelector('dialog[open]')) return;
      if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'k') {
        e.preventDefault();
        setPaletteOpen((prev) => !prev);
      }
    };
    window.addEventListener('keydown', onKeyDown);
    return () => window.removeEventListener('keydown', onKeyDown);
  }, []);

  const isLight = useMemo(() => {
    if (!state) return false;
    return resolveIsLight(state.appearance.themeMode, state.appearance.resolvedTheme);
  }, [state?.appearance.themeMode, state?.appearance.resolvedTheme]);

  const tokens = useMemo(() => {
    if (!state) return buildSkinTokens('ObsidianFlow', 'ObsidianIndigo', false, 190);
    return buildSkinTokens(
      state.appearance.uiStyle,
      state.appearance.themePalette,
      isLight,
      state.appearance.acrylicBackgroundOpacity
    );
  }, [state?.appearance.uiStyle, state?.appearance.themePalette, isLight, state?.appearance.acrylicBackgroundOpacity]);

  useEffect(() => {
    applyTokensToCssVars(tokens);
  }, [tokens]);

  const isZh = state?.appearance.resolvedLanguageTag?.toLowerCase().startsWith('zh') ?? false;

  const pushToast = useCallback((toast: UndoToastItem) => {
    setToasts((prev) => [...prev.slice(-2), toast]);
    setTimeout(() => {
      setToasts((prev) => prev.filter((item) => item.id !== toast.id));
    }, 4200);
  }, []);

  const notify = useCallback(
    (message: string, variant: 'success' | 'error' | 'warning' = 'success', undoId: string | null = null) => {
      if (!message) return;
      pushToast({
        id: `${Date.now()}_${Math.random()}`,
        undoId,
        message,
        variant,
      });
    },
    [pushToast]
  );

  const handlePatch = useCallback(
    async (patch: Record<string, unknown>) => {
      if (patch.uiStyle) {
        setMorphKey((k) => k + 1);
      }
      try {
        const res = await rpc.invoke<PatchSettingsResult>('settings.patch', patch);
        if (res?.state) {
          setState(res.state);
          let activeStrings = strings;
          const nextZh = res.state.appearance.resolvedLanguageTag.toLowerCase().startsWith('zh');
          if (patch.language && bootstrap) {
            activeStrings = nextZh ? bootstrap.zhStrings : bootstrap.enStrings;
            setStrings(activeStrings);
          }
          notify(
            t(activeStrings, res.summaryKey, nextZh ? '設定已套用' : 'Applied & saved'),
            'success',
            res.undoId
          );
        }
      } catch (err) {
        const msg = err instanceof Error ? err.message : String(err);
        notify(isZh ? `操作失敗：${msg}` : `Failed: ${msg}`, 'error');
      }
    },
    [bootstrap, isZh, notify, strings]
  );

  const handleUndo = useCallback(
    async (toast: UndoToastItem) => {
      setToasts((prev) => prev.filter((x) => x.id !== toast.id));
      if (!toast.undoId) return;
      try {
        const res = await rpc.invoke<{ undone: boolean; state: AppStateSnapshotDto }>('settings.undo', {
          undoId: toast.undoId,
        });
        if (res?.state) {
          setState(res.state);
          if (!res.undone) {
            notify(isZh ? '設定已變更，無法復原這次操作。' : 'Settings have changed. Undo is no longer available.', 'warning');
          }
          if (bootstrap) {
            const nextZh = res.state.appearance.resolvedLanguageTag.toLowerCase().startsWith('zh');
            setStrings(nextZh ? bootstrap.zhStrings : bootstrap.enStrings);
          }
        }
      } catch (err) {
        const msg = err instanceof Error ? err.message : String(err);
        notify(isZh ? `復原失敗：${msg}` : `Undo failed: ${msg}`, 'error');
      }
    },
    [bootstrap, isZh, notify]
  );

  const handleInvoke = useCallback(
    async <T = unknown,>(method: string, params?: Record<string, unknown>): Promise<T> => {
      try {
        const res = await rpc.invoke<T>(method, params);
        if (res && typeof res === 'object') {
          const maybeObj = res as Record<string, unknown>;
          if (maybeObj.state && typeof maybeObj.state === 'object') {
            setState(maybeObj.state as AppStateSnapshotDto);
          } else if ('appearance' in maybeObj && 'accounts' in maybeObj) {
            setState(res as unknown as AppStateSnapshotDto);
          }

          if (method.startsWith('launch.') && typeof maybeObj.error === 'string' && maybeObj.error) {
            notify(maybeObj.error, maybeObj.needsTarget ? 'warning' : 'error');
          } else if (method.startsWith('launch.') && typeof maybeObj.warning === 'string' && maybeObj.warning) {
            notify(maybeObj.warning, 'warning');
          }
        }
        return res;
      } catch (err) {
        const msg = err instanceof Error ? err.message : String(err);
        notify(isZh ? `執行失敗：${msg}` : `Action failed: ${msg}`, 'error');
        throw err;
      }
    },
    [isZh, notify]
  );

  const handleWindowAction = useCallback((action: 'drag' | 'minimize' | 'toggleMaximize' | 'close') => {
    void rpc.invoke(`window.${action}`);
  }, []);

  const handleCycleSkin = useCallback(() => {
    if (!state) return;
    const idx = UI_SKIN_ORDER.indexOf(state.appearance.uiStyle);
    const next: UiStyle = UI_SKIN_ORDER[(idx + 1) % UI_SKIN_ORDER.length];
    void handlePatch({ uiStyle: next });
  }, [handlePatch, state]);

  if (bootFailed) {
    const zh = navigator.language.toLowerCase().startsWith('zh');
    return (
      <div role="alert" className="flex h-full flex-col items-center justify-center gap-4">
        <p>{zh ? '無法載入啟動器設定。' : 'Could not load launcher settings.'}</p>
        <button className="ui-btn ui-btn-primary" onClick={() => setBootAttempt((n) => n + 1)}>
          {zh ? '重試' : 'Retry'}
        </button>
      </div>
    );
  }

  if (!bootstrap || !state) {
    return (
      <div className="flex h-full w-full items-center justify-center bg-[#080910] text-sm text-white/70">
        BaBaBooeyStrap 2.0…
      </div>
    );
  }

  const skin = state.appearance.uiStyle;
  const intensity = state.appearance.animationIntensity;
  const reduced = intensity === 'Reduced';
  const spring = getSpringConfig(skin);

  const workspaceView = (
    <AnimatePresence mode="wait">
      <motion.div
        key={`${skin}-${workspace}`}
        initial={reduced ? { opacity: 0 } : { opacity: 0, y: skin === 'AtelierEditorial' ? 6 : 12, scale: 0.99 }}
        animate={{ opacity: 1, y: 0, scale: 1 }}
        exit={reduced ? { opacity: 0 } : { opacity: 0, y: -8, scale: 0.99 }}
        transition={reduced ? { duration: 0.08 } : spring}
      >
        {workspace === 'Home' && (
          <CommandHubView
            state={state}
            isZh={isZh}
            onNavigate={setWorkspace}
            onInvoke={handleInvoke}
            onNotify={notify}
            onIgniteLaunch={() => setIgniteTick((v) => v + 1)}
          />
        )}
        {workspace === 'Accounts' && (
          <AccountsView
            state={state}
            monitors={bootstrap.monitors}
            isZh={isZh}
            onPatch={handlePatch}
            onInvoke={handleInvoke}
            onNotify={notify}
            onIgniteLaunch={() => setIgniteTick((v) => v + 1)}
          />
        )}
        {workspace === 'Studio' && (
          <StudioView state={state} isZh={isZh} onPatch={handlePatch} onInvoke={handleInvoke} onNotify={notify} />
        )}
        {workspace === 'Companion' && (
          <CompanionView
            state={state}
            isZh={isZh}
            onPatch={handlePatch}
            onInvoke={handleInvoke}
            onNotify={notify}
            onIgniteLaunch={() => setIgniteTick((v) => v + 1)}
          />
        )}
        {workspace === 'Settings' && (
          <SystemSettingsView
            bootstrap={bootstrap}
            state={state}
            isZh={isZh}
            onPatch={handlePatch}
            onInvoke={handleInvoke}
            onNotify={notify}
          />
        )}
      </motion.div>
    </AnimatePresence>
  );

  const shellProps = {
    workspace,
    onSelectWorkspace: setWorkspace,
    onOpenCommandPalette: () => setPaletteOpen(true),
    onCycleSkin: handleCycleSkin,
    onWindowAction: handleWindowAction,
    state,
    isZh,
    children: workspaceView,
  };

  return (
    <div className="relative h-full w-full overflow-hidden bg-[var(--ui-canvas)] text-[var(--ui-text)]">
      <AmbientCanvas
        skin={skin}
        intensity={intensity}
        isLight={isLight}
        tokens={tokens}
        igniteTick={igniteTick}
      />

      {skin === 'ObsidianFlow' && <div className="noise-overlay pointer-events-none fixed inset-0 z-[1]" />}

      {skin === 'AtelierEditorial' ? (
        <AtelierEditorialShell {...shellProps} />
      ) : skin === 'LiquidSpatial' ? (
        <LiquidSpatialShell {...shellProps} />
      ) : (
        <ObsidianFlowShell {...shellProps} />
      )}

      {/* Smooth Skin Morph Veil */}
      <AnimatePresence>
        {morphKey > 0 && !reduced && (
          <motion.div
            key={morphKey}
            initial={{ opacity: 0.32 }}
            animate={{ opacity: 0 }}
            exit={{ opacity: 0 }}
            transition={{ duration: 0.34, ease: 'easeOut' }}
            className="pointer-events-none fixed inset-0 z-[75]"
            style={{
              background: 'radial-gradient(circle at center, var(--ui-accent-soft), transparent 72%)',
            }}
          />
        )}
      </AnimatePresence>

      <CommandPalette
        open={paletteOpen}
        onClose={() => setPaletteOpen(false)}
        state={state}
        isZh={isZh}
        onNavigate={setWorkspace}
        onPatch={(p) => void handlePatch(p)}
        onInvoke={(m, p) => void handleInvoke(m, p)}
        onIgniteLaunch={() => setIgniteTick((v) => v + 1)}
      />

      <UndoToastStack
        toasts={toasts}
        skin={skin}
        intensity={intensity}
        undoLabel={t(strings, 'Str_Ui_Undo', isZh ? '復原' : 'Undo')}
        onUndo={(toast) => void handleUndo(toast)}
        onDismiss={(id) => setToasts((prev) => prev.filter((x) => x.id !== id))}
      />

      {needsOnboarding && (
        <OnboardingOverlay
          initialStyle={skin}
          initialPalette={state.appearance.themePalette}
          initialLanguage={state.appearance.language}
          resolvedLanguageTag={state.appearance.resolvedLanguageTag}
          onPreviewPatch={(p) => void handlePatch(p)}
          onComplete={async (opts) => {
            try {
              const res = await rpc.invoke<{ completed: boolean; state: AppStateSnapshotDto }>('onboarding.complete', opts);
              if (res?.state) {
                setState(res.state);
                const nextZh = res.state.appearance.resolvedLanguageTag.toLowerCase().startsWith('zh');
                setStrings(nextZh ? bootstrap.zhStrings : bootstrap.enStrings);
              }
              setNeedsOnboarding(false);
            } catch (err) {
              const msg = err instanceof Error ? err.message : String(err);
              notify(isZh ? `完成設定失敗：${msg}` : `Onboarding failed: ${msg}`, 'error');
            }
          }}
        />
      )}
    </div>
  );
}
