import { useEffect, useState } from 'react';
import { motion } from 'framer-motion';
import {
  Activity,
  ArrowUpRight,
  Cpu,
  Crown,
  Focus,
  Gamepad2,
  GripVertical,
  Layers,
  LayoutGrid,
  Loader2,
  Maximize2,
  Play,
  Plus,
  Rocket,
  ShieldCheck,
  Sparkles,
  Trash2,
  User,
  Volume2,
  VolumeX,
  X,
} from 'lucide-react';
import { parsePlaceId } from '../bridge/parsePlaceId';
import type { AppStateSnapshotDto, BrowserGameInfoDto, WorkspaceId } from '../bridge/types';
import { getSpringConfig } from '../skins/tokens';
import { SpotlightCard } from '../components/SpotlightCard';
import { SlideOverDrawer } from '../components/SlideOverDrawer';
import { TargetThumbnail } from '../components/TargetThumbnail';
import { usePointerReorder } from '../hooks/usePointerReorder';

interface CommandHubViewProps {
  state: AppStateSnapshotDto;
  isZh: boolean;
  onNavigate: (ws: WorkspaceId) => void;
  onInvoke: <T = unknown>(method: string, params?: Record<string, unknown>) => Promise<T>;
  onNotify?: (message: string, variant?: 'success' | 'error' | 'warning') => void;
  onIgniteLaunch: () => void;
}

const gameCache = new Map<number, BrowserGameInfoDto>();
const pendingGames = new Map<number, Promise<BrowserGameInfoDto | undefined>>();

function useGameInfo(placeId: number, onInvoke: CommandHubViewProps['onInvoke']) {
  const [resolved, setResolved] = useState<BrowserGameInfoDto>();
  useEffect(() => {
    if (placeId <= 0 || gameCache.has(placeId)) return;
    let cancelled = false;
    let request = pendingGames.get(placeId);
    if (!request) {
      request = onInvoke<{ gameInfo?: BrowserGameInfoDto | null }>('companion.games.resolve', { placeId })
        .then(({ gameInfo }) => {
          if (gameInfo?.placeId !== placeId) return;
          gameCache.set(placeId, gameInfo);
          return gameInfo;
        })
        .finally(() => pendingGames.delete(placeId));
      pendingGames.set(placeId, request);
    }
    request.then(info => {
      if (!cancelled && info) setResolved(info);
    }).catch(() => {
      // App reports bridge errors. Keep showing local session details.
    });
    return () => { cancelled = true; };
  }, [placeId, onInvoke]);
  return resolved?.placeId === placeId ? resolved : gameCache.get(placeId);
}

function HeroImage({ url, children }: { url?: string | null; children: React.ReactNode }) {
  const [failedImageUrl, setFailedImageUrl] = useState<string>();
  if (!url || failedImageUrl === url) return children;
  return <img key={url} src={url} alt="" className="h-full w-full object-cover" onError={() => setFailedImageUrl(url)} />;
}

function greetingBucket(): 'morning' | 'afternoon' | 'evening' {
  const hour = new Date().getHours();
  if (hour >= 5 && hour < 12) return 'morning';
  if (hour >= 12 && hour < 18) return 'afternoon';
  return 'evening';
}

function IdleTitle({ name, isZh }: { name?: string; isZh: boolean }) {
  const [period, setPeriod] = useState(greetingBucket);
  useEffect(() => {
    const timer = window.setInterval(() => setPeriod(greetingBucket()), 60_000);
    return () => window.clearInterval(timer);
  }, []);
  if (!name) return isZh ? '準備好進入 Roblox 世界' : 'Ready to Launch Roblox';
  const greeting = { morning: '早安', afternoon: '午安', evening: '晚安' };
  return isZh ? `${greeting[period]}，${name}` : `Good ${period}, ${name}`;
}

