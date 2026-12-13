import { useEffect, useState } from 'react';
import {
  Activity,
  Clock,
  Globe,
  Pause,
  Play,
  Plus,
  RefreshCw,
  ShieldCheck,
  Sparkles,
  Trash2,
  VolumeX,
  Zap,
} from 'lucide-react';
import type { AppStateSnapshotDto, PublicServerDto } from '../bridge/types';
import { SpotlightCard } from '../components/SpotlightCard';
import { CollapsibleSection, SpringSwitch, TactileSlider } from '../components/Controls';

interface CompanionViewProps {
  state: AppStateSnapshotDto;
  isZh: boolean;
  onPatch: (patch: Record<string, unknown>) => Promise<void>;
  onInvoke: <T = unknown>(method: string, params?: Record<string, unknown>) => Promise<T>;
  onNotify?: (message: string, variant?: 'success' | 'error' | 'warning') => void;
  onIgniteLaunch: () => void;
}

function parsePlaceId(raw: string): number {
  const trimmed = raw.trim();
  if (/^\d+$/.test(trimmed)) return Number(trimmed);
  const match = trimmed.match(/(?:games|places)\/(\d+)/i) ?? trimmed.match(/placeId=(\d+)/i);
  return match ? Number(match[1]) : 0;
}

export function CompanionView({
  state,
  isZh,
  onPatch,
  onInvoke,
  onNotify,
  onIgniteLaunch,
}: CompanionViewProps) {
  const skin = state.appearance.uiStyle;
  const intensity = state.appearance.animationIntensity;
  const comp = state.companion;

  const initialPlaceId = String(
    comp.snapshot.placeId || parsePlaceId(state.accounts.launchTargetInput) || state.accounts.savedTargets[0]?.placeId || ''
  );
  const [placeIdInput, setPlaceIdInput] = useState(initialPlaceId);
  const [servers, setServers] = useState<PublicServerDto[]>(comp.publicServers);
  const [hopMessage, setHopMessage] = useState('');
  const [timerLabel, setTimerLabel] = useState('');
  const [timerSeconds, setTimerSeconds] = useState(300);
  const [notePlaceId, setNotePlaceId] = useState(initialPlaceId);
  const [noteText, setNoteText] = useState('');
  const [hudHotkeyDraft, setHudHotkeyDraft] = useState(comp.hudHotkey);
  const [commandBarHotkeyDraft, setCommandBarHotkeyDraft] = useState(comp.commandBarHotkey);

  useEffect(() => {
    setServers(comp.publicServers);
  }, [comp.publicServers]);

  useEffect(() => {
    const pid = comp.snapshot.placeId ?? 0;
    if (!placeIdInput && pid > 0) {
      setPlaceIdInput(String(pid));
      if (!notePlaceId) setNotePlaceId(String(pid));
    }
  }, [comp.snapshot.placeId, placeIdInput, notePlaceId]);

  useEffect(() => {
    setHudHotkeyDraft(comp.hudHotkey);
  }, [comp.hudHotkey]);

  useEffect(() => {
    setCommandBarHotkeyDraft(comp.commandBarHotkey);
  }, [comp.commandBarHotkey]);

  const corners = [
    { id: 'TopLeft', label: isZh ? '左上角' : 'Top Left', pos: 'top-3 left-3' },
    { id: 'TopRight', label: isZh ? '右上角' : 'Top Right', pos: 'top-3 right-3' },
    { id: 'BottomLeft', label: isZh ? '左下角' : 'Bottom Left', pos: 'bottom-3 left-3' },
    { id: 'BottomRight', label: isZh ? '右下角' : 'Bottom Right', pos: 'bottom-3 right-3' },
  ];

  const activeCornerPos = corners.find((c) => c.id === comp.hudCorner)?.pos ?? 'top-3 right-3';

  const handleBrowse = async () => {
    const pid = parsePlaceId(placeIdInput);
    if (!pid || pid <= 0) {
      onNotify?.(isZh ? '請輸入有效的 PlaceId 或遊戲連結' : 'Please enter a valid Place ID or game URL.', 'warning');
      return;
    }
    setPlaceIdInput(String(pid));
    const res = await onInvoke<{ servers: PublicServerDto[] }>('companion.servers.browse', { placeId: pid });
    if (res?.servers) setServers(res.servers);
  };

  const handleLowestPingHop = async () => {
    const pid = parsePlaceId(placeIdInput);
    if (!pid || pid <= 0) {
      onNotify?.(isZh ? '請輸入有效的 PlaceId 或遊戲連結' : 'Please enter a valid Place ID or game URL.', 'warning');
      return;
    }
    setPlaceIdInput(String(pid));
    const res = await onInvoke<{
      hop?: { found: boolean; jobId?: string; pingMs?: number; region?: string; reason?: string };
    }>('companion.servers.findLowestPing', { placeId: pid, currentJobId: comp.snapshot.jobId });
    if (res?.hop?.found && res.hop.jobId) {
      setHopMessage(
        `${isZh ? '找到最低延遲伺服器' : 'Lowest Ping Found'}: ${res.hop.region ?? 'Auto'} (${res.hop.pingMs ?? '?'} ms)`
      );
      onIgniteLaunch();
      const launchRes = await onInvoke<{ launched?: boolean; error?: string }>('launch.target', {
        targetInput: String(pid),
        jobId: res.hop.jobId,
        replaceExisting: true,
      });
      if (launchRes?.launched === false && launchRes.error) {
        onNotify?.(launchRes.error, 'error');
      }
    } else if (res?.hop?.reason) {
      setHopMessage(res.hop.reason);
      onNotify?.(res.hop.reason, 'warning');
    }
  };

  return (
    <div className="space-y-4 pb-6">
      {/* Compliance & HUD Live Preview */}
      <SpotlightCard skin={skin} intensity={intensity} className="p-5">
        <div className="mb-4 flex flex-wrap items-center justify-between gap-3">
          <div>
            <div className="flex items-center gap-2">
              <ShieldCheck className="h-5 w-5 text-[var(--ui-success)]" />
              <h2 className="font-display text-xl font-black text-[var(--ui-text)]">
                {isZh ? 'R4 合規遊戲內輔助系統' : 'Compliant In-Game Companion'}
              </h2>
            </div>
            <p className="mt-0.5 text-xs text-[var(--ui-text-muted)]">
              {isZh
                ? '純外部 Win32 視窗／WASAPI 音訊／官方公開 API 與日誌遙測——零記憶體讀寫、零注入、完全符合規範'
                : 'Strictly external Win32 / WASAPI / Log & Public API telemetry — zero memory R/W or injection'}
            </p>
          </div>
          <div className="w-56">
            <SpringSwitch
              checked={comp.complianceAcknowledged}
              onChange={(v) => void onPatch({ complianceAcknowledged: v })}
              skin={skin}
              intensity={intensity}
              label={isZh ? '啟用合規輔助模組' : 'Enable Companion'}
            />
          </div>
        </div>

        <div className="grid gap-5 lg:grid-cols-12">
          {/* Interactive 4-Corner HUD Visual Preview */}
          <div className="space-y-3 lg:col-span-6">
            <div
              className="relative h-48 w-full overflow-hidden border"
              style={{
                borderRadius: 'var(--ui-radius-control)',
                borderColor: 'var(--ui-border-strong)',
                background: 'radial-gradient(circle at 40% 35%, color-mix(in srgb, var(--ui-accent) 18%, #070910), #06070d)',
              }}
            >
              <div className="absolute inset-0 flex items-center justify-center font-mono-code text-[11px] uppercase tracking-widest text-white/25">
                {isZh ? 'ROBLOX 遊戲視窗預覽' : 'ROBLOX VIEWPORT PREVIEW'}
              </div>

              {/* Corner Click Hotspots */}
              {corners.map((c) => (
                <button
                  key={c.id}
                  type="button"
                  onClick={() => void onPatch({ hudCorner: c.id })}
                  className={`absolute ${c.pos} z-10 cursor-pointer border px-2 py-0.5 text-[10px] transition-opacity ${
                    comp.hudCorner === c.id ? 'opacity-0 pointer-events-none' : 'opacity-60 hover:opacity-100'
                  }`}
                  style={{
                    borderRadius: 'var(--ui-radius-pill)',
                    borderColor: 'rgba(255,255,255,0.22)',
                    background: 'rgba(0,0,0,0.45)',
                    color: '#e2e8f0',
                  }}
                >
                  {c.label}
                </button>
              ))}

              {/* Styled HUD Preview matching active UiStyle! */}
              <div
                className={`absolute ${activeCornerPos} z-20 max-w-[230px] border px-3 py-2 text-left transition-all duration-300`}
                style={{
                  opacity: comp.hudEnabled ? comp.hudOpacity : 0.35,
                  background: 'var(--ui-surface)',
                  borderColor: skin === 'LiquidSpatial' ? 'var(--ui-accent)' : 'var(--ui-border-strong)',
                  borderRadius: skin === 'AtelierEditorial' ? '2px' : skin === 'LiquidSpatial' ? '18px' : '11px',
                  borderLeftWidth: skin === 'AtelierEditorial' ? '3px' : '1px',
                  borderLeftColor: skin === 'AtelierEditorial' ? 'var(--ui-accent)' : undefined,
                  backdropFilter: 'blur(16px)',
                }}
              >
                {skin === 'AtelierEditorial' && (
                  <div className="font-mono-code text-[9px] font-bold tracking-widest text-[var(--ui-accent)]">
                    HUD // LIVE
                  </div>
                )}
                <div className="truncate text-xs font-bold text-[var(--ui-text)]">
                  {comp.snapshot.gameName || (isZh ? '等待偵測遊戲…' : 'Awaiting game…')}
                </div>
                <div className="font-mono-code text-[10.5px] text-[var(--ui-text-muted)]">
                  {comp.snapshot.serverRegion || (isZh ? '未知地區' : 'Unknown Region')} ·{' '}
                  {comp.snapshot.estimatedPingMs != null ? `${comp.snapshot.estimatedPingMs} ms` : '-- ms'} ·{' '}
                  {comp.snapshot.sessionDuration}
                </div>
              </div>
            </div>

            <div className="grid grid-cols-4 gap-2">
              {corners.map((c) => (
                <button
                  key={c.id}
                  type="button"
                  onClick={() => void onPatch({ hudCorner: c.id })}
                  className={`ui-btn !py-1.5 !text-xs ${comp.hudCorner === c.id ? 'ui-btn-primary' : ''}`}
                >
                  {c.label}
                </button>
              ))}
            </div>
          </div>

          {/* Controls */}
          <div className="space-y-3.5 lg:col-span-6">
            <SpringSwitch
              checked={comp.hudEnabled}
              onChange={(v) => void onPatch({ hudEnabled: v })}
              skin={skin}
              intensity={intensity}
              label={`${isZh ? '啟用點擊穿透 HUD 覆蓋層' : 'Click-Through HUD Overlay'} (${comp.hudHotkey})`}
            />
            <TactileSlider
              label={isZh ? 'HUD 透明度' : 'HUD Opacity'}
              value={Math.round(comp.hudOpacity * 100)}
              min={20}
              max={100}
              step={5}
              formatValue={(v) => `${v}%`}
              onChange={() => {}}
              onCommit={(v) => void onPatch({ hudOpacity: v / 100 })}
              skin={skin}
            />
            <SpringSwitch
              checked={comp.autoMuteBackgroundInstances}
              onChange={(v) => void onPatch({ autoMuteBackgroundInstances: v })}
              skin={skin}
              intensity={intensity}
              label={isZh ? '背景 Roblox 實例自動靜音 (WASAPI)' : 'Auto-Mute Unfocused Instances (WASAPI)'}
            />
            <SpringSwitch
              checked={comp.backgroundInstanceEcoQoS}
              onChange={(v) => void onPatch({ backgroundInstanceEcoQoS: v })}
              skin={skin}
              intensity={intensity}
              label={isZh ? '背景實例自動啟用省電 EcoQoS 與降優先權' : 'EcoQoS Efficiency Mode on Background Slots'}
            />
            <SpringSwitch
              checked={comp.autoBorderlessOnLaunch}
              onChange={(v) => void onPatch({ autoBorderlessOnLaunch: v })}
              skin={skin}
              intensity={intensity}
              label={isZh ? '啟動後自動無邊框全螢幕' : 'Auto Borderless Fullscreen'}
            />
            <div className="flex flex-wrap items-center justify-between gap-2 pt-1 text-xs text-[var(--ui-text-muted)]">
              <span className="flex items-center gap-1.5">
                <VolumeX className="h-3.5 w-3.5 text-[var(--ui-accent)]" />
                {isZh ? `快捷指令列熱鍵：${comp.commandBarHotkey}` : `Command Bar: ${comp.commandBarHotkey}`}
              </span>
              <span className="font-mono-code text-[var(--ui-text)]">{comp.activeInstancePriority}</span>
            </div>
          </div>
        </div>
      </SpotlightCard>

      {/* RoValra Live Public Server Browser & Lowest-Ping Hop */}
      <SpotlightCard skin={skin} intensity={intensity} delay={0.06} className="p-5">
        <div className="mb-4 flex flex-wrap items-center justify-between gap-3">
          <div>
            <h3 className="font-display text-base font-bold text-[var(--ui-text)]">
              {isZh ? '公開伺服器瀏覽器與最低延遲一鍵跳服' : 'Live Public Server Browser & Lowest-Ping Hop'}
            </h3>
            <p className="text-xs text-[var(--ui-text-muted)]">
              {isZh ? '即時探測各區伺服器 Ping 延遲與人數負載' : 'Probe regional server RTT ping & player capacity'}
            </p>
          </div>
          <div className="flex flex-wrap items-center gap-2">
            <input
              value={placeIdInput}
              onChange={(e) => setPlaceIdInput(e.target.value)}
              className="ui-input !w-44 font-mono-code !text-xs"
              placeholder={isZh ? 'PlaceId 或遊戲網址' : 'PlaceId or URL'}
            />
            <button
              type="button"
              disabled={comp.isLoadingServers}
              onClick={() => void handleBrowse()}
              className="ui-btn"
            >
              <Globe className="h-3.5 w-3.5" />
              {comp.isLoadingServers ? (isZh ? '掃描中…' : 'Scanning…') : isZh ? '掃描伺服器' : 'Browse'}
            </button>
            <button
              type="button"
              disabled={comp.isLoadingServers}
              onClick={() => void handleLowestPingHop()}
              className="ui-btn ui-btn-primary"
            >
              <Zap className="h-3.5 w-3.5" />
              {isZh ? '跳至最低 Ping' : 'Hop Lowest Ping'}
            </button>
          </div>
        </div>

        {hopMessage && (
          <div
            className="mb-3 flex items-center gap-2 border px-3 py-2 text-xs text-[var(--ui-success)]"
            style={{ borderRadius: 'var(--ui-radius-control)', borderColor: 'var(--ui-border-strong)', background: 'var(--ui-surface-elevated)' }}
          >
            <Sparkles className="h-3.5 w-3.5" />
            {hopMessage}
          </div>
        )}

        <div className="grid gap-2.5 md:grid-cols-3">
          {servers.slice(0, 6).map((srv) => {
            const fillPct = srv.maxPlayers > 0 ? Math.min(100, Math.round((srv.playing / srv.maxPlayers) * 100)) : 0;
            return (
              <div
                key={srv.jobId}
                className="flex flex-col justify-between gap-2.5 border p-3.5"
                style={{
                  borderRadius: 'var(--ui-radius-control)',
                  background: 'var(--ui-surface-elevated)',
                  borderColor: 'var(--ui-border)',
                }}
              >
                <div className="flex items-center justify-between">
                  <span className="text-xs font-bold text-[var(--ui-text)]">{srv.region || 'Global'}</span>
                  <span
                    className="font-mono-code text-xs font-bold"
                    style={{
                      color:
                        (srv.pingMs ?? 999) < 60
                          ? 'var(--ui-success)'
                          : (srv.pingMs ?? 999) < 120
                          ? 'var(--ui-warning)'
                          : 'var(--ui-danger)',
                    }}
                  >
                    {srv.pingMs != null ? `${srv.pingMs} ms` : 'N/A'}
                  </span>
                </div>
                <div className="space-y-1">
                  <div className="flex justify-between font-mono-code text-[11px] text-[var(--ui-text-muted)]">
                    <span>
                      {srv.playing} / {srv.maxPlayers}
                    </span>
                    {srv.fps != null && <span>{srv.fps.toFixed(1)} FPS</span>}
                  </div>
                  <div className="h-1.5 w-full overflow-hidden rounded-full bg-black/25">
                    <div
                      className="h-full rounded-full"
                      style={{
                        width: `${fillPct}%`,
                        background: 'linear-gradient(90deg, var(--ui-accent), var(--ui-accent-2))',
                      }}
                    />
                  </div>
                </div>
                <button
                  type="button"
                  onClick={async () => {
                    const pid = parsePlaceId(placeIdInput);
                    if (!pid) {
                      onNotify?.(isZh ? '請輸入有效的 PlaceId' : 'Invalid PlaceId', 'warning');
                      return;
                    }
                    onIgniteLaunch();
                    const res = await onInvoke<{ launched?: boolean; error?: string }>('launch.target', {
                      targetInput: String(pid),
                      jobId: srv.jobId,
                      replaceExisting: true,
                    });
                    if (res?.launched === false && res.error) {
                      onNotify?.(res.error, 'error');
                    }
                  }}
                  className="ui-btn !py-1.5 !text-xs"
                >
                  <Play className="h-3 w-3" />
                  {isZh ? '跳服加入' : 'Hop & Join'}
                </button>
              </div>
            );
          })}
        </div>
      </SpotlightCard>

      {/* Timers & Place Notes + Recent Session History */}
      <div className="grid gap-4 lg:grid-cols-12">
        <SpotlightCard skin={skin} intensity={intensity} delay={0.1} className="space-y-3 p-5 lg:col-span-6">
          <div className="flex items-center justify-between">
            <h3 className="font-display text-base font-bold text-[var(--ui-text)]">
              {isZh ? '碼錶、倒數計時器與地點筆記' : 'Session Timers & Place Notes'}
            </h3>
            <Clock className="h-4 w-4 text-[var(--ui-accent)]" />
          </div>

          <div className="flex flex-wrap gap-2">
            <input
              value={timerLabel}
              onChange={(e) => setTimerLabel(e.target.value)}
              placeholder={isZh ? '標籤 (例如 Boss 重生)' : 'Label (e.g. Boss Respawn)'}
              className="ui-input flex-1 !text-xs"
            />
            <input
              type="number"
              value={timerSeconds}
              onChange={(e) => setTimerSeconds(Number(e.target.value))}
              className="ui-input !w-20 font-mono-code !text-xs"
            />
            <button
              type="button"
              onClick={() => void onInvoke('companion.timers.startStopwatch', { label: timerLabel || 'Stopwatch' })}
              className="ui-btn !px-3 !text-xs"
            >
              <Plus className="h-3.5 w-3.5" />
              {isZh ? '碼錶' : 'Stopwatch'}
            </button>
            <button
              type="button"
              onClick={() =>
                void onInvoke('companion.timers.startCountdown', {
                  label: timerLabel || 'Countdown',
                  seconds: timerSeconds,
                })
              }
              className="ui-btn ui-btn-primary !px-3 !text-xs"
            >
              {isZh ? '倒數' : 'Timer'}
            </button>
          </div>

          <div className="space-y-2">
            {comp.timers.map((tm) => (
              <div
                key={tm.id}
                className="flex items-center justify-between border px-3 py-2"
                style={{ borderRadius: 'var(--ui-radius-control)', background: 'var(--ui-surface-elevated)', borderColor: 'var(--ui-border)' }}
              >
                <div>
                  <div className="text-xs font-bold text-[var(--ui-text)]">{tm.label}</div>
                  <div className="font-mono-code text-[11px] text-[var(--ui-accent)]">
                    {tm.kind === 'Countdown' ? tm.remaining : tm.elapsed}
                  </div>
                </div>
                <div className="flex gap-1.5">
                  <button
                    type="button"
                    onClick={() => void onInvoke('companion.timers.togglePause', { timerId: tm.id })}
                    className="ui-btn !p-1.5"
                  >
                    {tm.isPaused ? <Play className="h-3.5 w-3.5" /> : <Pause className="h-3.5 w-3.5" />}
                  </button>
                  <button
                    type="button"
                    onClick={() => void onInvoke('companion.timers.remove', { timerId: tm.id })}
                    className="ui-btn !p-1.5 hover:!text-rose-400"
                  >
                    <Trash2 className="h-3.5 w-3.5" />
                  </button>
                </div>
              </div>
            ))}
          </div>

          <div className="border-t pt-3 space-y-2" style={{ borderColor: 'var(--ui-border)' }}>
            <div className="flex gap-2">
              <input
                value={notePlaceId}
                onChange={(e) => setNotePlaceId(e.target.value)}
                placeholder="PlaceId"
                className="ui-input !w-32 font-mono-code !text-xs"
              />
              <button
                type="button"
                onClick={async () => {
                  const res = await onInvoke<{ note: string }>('companion.notes.get', { placeId: Number(notePlaceId) });
                  setNoteText(res?.note ?? '');
                }}
                className="ui-btn !px-3 !text-xs"
              >
                {isZh ? '讀取筆記' : 'Load Note'}
              </button>
              <button
                type="button"
                onClick={async () => {
                  const pid = parsePlaceId(notePlaceId);
                  if (!pid) {
                    onNotify?.(isZh ? '請輸入有效的 PlaceId' : 'Please enter a valid Place ID.', 'warning');
                    return;
                  }
                  await onInvoke('companion.notes.save', { placeId: pid, note: noteText });
                  onNotify?.(isZh ? '已儲存遊戲筆記' : 'Saved game note.', 'success');
                }}
                className="ui-btn ui-btn-primary !px-3 !text-xs"
              >
                {isZh ? '儲存筆記' : 'Save Note'}
              </button>
            </div>
            <textarea
              value={noteText}
              onChange={(e) => setNoteText(e.target.value)}
              rows={2}
              placeholder={isZh ? '紀錄此遊戲的刷寶攻略、代碼或隊友資訊…' : 'Save quick notes or codes for this Place ID…'}
              className="ui-input text-xs"
            />
          </div>
        </SpotlightCard>

        <SpotlightCard skin={skin} intensity={intensity} delay={0.14} className="space-y-3 p-5 lg:col-span-6">
          <div className="flex items-center justify-between">
            <h3 className="font-display text-base font-bold text-[var(--ui-text)]">
              {isZh ? '近期遊玩歷史與一鍵重連' : 'Recent Sessions & 1-Click Rejoin'}
            </h3>
            <button type="button" onClick={() => void onInvoke('companion.history.refresh')} className="ui-btn !p-1.5">
              <RefreshCw className="h-3.5 w-3.5" />
            </button>
          </div>
          <div className="space-y-2">
            {comp.recentSessions.slice(0, 6).map((ses) => (
              <div
                key={ses.sessionId}
                className="flex items-center justify-between gap-3 border px-3.5 py-2.5"
                style={{ borderRadius: 'var(--ui-radius-control)', background: 'var(--ui-surface-elevated)', borderColor: 'var(--ui-border)' }}
              >
                <div className="min-w-0">
                  <div className="flex items-center gap-2 text-xs font-bold text-[var(--ui-text)]">
                    <Activity className="h-3.5 w-3.5 text-[var(--ui-accent)]" />
                    <span className="truncate">{ses.gameName || `Place ${ses.placeId}`}</span>
                  </div>
                  <div className="font-mono-code text-[10.5px] text-[var(--ui-text-muted)]">
                    {ses.serverRegion || 'Global'} · {ses.startedAtUtc} {ses.duration ? `· ${ses.duration}` : ''}
                  </div>
                </div>
                <button
                  type="button"
                  onClick={async () => {
                    onIgniteLaunch();
                    const res = await onInvoke<{ launched?: boolean; error?: string }>('launch.target', {
                      targetInput: String(ses.placeId),
                      jobId: ses.jobId ?? '',
                    });
                    if (res?.launched === false && res.error) {
                      onNotify?.(res.error, 'error');
                    }
                  }}
                  className="ui-btn !px-3 !py-1.5 !text-xs"
                >
                  {isZh ? '重連' : 'Rejoin'}
                </button>
              </div>
            ))}
          </div>
        </SpotlightCard>
      </div>

      {/* Advanced Companion Options */}
      <CollapsibleSection
        title={isZh ? '進階伴侶熱鍵與處理程序優先權' : 'Advanced Companion Hotkeys & Process Priority'}
        subtitle={isZh ? '自訂 HUD / 指令列快捷鍵與前景遊戲 CPU 排程等級' : 'Customize HUD & Command Bar hotkeys and foreground CPU priority'}
        skin={skin}
      >
        <div className="grid gap-3 md:grid-cols-3">
          <div>
            <label className="mb-1 block text-xs font-semibold text-[var(--ui-text-secondary)]">
              {isZh ? 'HUD 切換快捷鍵' : 'HUD Toggle Hotkey'}
            </label>
            <input
              value={hudHotkeyDraft}
              onChange={(e) => setHudHotkeyDraft(e.target.value)}
              onBlur={() => {
                if (hudHotkeyDraft.trim() && hudHotkeyDraft.trim() !== comp.hudHotkey) {
                  void onPatch({ hudHotkey: hudHotkeyDraft.trim() });
                }
              }}
              onKeyDown={(e) => {
                if (e.key === 'Enter' && hudHotkeyDraft.trim() !== comp.hudHotkey) {
                  void onPatch({ hudHotkey: hudHotkeyDraft.trim() });
                }
              }}
              placeholder="Alt+H"
              className="ui-input font-mono-code text-xs"
            />
          </div>
          <div>
            <label className="mb-1 block text-xs font-semibold text-[var(--ui-text-secondary)]">
              {isZh ? '指令面板快捷鍵' : 'Command Bar Hotkey'}
            </label>
            <input
              value={commandBarHotkeyDraft}
              onChange={(e) => setCommandBarHotkeyDraft(e.target.value)}
              onBlur={() => {
                if (commandBarHotkeyDraft.trim() && commandBarHotkeyDraft.trim() !== comp.commandBarHotkey) {
                  void onPatch({ commandBarHotkey: commandBarHotkeyDraft.trim() });
                }
              }}
              onKeyDown={(e) => {
                if (e.key === 'Enter' && commandBarHotkeyDraft.trim() !== comp.commandBarHotkey) {
                  void onPatch({ commandBarHotkey: commandBarHotkeyDraft.trim() });
                }
              }}
              placeholder="Alt+Space"
              className="ui-input font-mono-code text-xs"
            />
          </div>
          <div>
            <label className="mb-1 block text-xs font-semibold text-[var(--ui-text-secondary)]">
              {isZh ? '活動視窗 CPU 優先順序' : 'Active Instance CPU Priority'}
            </label>
            <select
              value={comp.activeInstancePriority}
              onChange={(e) => void onPatch({ activeInstancePriority: e.target.value })}
              className="ui-input text-xs"
            >
              <option value="Normal">{isZh ? '標準 (Normal)' : 'Normal'}</option>
              <option value="AboveNormal">{isZh ? '高於標準 (AboveNormal)' : 'Above Normal'}</option>
              <option value="High">{isZh ? '高 (High)' : 'High'}</option>
            </select>
          </div>
        </div>
      </CollapsibleSection>
    </div>
  );
}
