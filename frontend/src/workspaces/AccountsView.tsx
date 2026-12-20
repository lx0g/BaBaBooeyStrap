import { useEffect, useRef, useState } from 'react';
import { motion } from 'framer-motion';
import {
  Bookmark,
  CheckSquare,
  Crown,
  Focus,
  Gamepad2,
  Globe,
  GripVertical,
  KeyRound,
  LayoutGrid,
  Monitor,
  Play,
  Plus,
  RefreshCw,
  Shield,
  Sliders,
  Square,
  Trash2,
  UserCheck,
  UserPlus,
  Wrench,
  X,
} from 'lucide-react';
import type {
  AccountDto,
  AccountSettingsProfileDto,
  AppStateSnapshotDto,
  MonitorDto,
} from '../bridge/types';
import { SpotlightCard } from '../components/SpotlightCard';
import { CollapsibleSection, SegmentedPills, SpringSwitch, TactileSlider } from '../components/Controls';
import { SlideOverDrawer } from '../components/SlideOverDrawer';
import { TargetThumbnail } from '../components/TargetThumbnail';
import { usePointerReorder } from '../hooks/usePointerReorder';

interface AccountsViewProps {
  state: AppStateSnapshotDto;
  monitors: MonitorDto[];
  isZh: boolean;
  onPatch: (patch: Record<string, unknown>) => Promise<void>;
  onInvoke: <T = unknown>(method: string, params?: Record<string, unknown>) => Promise<T>;
  onNotify: (message: string, variant?: 'success' | 'error' | 'warning') => void;
  onIgniteLaunch: () => void;
}