export function CommandHubView({
  state,
  isZh,
  onNavigate,
  onInvoke,
  onNotify,
  onIgniteLaunch,
}: CommandHubViewProps) {
  const skin = state.appearance.uiStyle;
  const intensity = state.appearance.animationIntensity;
  const spring = getSpringConfig(skin);
  const reduced = intensity === 'Reduced';

  const [addTargetOpen, setAddTargetOpen] = useState(false);
  const [targetName, setTargetName] = useState('');
  const [targetInput, setTargetInput] = useState('');
  const [targetJobId, setTargetJobId] = useState('');
  const [isManagingTargets, setIsManagingTargets] = useState(false);
  const [isRosterExpanded, setIsRosterExpanded] = useState(false);
  const [launchingTargetId, setLaunchingTargetId] = useState<string | null>(null);
  const [launchingAccountId, setLaunchingAccountId] = useState<string | null>(null);
  const launchBusy = state.accounts.isLaunching || launchingTargetId !== null || launchingAccountId !== null;
  const [confirmDeleteTargetId, setConfirmDeleteTargetId] = useState<string | null>(null);
  // Unrelated bridge snapshots also recreate the targets array.
  const targetsKey = JSON.stringify(state.accounts.savedTargets);
  useEffect(() => {
    setConfirmDeleteTargetId(null);
    if (!state.accounts.savedTargets.length) setIsManagingTargets(false);
  }, [targetsKey, state.accounts.savedTargets.length]);

  useEffect(() => {
    if (state.accounts.items.length <= 4) setIsRosterExpanded(false);
  }, [state.accounts.items.length]);

  const canReorderAccounts = state.accounts.items.length > 1;
  const hasMoreRosterAccounts = state.accounts.items.length > 4;
  const rosterAccounts = isRosterExpanded ? state.accounts.items : state.accounts.items.slice(0, 4);
  const rosterReorder = usePointerReorder({
    items: rosterAccounts,
    skin,
    reduced,
    disabled: launchBusy || !canReorderAccounts,
    axis: 'y',
    onCommitMove: (accountId, delta) => onInvoke('accounts.move', { accountId, delta }),
  });
  const primaryAcc = state.accounts.items.find((a) => a.isPrimary) ?? state.accounts.items[0];
  const running = state.multiInstance.runningInstances;
  const hasTarget = Boolean(state.accounts.launchTargetInput?.trim());
  const activeProfile =
    state.studio.experienceProfiles.find((p) => p.id === state.studio.activeDefaultProfileId) ??
    state.studio.experienceProfiles[0];

  const { accounts, companion } = state;
  const { snapshot } = companion;
  const activeSession = companion.recentSessions.find(
    s => !s.endedAtUtc && (s.placeId > 0 || Boolean(s.gameName?.trim()))
  );
  const playingPlaceId = snapshot.placeId || activeSession?.placeId || 0;
  const playingGameName = snapshot.gameName?.trim() || activeSession?.gameName?.trim() || '';
  const isPlaying = running.length > 0 && (playingPlaceId > 0 || Boolean(playingGameName));
  const focusedUsername = running.find(i => i.isFocused)?.accountUsername;
  const activeAccount = accounts.items.find(a => a.username === focusedUsername)
    ?? accounts.items.find(a => running.some(i => i.accountUsername === a.username))
    ?? primaryAcc;
  const matchesTarget = accounts.resolvedGamePlaceIdText.includes(String(playingPlaceId))
    || parsePlaceId(accounts.launchTargetInput) === playingPlaceId;
  const localCover = playingPlaceId > 0 ? (
    companion.savedBrowserGames.find(g => g.placeId === playingPlaceId)?.thumbnailUrl
    || accounts.savedTargets.find(t => t.placeId === playingPlaceId)?.thumbnailUrl
    || (matchesTarget ? accounts.resolvedGameThumbnailUrl : null)
  ) : null;
  const resolvedInfo = useGameInfo(isPlaying && (!localCover || !playingGameName) ? playingPlaceId : 0, onInvoke);
  const gameTitle = resolvedInfo?.gameName || playingGameName
    || (playingPlaceId ? `Place ${playingPlaceId}` : isZh ? '正在遊玩 Roblox' : 'Playing Roblox');

  const handleSaveTarget = async () => {
    if (!targetInput.trim()) return;
    await onInvoke('targets.addOrSave', {
      name: targetName.trim() || targetInput.trim(),
      targetInput: targetInput.trim(),
      jobId: targetJobId.trim(),
      isFollowUser: false,
    });
    setTargetName('');
    setTargetInput('');
    setTargetJobId('');
    setAddTargetOpen(false);
  };

  return (
    <div className="space-y-4 pb-6">
      {/* Immersive Kinetic Launch Hero */}
      <SpotlightCard skin={skin} intensity={intensity} tilt className="overflow-hidden p-6">
        <div className="relative flex flex-col justify-between gap-6 lg:flex-row lg:items-center">
          <div className="min-w-0 flex-1 space-y-3">
            <div className="flex flex-wrap items-center gap-2">
              <span
                className="inline-flex items-center gap-1.5 px-2.5 py-1 text-[11px] font-bold tracking-wider uppercase"
                style={{
                  borderRadius: 'var(--ui-radius-pill)',
                  background: 'var(--ui-accent-soft)',
                  color: 'var(--ui-accent)',
                }}
              >
                <Sparkles className="h-3 w-3" />
                {isZh ? '空間啟動樞紐 · 2.0' : 'COMMAND HUB · V2.0'}
              </span>
              {activeProfile && (
                <button
                  type="button"
                  onClick={() => onNavigate('Studio')}
                  className="inline-flex cursor-pointer items-center gap-1.5 border px-2.5 py-1 text-[11px] font-medium text-[var(--ui-text-secondary)] hover:border-[var(--ui-accent)]"
                  style={{
                    borderRadius: 'var(--ui-radius-pill)',
                    borderColor: 'var(--ui-border)',
                    background: 'var(--ui-surface-elevated)',
                  }}
                >
                  <Layers className="h-3 w-3 text-[var(--ui-accent-2)]" />
                  {activeProfile.name}
                </button>
              )}
              <span
                className="inline-flex items-center gap-1.5 border px-2.5 py-1 font-mono-code text-[11px]"
                style={{
                  borderRadius: 'var(--ui-radius-pill)',
                  borderColor: 'var(--ui-border)',
                  color: state.multiInstance.ownsMutex ? 'var(--ui-success)' : 'var(--ui-text-muted)',
                }}
              >
                <ShieldCheck className="h-3 w-3" />
                {state.multiInstance.ownsMutex
                  ? isZh
                    ? '多開互斥已就緒'
                    : 'MUTEX READY'
                  : state.multiInstance.mutexBadgeText || (isZh ? '待命中' : 'STANDBY')}
              </span>
            </div>

            <div className="flex items-center gap-4">
              <div className="relative shrink-0">
                <div
                  className={`grid h-20 w-20 place-items-center overflow-hidden border border-[var(--ui-border-strong)] bg-[var(--ui-accent-soft)] text-3xl font-bold text-[var(--ui-accent)] sm:h-24 sm:w-24 ${
                    isPlaying ? 'rounded-[var(--ui-radius-control)]' : 'rounded-full'
                  }`}
                >
                  {isPlaying ? (
                    <HeroImage url={localCover || resolvedInfo?.thumbnailUrl}>
                      <Gamepad2 className="h-10 w-10" />
                    </HeroImage>
                  ) : (
                    <HeroImage url={primaryAcc?.avatarUrl}>
                      {primaryAcc?.avatarInitial || <User className="h-10 w-10" />}
                    </HeroImage>
                  )}
                </div>
                {isPlaying && activeAccount && (
                  <span
                    title={activeAccount.username}
                    className="absolute -right-1 -bottom-1 grid h-7 w-7 place-items-center overflow-hidden rounded-full border-2 border-[var(--ui-surface)] bg-[var(--ui-surface-elevated)] text-xs font-bold text-[var(--ui-accent)]"
                  >
                    <HeroImage url={activeAccount.avatarUrl}>{activeAccount.avatarInitial}</HeroImage>
                  </span>
                )}
              </div>
              <div className="min-w-0 space-y-1.5">
                {isPlaying && (
                  <span className="inline-flex items-center gap-1.5 rounded-[var(--ui-radius-pill)] border border-[var(--ui-border)] bg-[var(--ui-surface-elevated)] px-2 py-0.5 text-[11px] font-bold tracking-wider text-[var(--ui-success)]">
                    <span className="h-1.5 w-1.5 rounded-full bg-current" />
                    {isZh ? '遊玩中' : 'PLAYING'}
                  </span>
                )}
                <h2 className="font-display text-3xl font-black tracking-tight text-[var(--ui-text)] [overflow-wrap:anywhere] sm:text-4xl">
                  {isPlaying ? gameTitle : <IdleTitle name={primaryAcc?.displayName || primaryAcc?.username} isZh={isZh} />}
                </h2>
                <p className="max-w-xl text-[13px] text-[var(--ui-text-secondary)]">
                  {isZh
                    ? `已就緒頻道 ${state.channel.channel} · ${state.studio.fastFlagCount} 項 FastFlags · ${state.studio.modPacks.filter((m) => m.enabled).length} 組啟用模組`
                    : `Channel ${state.channel.channel} · ${state.studio.fastFlagCount} FastFlags · ${state.studio.modPacks.filter((m) => m.enabled).length} active ModPacks`}
                </p>
                {!isPlaying && hasTarget && (
                  <div className="w-fit max-w-full truncate rounded-[var(--ui-radius-pill)] bg-[var(--ui-accent-soft)] px-2.5 py-1 text-xs font-medium text-[var(--ui-accent)]">
                    {isZh ? '已選目標：' : 'Target: '}{accounts.resolvedGameName || accounts.launchTargetInput}
                  </div>
                )}
              </div>
            </div>

            <div className="flex flex-wrap items-center gap-3 pt-1">
              <motion.button
                type="button"
                whileHover={reduced ? undefined : { scale: 1.03 }}
                whileTap={reduced ? undefined : { scale: 0.96 }}
                transition={spring}
                disabled={launchBusy}
                onClick={async () => {
                  onIgniteLaunch();
                  await onInvoke('launch.roblox');
                }}
                className="ui-btn ui-btn-primary !px-6 !py-3 !text-[14px]"
              >
                <Rocket className="h-4 w-4" />
                {hasTarget
                  ? isZh
                    ? '加入目標遊戲'
                    : 'Join Active Target'
                  : isZh
                  ? '啟動 Roblox 主頁'
                  : 'Launch Roblox Home'}
              </motion.button>

              {hasTarget && (
                <button
                  type="button"
                  disabled={launchBusy}
                  onClick={async () => {
                    onIgniteLaunch();
                    await onInvoke('launch.roblox', { forceHome: true });
                  }}
                  className="ui-btn !px-4 !py-3"
                >
                  {isZh ? '僅啟動主頁' : 'Launch Home Only'}
                </button>
              )}

              {primaryAcc && (
                <motion.button
                  type="button"
                  whileHover={reduced ? undefined : { scale: 1.02 }}
                  whileTap={reduced ? undefined : { scale: 0.97 }}
                  transition={spring}
                  disabled={launchBusy}
                  onClick={async () => {
                    onIgniteLaunch();
                    const res = await onInvoke<{ launched?: boolean; error?: string; needsTarget?: boolean }>(
                      'launch.primary'
                    );
                    if (res?.needsTarget) onNavigate('Accounts');
                  }}
                  className="ui-btn !px-4 !py-3"
                >
                  <Crown className="h-4 w-4 text-[var(--ui-warning)]" />
                  <span>
                    {isZh ? `主帳號加入 (${primaryAcc.username})` : `Join as Primary (${primaryAcc.username})`}
                  </span>
                </motion.button>
              )}

              <button
                type="button"
                onClick={() => onNavigate('Settings')}
                className="ui-btn !px-4 !py-3 text-[var(--ui-text-secondary)]"
              >
                {isZh ? '切換介面風格' : 'Switch Skin'}
                <ArrowUpRight className="h-4 w-4" />
              </button>
            </div>
          </div>

          {/* Right Live Telemetry / Decorative Kinetic Orb */}
          <div
            className="flex shrink-0 flex-col justify-between gap-3 border p-4 lg:w-[275px]"
            style={{
              borderRadius: 'var(--ui-radius-control)',
              background: 'var(--ui-surface-elevated)',
              borderColor: 'var(--ui-border)',
            }}
          >
            <div className="flex items-center justify-between text-xs">
              <span className="font-mono-code uppercase text-[var(--ui-text-muted)]">
                {isZh ? '系統狀態' : 'TELEMETRY'}
              </span>
              <span className="font-mono-code text-[var(--ui-success)]">
                {state.channel.channel.toUpperCase()}
              </span>
            </div>
            <div className="grid grid-cols-3 gap-2 text-center">
              <div className="border p-2" style={{ borderRadius: 'var(--ui-radius-control)', borderColor: 'var(--ui-border)' }}>
                <div className="font-display text-xl font-bold text-[var(--ui-text)]">{state.accounts.items.length}</div>
                <div className="text-[10.5px] text-[var(--ui-text-muted)]">{isZh ? '帳號' : 'Accounts'}</div>
              </div>
              <div className="border p-2" style={{ borderRadius: 'var(--ui-radius-control)', borderColor: 'var(--ui-border)' }}>
                <div className="font-display text-xl font-bold text-[var(--ui-accent)]">{running.length}</div>
                <div className="text-[10.5px] text-[var(--ui-text-muted)]">{isZh ? '運行中' : 'Running'}</div>
              </div>
              <div className="border p-2" style={{ borderRadius: 'var(--ui-radius-control)', borderColor: 'var(--ui-border)' }}>
                <div className="font-display text-xl font-bold text-[var(--ui-text)]">{state.accounts.savedTargets.length}</div>
                <div className="text-[10.5px] text-[var(--ui-text-muted)]">{isZh ? '目標' : 'Targets'}</div>
              </div>
            </div>
            <div className="truncate font-mono-code text-[11px] text-[var(--ui-text-muted)]">
              {state.channel.installedPlayerVersion || 'Roblox Player Ready'}
            </div>
          </div>
        </div>
      </SpotlightCard>

      {/* Live Running Instances Command Strip */}
      {running.length > 0 && (
        <SpotlightCard skin={skin} intensity={intensity} delay={0.05} className="p-4">
          <div className="mb-3 flex flex-wrap items-center justify-between gap-2">
            <div className="flex items-center gap-2">
              <Activity className="h-4 w-4 text-[var(--ui-success)]" />
              <h3 className="font-display text-sm font-bold text-[var(--ui-text)]">
                {isZh ? '即時實例控制列' : 'Live Instances Control Strip'}
              </h3>
            </div>
            <div className="flex items-center gap-2">
              <button type="button" onClick={() => void onInvoke('instances.tile')} className="ui-btn !px-3 !py-1.5 !text-xs">
                <LayoutGrid className="h-3.5 w-3.5" />
                {isZh ? '一鍵平鋪' : 'Tile Grid'}
              </button>
              <button type="button" onClick={() => void onInvoke('instances.toggleFloatingBar')} className="ui-btn !px-3 !py-1.5 !text-xs">
                {isZh ? '懸浮切換列' : 'Floating Bar'}
              </button>
            </div>
          </div>

          <div className="grid gap-2.5 md:grid-cols-2">
            {running.map((inst) => (
              <div
                key={inst.processId}
                className="flex items-center justify-between gap-3 border px-3.5 py-2.5"
                style={{
                  borderRadius: 'var(--ui-radius-control)',
                  background: 'var(--ui-surface-elevated)',
                  borderColor: inst.isFocused ? 'var(--ui-accent)' : 'var(--ui-border)',
                }}
              >
                <div className="min-w-0">
                  <div className="flex items-center gap-2">
                    <span
                      className="h-2 w-2 rounded-full"
                      style={{ background: inst.isFocused ? 'var(--ui-success)' : 'var(--ui-text-muted)' }}
                    />
                    <span className="truncate text-[13px] font-semibold text-[var(--ui-text)]">
                      {inst.accountUsername || inst.title}
                    </span>
                    <span className="font-mono-code text-[10.5px] text-[var(--ui-text-muted)]">
                      PID {inst.processId}
                    </span>
                  </div>
                  <div className="mt-0.5 truncate text-[11px] text-[var(--ui-text-muted)]">{inst.title}</div>
                </div>

                <div className="flex shrink-0 items-center gap-1">
                  <button
                    type="button"
                    title={isZh ? '聚焦視窗' : 'Focus'}
                    onClick={() => void onInvoke('instances.focus', { pid: inst.processId })}
                    className="ui-btn !p-1.5"
                  >
                    <Focus className="h-3.5 w-3.5" />
                  </button>
                  <button
                    type="button"
                    title={isZh ? '切換靜音 (WASAPI)' : 'Toggle Mute'}
                    onClick={() => void onInvoke('instances.muteToggle', { pid: inst.processId })}
                    className="ui-btn !p-1.5"
                  >
                    {inst.isMuted ? <VolumeX className="h-3.5 w-3.5 text-[var(--ui-warning)]" /> : <Volume2 className="h-3.5 w-3.5" />}
                  </button>
                  <button
                    type="button"
                    title={isZh ? '切換無邊框' : 'Toggle Borderless'}
                    onClick={() => void onInvoke('instances.borderlessToggle', { pid: inst.processId })}
                    className="ui-btn !p-1.5"
                  >
                    <Maximize2 className="h-3.5 w-3.5" />
                  </button>
                  <button
                    type="button"
                    title={isZh ? '關閉實例' : 'Close'}
                    onClick={() => void onInvoke('instances.close', { pid: inst.processId })}
                    className="ui-btn !p-1.5 hover:!border-rose-500/60 hover:!text-rose-400"
                  >
                    <X className="h-3.5 w-3.5" />
                  </button>
                </div>
              </div>
            ))}
          </div>
        </SpotlightCard>
      )}

      {/* Bento Row: Saved Targets + Account Quick Switch */}
      <div className="grid gap-4 lg:grid-cols-12">
        <SpotlightCard skin={skin} intensity={intensity} delay={0.08} className="p-5 lg:col-span-7">
          <div className="mb-3.5 flex flex-wrap items-center justify-between gap-2">
            <div className="flex-1">
              <h3 className="font-display text-base font-bold text-[var(--ui-text)]">
                {isZh ? '常用啟動目標' : 'Saved Launch Targets'}
              </h3>
              <p className="text-xs text-[var(--ui-text-muted)]">
                {isManagingTargets
                  ? (isZh ? '選擇要刪除的目標' : 'Choose a target to remove')
                  : (isZh ? '點擊卡片設為目標，點擊播放按鈕直接進場' : 'Click a card to select target, or click Play to join')}
              </p>
            </div>
            {state.accounts.savedTargets.length > 0 && (
              <button
                type="button"
                className={`ui-btn !px-3 !py-1 !text-xs ${isManagingTargets ? 'ui-btn-primary' : ''}`}
                onClick={() => {
                  setConfirmDeleteTargetId(null);
                  setIsManagingTargets(!isManagingTargets);
                }}
              >
                {isManagingTargets ? (isZh ? '完成' : 'Done') : (isZh ? '管理' : 'Manage')}
              </button>
            )}
            <button type="button" onClick={() => setAddTargetOpen(true)} className="ui-btn !px-3 !py-1.5 !text-xs">
              <Plus className="h-3.5 w-3.5" />
              {isZh ? '新增目標' : 'Add Target'}
            </button>
          </div>

          {state.accounts.savedTargets.length === 0 ? (
            <div
              className="flex flex-col items-center justify-center border border-dashed py-8 text-center text-xs text-[var(--ui-text-muted)]"
              style={{ borderRadius: 'var(--ui-radius-control)', borderColor: 'var(--ui-border)' }}
            >
              {isZh ? '尚未儲存遊戲目標，點右上角新增 PlaceId 或私人伺服器連結。' : 'No saved targets yet. Add a Place ID or private server link.'}
            </div>
          ) : (
            <div className="grid gap-2.5 sm:grid-cols-2">
              {state.accounts.savedTargets.map((tgt) => {
                const isActiveTarget = accounts.launchTargetInput === tgt.targetInput
                  && (accounts.launchJobId || '') === (tgt.jobId || '');
                const joinLabel = isZh ? `加入 ${tgt.name}` : `Join ${tgt.name}`;
                return (
                  <div
                    key={tgt.id}
                    className={`relative flex min-w-0 items-center justify-between gap-2 border p-3.5 transition-colors ${isManagingTargets ? 'flex-wrap' : ''}`}
                    style={{
                      borderRadius: 'var(--ui-radius-control)',
                      background: isActiveTarget ? 'var(--ui-accent-soft)' : 'var(--ui-surface-elevated)',
                      borderColor: isActiveTarget ? 'var(--ui-accent)' : 'var(--ui-border)',
                    }}
                  >
                    {!isManagingTargets && (
                      <button
                        type="button"
                        aria-label={isZh ? `選擇 ${tgt.name}` : `Select ${tgt.name}`}
                        aria-pressed={isActiveTarget}
                        className="absolute inset-0 cursor-pointer rounded-[inherit] hover:ring-1 hover:ring-[var(--ui-accent)]"
                        onClick={() => void onInvoke('targets.setActive', { targetId: tgt.id })}
                      />
                    )}
                    <div className="flex min-w-0 flex-1 items-center gap-3">
                      <TargetThumbnail
                        size="md"
                        thumbnailUrl={tgt.thumbnailUrl}
                        isUserTarget={Boolean(tgt.userId && tgt.userId > 0)}
                      />
                      <div className="min-w-0 flex-1">
                        <div className="truncate text-[13.5px] font-bold text-[var(--ui-text)]">{tgt.name}</div>
                        <div className="truncate font-mono-code text-[11px] text-[var(--ui-text-muted)]">
                          {tgt.targetInput}
                        </div>
                      </div>
                    </div>
                    {isManagingTargets && (confirmDeleteTargetId === tgt.id ? (
                      <div className="flex shrink-0 items-center gap-1.5 px-1">
                        <button
                          type="button"
                          className="ui-btn !border-rose-500/70 !bg-rose-500/20 !px-2.5 !py-1 !text-xs !text-rose-300"
                          onClick={() => {
                            setConfirmDeleteTargetId(null);
                            void onInvoke('targets.remove', { targetId: tgt.id });
                          }}
                        >
                          {isZh ? '確認刪除' : 'Confirm'}
                        </button>
                        <button type="button" className="ui-btn !px-2 !py-1 !text-xs" onClick={() => setConfirmDeleteTargetId(null)}>
                          {isZh ? '取消' : 'Cancel'}
                        </button>
                      </div>
                    ) : (
                      <button
                        type="button"
                        title={isZh ? '刪除目標' : 'Remove target'}
                        className="ml-1 shrink-0 cursor-pointer border-l border-[var(--ui-border)] py-1 pl-1.5 pr-2 text-[var(--ui-text-muted)] hover:text-[var(--ui-danger)]"
                        onClick={() => setConfirmDeleteTargetId(tgt.id)}
                      >
                        <Trash2 className="h-3.5 w-3.5" />
                      </button>
                    ))}
                    {!isManagingTargets && (
                      <button
                        type="button"
                        aria-label={joinLabel}
                        title={joinLabel}
                        disabled={launchBusy}
                        onClick={async e => {
                          e.stopPropagation();
                          if (launchBusy) return;
                          setLaunchingTargetId(tgt.id);
                          try {
                            onIgniteLaunch();
                            onNotify?.(isZh ? `正在加入「${tgt.name}」…` : `Joining ${tgt.name}…`, 'success');
                            await onInvoke<{ launched?: boolean; error?: string }>('launch.target', {
                              targetInput: tgt.targetInput,
                              jobId: tgt.jobId ?? '',
                            });
                          } finally {
                            setLaunchingTargetId(null);
                          }
                        }}
                        className="relative flex h-8 w-8 shrink-0 cursor-pointer items-center justify-center transition-transform enabled:hover:scale-110 disabled:cursor-wait disabled:opacity-60"
                        style={{
                          borderRadius: 'var(--ui-radius-pill)',
                          background: 'var(--ui-accent-soft)',
                          color: 'var(--ui-accent)',
                        }}
                      >
                        {launchingTargetId === tgt.id
                          ? <Loader2 className={`h-4 w-4 ${reduced ? '' : 'animate-spin'}`} />
                          : <Play className="h-3.5 w-3.5 fill-current" />}
                      </button>
                    )}
                  </div>
                );
              })}
            </div>
          )}
        </SpotlightCard>

        {/* Quick Account Switcher + Shortcuts */}
        <SpotlightCard skin={skin} intensity={intensity} delay={0.12} className="p-5 lg:col-span-5">
          <div className="mb-3.5 flex flex-wrap items-center justify-between gap-2">
            <div className="min-w-0 flex-1">
              <h3 className="font-display text-base font-bold text-[var(--ui-text)]">
                {isZh ? '帳號快切列' : 'Account Roster'}
              </h3>
              <p className="text-xs text-[var(--ui-text-muted)]">
                {canReorderAccounts
                  ? isZh
                    ? '拖曳左側把手調整順序，點擊按鈕啟動'
                    : 'Drag handles to reorder, click Play to launch'
                  : isZh
                  ? '快速一鍵啟動或前往管理多帳號'
                  : 'Instant per-account launch'}
              </p>
            </div>
            <div className="flex shrink-0 items-center gap-1.5">
              {hasMoreRosterAccounts && (
                <button
                  type="button"
                  onClick={() => setIsRosterExpanded((prev) => !prev)}
                  className={`ui-btn !px-3 !py-1.5 !text-xs ${isRosterExpanded ? 'ui-btn-primary' : ''}`}
                >
                  {isRosterExpanded ? (isZh ? '收合' : 'Collapse') : (isZh ? `全部 (${state.accounts.items.length})` : `All (${state.accounts.items.length})`)}
                </button>
              )}
              <button type="button" onClick={() => onNavigate('Accounts')} className="ui-btn !px-3 !py-1.5 !text-xs">
                {isZh ? '管理' : 'Manage'}
              </button>
            </div>
          </div>

          <div
            ref={rosterReorder.containerRef}
            className={`relative space-y-2 ${isRosterExpanded ? 'max-h-[340px] overflow-y-auto px-0.5 py-0.5 pr-1' : ''}`}
          >
            {rosterReorder.orderedItems.map((acc, idx) => {
              const itemProps = rosterReorder.getItemProps(acc.id, {
                borderRadius: 'var(--ui-radius-control)',
                background: 'var(--ui-surface-elevated)',
                borderColor: acc.isPrimary ? 'var(--ui-border-strong)' : 'var(--ui-border)',
              });
              return (
                <motion.div
                  key={acc.id}
                  {...itemProps}
                  className="flex items-center justify-between gap-2.5 border px-2.5 py-2.5 transition-[border-color,box-shadow] duration-150"
                >
                  <div className="flex min-w-0 items-center gap-2">
                    {canReorderAccounts && (
                      <button
                        type="button"
                        disabled={launchBusy}
                        title={isZh ? '拖曳調整順序（方向鍵亦可微調）' : 'Drag to reorder (or use arrow keys)'}
                        aria-label={isZh ? `拖曳排序 ${acc.username}` : `Drag to reorder ${acc.username}`}
                        className={`flex h-7 w-5 shrink-0 touch-none items-center justify-center rounded text-[var(--ui-text-muted)] transition-colors ${
                          launchBusy
                            ? 'cursor-not-allowed opacity-35'
                            : 'cursor-grab hover:bg-[var(--ui-surface-hover)] hover:text-[var(--ui-text)] active:cursor-grabbing'
                        }`}
                        {...rosterReorder.getHandleProps(acc.id, idx, rosterReorder.orderedItems.length)}
                      >
                        <GripVertical className="h-3.5 w-3.5" />
                      </button>
                    )}
                    <div
                      className="flex h-8 w-8 shrink-0 items-center justify-center overflow-hidden font-bold text-xs"
                      style={{
                        borderRadius: 'var(--ui-radius-pill)',
                        background: 'var(--ui-accent-soft)',
                        color: 'var(--ui-accent)',
                      }}
                    >
                      {acc.avatarUrl ? (
                        <img src={acc.avatarUrl} alt={acc.username} className="h-full w-full object-cover" />
                      ) : (
                        acc.avatarInitial
                      )}
                    </div>
                    <div className="min-w-0">
                      <div className="flex items-center gap-1.5 truncate text-[13px] font-semibold text-[var(--ui-text)]">
                        {acc.username}
                        {acc.isPrimary && <Crown className="h-3 w-3 text-[var(--ui-warning)]" />}
                      </div>
                      <div className="truncate text-[11px] text-[var(--ui-text-muted)]">
                        {acc.notes || acc.settingsSummary}
                      </div>
                    </div>
                  </div>
                  <button
                    type="button"
                    disabled={launchBusy}
                    onClick={async () => {
                      if (launchBusy) return;
                      if (hasTarget) {
                        const targetLabel = accounts.resolvedGameName || accounts.targetName || accounts.launchTargetInput.trim();
                        onNotify?.(
                          isZh ? `正在以 ${acc.username} 加入「${targetLabel}」…` : `Joining ${targetLabel} as ${acc.username}…`,
                          'success',
                        );
                      }
                      try {
                        setLaunchingAccountId(acc.id);
                        onIgniteLaunch();
                        await onInvoke('launch.account', { accountId: acc.id });
                      } finally {
                        setLaunchingAccountId(null);
                      }
                    }}
                    className="ui-btn shrink-0 !px-2.5 !py-1.5 !text-xs"
                  >
                    {launchingAccountId === acc.id
                      ? <Loader2 className={`h-3 w-3 ${reduced ? '' : 'animate-spin'}`} />
                      : <Play className="h-3 w-3" />}
                    {isZh ? '啟動' : 'Play'}
                  </button>
                </motion.div>
              );
            })}
            {state.accounts.items.length === 0 && (
              <button
                type="button"
                onClick={() => void onInvoke('accounts.add')}
                className="ui-btn w-full justify-center py-4"
              >
                <Plus className="h-4 w-4" />
                {isZh ? '登入第一個 Roblox 帳號' : 'Add First Roblox Account'}
              </button>
            )}
          </div>
        </SpotlightCard>
      </div>

      {/* Quick Feature Portals */}
      <div className="grid gap-3 sm:grid-cols-3">
        <SpotlightCard
          skin={skin}
          intensity={intensity}
          delay={0.14}
          onClick={() => onNavigate('Studio')}
          className="flex items-center justify-between p-4"
        >
          <div className="flex items-center gap-3">
            <Cpu className="h-5 w-5 text-[var(--ui-accent)]" />
            <div>
              <div className="text-[13.5px] font-bold text-[var(--ui-text)]">
                {isZh ? 'FastFlags 與視覺工作室' : 'FastFlags & Mod Studio'}
              </div>
              <div className="text-[11px] text-[var(--ui-text-muted)]">
                {state.studio.fastFlagCount} Flags · {state.studio.selectedSoundPack}
              </div>
            </div>
          </div>
          <ArrowUpRight className="h-4 w-4 text-[var(--ui-text-muted)]" />
        </SpotlightCard>

        <SpotlightCard
          skin={skin}
          intensity={intensity}
          delay={0.17}
          onClick={() => onNavigate('Companion')}
          className="flex items-center justify-between p-4"
        >
          <div className="flex items-center gap-3">
            <Activity className="h-5 w-5 text-[var(--ui-success)]" />
            <div>
              <div className="text-[13.5px] font-bold text-[var(--ui-text)]">
                {isZh ? '遊戲內 HUD 與跳服雷達' : 'In-Game HUD & Server Hop'}
              </div>
              <div className="text-[11px] text-[var(--ui-text-muted)]">
                {state.companion.hudEnabled
                  ? isZh
                    ? 'HUD 執行中'
                    : 'HUD Active'
                  : isZh
                  ? 'HUD 待命中'
                  : 'HUD Standby'}{' '}
                · WASAPI
              </div>
            </div>
          </div>
          <ArrowUpRight className="h-4 w-4 text-[var(--ui-text-muted)]" />
        </SpotlightCard>

        <SpotlightCard
          skin={skin}
          intensity={intensity}
          delay={0.2}
          onClick={() => onNavigate('Settings')}
          className="flex items-center justify-between p-4"
        >
          <div className="flex items-center gap-3">
            <Sparkles className="h-5 w-5 text-[var(--ui-accent-2)]" />
            <div>
              <div className="text-[13.5px] font-bold text-[var(--ui-text)]">
                {isZh ? '3 套介面風格與調色盤' : '3 UI Architectures & Themes'}
              </div>
              <div className="text-[11px] text-[var(--ui-text-muted)]">
                {skin} · {state.appearance.themePalette}
              </div>
            </div>
          </div>
          <ArrowUpRight className="h-4 w-4 text-[var(--ui-text-muted)]" />
        </SpotlightCard>
      </div>

      <SlideOverDrawer
        open={addTargetOpen}
        onClose={() => setAddTargetOpen(false)}
        title={isZh ? '新增快速啟動目標' : 'Add Saved Join Target'}
        subtitle={isZh ? '支援 PlaceId、遊戲網址或私人伺服器分享連結' : 'Supports Place ID, Roblox URL, or private server share link'}
        skin={skin}
        intensity={intensity}
        widthClass="max-w-[440px]"
        footer={
          <div className="flex justify-end gap-2">
            <button type="button" onClick={() => setAddTargetOpen(false)} className="ui-btn">
              {isZh ? '取消' : 'Cancel'}
            </button>
            <button type="button" onClick={() => void handleSaveTarget()} className="ui-btn ui-btn-primary">
              {isZh ? '儲存目標' : 'Save Target'}
            </button>
          </div>
        }
      >
        <div className="space-y-4">
          <div>
            <label className="mb-1.5 block text-xs font-semibold text-[var(--ui-text-secondary)]">
              {isZh ? '顯示名稱' : 'Display Name'}
            </label>
            <input
              value={targetName}
              onChange={(e) => setTargetName(e.target.value)}
              placeholder={isZh ? '例：最常遊玩的體驗' : 'e.g., Favorite Experience'}
              className="ui-input"
            />
          </div>
          <div>
            <label className="mb-1.5 block text-xs font-semibold text-[var(--ui-text-secondary)]">
              {isZh ? 'PlaceId 或連結' : 'Place ID or URL'}
            </label>
            <input
              value={targetInput}
              onChange={(e) => setTargetInput(e.target.value)}
              placeholder="4111023553"
              className="ui-input font-mono-code"
            />
          </div>
          <div>
            <label className="mb-1.5 block text-xs font-semibold text-[var(--ui-text-secondary)]">
              {isZh ? '指定 JobId (可留空)' : 'Job ID (Optional)'}
            </label>
            <input
              value={targetJobId}
              onChange={(e) => setTargetJobId(e.target.value)}
              placeholder={isZh ? '選填伺服器實例 JobId' : 'Optional server instance ID'}
              className="ui-input font-mono-code"
            />
          </div>
        </div>
      </SlideOverDrawer>
    </div>
  );
}
