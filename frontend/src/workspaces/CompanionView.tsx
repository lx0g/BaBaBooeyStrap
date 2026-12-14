import { useEffect, useMemo, useRef, useState } from 'react';
import {
  Activity,
  Bookmark,
  Gamepad2,
  Star,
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
import type { AppStateSnapshotDto, BrowserGameInfoDto, PublicServerDto } from '../bridge/types';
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

type SortMode = 'ping-asc' | 'players-desc' | 'players-asc' | 'fps-desc';

interface BrowserSessionCache {
  placeIdInput: string;
  servers: PublicServerDto[];
  nextCursor: string | null;
  flagIcons: Record<string, string>;
  activeBrowsePlaceId: number;
  resolvedGameInfo: BrowserGameInfoDto | null;
  sortMode: SortMode;
  countryFilter: string;
  viewMode: 'list' | 'grid';
  browseError: string | null;
}

let cachedBrowserSession: BrowserSessionCache | null = null;

interface BrowsePage {
  errorCode?: string | null;
  servers: PublicServerDto[];
  nextCursor?: string | null;
  gameInfo?: BrowserGameInfoDto | null;
  flagIcons?: Record<string, string>;
}

function countryKey(code?: string | null) {
  return code && /^[A-Za-z]{2}$/.test(code) ? code.toUpperCase() : 'UNKNOWN';
}

function CountryFlag({ countryCode, flagIcons }: { countryCode?: string | null; flagIcons: Record<string, string> }) {
  const [failedFlagSrcs, setFailedFlagSrcs] = useState<Set<string>>(() => new Set());
  const iso = countryKey(countryCode);
  if (iso === 'UNKNOWN') return <Globe className="h-3.5 w-3.5 shrink-0 text-[var(--ui-text-muted)]" />;

  const src = flagIcons[iso] || `https://flagcdn.com/w40/${iso.toLowerCase()}.png`;
  if (failedFlagSrcs.has(src)) {
    return (
      <span className="inline-flex h-3.5 min-w-5 shrink-0 items-center justify-center rounded-[2px] border border-white/15 bg-[var(--ui-surface)] px-1 font-mono-code text-[9px] font-bold text-[var(--ui-text-secondary)]">
        {iso}
      </span>
    );
  }
  return (
    <img
      src={src}
      alt={iso}
      className="h-3.5 w-5 shrink-0 rounded-[2px] border border-white/15 object-cover"
      onError={() => setFailedFlagSrcs((prev) => new Set(prev).add(src))}
    />
  );
}

function GameCover({ url, name, small = false }: { url: string | null; name: string; small?: boolean }) {
  const [failed, setFailed] = useState<string | null>(null);
  return (
    <span className={`flex shrink-0 items-center justify-center overflow-hidden border border-[var(--ui-border)] bg-[var(--ui-accent-soft)] ${small ? 'h-5 w-5 rounded' : 'h-14 w-14 rounded-xl'}`}>
      {url && url !== failed ? (
        <img src={url} alt={name} className="h-full w-full object-cover" onError={() => setFailed(url)} />
      ) : (
        <Gamepad2 className={small ? 'h-3.5 w-3.5 text-[var(--ui-accent)]' : 'h-6 w-6 text-[var(--ui-accent)]'} />
      )}
    </span>
  );
}

function parsePlaceId(raw: string): number {
  const trimmed = raw.trim();
  const match = trimmed.match(/(?:games|places)\/(\d+)/i) ?? trimmed.match(/placeId=(\d+)/i);
  const id = Number(/^\d+$/.test(trimmed) ? trimmed : match?.[1]);
  return Number.isSafeInteger(id) && id > 0 ? id : 0;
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
  const [placeIdInput, setPlaceIdInput] = useState(() => cachedBrowserSession?.placeIdInput ?? initialPlaceId);
  const [servers, setServers] = useState<PublicServerDto[]>(() => cachedBrowserSession?.servers ?? []);
  const [nextCursor, setNextCursor] = useState<string | null>(() => cachedBrowserSession?.nextCursor ?? null);
  const [flagIcons, setFlagIcons] = useState<Record<string, string>>(() => cachedBrowserSession?.flagIcons ?? {});
  const [activeBrowsePlaceId, setActiveBrowsePlaceId] = useState(() => cachedBrowserSession?.activeBrowsePlaceId ?? 0);
  const [resolvedGameInfo, setResolvedGameInfo] = useState<BrowserGameInfoDto | null>(() => cachedBrowserSession?.resolvedGameInfo ?? null);
  const [sortMode, setSortMode] = useState<SortMode>(() => cachedBrowserSession?.sortMode ?? 'ping-asc');
  const [countryFilter, setCountryFilter] = useState(() => cachedBrowserSession?.countryFilter ?? 'ALL');
  const [viewMode, setViewMode] = useState<'list' | 'grid'>(() => cachedBrowserSession?.viewMode ?? 'list');
  const [browseError, setBrowseError] = useState<string | null>(() => cachedBrowserSession?.browseError ?? null);
  const pid = parsePlaceId(placeIdInput);
  const [isLoadingMore, setIsLoadingMore] = useState(false);
  const [isBrowsing, setIsBrowsing] = useState(false);
  const [isManagingGames, setIsManagingGames] = useState(false);
  const [confirmDeleteGamePlaceId, setConfirmDeleteGamePlaceId] = useState<number | null>(null);
  const [showTargets, setShowTargets] = useState(false);
  const resolveSeqRef = useRef(0);
  const browseSeqRef = useRef(0);
  const savedGames = comp.savedBrowserGames ?? [];
  const gameTargets = state.accounts.savedTargets.filter(
    (target): target is typeof target & { placeId: number } => target.placeId != null && target.placeId > 0
  );
  const savedGame = savedGames.find((game) => game.placeId === pid);
  const target = gameTargets.find((item) => item.placeId === pid);
  const gameInfo = resolvedGameInfo?.placeId === pid ? resolvedGameInfo : null;
  const activeGameName = gameInfo?.gameName || savedGame?.name || target?.gameName || target?.name ||
    (pid ? `Place ${pid}` : isZh ? '輸入 PlaceId 或選擇遊戲' : 'Enter a PlaceId or choose a game');
  const activeGameThumbnailUrl = gameInfo?.thumbnailUrl || savedGame?.thumbnailUrl || target?.thumbnailUrl || null;
  const hasScan = pid > 0 && pid === activeBrowsePlaceId;
  const busy = isBrowsing || isLoadingMore || comp.isLoadingServers;
  const grid = viewMode === 'grid';

  const countryCounts = useMemo(() => {
    const counts = new Map<string, number>();
    for (const server of servers) {
      const key = countryKey(server.countryCode);
      counts.set(key, (counts.get(key) ?? 0) + 1);
    }
    return counts;
  }, [servers]);

  const displayedServers = useMemo(() => {
    const rows = servers.filter((s) => countryFilter === 'ALL' || countryKey(s.countryCode) === countryFilter);
    return rows.sort((a, b) => {
      switch (sortMode) {
        case 'players-desc': return b.playing - a.playing;
        case 'players-asc': return a.playing - b.playing;
        case 'fps-desc': return (b.fps ?? -1) - (a.fps ?? -1);
        case 'ping-asc': return (a.pingMs ?? Infinity) - (b.pingMs ?? Infinity);
      }
    });
  }, [servers, countryFilter, sortMode]);
  const [hopMessage, setHopMessage] = useState('');
  const [timerLabel, setTimerLabel] = useState('');
  const [timerSeconds, setTimerSeconds] = useState(300);
  const [notePlaceId, setNotePlaceId] = useState(initialPlaceId);
  const [noteText, setNoteText] = useState('');
  const [hudHotkeyDraft, setHudHotkeyDraft] = useState(comp.hudHotkey);
  const [commandBarHotkeyDraft, setCommandBarHotkeyDraft] = useState(comp.commandBarHotkey);

  useEffect(() => {
    cachedBrowserSession = {
      placeIdInput, servers, nextCursor, flagIcons, activeBrowsePlaceId,
      resolvedGameInfo, sortMode, countryFilter, viewMode, browseError,
    };
  }, [
    placeIdInput, servers, nextCursor, flagIcons, activeBrowsePlaceId,
    resolvedGameInfo, sortMode, countryFilter, viewMode, browseError,
  ]);

  useEffect(() => {
    if (!savedGames.length) setIsManagingGames(false);
    if (!isManagingGames || !savedGames.some((game) => game.placeId === confirmDeleteGamePlaceId)) {
      setConfirmDeleteGamePlaceId(null);
    }
  }, [savedGames, isManagingGames, confirmDeleteGamePlaceId]);

  useEffect(() => {
    const seq = ++resolveSeqRef.current;
    setHopMessage('');
    if (!pid || resolvedGameInfo?.placeId === pid) return;
    const timer = window.setTimeout(async () => {
      try {
        const result = await onInvoke<{ gameInfo?: BrowserGameInfoDto | null }>('companion.games.resolve', { placeId: pid });
        if (seq === resolveSeqRef.current && result?.gameInfo) setResolvedGameInfo(result.gameInfo);
      } catch {
        // The bridge reports errors. Keep the local preview available.
      }
    }, 400);
    return () => {
      window.clearTimeout(timer);
      resolveSeqRef.current++;
    };
  }, [pid, onInvoke, resolvedGameInfo?.placeId]);

  async function saveBrowserGame() {
    const result = await onInvoke<{ saved: boolean }>('companion.games.save', {
      placeId: pid, name: activeGameName, thumbnailUrl: activeGameThumbnailUrl,
    });
    if (result?.saved) onNotify?.(isZh ? '已收藏遊戲' : 'Game saved', 'success');
  }

  async function removeBrowserGame(placeId: number) {
    const result = await onInvoke<{ removed: boolean }>('companion.games.remove', { placeId });
    if (result?.removed) onNotify?.(isZh ? '已移除收藏遊戲' : 'Game removed', 'success');
  }

  const previousPlaceId = useRef(comp.snapshot.placeId);
  useEffect(() => {
    const current = comp.snapshot.placeId;
    if (current === previousPlaceId.current) return;
    previousPlaceId.current = current;
    if (current && current > 0) {
      setPlaceIdInput((value) => value || String(current));
      setNotePlaceId((value) => value || String(current));
    }
  }, [comp.snapshot.placeId]);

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

  function reportBrowseError(errorCode?: string | null) {
    const rateLimited = errorCode === 'RateLimited';
    const message = rateLimited
      ? (isZh ? 'Roblox 伺服器 API 暫時限流，請稍候幾秒後重試。' : 'Roblox server API is temporarily rate-limited. Please retry in a few seconds.')
      : (isZh ? '掃描伺服器失敗，請檢查網路連線後重試。' : 'Failed to scan servers. Please check your connection and retry.');
    setBrowseError(message);
    onNotify?.(message, rateLimited ? 'warning' : 'error');
  }

  const handleBrowse = async (overridePlaceId?: number) => {
    const placeId = overridePlaceId ?? pid;
    if (!placeId) {
      onNotify?.(isZh ? '請輸入有效的 PlaceId 或遊戲連結' : 'Please enter a valid Place ID or game URL.', 'warning');
      return;
    }
    const seq = ++browseSeqRef.current;
    setBrowseError(null);
    setPlaceIdInput(String(placeId));
    setIsBrowsing(true);
    setIsLoadingMore(false);
    setHopMessage('');
    try {
      const page = await onInvoke<BrowsePage>('companion.servers.browse', { placeId, sortByPing: sortMode === 'ping-asc' });
      if (seq !== browseSeqRef.current) return;
      if (page?.gameInfo) setResolvedGameInfo(page.gameInfo);
      if (page?.errorCode != null || !page?.servers) return reportBrowseError(page?.errorCode);
      setServers(page.servers);
      setActiveBrowsePlaceId(placeId);
      setFlagIcons(page.flagIcons ?? {});
      setNextCursor(page.nextCursor ?? null);
      setCountryFilter((filter) => page.servers.some((s) => countryKey(s.countryCode) === filter) ? filter : 'ALL');
    } catch {
      if (seq === browseSeqRef.current) reportBrowseError();
    } finally {
      if (seq === browseSeqRef.current) setIsBrowsing(false);
    }
  };

  const switchGame = (placeId: number) => {
    setCountryFilter('ALL');
    setShowTargets(false);
    setConfirmDeleteGamePlaceId(null);
    void handleBrowse(placeId);
  };

  const handleLoadMore = async () => {
    if (busy || !nextCursor || !hasScan) return;
    const seq = browseSeqRef.current;
    setBrowseError(null);
    setIsLoadingMore(true);
    try {
      const page = await onInvoke<BrowsePage>('companion.servers.browse', {
        placeId: activeBrowsePlaceId, cursor: nextCursor, append: true, sortByPing: sortMode === 'ping-asc',
      });
      if (seq !== browseSeqRef.current) return;
      if (page?.errorCode != null || !page?.servers) return reportBrowseError(page?.errorCode);
      setServers((previous) => {
        const byJob = new Map(previous.map((server) => [server.jobId.toLowerCase(), server]));
        for (const server of page.servers) byJob.set(server.jobId.toLowerCase(), server);
        return Array.from(byJob.values());
      });
      setFlagIcons((previous) => ({ ...previous, ...page.flagIcons }));
      setNextCursor(page.nextCursor ?? null);
    } catch {
      if (seq === browseSeqRef.current) reportBrowseError();
    } finally {
      if (seq === browseSeqRef.current) setIsLoadingMore(false);
    }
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
              disabled={busy}
              onClick={() => void handleBrowse()}
              className="ui-btn"
            >
              <Globe className="h-3.5 w-3.5" />
              {isBrowsing || comp.isLoadingServers ? (isZh ? '掃描中…' : 'Scanning…') : isZh ? '掃描伺服器' : 'Browse'}
            </button>
            <button
              type="button"
              disabled={busy}
              onClick={() => void handleLowestPingHop()}
              className="ui-btn ui-btn-primary"
            >
              <Zap className="h-3.5 w-3.5" />
              {isZh ? '跳至最低 Ping' : 'Hop Lowest Ping'}
            </button>
          </div>
        </div>

        <div className="mb-3 flex items-center gap-3 rounded-[var(--ui-radius-control)] border border-[var(--ui-border)] bg-[var(--ui-surface-elevated)] p-3">
          <GameCover url={activeGameThumbnailUrl} name={activeGameName} />
          <div className="min-w-0 flex-1">
            <div className="truncate text-sm font-bold text-[var(--ui-text)]" title={activeGameName}>{activeGameName}</div>
            <div className="mt-1 flex flex-wrap items-center gap-2 text-[11px] text-[var(--ui-text-muted)]">
              <span className="font-mono-code">PlaceId: {pid || '—'}</span>
              {hasScan && servers.length > 0 && (
                <span className="rounded-full bg-[var(--ui-accent-soft)] px-2 py-0.5 text-[var(--ui-accent)]">
                  {isZh ? `已掃描 ${servers.length} 台` : `${servers.length} scanned`}
                </span>
              )}
            </div>
          </div>
          <button
            type="button"
            disabled={!pid}
            aria-pressed={!!savedGame}
            className="ui-btn shrink-0 !text-xs"
            onClick={() => savedGame ? void removeBrowserGame(pid) : void saveBrowserGame()}
          >
            {savedGame ? <Star className="h-3.5 w-3.5 fill-current text-[var(--ui-accent)]" /> : <Bookmark className="h-3.5 w-3.5" />}
            {savedGame ? (isZh ? '已收藏' : 'Saved') : (isZh ? '收藏遊戲' : 'Save Game')}
          </button>
        </div>

        {browseError && (
          <div
            role="alert"
            className="mb-3 flex items-center justify-between gap-3 rounded-[var(--ui-radius-control)] border border-[var(--ui-warning)]/40 bg-[var(--ui-surface-elevated)] px-3 py-2 text-xs text-[var(--ui-warning)]"
          >
            <span>{browseError}</span>
            <button type="button" className="ui-btn shrink-0 !text-xs" disabled={busy} onClick={() => void handleBrowse()}>
              <RefreshCw className="h-3.5 w-3.5" />
              {isZh ? '重試' : 'Retry'}
            </button>
          </div>
        )}

        <div className="mb-3 flex flex-wrap items-center gap-2 text-xs">
          {savedGames.map((game) => (
            <div
              key={game.placeId}
              className="inline-flex max-w-full items-center rounded-[var(--ui-radius-pill)] border"
              style={{
                borderColor: pid === game.placeId ? 'var(--ui-accent)' : 'var(--ui-border)',
                background: pid === game.placeId ? 'var(--ui-accent-soft)' : 'var(--ui-surface-elevated)',
              }}
            >
              <button
                type="button"
                className="flex min-w-0 cursor-pointer items-center gap-1.5 px-3 py-1 font-semibold text-[var(--ui-text)]"
                onClick={() => switchGame(game.placeId)}
                title={game.name}
              >
                <GameCover small url={game.thumbnailUrl} name={game.name} />
                <span className="max-w-36 truncate">{game.name}</span>
              </button>
              {isManagingGames && (confirmDeleteGamePlaceId === game.placeId ? (
                <div className="flex shrink-0 items-center gap-1.5 px-1">
                  <button
                    type="button"
                    className="ui-btn !border-[var(--ui-danger)] !px-2.5 !py-1 !text-xs !text-[var(--ui-danger)]"
                    onClick={() => {
                      setConfirmDeleteGamePlaceId(null);
                      void removeBrowserGame(game.placeId);
                    }}
                  >
                    {isZh ? '確認刪除' : 'Confirm'}
                  </button>
                  <button type="button" className="ui-btn !px-2 !py-1 !text-xs" onClick={() => setConfirmDeleteGamePlaceId(null)}>
                    {isZh ? '取消' : 'Cancel'}
                  </button>
                </div>
              ) : (
                <button
                  type="button"
                  title={isZh ? '移除遊戲' : 'Remove game'}
                  className="ml-1 shrink-0 cursor-pointer border-l border-[var(--ui-border)] py-1 pl-1.5 pr-2 text-[var(--ui-text-muted)] hover:text-[var(--ui-danger)]"
                  onClick={() => setConfirmDeleteGamePlaceId(game.placeId)}
                >
                  <Trash2 className="h-3.5 w-3.5" />
                </button>
              ))}
            </div>
          ))}
          {savedGames.length > 0 && (
            <button
              type="button"
              className={`ui-btn !px-2 !py-1 !text-xs ${isManagingGames ? 'ui-btn-primary' : ''}`}
              onClick={() => {
                setConfirmDeleteGamePlaceId(null);
                setIsManagingGames(!isManagingGames);
              }}
            >
              {isManagingGames ? (isZh ? '完成' : 'Done') : (isZh ? '管理' : 'Manage')}
            </button>
          )}
          {gameTargets.length > 0 && (
            <button type="button" className="ui-btn !px-2 !py-1 !text-xs" aria-expanded={showTargets} onClick={() => setShowTargets(!showTargets)}>
              {isZh ? '從常用目標匯入' : 'From Saved Targets'}
            </button>
          )}
        </div>
        {showTargets && gameTargets.length > 0 && (
          <div className="mb-3 grid max-h-40 gap-1 overflow-y-auto sm:grid-cols-2">
            {gameTargets.map((item) => (
              <button key={item.id} type="button" className="ui-btn min-w-0 !justify-start !text-xs" onClick={() => switchGame(item.placeId)}>
                <GameCover small url={item.thumbnailUrl} name={item.name} />
                <span className="truncate">{item.name}</span>
                <span className="ml-auto font-mono-code text-[var(--ui-text-muted)]">PlaceId: {item.placeId}</span>
              </button>
            ))}
          </div>
        )}

        {hopMessage && (
          <div
            className="mb-3 flex items-center gap-2 border px-3 py-2 text-xs text-[var(--ui-success)]"
            style={{ borderRadius: 'var(--ui-radius-control)', borderColor: 'var(--ui-border-strong)', background: 'var(--ui-surface-elevated)' }}
          >
            <Sparkles className="h-3.5 w-3.5" />
            {hopMessage}
          </div>
        )}

        {hasScan && servers.length > 0 && (
          <>
            <div className="mb-2 flex flex-wrap items-center gap-2 text-xs">
              <select
                aria-label={isZh ? '排序' : 'Sort servers'}
                className="ui-input !w-auto !py-1 !text-xs"
                value={sortMode}
                onChange={(e) => setSortMode(e.target.value as SortMode)}
              >
                <option value="ping-asc">{isZh ? 'Ping 低到高' : 'Ping low to high'}</option>
                <option value="players-desc">{isZh ? '人數多到少' : 'Most players'}</option>
                <option value="players-asc">{isZh ? '人數少到多' : 'Fewest players'}</option>
                <option value="fps-desc">{isZh ? 'FPS 高到低' : 'Highest FPS'}</option>
              </select>
              <select
                aria-label={isZh ? '地區' : 'Country'}
                className="ui-input !w-auto !py-1 !text-xs"
                value={countryFilter}
                onChange={(e) => setCountryFilter(e.target.value)}
              >
                <option value="ALL">{isZh ? '全部地區' : 'All countries'}</option>
                {[...countryCounts.keys()].filter((key) => key !== 'UNKNOWN').sort().map((key) => (
                  <option key={key} value={key}>{key} ({countryCounts.get(key)})</option>
                ))}
                {countryCounts.has('UNKNOWN') && (
                  <option value="UNKNOWN">{isZh ? '全球 / 未知' : 'Global / Unknown'} ({countryCounts.get('UNKNOWN')})</option>
                )}
              </select>
              {(['list', 'grid'] as const).map((mode) => (
                <button
                  key={mode}
                  type="button"
                  aria-pressed={viewMode === mode}
                  className={`ui-btn !px-2 !py-1 !text-xs ${viewMode === mode ? 'ui-btn-primary' : ''}`}
                  onClick={() => setViewMode(mode)}
                >
                  {mode === 'list' ? (isZh ? '列表' : 'List') : (isZh ? '網格' : 'Grid')}
                </button>
              ))}
              <span className="ml-auto text-[var(--ui-text-muted)]">
                {isZh ? '顯示' : 'Showing'} {displayedServers.length} / {servers.length}
              </span>
            </div>
            <div className={`max-h-[380px] overflow-y-auto pr-1 ${grid ? 'grid gap-2 md:grid-cols-3' : 'space-y-1.5'}`}>
              {displayedServers.map((srv) => {
                const fillPct = srv.maxPlayers > 0 ? Math.min(100, (srv.playing / srv.maxPlayers) * 100) : 0;
                const iso = countryKey(srv.countryCode);
                const region = srv.region || (iso === 'UNKNOWN' ? (isZh ? '全球' : 'Global') : iso);
                const pingColor = srv.pingMs == null ? 'var(--ui-text-muted)' : srv.pingMs < 60
                  ? 'var(--ui-success)' : srv.pingMs < 120 ? 'var(--ui-warning)' : 'var(--ui-danger)';
                return (
                  <div
                    key={srv.jobId}
                    className={`flex flex-wrap items-center justify-between gap-2.5 rounded-[var(--ui-radius-control)] border border-[var(--ui-border)] bg-[var(--ui-surface-elevated)] px-3 py-2 text-xs ${grid ? 'content-between' : ''}`}
                  >
                    <span className="flex min-w-0 flex-1 items-center gap-1.5 font-bold text-[var(--ui-text)]">
                      <CountryFlag countryCode={srv.countryCode} flagIcons={flagIcons} />
                      <span className="truncate" title={region}>{region}</span>
                    </span>
                    <span className={`w-16 text-right font-mono-code font-bold ${grid ? '' : 'order-3'}`} style={{ color: pingColor }}>
                      {srv.pingMs == null ? '—' : `${srv.pingMs} ms`}
                    </span>
                    <div className={`flex items-center gap-3 font-mono-code text-[11px] text-[var(--ui-text-secondary)] ${grid ? 'w-full' : 'w-52'}`}>
                      <span>{srv.playing}/{srv.maxPlayers}</span>
                      <div className="h-1.5 flex-1 overflow-hidden rounded-full bg-[var(--ui-border)]">
                        <div className="h-full rounded-full bg-[var(--ui-accent)]" style={{ width: `${fillPct}%` }} />
                      </div>
                      <span className="w-16 text-right">{srv.fps?.toFixed(1) ?? '—'} FPS</span>
                    </div>
                    <button
                      type="button"
                      className={`ui-btn order-last !py-1 !text-xs ${grid ? 'w-full' : ''}`}
                      onClick={async () => {
                        onIgniteLaunch();
                        const res = await onInvoke<{ launched?: boolean; error?: string }>('launch.target', {
                          targetInput: String(activeBrowsePlaceId), jobId: srv.jobId, replaceExisting: true,
                        });
                        if (res?.launched === false && res.error) onNotify?.(res.error, 'error');
                      }}
                    >
                      <Play className="h-3 w-3" />
                      {isZh ? '跳服加入' : 'Hop & Join'}
                    </button>
                  </div>
                );
              })}
            </div>
          </>
        )}
        {hasScan && !servers.length && !busy && !browseError && (
          <p className="text-xs text-[var(--ui-text-muted)]">{isZh ? '找不到可加入的伺服器' : 'No joinable servers found.'}</p>
        )}
        {hasScan && nextCursor && (
          <button type="button" className="ui-btn mt-2 w-full !text-xs" disabled={busy} onClick={() => void handleLoadMore()}>
            {isLoadingMore ? (isZh ? '載入中…' : 'Loading…') : (isZh ? '載入更多伺服器' : 'Load More Servers')}
          </button>
        )}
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