export function AccountsView({
  state,
  monitors,
  isZh,
  onPatch,
  onInvoke,
  onNotify,
  onIgniteLaunch,
}: AccountsViewProps) {
  const skin = state.appearance.uiStyle;
  const intensity = state.appearance.animationIntensity;
  const reduced = intensity === 'Reduced';
  const [search, setSearch] = useState('');
  const [editingNoteId, setEditingNoteId] = useState<string | null>(null);
  const [noteDraft, setNoteDraft] = useState('');
  const [confirmDeleteId, setConfirmDeleteId] = useState<string | null>(null);
  const [isManagingTargets, setIsManagingTargets] = useState(false);
  const [confirmDeleteTargetId, setConfirmDeleteTargetId] = useState<string | null>(null);
  // Unrelated bridge snapshots also recreate the targets array.
  const targetsKey = JSON.stringify(state.accounts.savedTargets);
  useEffect(() => {
    setConfirmDeleteTargetId(null);
    if (!state.accounts.savedTargets.length) setIsManagingTargets(false);
  }, [targetsKey, state.accounts.savedTargets.length]);

  // Integrated Join Target state synced with backend
  const [targetInputDraft, setTargetInputDraft] = useState(state.accounts.launchTargetInput);
  const [jobIdDraft, setJobIdDraft] = useState(state.accounts.launchJobId);
  const [targetNameDraft, setTargetNameDraft] = useState(state.accounts.targetName);
  const [highlightTargetInput, setHighlightTargetInput] = useState(false);
  const targetInputRef = useRef<HTMLInputElement | null>(null);
  const draftSyncTimerRef = useRef<number | null>(null);

  // In-app 2.0 Account Settings Drawer
  const [settingsDrawerOpen, setSettingsDrawerOpen] = useState(false);
  const [settingsAccount, setSettingsAccount] = useState<AccountDto | null>(null);
  const [settingsProfile, setSettingsProfile] = useState<AccountSettingsProfileDto>({
    masterVolumePercent: null,
    qualityLevel: null,
    framerateCap: null,
    fullscreen: null,
    customOverrides: [],
  });
  const [settingsError, setSettingsError] = useState<string | null>(null);
  const [settingsSaving, setSettingsSaving] = useState(false);

  // In-app 2.0 Add / Update Cookie Drawer
  const [cookieDrawerOpen, setCookieDrawerOpen] = useState(false);
  const [cookieTargetAccount, setCookieTargetAccount] = useState<AccountDto | null>(null);
  const [cookieText, setCookieText] = useState('');
  const [cookieNotes, setCookieNotes] = useState('');
  const [cookieError, setCookieError] = useState<string | null>(null);
  const [cookieSaving, setCookieSaving] = useState(false);

  // Advanced hotkey & template drafts
  const [quickHotkeyDraft, setQuickHotkeyDraft] = useState(state.multiInstance.quickSwitcherHotkey);
  const [cycleHotkeyDraft, setCycleHotkeyDraft] = useState(state.multiInstance.cycleWindowHotkey);
  const [cyclePrevHotkeyDraft, setCyclePrevHotkeyDraft] = useState(state.multiInstance.cyclePreviousWindowHotkey);
  const [titleTplDraft, setTitleTplDraft] = useState(state.multiInstance.multiInstanceWindowTitleTemplate);

  useEffect(() => {
    setTargetInputDraft(state.accounts.launchTargetInput);
  }, [state.accounts.launchTargetInput]);

  useEffect(() => {
    setJobIdDraft(state.accounts.launchJobId);
  }, [state.accounts.launchJobId]);

  useEffect(() => {
    setTargetNameDraft(state.accounts.targetName);
  }, [state.accounts.targetName]);

  useEffect(() => {
    setQuickHotkeyDraft(state.multiInstance.quickSwitcherHotkey);
    setCycleHotkeyDraft(state.multiInstance.cycleWindowHotkey);
    setCyclePrevHotkeyDraft(state.multiInstance.cyclePreviousWindowHotkey);
    setTitleTplDraft(state.multiInstance.multiInstanceWindowTitleTemplate);
  }, [
    state.multiInstance.quickSwitcherHotkey,
    state.multiInstance.cycleWindowHotkey,
    state.multiInstance.cyclePreviousWindowHotkey,
    state.multiInstance.multiInstanceWindowTitleTemplate,
  ]);

  const scheduleDraftSync = (nextInput: string, nextJobId: string, nextFollow = state.accounts.isFollowUserTargetMode) => {
    if (draftSyncTimerRef.current !== null) {
      window.clearTimeout(draftSyncTimerRef.current);
    }
    draftSyncTimerRef.current = window.setTimeout(() => {
      void onInvoke('targets.setDraft', {
        targetInput: nextInput,
        jobId: nextJobId,
        followUserMode: nextFollow,
      });
    }, 320);
  };

  const flushDraftBeforeLaunch = async () => {
    if (draftSyncTimerRef.current !== null) {
      window.clearTimeout(draftSyncTimerRef.current);
      draftSyncTimerRef.current = null;
    }
    if (targetInputDraft !== state.accounts.launchTargetInput || jobIdDraft !== state.accounts.launchJobId) {
      await onInvoke('targets.setDraft', {
        targetInput: targetInputDraft,
        jobId: state.accounts.isFollowUserTargetMode ? '' : jobIdDraft,
        followUserMode: state.accounts.isFollowUserTargetMode,
      });
    }
  };

  const handleLaunchResponse = (res: unknown) => {
    if (res && typeof res === 'object' && (res as { needsTarget?: boolean }).needsTarget) {
      setHighlightTargetInput(true);
      targetInputRef.current?.focus();
      window.setTimeout(() => setHighlightTargetInput(false), 2600);
    }
  };

  const openAccountSettingsDrawer = async (acc: AccountDto) => {
    setSettingsError(null);
    setSettingsAccount(acc);
    try {
      const res = await onInvoke<{ profile: AccountSettingsProfileDto }>('accounts.getSettings', { accountId: acc.id });
      if (res?.profile) {
        setSettingsProfile(res.profile);
      }
      setSettingsDrawerOpen(true);
    } catch {
      // handled by App toast
    }
  };

  const openCookieDrawer = (acc: AccountDto | null) => {
    setCookieTargetAccount(acc);
    setCookieText('');
    setCookieNotes(acc?.notes ?? '');
    setCookieError(null);
    setCookieDrawerOpen(true);
  };

  const isFilteringAccounts = Boolean(search.trim());
  const canReorderAccounts = state.accounts.items.length > 1;
  const isReorderDisabled = state.accounts.isLaunching || isFilteringAccounts;
  const filteredAccounts = state.accounts.items.filter((a) => {
    const q = search.trim().toLowerCase();
    if (!q) return true;
    return (
      a.username.toLowerCase().includes(q) ||
      a.displayName.toLowerCase().includes(q) ||
      a.notes.toLowerCase().includes(q)
    );
  });

  const accountReorder = usePointerReorder({
    items: filteredAccounts,
    skin,
    reduced,
    disabled: isReorderDisabled || !canReorderAccounts,
    axis: 'both',
    onCommitMove: (accountId, delta) => onInvoke('accounts.move', { accountId, delta }),
  });

  const checkedCount = state.accounts.items.filter((a) => a.isChecked).length;

  const tilingModes = [
    { id: 'SingleMonitorGrid', label: isZh ? '單螢幕網格' : 'Single Grid', cells: 'grid-cols-2' },
    { id: 'MainAndSide', label: isZh ? '主副焦點分割' : 'Main + Side', cells: 'grid-cols-3' },
    { id: 'SpreadAcrossMonitors', label: isZh ? '跨螢幕延伸' : 'Span Monitors', cells: 'grid-cols-4' },
  ];

  const hasResolvedPreview = Boolean(
    state.accounts.resolvedGameName || state.accounts.resolvedOwnerName || state.accounts.resolvedGamePlaceIdText
  );

  return (
    <div className="space-y-4 pb-6">
      {/* Multi-Instance Engine Header Card */}
      <SpotlightCard skin={skin} intensity={intensity} className="p-5">
        <div className="flex flex-col gap-4 lg:flex-row lg:items-center lg:justify-between">
          <div className="space-y-1">
            <div className="flex flex-wrap items-center gap-2">
              <h2 className="font-display text-xl font-black text-[var(--ui-text)]">
                {isZh ? '多帳號與預先佔位多開引擎' : 'Multi-Account & Preemptive Instance Engine'}
              </h2>
              <span
                className="px-2.5 py-0.5 font-mono-code text-[11px] font-bold"
                style={{
                  borderRadius: 'var(--ui-radius-pill)',
                  background: state.multiInstance.ownsMutex ? 'rgba(52,211,153,0.16)' : 'var(--ui-surface-elevated)',
                  color: state.multiInstance.ownsMutex ? 'var(--ui-success)' : 'var(--ui-text-muted)',
                }}
              >
                {state.multiInstance.mutexBadgeText || 'READY'}
              </span>
              <span
                className="px-2.5 py-0.5 font-mono-code text-[11px]"
                style={{
                  borderRadius: 'var(--ui-radius-pill)',
                  background: 'var(--ui-surface-elevated)',
                  color: state.multiInstance.isProtocolRegistered ? 'var(--ui-accent)' : 'var(--ui-warning)',
                }}
              >
                {state.multiInstance.protocolStatusText || 'roblox-player://'}
              </span>
            </div>
            <p className="text-xs text-[var(--ui-text-muted)]">
              {isZh
                ? 'DPAPI 本機加密憑證、帳號專屬畫質隔離保護、遊戲目標選擇與跨螢幕視窗平鋪'
                : 'DPAPI-encrypted local credentials, isolated GlobalSettings guard, target selector & monitor tiling'}
            </p>
          </div>

          <div className="flex flex-wrap items-center gap-2">
            {state.accounts.isLaunching && (
              <button
                type="button"
                onClick={() => void onInvoke('launch.cancel')}
                className="ui-btn !border-rose-500/60 !text-rose-400"
              >
                <X className="h-4 w-4" />
                {isZh ? '取消啟動' : 'Cancel Launch'}
              </button>
            )}
            <button type="button" onClick={() => openCookieDrawer(null)} className="ui-btn ui-btn-primary">
              <UserPlus className="h-4 w-4" />
              {isZh ? '新增帳號' : 'Add Account'}
            </button>
            <button
              type="button"
              onClick={async () => {
                const res = await onInvoke<{ valid: number; invalid: number }>('accounts.verifyAll');
                onNotify(
                  isZh
                    ? `憑證檢查完成：有效 ${res?.valid ?? 0} 個、失效 ${res?.invalid ?? 0} 個`
                    : `Verified cookies: ${res?.valid ?? 0} valid, ${res?.invalid ?? 0} invalid`,
                  (res?.invalid ?? 0) > 0 ? 'warning' : 'success'
                );
              }}
              className="ui-btn"
            >
              <RefreshCw className={`h-3.5 w-3.5 ${state.accounts.isVerifyingCookies ? 'animate-spin' : ''}`} />
              {isZh ? '驗證憑證' : 'Verify All'}
            </button>
            <button
              type="button"
              onClick={async () => {
                await onInvoke('accounts.repairProtocol');
                onNotify(isZh ? '已重新註冊 roblox-player:// 與 Studio 協定' : 'Protocols repaired');
              }}
              className="ui-btn"
            >
              <Wrench className="h-3.5 w-3.5" />
              {isZh ? '修復協定' : 'Repair Protocol'}
            </button>
          </div>
        </div>

        <div className="mt-4 grid gap-4 border-t pt-4 md:grid-cols-2" style={{ borderColor: 'var(--ui-border)' }}>
          <SpringSwitch
            checked={state.multiInstance.multiInstanceEnabled}
            onChange={(v) => void onPatch({ multiInstanceEnabled: v })}
            skin={skin}
            intensity={intensity}
            label={isZh ? '啟用多實例互斥鎖引擎' : 'Enable Multi-Instance Mutex Engine'}
            description={isZh ? '搶佔 ROBLOX_singletonEvent 以允許同時多開 Roblox' : 'Holds singleton handle to allow concurrent Roblox clients'}
          />
          <TactileSlider
            label={isZh ? '批次啟動間隔延遲' : 'Batch Launch Delay'}
            value={state.multiInstance.multiInstanceLaunchDelayMs}
            min={300}
            max={5000}
            step={100}
            formatValue={(v) => `${v} ms`}
            onChange={() => {}}
            onCommit={(v) => void onPatch({ multiInstanceLaunchDelayMs: v })}
            skin={skin}
          />
        </div>
      </SpotlightCard>

      {/* Integrated Join Target Selector Card */}
      <SpotlightCard skin={skin} intensity={intensity} delay={0.03} className="space-y-4 p-5">
        <div className="flex flex-wrap items-center justify-between gap-3">
          <div>
            <h3 className="font-display text-base font-bold text-[var(--ui-text)]">
              {isZh ? '加入遊戲目標設定' : 'Join Target & Game Selector'}
            </h3>
            <p className="text-xs text-[var(--ui-text-muted)]">
              {isZh
                ? '選擇或輸入下方目標後，點任意帳號「啟動」或「批次啟動」即可直接進入該遊戲（與首頁同步）'
                : 'Select or enter a target game/server/user below, then launch any account directly into it'}
            </p>
          </div>

          <SegmentedPills
            layoutId="accounts-target-mode"
            skin={skin}
            value={state.accounts.isFollowUserTargetMode ? 'follow' : 'game'}
            onChange={(v) => {
              const follow = v === 'follow';
              void onInvoke('targets.setDraft', {
                targetInput: targetInputDraft,
                jobId: follow ? '' : jobIdDraft,
                followUserMode: follow,
              });
            }}
            items={[
              { value: 'game', label: isZh ? '遊戲 / 伺服器連結' : 'Game / Server' },
              { value: 'follow', label: isZh ? '跟隨玩家' : 'Follow User' },
            ]}
          />
        </div>

        {/* Saved Targets Quick Bar */}
        {state.accounts.savedTargets.length > 0 && (
          <div className="flex flex-wrap items-center gap-2">
            <span className="flex items-center gap-1 text-[11px] font-semibold text-[var(--ui-text-muted)]">
              <Bookmark className="h-3.5 w-3.5 text-[var(--ui-accent)]" />
              {isZh ? '常用目標：' : 'Saved:'}
            </span>
            {state.accounts.savedTargets.map((tgt) => {
              const active = state.accounts.launchTargetInput === tgt.targetInput && (state.accounts.launchJobId || '') === (tgt.jobId || '');
              return (
                <div
                  key={tgt.id}
                  className="inline-flex items-center max-w-full border text-xs"
                  style={{
                    borderRadius: 'var(--ui-radius-pill)',
                    borderColor: active ? 'var(--ui-accent)' : 'var(--ui-border)',
                    background: active ? 'var(--ui-accent-soft)' : 'var(--ui-surface-elevated)',
                  }}
                >
                  <button
                    type="button"
                    onClick={() => void onInvoke('targets.setActive', { targetId: tgt.id })}
                    className="inline-flex min-w-0 items-center gap-1.5 cursor-pointer px-3 py-1 font-semibold text-[var(--ui-text)] hover:text-[var(--ui-accent)]"
                  >
                    <TargetThumbnail
                      size="sm"
                      thumbnailUrl={tgt.thumbnailUrl}
                      isUserTarget={Boolean(tgt.userId && tgt.userId > 0)}
                    />
                    <span className="truncate">{tgt.name}</span>
                  </button>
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
                </div>
              );
            })}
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
          </div>
        )}

        <div className="grid gap-3 lg:grid-cols-12">
          <div className="space-y-2.5 lg:col-span-7">
            <div className="grid gap-2.5 sm:grid-cols-12">
              <div className={state.accounts.isFollowUserTargetMode ? 'sm:col-span-12' : 'sm:col-span-8'}>
                <label className="mb-1 block text-[11px] font-semibold text-[var(--ui-text-secondary)]">
                  {state.accounts.isFollowUserTargetMode
                    ? isZh ? '玩家 UserId、使用者名稱或個人檔案連結' : 'User ID, Username, or Profile URL'
                    : isZh ? 'PlaceId、遊戲網址、私服連結或分享連結' : 'PlaceId, Game URL, Private Server or Share Link'}
                </label>
                <input
                  ref={targetInputRef}
                  value={targetInputDraft}
                  onChange={(e) => {
                    const val = e.target.value;
                    setTargetInputDraft(val);
                    scheduleDraftSync(val, jobIdDraft);
                  }}
                  placeholder={
                    state.accounts.isFollowUserTargetMode
                      ? isZh ? '例如：12345678 或 RobloxUsername' : 'e.g. 12345678 or Username'
                      : isZh ? '例如：4111023553 或 https://www.roblox.com/games/...' : 'e.g. 4111023553 or Roblox URL'
                  }
                  className="ui-input font-mono-code text-xs transition-all"
                  style={highlightTargetInput ? { borderColor: 'var(--ui-warning)', boxShadow: '0 0 0 2px rgba(245,158,11,0.3)' } : undefined}
                />
              </div>
              {!state.accounts.isFollowUserTargetMode && (
                <div className="sm:col-span-4">
                  <label className="mb-1 block text-[11px] font-semibold text-[var(--ui-text-secondary)]">
                    {isZh ? '指定 JobId (選填)' : 'Server JobId (Optional)'}
                  </label>
                  <input
                    value={jobIdDraft}
                    onChange={(e) => {
                      const val = e.target.value;
                      setJobIdDraft(val);
                      scheduleDraftSync(targetInputDraft, val);
                    }}
                    placeholder="xxxxxxxx-xxxx-..."
                    className="ui-input font-mono-code text-xs"
                  />
                </div>
              )}
            </div>

            <div className="flex flex-wrap items-center gap-2">
              <input
                value={targetNameDraft}
                onChange={(e) => setTargetNameDraft(e.target.value)}
                placeholder={isZh ? '常用目標名稱（選填）' : 'Label for saved target (optional)'}
                className="ui-input !w-52 !py-1.5 !text-xs"
              />
              <button
                type="button"
                disabled={!targetInputDraft.trim()}
                onClick={async () => {
                  const res = await onInvoke<{ saved: boolean }>('targets.addOrSave', {
                    name: targetNameDraft.trim() || state.accounts.resolvedGameName || targetInputDraft.trim(),
                    targetInput: targetInputDraft.trim(),
                    jobId: state.accounts.isFollowUserTargetMode ? '' : jobIdDraft.trim(),
                    isFollowUser: state.accounts.isFollowUserTargetMode,
                  });
                  if (res?.saved) {
                    onNotify(isZh ? '已儲存常用加入目標' : 'Saved join target');
                  }
                }}
                className="ui-btn !px-3 !py-1.5 !text-xs"
              >
                <Bookmark className="h-3.5 w-3.5 text-[var(--ui-accent)]" />
                {isZh ? '儲存為常用目標' : 'Save Target'}
              </button>
              {targetInputDraft && (
                <button
                  type="button"
                  onClick={() => {
                    setTargetInputDraft('');
                    setJobIdDraft('');
                    setTargetNameDraft('');
                    void onInvoke('targets.setDraft', { targetInput: '', jobId: '', targetName: '' });
                  }}
                  className="ui-btn !px-2.5 !py-1.5 !text-xs"
                >
                  {isZh ? '清除目標' : 'Clear'}
                </button>
              )}
            </div>
          </div>

          {/* Live Resolved Game / User Preview Card */}
          <div
            className="flex items-center gap-3.5 border p-3.5 lg:col-span-5"
            style={{
              borderRadius: 'var(--ui-radius-control)',
              background: 'var(--ui-surface-elevated)',
              borderColor: hasResolvedPreview ? 'var(--ui-border-strong)' : 'var(--ui-border)',
            }}
          >
            <div
              className="flex h-16 w-16 shrink-0 items-center justify-center overflow-hidden border"
              style={{
                borderRadius: 'var(--ui-radius-control)',
                borderColor: 'var(--ui-border)',
                background: 'var(--ui-surface)',
              }}
            >
              {state.accounts.isFollowUserTargetMode && state.accounts.resolvedOwnerAvatarUrl ? (
                <img src={state.accounts.resolvedOwnerAvatarUrl} alt="User" className="h-full w-full object-cover" />
              ) : state.accounts.resolvedGameThumbnailUrl ? (
                <img src={state.accounts.resolvedGameThumbnailUrl} alt="Game" className="h-full w-full object-cover" />
              ) : state.accounts.isFollowUserTargetMode ? (
                <UserCheck className="h-6 w-6 text-[var(--ui-accent)]" />
              ) : (
                <Gamepad2 className="h-6 w-6 text-[var(--ui-accent)]" />
              )}
            </div>
            <div className="min-w-0 flex-1">
              <div className="truncate text-[14px] font-bold text-[var(--ui-text)]">
                {state.accounts.resolvedGameName ||
                  state.accounts.resolvedOwnerName ||
                  (targetInputDraft.trim()
                    ? isZh ? '正在解析遊戲目標資訊…' : 'Resolving target…'
                    : isZh ? '尚未選擇加入的遊戲' : 'No game target selected')}
              </div>
              <div className="mt-0.5 truncate font-mono-code text-[11px] text-[var(--ui-text-muted)]">
                {state.accounts.resolvedGamePlaceIdText ||
                  (state.accounts.resolvedOwnerName && !state.accounts.resolvedGameName
                    ? state.accounts.resolvedOwnerName
                    : isZh ? '請輸入 PlaceId、遊戲網址或從常用目標點選' : 'Enter PlaceId, URL or pick a saved target')}
              </div>
            </div>
          </div>
        </div>
      </SpotlightCard>

      {/* Account Roster */}
      <SpotlightCard skin={skin} intensity={intensity} delay={0.05} className="p-5">
        <div className="mb-4 flex flex-wrap items-center justify-between gap-3">
          <div className="flex items-center gap-3">
            <h3 className="font-display text-base font-bold text-[var(--ui-text)]">
              {isZh ? `已儲存帳號 (${state.accounts.items.length})` : `Saved Accounts (${state.accounts.items.length})`}
            </h3>
            {checkedCount > 0 && (
              <button
                type="button"
                disabled={state.accounts.isLaunching}
                onClick={async () => {
                  await flushDraftBeforeLaunch();
                  onIgniteLaunch();
                  const res = await onInvoke('launch.selectedAccounts');
                  handleLaunchResponse(res);
                }}
                className="ui-btn ui-btn-primary !px-3 !py-1.5 !text-xs"
              >
                <Play className="h-3.5 w-3.5" />
                {isZh ? `批次啟動已選 (${checkedCount})` : `Launch Selected (${checkedCount})`}
              </button>
            )}
          </div>

          <div className="flex items-center gap-2">
            <input
              value={search}
              onChange={(e) => setSearch(e.target.value)}
              placeholder={isZh ? '搜尋帳號或備註…' : 'Filter accounts…'}
              className="ui-input !w-48 !py-1.5 !text-xs"
            />
            <button
              type="button"
              onClick={async () => {
                const res = await onInvoke<{ accCount: number; targetCount: number }>('accounts.importMultiRoblox');
                onNotify(
                  isZh
                    ? `MultiRoblox 匯入完成：${res?.accCount ?? 0} 個帳號、${res?.targetCount ?? 0} 個目標`
                    : `Imported ${res?.accCount ?? 0} account(s), ${res?.targetCount ?? 0} target(s)`,
                  (res?.accCount ?? 0) + (res?.targetCount ?? 0) > 0 ? 'success' : 'warning'
                );
              }}
              className="ui-btn !px-3 !py-1.5 !text-xs"
            >
              <Plus className="h-3.5 w-3.5" />
              {isZh ? '匯入 MultiRoblox' : 'Import MultiRoblox'}
            </button>
          </div>
        </div>

        <div ref={accountReorder.containerRef} className="relative grid gap-3 md:grid-cols-2">
          {accountReorder.orderedItems.map((acc, idx) => {
            const isSelected = state.accounts.selectedAccountId === acc.id;
            const awaitingConfirmDelete = confirmDeleteId === acc.id;
            const itemProps = accountReorder.getItemProps(acc.id, {
              borderRadius: 'var(--ui-radius-control)',
              background: 'var(--ui-surface-elevated)',
              borderColor: acc.isPrimary || isSelected ? 'var(--ui-accent)' : 'var(--ui-border)',
            });
            return (
              <motion.div
                key={acc.id}
                {...itemProps}
                className="flex flex-col justify-between gap-3 border p-4 transition-[border-color,box-shadow] duration-150"
              >
                <div className="flex items-start justify-between gap-3">
                  <div className="flex min-w-0 items-center gap-2.5">
                    {canReorderAccounts && (
                      <button
                        type="button"
                        disabled={isReorderDisabled}
                        title={
                          isFilteringAccounts
                            ? isZh ? '清除搜尋後才能拖曳排序' : 'Clear filter to drag and reorder'
                            : isZh ? '拖曳調整順序（方向鍵亦可微調）' : 'Drag to reorder (or use arrow keys)'
                        }
                        aria-label={isZh ? `拖曳排序 ${acc.username}` : `Drag to reorder ${acc.username}`}
                        className={`-ml-1 flex h-7 w-5 shrink-0 touch-none items-center justify-center rounded text-[var(--ui-text-muted)] transition-colors ${
                          isReorderDisabled
                            ? 'cursor-not-allowed opacity-35'
                            : 'cursor-grab hover:bg-[var(--ui-surface-hover)] hover:text-[var(--ui-text)] active:cursor-grabbing'
                        }`}
                        {...accountReorder.getHandleProps(acc.id, idx, accountReorder.orderedItems.length)}
                      >
                        <GripVertical className="h-4 w-4" />
                      </button>
                    )}
                    <button
                      type="button"
                      onClick={() => void onInvoke('accounts.toggleSelect', { accountId: acc.id, isChecked: !acc.isChecked })}
                      className="cursor-pointer text-[var(--ui-accent)]"
                      title={isZh ? '勾選供批次啟動' : 'Select for batch launch'}
                    >
                      {acc.isChecked ? <CheckSquare className="h-4 w-4" /> : <Square className="h-4 w-4 text-[var(--ui-text-muted)]" />}
                    </button>
                    <div
                      onClick={() => void onInvoke('accounts.selectActive', { accountId: acc.id })}
                      className="flex h-10 w-10 shrink-0 cursor-pointer items-center justify-center overflow-hidden font-bold"
                      style={{
                        borderRadius: 'var(--ui-radius-pill)',
                        background: 'var(--ui-accent-soft)',
                        color: 'var(--ui-accent)',
                      }}
                    >
                      {acc.avatarUrl ? <img src={acc.avatarUrl} alt={acc.username} className="h-full w-full object-cover" /> : acc.avatarInitial}
                    </div>
                    <div className="min-w-0">
                      <div className="flex items-center gap-1.5 truncate text-[14px] font-bold text-[var(--ui-text)]">
                        {acc.username}
                        {acc.isPrimary && <Crown className="h-3.5 w-3.5 text-[var(--ui-warning)]" />}
                      </div>
                      <div className="truncate text-[11.5px] text-[var(--ui-text-muted)]">
                        {acc.settingsSummary} · {acc.cookieHealth}
                      </div>
                    </div>
                  </div>

                  <span
                    className="shrink-0 px-2 py-0.5 font-mono-code text-[10.5px]"
                    style={{
                      borderRadius: 'var(--ui-radius-pill)',
                      background: acc.runningProcessId ? 'rgba(52,211,153,0.16)' : 'var(--ui-surface)',
                      color: acc.runningProcessId ? 'var(--ui-success)' : 'var(--ui-text-muted)',
                    }}
                  >
                    {acc.runningProcessId ? `PID ${acc.runningProcessId}` : acc.runState}
                  </span>
                </div>

                {editingNoteId === acc.id ? (
                  <div className="flex gap-2">
                    <input
                      value={noteDraft}
                      onChange={(e) => setNoteDraft(e.target.value)}
                      className="ui-input !py-1 !text-xs"
                      placeholder={isZh ? '輸入帳號備註…' : 'Account note…'}
                    />
                    <button
                      type="button"
                      onClick={async () => {
                        await onInvoke('accounts.updateNotes', { accountId: acc.id, notes: noteDraft });
                        setEditingNoteId(null);
                      }}
                      className="ui-btn ui-btn-primary !px-2.5 !py-1 !text-xs"
                    >
                      OK
                    </button>
                  </div>
                ) : (
                  <div
                    onClick={() => {
                      setEditingNoteId(acc.id);
                      setNoteDraft(acc.notes);
                    }}
                    className="cursor-pointer truncate text-xs text-[var(--ui-text-secondary)] hover:text-[var(--ui-accent)]"
                  >
                    {acc.notes || (isZh ? '點擊新增備註…' : 'Click to add note…')}
                  </div>
                )}

                <div className="flex flex-wrap items-center justify-between gap-1.5 border-t pt-2.5" style={{ borderColor: 'var(--ui-border)' }}>
                  <button
                    type="button"
                    disabled={state.accounts.isLaunching}
                    onClick={async () => {
                      await flushDraftBeforeLaunch();
                      onIgniteLaunch();
                      const res = await onInvoke('launch.account', { accountId: acc.id });
                      handleLaunchResponse(res);
                    }}
                    className="ui-btn ui-btn-primary !px-3 !py-1 !text-xs"
                  >
                    <Play className="h-3 w-3" />
                    {isZh ? '啟動' : 'Launch'}
                  </button>

                  {awaitingConfirmDelete ? (
                    <div className="flex items-center gap-1.5">
                      <button
                        type="button"
                        onClick={async () => {
                          await onInvoke('accounts.remove', { accountId: acc.id });
                          setConfirmDeleteId(null);
                          onNotify(isZh ? `已移除帳號 ${acc.username}` : `Removed ${acc.username}`);
                        }}
                        className="ui-btn !border-rose-500/70 !bg-rose-500/20 !px-2.5 !py-1 !text-xs !text-rose-300"
                      >
                        {isZh ? '確認刪除' : 'Confirm'}
                      </button>
                      <button
                        type="button"
                        onClick={() => setConfirmDeleteId(null)}
                        className="ui-btn !px-2 !py-1 !text-xs"
                      >
                        {isZh ? '取消' : 'Cancel'}
                      </button>
                    </div>
                  ) : (
                    <div className="flex items-center gap-1">
                      <button
                        type="button"
                        title={isZh ? '設為主帳號' : 'Set Primary'}
                        onClick={() => void onInvoke('accounts.setPrimary', { accountId: acc.id })}
                        className="ui-btn !p-1.5"
                      >
                        <Crown className={`h-3.5 w-3.5 ${acc.isPrimary ? 'text-[var(--ui-warning)]' : ''}`} />
                      </button>
                      <button
                        type="button"
                        title={isZh ? '帳號專屬畫質/FPS設定' : 'Account Settings'}
                        onClick={() => void openAccountSettingsDrawer(acc)}
                        className="ui-btn !p-1.5"
                      >
                        <Sliders className="h-3.5 w-3.5" />
                      </button>
                      <button
                        type="button"
                        title={isZh ? '更新 Cookie' : 'Update Cookie'}
                        onClick={() => openCookieDrawer(acc)}
                        className="ui-btn !p-1.5"
                      >
                        <KeyRound className="h-3.5 w-3.5" />
                      </button>
                      <button
                        type="button"
                        title={isZh ? '刪除帳號' : 'Remove'}
                        onClick={() => setConfirmDeleteId(acc.id)}
                        className="ui-btn !p-1.5 hover:!text-rose-400"
                      >
                        <Trash2 className="h-3.5 w-3.5" />
                      </button>
                    </div>
                  )}
                </div>
              </motion.div>
            );
          })}
          {filteredAccounts.length === 0 && (
            <div
              className="col-span-full border border-dashed py-8 text-center text-xs text-[var(--ui-text-muted)]"
              style={{ borderColor: 'var(--ui-border)', borderRadius: 'var(--ui-radius-control)' }}
            >
              {isZh ? '尚無已儲存帳號，點右上角「新增帳號」即可登入或貼上 Cookie。' : 'No accounts saved yet. Click Add Account to sign in.'}
            </div>
          )}
        </div>
      </SpotlightCard>

      {/* Visual Window Tiling & Switcher */}
      <SpotlightCard skin={skin} intensity={intensity} delay={0.1} className="space-y-4 p-5">
        <div className="flex flex-wrap items-center justify-between gap-2">
          <div>
            <h3 className="font-display text-base font-bold text-[var(--ui-text)]">
              {isZh ? '視窗平鋪幾何與切換快捷鍵' : 'Window Tiling & Switcher'}
            </h3>
            <p className="text-xs text-[var(--ui-text-muted)]">
              {isZh ? `偵測到 ${monitors.length || 1} 部顯示器 · 支援記住各帳號視窗位置` : `${monitors.length || 1} monitor(s) detected · Per-account bounds memory`}
            </p>
          </div>
          <div className="flex items-center gap-2">
            <button type="button" onClick={() => void onInvoke('instances.showQuickSwitcher')} className="ui-btn !px-3 !py-1.5 !text-xs">
              <Focus className="h-3.5 w-3.5" />
              {isZh ? '呼出快切窗' : 'Quick Switcher'}
            </button>
            <button type="button" onClick={() => void onInvoke('instances.minimizeAll')} className="ui-btn !px-3 !py-1.5 !text-xs">
              <X className="h-3.5 w-3.5" />
              {isZh ? '全部最小化' : 'Minimize All'}
            </button>
          </div>
        </div>

        <div className="grid gap-3 sm:grid-cols-3">
          {tilingModes.map((tm) => {
            const active = state.multiInstance.defaultWindowTilingMode === tm.id;
            return (
              <button
                key={tm.id}
                type="button"
                onClick={async () => {
                  await onPatch({ defaultWindowTilingMode: tm.id });
                  await onInvoke('instances.tile', { mode: tm.id });
                }}
                className="flex cursor-pointer flex-col gap-2.5 border p-3.5 text-left transition-all"
                style={{
                  borderRadius: 'var(--ui-radius-control)',
                  background: active ? 'var(--ui-accent-soft)' : 'var(--ui-surface-elevated)',
                  borderColor: active ? 'var(--ui-accent)' : 'var(--ui-border)',
                }}
              >
                <div className={`grid h-12 w-full gap-1 p-1 ${tm.cells}`} style={{ border: '1px solid var(--ui-border)', borderRadius: '6px' }}>
                  <div className="rounded-sm bg-[var(--ui-accent)]/60" />
                  <div className="rounded-sm bg-[var(--ui-accent-2)]/50" />
                  {tm.id !== 'SingleMonitorGrid' && <div className="rounded-sm bg-[var(--ui-text-muted)]/35" />}
                  {tm.id === 'SpreadAcrossMonitors' && <div className="rounded-sm bg-[var(--ui-text-muted)]/25" />}
                </div>
                <div className="flex items-center justify-between text-xs font-bold text-[var(--ui-text)]">
                  <span>{tm.label}</span>
                  <LayoutGrid className="h-3.5 w-3.5 text-[var(--ui-accent)]" />
                </div>
              </button>
            );
          })}
        </div>

        <div className="grid gap-3 border-t pt-4 md:grid-cols-2" style={{ borderColor: 'var(--ui-border)' }}>
          <SpringSwitch
            checked={state.multiInstance.floatingSwitcherBarEnabled}
            onChange={(v) => void onPatch({ floatingSwitcherBarEnabled: v })}
            skin={skin}
            intensity={intensity}
            label={isZh ? '啟用懸浮實例切換列' : 'Enable Floating Switcher Bar'}
          />
          <SpringSwitch
            checked={state.multiInstance.restoreAccountWindowBounds}
            onChange={(v) => void onPatch({ restoreAccountWindowBounds: v })}
            skin={skin}
            intensity={intensity}
            label={isZh ? '記住各帳號視窗大小與座標' : 'Restore Per-Account Window Bounds'}
          />
          <SpringSwitch
            checked={state.multiInstance.autoTagMultiInstanceWindowTitle}
            onChange={(v) => void onPatch({ autoTagMultiInstanceWindowTitle: v })}
            skin={skin}
            intensity={intensity}
            label={isZh ? '自動標註多開視窗標題' : 'Auto-Tag Multi-Instance Window Titles'}
          />
          <SpringSwitch
            checked={state.multiInstance.enableQuickSwitcherHotkey}
            onChange={(v) => void onPatch({ enableQuickSwitcherHotkey: v })}
            skin={skin}
            intensity={intensity}
            label={`${isZh ? '快速切換熱鍵' : 'Quick Switcher Hotkey'} (${state.multiInstance.quickSwitcherHotkey})`}
          />
        </div>

        <CollapsibleSection
          title={isZh ? '進階多開螢幕指定與快捷鍵設定' : 'Advanced Monitor Assignment & Hotkeys'}
          subtitle={isZh ? '調整雙螢幕主副分配、快捷鍵組合、切換高亮框與視窗標題樣板' : 'Configure per-monitor tiling, hotkeys, highlight overlay & title template'}
          skin={skin}
        >
          <div className="space-y-4">
            <div className="grid gap-3 sm:grid-cols-2">
              <SpringSwitch
                checked={state.multiInstance.floatingSwitcherBarAutoShow}
                onChange={(v) => void onPatch({ floatingSwitcherBarAutoShow: v })}
                skin={skin}
                intensity={intensity}
                label={isZh ? '多開時自動顯示懸浮切換列' : 'Auto-Show Floating Bar'}
              />
              <SpringSwitch
                checked={state.multiInstance.enableWindowSwitchHighlight}
                onChange={(v) => void onPatch({ enableWindowSwitchHighlight: v })}
                skin={skin}
                intensity={intensity}
                label={isZh ? '切換視窗時顯示焦點高亮邊框' : 'Window Switch Highlight Overlay'}
              />
              <SpringSwitch
                checked={state.multiInstance.enableCycleWindowHotkey}
                onChange={(v) => void onPatch({ enableCycleWindowHotkey: v })}
                skin={skin}
                intensity={intensity}
                label={isZh ? '啟用下一個視窗快捷鍵' : 'Enable Cycle Next Hotkey'}
              />
              <SpringSwitch
                checked={state.multiInstance.enableDirectSlotHotkeys}
                onChange={(v) => void onPatch({ enableDirectSlotHotkeys: v })}
                skin={skin}
                intensity={intensity}
                label={isZh ? '啟用數字鍵直切槽位 (1–9)' : 'Enable Direct Slot Hotkeys (1–9)'}
              />
            </div>

            <div className="grid gap-3 sm:grid-cols-3">
              <div>
                <label className="mb-1 block text-[11px] font-semibold text-[var(--ui-text-secondary)]">
                  {isZh ? '快切視窗熱鍵' : 'Quick Switcher Hotkey'}
                </label>
                <input
                  value={quickHotkeyDraft}
                  onChange={(e) => setQuickHotkeyDraft(e.target.value)}
                  onBlur={() => {
                    if (quickHotkeyDraft !== state.multiInstance.quickSwitcherHotkey) {
                      void onPatch({ quickSwitcherHotkey: quickHotkeyDraft });
                    }
                  }}
                  className="ui-input font-mono-code text-xs"
                />
              </div>
              <div>
                <label className="mb-1 block text-[11px] font-semibold text-[var(--ui-text-secondary)]">
                  {isZh ? '下一視窗熱鍵' : 'Cycle Next Hotkey'}
                </label>
                <input
                  value={cycleHotkeyDraft}
                  onChange={(e) => setCycleHotkeyDraft(e.target.value)}
                  onBlur={() => {
                    if (cycleHotkeyDraft !== state.multiInstance.cycleWindowHotkey) {
                      void onPatch({ cycleWindowHotkey: cycleHotkeyDraft });
                    }
                  }}
                  className="ui-input font-mono-code text-xs"
                />
              </div>
              <div>
                <label className="mb-1 block text-[11px] font-semibold text-[var(--ui-text-secondary)]">
                  {isZh ? '上一視窗熱鍵' : 'Cycle Prev Hotkey'}
                </label>
                <input
                  value={cyclePrevHotkeyDraft}
                  onChange={(e) => setCyclePrevHotkeyDraft(e.target.value)}
                  onBlur={() => {
                    if (cyclePrevHotkeyDraft !== state.multiInstance.cyclePreviousWindowHotkey) {
                      void onPatch({ cyclePreviousWindowHotkey: cyclePrevHotkeyDraft });
                    }
                  }}
                  className="ui-input font-mono-code text-xs"
                />
              </div>
            </div>

            {monitors.length > 0 && (
              <div className="grid gap-3 sm:grid-cols-3">
                <div>
                  <label className="mb-1 block text-[11px] font-semibold text-[var(--ui-text-secondary)]">
                    {isZh ? '單螢幕平鋪目標顯示器' : 'Grid Tiling Monitor'}
                  </label>
                  <select
                    value={state.multiInstance.preferredTilingMonitorDevice ?? ''}
                    onChange={(e) => void onPatch({ preferredTilingMonitorDevice: e.target.value || null })}
                    className="ui-input text-xs"
                  >
                    <option value="">{isZh ? '自動 / 主螢幕' : 'Auto / Primary'}</option>
                    {monitors.map((m) => (
                      <option key={m.deviceName} value={m.deviceName}>
                        {m.displayName} ({m.width}×{m.height})
                      </option>
                    ))}
                  </select>
                </div>
                <div>
                  <label className="mb-1 block text-[11px] font-semibold text-[var(--ui-text-secondary)]">
                    {isZh ? '主副分割：主螢幕' : 'Main + Side: Main Monitor'}
                  </label>
                  <select
                    value={state.multiInstance.mainSidePrimaryMonitorDevice ?? ''}
                    onChange={(e) => void onPatch({ mainSidePrimaryMonitorDevice: e.target.value || null })}
                    className="ui-input text-xs"
                  >
                    <option value="">{isZh ? '自動' : 'Auto'}</option>
                    {monitors.map((m) => (
                      <option key={m.deviceName} value={m.deviceName}>
                        {m.displayName}
                      </option>
                    ))}
                  </select>
                </div>
                <div>
                  <label className="mb-1 block text-[11px] font-semibold text-[var(--ui-text-secondary)]">
                    {isZh ? '主副分割：副螢幕' : 'Main + Side: Side Monitor'}
                  </label>
                  <select
                    value={state.multiInstance.mainSideSecondaryMonitorDevice ?? ''}
                    onChange={(e) => void onPatch({ mainSideSecondaryMonitorDevice: e.target.value || null })}
                    className="ui-input text-xs"
                  >
                    <option value="">{isZh ? '自動' : 'Auto'}</option>
                    {monitors.map((m) => (
                      <option key={m.deviceName} value={m.deviceName}>
                        {m.displayName}
                      </option>
                    ))}
                  </select>
                </div>
              </div>
            )}

            <div>
              <label className="mb-1 block text-[11px] font-semibold text-[var(--ui-text-secondary)]">
                {isZh ? '多開視窗標題樣板' : 'Window Title Template'}
              </label>
              <input
                value={titleTplDraft}
                onChange={(e) => setTitleTplDraft(e.target.value)}
                onBlur={() => {
                  if (titleTplDraft !== state.multiInstance.multiInstanceWindowTitleTemplate) {
                    void onPatch({ multiInstanceWindowTitleTemplate: titleTplDraft });
                  }
                }}
                className="ui-input font-mono-code text-xs"
              />
            </div>
          </div>
        </CollapsibleSection>

        {monitors.length > 0 && (
          <div className="flex flex-wrap items-center gap-2 text-xs text-[var(--ui-text-muted)]">
            <Monitor className="h-3.5 w-3.5 text-[var(--ui-accent)]" />
            {monitors.map((m) => (
              <span
                key={m.deviceName}
                className="border px-2.5 py-1 font-mono-code text-[11px]"
                style={{ borderRadius: 'var(--ui-radius-pill)', borderColor: 'var(--ui-border)' }}
              >
                {m.displayName} ({m.width}×{m.height}){m.isPrimary ? ' ★' : ''}
              </span>
            ))}
          </div>
        )}
      </SpotlightCard>

      {/* Activity Log Tail */}
      {state.accounts.activityLogText && (
        <SpotlightCard skin={skin} intensity={intensity} delay={0.14} className="p-4">
          <div className="mb-2 flex items-center gap-2 text-xs font-bold uppercase text-[var(--ui-text-muted)]">
            <Shield className="h-3.5 w-3.5 text-[var(--ui-accent)]" />
            {isZh ? '啟動活動紀錄' : 'Launch Activity Log'}
          </div>
          <pre className="selectable max-h-28 overflow-y-auto font-mono-code text-[11px] leading-relaxed text-[var(--ui-text-secondary)]">
            {state.accounts.activityLogText}
          </pre>
        </SpotlightCard>
      )}

      {/* In-App 2.0 Account Settings Drawer (replaces legacy WPF AccountSettingsDialog) */}
      <SlideOverDrawer
        open={settingsDrawerOpen}
        onClose={() => setSettingsDrawerOpen(false)}
        title={
          settingsAccount
            ? isZh
              ? `帳號專屬設定 · ${settingsAccount.username}`
              : `Account Settings · ${settingsAccount.username}`
            : ''
        }
        subtitle={isZh ? '設定此帳號啟動時自動套用的獨立音量、畫質、FPS 與顯示模式' : 'Per-account Roblox GlobalBasicSettings overrides'}
        skin={skin}
        intensity={intensity}
        widthClass="max-w-[520px]"
        footer={
          <div className="flex flex-wrap items-center justify-between gap-2">
            <div className="flex gap-2">
              <button
                type="button"
                onClick={() =>
                  setSettingsProfile((p) => ({
                    ...p,
                    masterVolumePercent: 0,
                    qualityLevel: 1,
                    framerateCap: 30,
                    fullscreen: false,
                  }))
                }
                className="ui-btn !px-3 !py-1.5 !text-xs"
              >
                {isZh ? '一鍵掛機省電預設' : 'AFK Low-Perf Preset'}
              </button>
              <button
                type="button"
                onClick={() =>
                  setSettingsProfile({
                    masterVolumePercent: null,
                    qualityLevel: null,
                    framerateCap: null,
                    fullscreen: null,
                    customOverrides: [],
                  })
                }
                className="ui-btn !px-3 !py-1.5 !text-xs"
              >
                {isZh ? '全部重設' : 'Reset All'}
              </button>
            </div>
            <div className="flex gap-2">
              <button type="button" onClick={() => setSettingsDrawerOpen(false)} className="ui-btn">
                {isZh ? '取消' : 'Cancel'}
              </button>
              <button
                type="button"
                disabled={settingsSaving || !settingsAccount}
                onClick={async () => {
                  if (!settingsAccount) return;
                  setSettingsSaving(true);
                  setSettingsError(null);
                  try {
                    const res = await onInvoke<{ saved: boolean; error?: string }>('accounts.saveSettings', {
                      accountId: settingsAccount.id,
                      profile: settingsProfile,
                    });
                    if (res?.saved) {
                      setSettingsDrawerOpen(false);
                      onNotify(isZh ? `已儲存 ${settingsAccount.username} 的專屬設定` : 'Account settings saved');
                    } else {
                      setSettingsError(res?.error || (isZh ? '儲存設定失敗' : 'Failed to save settings'));
                    }
                  } finally {
                    setSettingsSaving(false);
                  }
                }}
                className="ui-btn ui-btn-primary"
              >
                {isZh ? '儲存設定' : 'Save'}
              </button>
            </div>
          </div>
        }
      >
        <div className="space-y-4">
          {settingsError && (
            <div className="border px-3 py-2 text-xs text-[var(--ui-danger)]" style={{ borderRadius: 'var(--ui-radius-control)', borderColor: 'var(--ui-danger)' }}>
              {settingsError}
            </div>
          )}

          {/* Volume Override */}
          <div className="space-y-2 border p-3.5" style={{ borderRadius: 'var(--ui-radius-control)', borderColor: 'var(--ui-border)', background: 'var(--ui-surface)' }}>
            <SpringSwitch
              checked={settingsProfile.masterVolumePercent !== null}
              onChange={(en) => setSettingsProfile((p) => ({ ...p, masterVolumePercent: en ? 50 : null }))}
              skin={skin}
              intensity={intensity}
              label={isZh ? '覆寫主音量 (Master Volume)' : 'Override Master Volume'}
            />
            {settingsProfile.masterVolumePercent !== null && (
              <TactileSlider
                label={isZh ? '音量百分比' : 'Volume'}
                value={settingsProfile.masterVolumePercent}
                min={0}
                max={100}
                step={5}
                formatValue={(v) => `${v}%`}
                onChange={(v) => setSettingsProfile((p) => ({ ...p, masterVolumePercent: v }))}
                skin={skin}
              />
            )}
          </div>

          {/* Quality Override */}
          <div className="space-y-2 border p-3.5" style={{ borderRadius: 'var(--ui-radius-control)', borderColor: 'var(--ui-border)', background: 'var(--ui-surface)' }}>
            <SpringSwitch
              checked={settingsProfile.qualityLevel !== null}
              onChange={(en) => setSettingsProfile((p) => ({ ...p, qualityLevel: en ? 1 : null }))}
              skin={skin}
              intensity={intensity}
              label={isZh ? '覆寫畫質等級' : 'Override Graphics Quality'}
            />
            {settingsProfile.qualityLevel !== null && (
              <TactileSlider
                label={isZh ? '畫質 (0=自動, 1=最低, 10=最高)' : 'Quality (0=Auto, 1–10)'}
                value={settingsProfile.qualityLevel}
                min={0}
                max={10}
                step={1}
                formatValue={(v) => (v === 0 ? (isZh ? '自動' : 'Auto') : `Lv ${v}`)}
                onChange={(v) => setSettingsProfile((p) => ({ ...p, qualityLevel: v }))}
                skin={skin}
              />
            )}
          </div>

          {/* FPS Override */}
          <div className="space-y-2 border p-3.5" style={{ borderRadius: 'var(--ui-radius-control)', borderColor: 'var(--ui-border)', background: 'var(--ui-surface)' }}>
            <SpringSwitch
              checked={settingsProfile.framerateCap !== null}
              onChange={(en) => setSettingsProfile((p) => ({ ...p, framerateCap: en ? 60 : null }))}
              skin={skin}
              intensity={intensity}
              label={isZh ? '覆寫 FPS 幀率上限' : 'Override Framerate Cap'}
            />
            {settingsProfile.framerateCap !== null && (
              <div className="flex flex-wrap items-center gap-2 pt-1">
                {[30, 60, 120, 144, 240].map((fps) => (
                  <button
                    key={fps}
                    type="button"
                    onClick={() => setSettingsProfile((p) => ({ ...p, framerateCap: fps }))}
                    className={`ui-btn !px-2.5 !py-1 !text-xs ${settingsProfile.framerateCap === fps ? 'ui-btn-primary' : ''}`}
                  >
                    {fps}
                  </button>
                ))}
                <input
                  type="number"
                  min={0}
                  value={settingsProfile.framerateCap}
                  onChange={(e) => setSettingsProfile((p) => ({ ...p, framerateCap: Number(e.target.value) || 0 }))}
                  className="ui-input !w-20 !py-1 font-mono-code !text-xs"
                />
              </div>
            )}
          </div>

          {/* Display Mode Override */}
          <div className="space-y-2 border p-3.5" style={{ borderRadius: 'var(--ui-radius-control)', borderColor: 'var(--ui-border)', background: 'var(--ui-surface)' }}>
            <SpringSwitch
              checked={settingsProfile.fullscreen !== null}
              onChange={(en) => setSettingsProfile((p) => ({ ...p, fullscreen: en ? false : null }))}
              skin={skin}
              intensity={intensity}
              label={isZh ? '覆寫顯示模式 (視窗 / 全螢幕)' : 'Override Display Mode'}
            />
            {settingsProfile.fullscreen !== null && (
              <div className="flex gap-2 pt-1">
                <button
                  type="button"
                  onClick={() => setSettingsProfile((p) => ({ ...p, fullscreen: false }))}
                  className={`ui-btn !px-3 !py-1 !text-xs ${settingsProfile.fullscreen === false ? 'ui-btn-primary' : ''}`}
                >
                  {isZh ? '視窗化' : 'Windowed'}
                </button>
                <button
                  type="button"
                  onClick={() => setSettingsProfile((p) => ({ ...p, fullscreen: true }))}
                  className={`ui-btn !px-3 !py-1 !text-xs ${settingsProfile.fullscreen === true ? 'ui-btn-primary' : ''}`}
                >
                  {isZh ? '全螢幕' : 'Fullscreen'}
                </button>
              </div>
            )}
          </div>

          {/* Custom XML Overrides */}
          <div className="space-y-2 border p-3.5" style={{ borderRadius: 'var(--ui-radius-control)', borderColor: 'var(--ui-border)', background: 'var(--ui-surface)' }}>
            <div className="flex items-center justify-between">
              <span className="text-xs font-bold text-[var(--ui-text)]">
                {isZh ? '自訂 GlobalBasicSettings XML 屬性' : 'Custom XML Setting Overrides'}
              </span>
              <button
                type="button"
                onClick={() =>
                  setSettingsProfile((p) => ({
                    ...p,
                    customOverrides: [...p.customOverrides, { key: 'VSync', value: 'false' }],
                  }))
                }
                className="ui-btn !px-2.5 !py-1 !text-xs"
              >
                <Plus className="h-3 w-3" />
                {isZh ? '新增' : 'Add'}
              </button>
            </div>
            {settingsProfile.customOverrides.map((ov, idx) => (
              <div key={idx} className="flex items-center gap-2">
                <input
                  value={ov.key}
                  onChange={(e) => {
                    const list = [...settingsProfile.customOverrides];
                    list[idx] = { ...list[idx], key: e.target.value };
                    setSettingsProfile((p) => ({ ...p, customOverrides: list }));
                  }}
                  placeholder="Key"
                  className="ui-input flex-1 font-mono-code !text-xs"
                />
                <input
                  value={ov.value}
                  onChange={(e) => {
                    const list = [...settingsProfile.customOverrides];
                    list[idx] = { ...list[idx], value: e.target.value };
                    setSettingsProfile((p) => ({ ...p, customOverrides: list }));
                  }}
                  placeholder="Value"
                  className="ui-input !w-28 font-mono-code !text-xs"
                />
                <button
                  type="button"
                  onClick={() =>
                    setSettingsProfile((p) => ({
                      ...p,
                      customOverrides: p.customOverrides.filter((_, i) => i !== idx),
                    }))
                  }
                  className="ui-btn !p-1.5 hover:!text-rose-400"
                >
                  <Trash2 className="h-3.5 w-3.5" />
                </button>
              </div>
            ))}
          </div>
        </div>
      </SlideOverDrawer>

      {/* In-App 2.0 Add / Update Cookie Drawer */}
      <SlideOverDrawer
        open={cookieDrawerOpen}
        onClose={() => setCookieDrawerOpen(false)}
        title={
          cookieTargetAccount
            ? isZh
              ? `更新 Cookie · ${cookieTargetAccount.username}`
              : `Update Cookie · ${cookieTargetAccount.username}`
            : isZh
            ? '新增 Roblox 帳號'
            : 'Add Roblox Account'
        }
        subtitle={
          isZh
            ? '可貼上 .ROBLOSECURITY Cookie 直接驗證儲存，或開啟內建網頁登入視窗'
            : 'Paste .ROBLOSECURITY cookie directly or launch the embedded web login'
        }
        skin={skin}
        intensity={intensity}
        widthClass="max-w-[460px]"
        footer={
          <div className="flex justify-end gap-2">
            <button type="button" onClick={() => setCookieDrawerOpen(false)} className="ui-btn">
              {isZh ? '取消' : 'Cancel'}
            </button>
            <button
              type="button"
              disabled={cookieSaving || !cookieText.trim()}
              onClick={async () => {
                setCookieSaving(true);
                setCookieError(null);
                try {
                  const res = await onInvoke<{ saved: boolean; username?: string; error?: string }>('accounts.addCookie', {
                    cookie: cookieText,
                    notes: cookieNotes,
                    accountId: cookieTargetAccount?.id,
                  });
                  if (res?.saved) {
                    setCookieDrawerOpen(false);
                    onNotify(
                      isZh ? `已驗證並儲存帳號：${res.username ?? ''}` : `Saved account: ${res.username ?? ''}`
                    );
                  } else {
                    setCookieError(res?.error || (isZh ? 'Cookie 驗證失敗' : 'Cookie verification failed'));
                  }
                } finally {
                  setCookieSaving(false);
                }
              }}
              className="ui-btn ui-btn-primary"
            >
              {cookieSaving ? (isZh ? '驗證中…' : 'Verifying…') : isZh ? '驗證並儲存 Cookie' : 'Verify & Save Cookie'}
            </button>
          </div>
        }
      >
        <div className="space-y-4">
          <button
            type="button"
            onClick={async () => {
              setCookieDrawerOpen(false);
              if (cookieTargetAccount) {
                await onInvoke('accounts.updateCookie', { accountId: cookieTargetAccount.id });
              } else {
                await onInvoke('accounts.add');
              }
            }}
            className="ui-btn w-full justify-center py-3"
          >
            <Globe className="h-4 w-4 text-[var(--ui-accent)]" />
            {isZh ? '開啟 Roblox 官方網頁登入視窗（自動擷取 Cookie）' : 'Open Roblox Web Login Window (Auto-Capture)'}
          </button>

          <div className="border-t pt-4 space-y-3" style={{ borderColor: 'var(--ui-border)' }}>
            {cookieError && (
              <div className="border px-3 py-2 text-xs text-[var(--ui-danger)]" style={{ borderRadius: 'var(--ui-radius-control)', borderColor: 'var(--ui-danger)' }}>
                {cookieError}
              </div>
            )}
            <div>
              <label className="mb-1 block text-xs font-semibold text-[var(--ui-text-secondary)]">
                {isZh ? '手動貼上 .ROBLOSECURITY Cookie' : 'Paste .ROBLOSECURITY Cookie'}
              </label>
              <textarea
                rows={4}
                value={cookieText}
                onChange={(e) => setCookieText(e.target.value)}
                placeholder="_|WARNING:-DO-NOT-SHARE-THIS.--Sharing-this-will-allow-someone-to-log-in-as-you..."
                className="ui-input font-mono-code text-xs"
              />
            </div>
            <div>
              <label className="mb-1 block text-xs font-semibold text-[var(--ui-text-secondary)]">
                {isZh ? '帳號備註（選填）' : 'Notes (Optional)'}
              </label>
              <input
                value={cookieNotes}
                onChange={(e) => setCookieNotes(e.target.value)}
                placeholder={isZh ? '例如：掛機分身 #1' : 'e.g. Main / Farm Alt'}
                className="ui-input text-xs"
              />
            </div>
          </div>
        </div>
      </SlideOverDrawer>
    </div>
  );
}
