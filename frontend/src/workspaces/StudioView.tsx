import { useEffect, useMemo, useRef, useState } from 'react';
import {
  AlertTriangle,
  ArrowDown,
  ArrowUp,
  CheckCircle2,
  Cpu,
  FolderOpen,
  History,
  Music2,
  Package,
  Play,
  Plus,
  RefreshCw,
  RotateCcw,
  ShieldCheck,
  Sliders,
  Sparkles,
  Square,
  Trash2,
} from 'lucide-react';
import type {
  AppStateSnapshotDto,
  ExperienceProfileDto,
  FastFlagDiffDto,
  FastFlagPresetDto,
  FastFlagWorkspacePayload,
  StudioTabId,
} from '../bridge/types';
import { SpotlightCard } from '../components/SpotlightCard';
import { SegmentedPills, SpringSwitch } from '../components/Controls';
import { SlideOverDrawer } from '../components/SlideOverDrawer';
import { FastFlagCommitPill } from '../components/FastFlagCommitPill';

interface StudioViewProps {
  state: AppStateSnapshotDto;
  isZh: boolean;
  onPatch: (patch: Record<string, unknown>) => Promise<void>;
  onInvoke: <T = unknown>(method: string, params?: Record<string, unknown>) => Promise<T>;
  onNotify: (message: string, variant?: 'success' | 'error' | 'warning') => void;
}

const RENDER_API_FLAGS = [
  'FFlagDebugGraphicsPreferD3D11',
  'FFlagDebugGraphicsPreferVulkan',
  'FFlagDebugGraphicsPreferOpenGL',
];

const LIGHTING_FLAGS = [
  'DFFlagDebugRenderForceTechnologyVoxel',
  'DFFlagDebugForceFutureIsBrightPhase2',
  'FFlagDebugForceFutureIsBrightPhase3',
];

const TELEMETRY_FLAGS = [
  'FFlagDebugDisableTelemetryV2Counter',
  'FFlagDebugDisableTelemetryEventIngest',
  'FFlagDebugDisableTelemetryPoint',
];

export function StudioView({ state, isZh, onPatch, onInvoke, onNotify }: StudioViewProps) {
  const skin = state.appearance.uiStyle;
  const intensity = state.appearance.animationIntensity;

  const [tab, setTab] = useState<StudioTabId>('FastFlags');
  const [ffPayload, setFfPayload] = useState<FastFlagWorkspacePayload | null>(null);
  const [stagedFlags, setStagedFlags] = useState<Record<string, string>>({});
  const [drawerOpen, setDrawerOpen] = useState(false);
  const [drawerTab, setDrawerTab] = useState<'catalog' | 'editor' | 'diff' | 'json' | 'snapshots'>('editor');
  const [catalogCategory, setCatalogCategory] = useState<string>('ALL');
  const [catalogSearch, setCatalogSearch] = useState('');
  const [flagSearch, setFlagSearch] = useState('');
  const [newFlagName, setNewFlagName] = useState('');
  const [newFlagValue, setNewFlagValue] = useState('');
  const [rawJsonDraft, setRawJsonDraft] = useState('{}');
  const [jsonError, setJsonError] = useState<string | null>(null);
  const [diffEntries, setDiffEntries] = useState<FastFlagDiffDto[]>([]);
  const [playingSound, setPlayingSound] = useState<string | null>(null);
  const audioRef = useRef<HTMLAudioElement | null>(null);

  const [profileDrawerOpen, setProfileDrawerOpen] = useState(false);
  const [profileError, setProfileError] = useState<string | null>(null);
  const [profileOverridesDraft, setProfileOverridesDraft] = useState('{}');
  const [profileDraft, setProfileDraft] = useState<ExperienceProfileDto>({
    id: '',
    name: '',
    placeId: null,
    universeId: null,
    enabled: true,
    framerateCap: 144,
    graphicsQualityLevel: 5,
    windowTilingMode: 'SingleMonitorGrid',
    companionHudCorner: null,
    companionHudEnabled: false,
    autoMuteBackground: true,
    fastFlagOverrides: {},
    notes: '',
  });

  const syncJsonFromMap = (map: Record<string, string>) => {
    const typed: Record<string, unknown> = {};
    for (const key of Object.keys(map).sort()) {
      const raw = map[key];
      if (raw.toLowerCase() === 'true') typed[key] = true;
      else if (raw.toLowerCase() === 'false') typed[key] = false;
      else if (raw !== '' && !Number.isNaN(Number(raw))) typed[key] = Number(raw);
      else typed[key] = raw;
    }
    setRawJsonDraft(JSON.stringify(typed, null, 2));
    setJsonError(null);
  };

  const loadFastFlags = async () => {
    const res = await onInvoke<FastFlagWorkspacePayload>('studio.fastflags.getAll');
    setFfPayload(res);
    const map: Record<string, string> = {};
    for (const e of res.entries) map[e.name] = e.value;
    setStagedFlags(map);
    syncJsonFromMap(map);
  };

  useEffect(() => {
    void loadFastFlags();
    return () => {
      if (audioRef.current) {
        audioRef.current.pause();
        audioRef.current = null;
      }
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  const baselineMap = useMemo(() => {
    const map: Record<string, string> = {};
    for (const e of ffPayload?.entries ?? []) map[e.name] = e.value;
    return map;
  }, [ffPayload]);

  const stagedChangeCount = useMemo(() => {
    const allKeys = new Set([...Object.keys(baselineMap), ...Object.keys(stagedFlags)]);
    let count = 0;
    for (const k of allKeys) {
      if (baselineMap[k] !== stagedFlags[k]) count++;
    }
    return count;
  }, [baselineMap, stagedFlags]);

  const updateStaged = (updater: (prev: Record<string, string>) => Record<string, string>) => {
    setStagedFlags((prev) => {
      const next = updater(prev);
      syncJsonFromMap(next);
      return next;
    });
  };

  const setFlag = (key: string, value: string | null) => {
    updateStaged((prev) => {
      const next = { ...prev };
      if (value === null) delete next[key];
      else next[key] = value;
      return next;
    });
  };

  const isTrue = (key: string) => stagedFlags[key]?.toLowerCase() === 'true';

  const currentRenderApi = useMemo(() => {
    if (isTrue('FFlagDebugGraphicsPreferVulkan')) return 'Vulkan';
    if (isTrue('FFlagDebugGraphicsPreferD3D11')) return 'D3D11';
    if (isTrue('FFlagDebugGraphicsPreferOpenGL')) return 'OpenGL';
    return 'Auto';
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [stagedFlags]);

  const setRenderApi = (mode: string) => {
    updateStaged((prev) => {
      const next = { ...prev };
      for (const k of RENDER_API_FLAGS) delete next[k];
      if (mode === 'Vulkan') next.FFlagDebugGraphicsPreferVulkan = 'True';
      else if (mode === 'D3D11') next.FFlagDebugGraphicsPreferD3D11 = 'True';
      else if (mode === 'OpenGL') next.FFlagDebugGraphicsPreferOpenGL = 'True';
      return next;
    });
  };

  const currentLighting = useMemo(() => {
    if (isTrue('DFFlagDebugRenderForceTechnologyVoxel')) return 'Voxel';
    if (isTrue('DFFlagDebugForceFutureIsBrightPhase2')) return 'ShadowMap';
    if (isTrue('FFlagDebugForceFutureIsBrightPhase3')) return 'Future';
    return 'Default';
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [stagedFlags]);

  const setLighting = (mode: string) => {
    updateStaged((prev) => {
      const next = { ...prev };
      for (const k of LIGHTING_FLAGS) delete next[k];
      if (mode === 'Voxel') next.DFFlagDebugRenderForceTechnologyVoxel = 'True';
      else if (mode === 'ShadowMap') next.DFFlagDebugForceFutureIsBrightPhase2 = 'True';
      else if (mode === 'Future') next.FFlagDebugForceFutureIsBrightPhase3 = 'True';
      return next;
    });
  };

  const currentMsaa = stagedFlags.FIntDebugForceMSAASamples ?? 'Default';
  const currentTexture =
    stagedFlags.DFFlagTextureQualityOverrideEnabled?.toLowerCase() === 'true'
      ? stagedFlags.DFIntTextureQualityOverride ?? '3'
      : 'Default';
  const currentFpsCap = stagedFlags.DFIntTaskSchedulerTargetFps ?? '';
  const currentFrm = stagedFlags.DFIntDebugFRMQualityLevelOverride ?? '';
  const telemetryDisabled = TELEMETRY_FLAGS.every((k) => stagedFlags[k]?.toLowerCase() === 'true');

  const toggleTelemetry = (disable: boolean) => {
    updateStaged((prev) => {
      const next = { ...prev };
      for (const k of TELEMETRY_FLAGS) {
        if (disable) next[k] = 'True';
        else delete next[k];
      }
      return next;
    });
  };

  const computeDiffPreview = async () => {
    const res = await onInvoke<{ diffs: FastFlagDiffDto[] }>('studio.fastflags.previewDiff', {
      flags: stagedFlags,
    });
    setDiffEntries(res.diffs || []);
    setDrawerTab('diff');
    setDrawerOpen(true);
  };

  const commitStagedFlags = async () => {
    const res = await onInvoke<{ payload: FastFlagWorkspacePayload }>('studio.fastflags.applyBatch', {
      flags: stagedFlags,
      createSnapshot: true,
      snapshotLabel: `Studio ${new Date().toLocaleTimeString()}`,
    });
    if (res?.payload) {
      setFfPayload(res.payload);
      const map: Record<string, string> = {};
      for (const e of res.payload.entries) map[e.name] = e.value;
      setStagedFlags(map);
      syncJsonFromMap(map);
      onNotify(isZh ? 'FastFlags 已套用並建立快照' : 'FastFlags applied with snapshot');
    }
  };

  const togglePresetInStaged = (preset: FastFlagPresetDto) => {
    updateStaged((prev) => {
      const next = { ...prev };
      const currentlyActive = next[preset.flagName]?.toLowerCase() === preset.defaultValue.toLowerCase();
      if (currentlyActive) {
        delete next[preset.flagName];
        return next;
      }
      if (preset.mutualExclusionGroup) {
        for (const peer of state.studio.fastFlagPresets) {
          if (peer.mutualExclusionGroup === preset.mutualExclusionGroup && peer.flagName !== preset.flagName) {
            delete next[peer.flagName];
          }
        }
      }
      next[preset.flagName] = preset.defaultValue;
      return next;
    });
  };

  const isPresetActive = (preset: FastFlagPresetDto) =>
    stagedFlags[preset.flagName]?.toLowerCase() === preset.defaultValue.toLowerCase();

  const filteredFlagKeys = useMemo(() => {
    const q = flagSearch.trim().toLowerCase();
    return Object.keys(stagedFlags)
      .filter((k) => !q || k.toLowerCase().includes(q) || stagedFlags[k].toLowerCase().includes(q))
      .sort();
  }, [stagedFlags, flagSearch]);

  const catalogCategories = useMemo(() => {
    const map = new Map<string, string>();
    for (const p of state.studio.fastFlagPresets) {
      if (!map.has(p.category)) {
        map.set(p.category, p.categoryLabel || p.category);
      }
    }
    return Array.from(map.entries());
  }, [state.studio.fastFlagPresets]);

  const filteredCatalog = useMemo(() => {
    const q = catalogSearch.trim().toLowerCase();
    return state.studio.fastFlagPresets.filter((p) => {
      if (catalogCategory !== 'ALL' && p.category !== catalogCategory) return false;
      if (!q) return true;
      return (
        p.title.toLowerCase().includes(q) ||
        p.description.toLowerCase().includes(q) ||
        p.flagName.toLowerCase().includes(q)
      );
    });
  }, [state.studio.fastFlagPresets, catalogCategory, catalogSearch]);

  const safetyColor = (level: string) => {
    if (level === 'AllowlistSafe') return 'var(--ui-success)';
    if (level === 'VisualRisky') return 'var(--ui-warning)';
    return 'var(--ui-danger)';
  };

  const stopPreviewAudio = () => {
    if (audioRef.current) {
      audioRef.current.pause();
      audioRef.current = null;
    }
    setPlayingSound(null);
  };

  const handlePreviewSound = async (preset: string) => {
    if (playingSound === preset) {
      stopPreviewAudio();
      return;
    }
    stopPreviewAudio();
    const res = await onInvoke<{ played: boolean; audioDataUrl?: string | null }>('studio.sounds.preview', { preset });
    if (!res?.audioDataUrl) {
      onNotify(isZh ? '無法載入音效試聽檔' : 'Unable to load sound preview', 'warning');
      return;
    }
    const audio = new Audio(res.audioDataUrl);
    audioRef.current = audio;
    setPlayingSound(preset);
    audio.onended = () => setPlayingSound(null);
    audio.onerror = () => {
      setPlayingSound(null);
      onNotify(isZh ? '音訊播放失敗' : 'Audio playback failed', 'error');
    };
    void audio.play().catch(() => {
      setPlayingSound(null);
      onNotify(isZh ? '音訊播放失敗' : 'Audio playback failed', 'error');
    });
  };

  const cursorOptions = [
    { id: 'Default', label: isZh ? '現代預設' : 'Default' },
    { id: 'Classic2006', label: isZh ? '2006 經典' : '2006 Classic' },
    { id: 'Classic2013', label: isZh ? '2013 經典' : '2013 Classic' },
  ];

  const renderChoicePills = (
    items: { value: string; label: string }[],
    activeValue: string,
    onSelect: (v: string) => void
  ) => (
    <div className="flex flex-wrap gap-1.5">
      {items.map((it) => {
        const active = activeValue === it.value;
        return (
          <button
            key={it.value}
            type="button"
            onClick={() => onSelect(it.value)}
            className={`ui-btn !px-2.5 !py-1 !text-xs ${active ? 'ui-btn-primary' : ''}`}
          >
            {it.label}
          </button>
        );
      })}
    </div>
  );

  return (
    <div className="space-y-4 pb-24">
      {/* Studio Sub-Navigation Header */}
      <SpotlightCard skin={skin} intensity={intensity} className="flex flex-wrap items-center justify-between gap-3 p-4">
        <div>
          <h2 className="font-display text-xl font-black text-[var(--ui-text)]">
            {isZh ? '客製化與引擎調校工作室' : 'Customization Studio'}
          </h2>
          <p className="text-xs text-[var(--ui-text-muted)]">
            {isZh
              ? '白話效能／畫質調校 · 進階 FastFlags 安全檢查＋快照 · 遊戲設定檔 · 模組與音效'
              : 'Plain-language graphics & FPS tweaks · Safe FastFlags · Profiles · ModPacks & Audio'}
          </p>
        </div>

        <div className="relative z-10 shrink-0">
          <SegmentedPills
            layoutId="studio-sub-tab"
            skin={skin}
            value={tab}
            onChange={setTab}
            items={[
              { value: 'FastFlags', label: isZh ? `畫質與效能 (${Object.keys(stagedFlags).length})` : `Tweaks (${Object.keys(stagedFlags).length})` },
              { value: 'Profiles', label: isZh ? `遊戲設定檔 (${state.studio.experienceProfiles.length})` : `Profiles (${state.studio.experienceProfiles.length})` },
              { value: 'Mods', label: isZh ? `模組包 (${state.studio.modPacks.length})` : `Mod Packs (${state.studio.modPacks.length})` },
              { value: 'Sounds', label: isZh ? '音效與外觀包' : 'Sounds & Assets' },
            ]}
          />
        </div>
      </SpotlightCard>

      {/* TAB 1: TWO-TIER FASTFLAGS (Plain-Language Controls + Advanced Drawer) */}
      {tab === 'FastFlags' && (
        <div className="space-y-4">
          <SpotlightCard skin={skin} intensity={intensity} className="flex flex-wrap items-center justify-between gap-4 p-4">
            <div className="min-w-[220px] max-w-xl flex-1">
              <SpringSwitch
                checked={state.studio.useFastFlagManager}
                onChange={(v) => void onPatch({ useFastFlagManager: v })}
                skin={skin}
                intensity={intensity}
                label={isZh ? '啟用 FastFlag 引擎設定覆寫' : 'Enable FastFlag Engine Overrides'}
                description={
                  isZh
                    ? '開啟後下方所有畫質、幀率與優化開關才會套用至 Roblox 啟動設定'
                    : 'Applies graphics, FPS & optimization tweaks below to ClientAppSettings.json'
                }
              />
            </div>
            <div className="relative z-10 flex shrink-0 flex-wrap items-center gap-2">
              <button
                type="button"
                data-testid="open-flag-editor-drawer"
                onClick={() => {
                  syncJsonFromMap(stagedFlags);
                  setDrawerTab('editor');
                  setDrawerOpen(true);
                }}
                className="ui-btn ui-btn-primary"
              >
                <Sliders className="h-4 w-4" />
                {isZh ? '進階 FastFlag 原始編輯器' : 'Advanced FastFlag Editor'}
              </button>
              <button
                type="button"
                onClick={() => {
                  setDrawerTab('snapshots');
                  setDrawerOpen(true);
                }}
                className="ui-btn"
              >
                <History className="h-4 w-4" />
                {isZh ? `還原快照 (${ffPayload?.snapshots.length ?? 0})` : `Snapshots (${ffPayload?.snapshots.length ?? 0})`}
              </button>
            </div>
          </SpotlightCard>

          <div className="grid gap-4 lg:grid-cols-2">
            {/* Group 1: Graphics & Rendering */}
            <SpotlightCard skin={skin} intensity={intensity} className="space-y-4 p-5">
              <div>
                <h3 className="font-display text-base font-bold text-[var(--ui-text)]">
                  {isZh ? '畫質與渲染引擎' : 'Graphics & Rendering Engine'}
                </h3>
                <p className="text-xs text-[var(--ui-text-muted)]">
                  {isZh ? '選擇圖形 API、反鋸齒、光照與貼圖品質，隨時可點「預設」還原' : 'Choose graphics API, MSAA, lighting and texture quality'}
                </p>
              </div>

              <div className="space-y-1.5">
                <div className="text-xs font-semibold text-[var(--ui-text)]">
                  {isZh ? '渲染引擎模式 (Rendering API)' : 'Rendering API'}
                </div>
                <div className="text-[11px] text-[var(--ui-text-muted)]">
                  {isZh ? 'Vulkan 適合新顯示卡與 AMD 衝幀；Direct3D 11 最穩定' : 'Vulkan can boost FPS on modern GPUs; Direct3D 11 is most stable'}
                </div>
                {renderChoicePills(
                  [
                    { value: 'Auto', label: isZh ? '自動預設' : 'Auto' },
                    { value: 'D3D11', label: 'Direct3D 11' },
                    { value: 'Vulkan', label: 'Vulkan' },
                    { value: 'OpenGL', label: 'OpenGL' },
                  ],
                  currentRenderApi,
                  setRenderApi
                )}
              </div>

              <div className="space-y-1.5">
                <div className="text-xs font-semibold text-[var(--ui-text)]">
                  {isZh ? '邊緣反鋸齒 (MSAA)' : 'Antialiasing (MSAA)'}
                </div>
                <div className="text-[11px] text-[var(--ui-text-muted)]">
                  {isZh ? '關閉 (0x) 效能最好，提高倍數可消除邊緣鋸齒' : '0x gives maximum FPS; higher samples smooth jagged edges'}
                </div>
                {renderChoicePills(
                  [
                    { value: 'Default', label: isZh ? '預設' : 'Default' },
                    { value: '0', label: isZh ? '關閉 (0x)' : 'Off (0x)' },
                    { value: '2', label: '2x' },
                    { value: '4', label: '4x' },
                    { value: '8', label: '8x' },
                  ],
                  currentMsaa,
                  (v) => setFlag('FIntDebugForceMSAASamples', v === 'Default' ? null : v)
                )}
              </div>

              <div className="space-y-1.5">
                <div className="text-xs font-semibold text-[var(--ui-text)]">
                  {isZh ? '光影照明技術 (Lighting)' : 'Lighting Technology'}
                </div>
                <div className="text-[11px] text-[var(--ui-text-muted)]">
                  {isZh ? '「體素」最輕量順暢；「未來照明」光影最逼真但較吃顯卡' : 'Voxel is fastest; Future offers dynamic shadows at higher GPU cost'}
                </div>
                {renderChoicePills(
                  [
                    { value: 'Default', label: isZh ? '跟隨遊戲' : 'Game Default' },
                    { value: 'Voxel', label: isZh ? '體素 (極速)' : 'Voxel (Fast)' },
                    { value: 'ShadowMap', label: isZh ? '陰影貼圖 (均衡)' : 'ShadowMap' },
                    { value: 'Future', label: isZh ? '未來照明 (高畫質)' : 'Future' },
                  ],
                  currentLighting,
                  setLighting
                )}
              </div>

              <div className="space-y-1.5">
                <div className="text-xs font-semibold text-[var(--ui-text)]">
                  {isZh ? '貼圖材質解析度' : 'Texture Quality'}
                </div>
                {renderChoicePills(
                  [
                    { value: 'Default', label: isZh ? '預設' : 'Default' },
                    { value: '0', label: isZh ? '極低省顯存 (0)' : 'Lowest (0)' },
                    { value: '1', label: isZh ? '低 (1)' : 'Low (1)' },
                    { value: '2', label: isZh ? '中 (2)' : 'Medium (2)' },
                    { value: '3', label: isZh ? '最高 (3)' : 'High (3)' },
                  ],
                  currentTexture,
                  (v) => {
                    updateStaged((prev) => {
                      const next = { ...prev };
                      if (v === 'Default') {
                        delete next.DFFlagTextureQualityOverrideEnabled;
                        delete next.DFIntTextureQualityOverride;
                      } else {
                        next.DFFlagTextureQualityOverrideEnabled = 'True';
                        next.DFIntTextureQualityOverride = v;
                      }
                      return next;
                    });
                  }
                )}
              </div>

              <div className="space-y-2.5 border-t pt-3" style={{ borderColor: 'var(--ui-border)' }}>
                <SpringSwitch
                  checked={isTrue('FFlagDisablePostFx')}
                  onChange={(v) => setFlag('FFlagDisablePostFx', v ? 'True' : null)}
                  skin={skin}
                  intensity={intensity}
                  label={isZh ? '關閉後製特效 (泛光／景深／模糊)' : 'Disable Post-Processing FX'}
                  description={isZh ? '畫面更乾淨銳利，同時減少顯示卡負擔' : 'Removes bloom, blur and color grading'}
                />
                <SpringSwitch
                  checked={isTrue('FFlagRenderNoClouds')}
                  onChange={(v) => setFlag('FFlagRenderNoClouds', v ? 'True' : null)}
                  skin={skin}
                  intensity={intensity}
                  label={isZh ? '關閉天空動態雲層' : 'Disable Dynamic Sky Clouds'}
                />
                <SpringSwitch
                  checked={isTrue('FFlagDebugSkyGray')}
                  onChange={(v) => setFlag('FFlagDebugSkyGray', v ? 'True' : null)}
                  skin={skin}
                  intensity={intensity}
                  label={isZh ? '純灰極簡天空盒 (極限省 GPU)' : 'Flat Gray Skybox (Max FPS)'}
                />
              </div>
            </SpotlightCard>

            {/* Group 2, 3, 4: Performance + Window + Privacy */}
            <div className="space-y-4">
              <SpotlightCard skin={skin} intensity={intensity} delay={0.04} className="space-y-4 p-5">
                <div>
                  <h3 className="font-display text-base font-bold text-[var(--ui-text)]">
                    {isZh ? '效能與幀率上限' : 'Performance & Frame Rate'}
                  </h3>
                  <p className="text-xs text-[var(--ui-text-muted)]">
                    {isZh ? '設定目標 FPS 與簡化運算，提升低配或高刷新率螢幕流暢度' : 'Configure target FPS cap and lightweight rendering tweaks'}
                  </p>
                </div>

                <div className="space-y-1.5">
                  <div className="flex items-center justify-between gap-2">
                    <span className="text-xs font-semibold text-[var(--ui-text)]">
                      {isZh ? '目標 FPS 上限覆寫' : 'Target FPS Cap Override'}
                    </span>
                    <input
                      type="number"
                      min={0}
                      max={1000}
                      value={currentFpsCap}
                      onChange={(e) => setFlag('DFIntTaskSchedulerTargetFps', e.target.value ? e.target.value : null)}
                      placeholder={isZh ? '預設' : 'Default'}
                      className="ui-input !w-24 !py-1 text-right font-mono-code !text-xs"
                    />
                  </div>
                  {renderChoicePills(
                    [
                      { value: '', label: isZh ? '預設' : 'Default' },
                      { value: '60', label: '60' },
                      { value: '120', label: '120' },
                      { value: '144', label: '144' },
                      { value: '240', label: '240' },
                      { value: '360', label: '360' },
                    ],
                    currentFpsCap,
                    (v) => setFlag('DFIntTaskSchedulerTargetFps', v === '' ? null : v)
                  )}
                </div>

                <div className="space-y-1.5">
                  <div className="flex items-center justify-between gap-2">
                    <span className="text-xs font-semibold text-[var(--ui-text)]">
                      {isZh ? '鎖定渲染畫質等級 (FRM 1–21)' : 'Lock FRM Quality Level (1–21)'}
                    </span>
                    <input
                      type="number"
                      min={1}
                      max={21}
                      value={currentFrm}
                      onChange={(e) => setFlag('DFIntDebugFRMQualityLevelOverride', e.target.value ? e.target.value : null)}
                      placeholder={isZh ? '自動' : 'Auto'}
                      className="ui-input !w-24 !py-1 text-right font-mono-code !text-xs"
                    />
                  </div>
                  <div className="text-[11px] text-[var(--ui-text-muted)]">
                    {isZh ? '1 畫質最低但視距最短最順暢；21 最高；留空跟隨遊戲設定' : '1 = lowest/fastest, 21 = highest; blank = default'}
                  </div>
                </div>

                <SpringSwitch
                  checked={isTrue('FFlagDebugDisplayFPS')}
                  onChange={(v) => setFlag('FFlagDebugDisplayFPS', v ? 'True' : null)}
                  skin={skin}
                  intensity={intensity}
                  label={isZh ? '在遊戲左上角顯示即時 FPS 數據' : 'Show Built-in Debug FPS Counter'}
                />
                <SpringSwitch
                  checked={isTrue('DFFlagDebugPauseVoxelizer')}
                  onChange={(v) => setFlag('DFFlagDebugPauseVoxelizer', v ? 'True' : null)}
                  skin={skin}
                  intensity={intensity}
                  label={isZh ? '暫停動態光照體素計算 (大幅提升 FPS)' : 'Pause Lighting Voxelizer (Boost FPS)'}
                />
                <SpringSwitch
                  checked={stagedFlags.FIntGrassMovementReducedMotionFactor === '0'}
                  onChange={(v) => setFlag('FIntGrassMovementReducedMotionFactor', v ? '0' : null)}
                  skin={skin}
                  intensity={intensity}
                  label={isZh ? '停止草地隨風擺動動畫' : 'Stop Grass Wind Animation'}
                />
              </SpotlightCard>

              <SpotlightCard skin={skin} intensity={intensity} delay={0.08} className="space-y-3.5 p-5">
                <h3 className="font-display text-base font-bold text-[var(--ui-text)]">
                  {isZh ? '視窗顯示與隱私優化' : 'Window Display & Telemetry'}
                </h3>
                <SpringSwitch
                  checked={isTrue('DFFlagDisableDPIScale')}
                  onChange={(v) => setFlag('DFFlagDisableDPIScale', v ? 'True' : null)}
                  skin={skin}
                  intensity={intensity}
                  label={isZh ? '停用 Windows 高 DPI 模糊縮放' : 'Disable High-DPI Scaling'}
                  description={isZh ? '高解析度螢幕下維持 1:1 銳利畫面不糊化' : 'Keeps 1:1 crisp pixels on 1440p/4K displays'}
                />
                <SpringSwitch
                  checked={stagedFlags.FFlagHandleAltEnterFullscreenManually?.toLowerCase() === 'false'}
                  onChange={(v) => setFlag('FFlagHandleAltEnterFullscreenManually', v ? 'False' : null)}
                  skin={skin}
                  intensity={intensity}
                  label={isZh ? '啟用原生 Alt+Enter 切換全螢幕' : 'Allow Native Alt+Enter Fullscreen'}
                />
                <SpringSwitch
                  checked={telemetryDisabled}
                  onChange={toggleTelemetry}
                  skin={skin}
                  intensity={intensity}
                  label={isZh ? '停用 Roblox 遙測與診斷資料回傳' : 'Disable Roblox Telemetry & Diagnostics'}
                  description={isZh ? '減少背景分析封包傳送（一次關閉 3 項遙測旗標）' : 'Disables V2 counter, event ingest & point telemetry'}
                />
              </SpotlightCard>
            </div>
          </div>
        </div>
      )}

      {/* TAB 2: EXPERIENCE PROFILES */}
      {tab === 'Profiles' && (
        <SpotlightCard skin={skin} intensity={intensity} className="p-5">
          <div className="mb-4 flex flex-wrap items-center justify-between gap-2">
            <div>
              <h3 className="font-display text-base font-bold text-[var(--ui-text)]">
                {isZh ? '遊戲體驗自動設定檔 (Experience Profiles)' : 'Experience Auto-Profiles'}
              </h3>
              <p className="text-xs text-[var(--ui-text-muted)]">
                {isZh ? '依照 PlaceId 在啟動前自動套用專屬 FPS、畫質、視窗排版與 FastFlags，結束後自動還原' : 'Automatically apply per-PlaceId FPS, quality, tiling & FastFlags on launch'}
              </p>
            </div>
            <button
              type="button"
              onClick={() => {
                setProfileError(null);
                setProfileOverridesDraft('{}');
                setProfileDraft({
                  id: '',
                  name: '',
                  placeId: null,
                  universeId: null,
                  enabled: true,
                  framerateCap: 144,
                  graphicsQualityLevel: 5,
                  windowTilingMode: 'SingleMonitorGrid',
                  companionHudCorner: null,
                  companionHudEnabled: false,
                  autoMuteBackground: true,
                  fastFlagOverrides: {},
                  notes: '',
                });
                setProfileDrawerOpen(true);
              }}
              className="ui-btn ui-btn-primary"
            >
              <Plus className="h-4 w-4" />
              {isZh ? '新增遊戲設定檔' : 'New Profile'}
            </button>
          </div>

          <div className="grid gap-3 md:grid-cols-2">
            {state.studio.experienceProfiles.map((prof) => {
              const isDef = state.studio.activeDefaultProfileId === prof.id;
              return (
                <div
                  key={prof.id}
                  className="flex flex-col justify-between gap-3 border p-4"
                  style={{
                    borderRadius: 'var(--ui-radius-control)',
                    background: 'var(--ui-surface-elevated)',
                    borderColor: isDef ? 'var(--ui-accent)' : 'var(--ui-border)',
                  }}
                >
                  <div>
                    <div className="flex items-center justify-between gap-2">
                      <span className="text-[15px] font-bold text-[var(--ui-text)]">{prof.name}</span>
                      {isDef && (
                        <span
                          className="px-2 py-0.5 text-[10px] font-bold uppercase"
                          style={{ borderRadius: 'var(--ui-radius-pill)', background: 'var(--ui-accent-soft)', color: 'var(--ui-accent)' }}
                        >
                          {isZh ? '預設' : 'DEFAULT'}
                        </span>
                      )}
                    </div>
                    <div className="mt-1 font-mono-code text-[11px] text-[var(--ui-text-muted)]">
                      {isZh
                        ? `PlaceId: ${prof.placeId ?? '不限'} · FPS: ${prof.framerateCap ?? '原生'} · 畫質: ${prof.graphicsQualityLevel ?? '原生'}`
                        : `PlaceId: ${prof.placeId ?? 'Any'} · FPS: ${prof.framerateCap ?? 'Native'} · Quality: ${prof.graphicsQualityLevel ?? 'Native'}`}
                    </div>
                    {prof.notes && <div className="mt-1.5 text-xs text-[var(--ui-text-secondary)]">{prof.notes}</div>}
                  </div>
                  <div className="flex items-center justify-between gap-2 border-t pt-2.5" style={{ borderColor: 'var(--ui-border)' }}>
                    <button
                      type="button"
                      onClick={() => void onInvoke('studio.profiles.setDefault', { profileId: isDef ? null : prof.id })}
                      className="ui-btn !px-3 !py-1 !text-xs"
                    >
                      {isDef ? (isZh ? '取消預設' : 'Unset Default') : (isZh ? '設為預設' : 'Set Default')}
                    </button>
                    <div className="flex items-center gap-1.5">
                      <button
                        type="button"
                        onClick={() => {
                          setProfileError(null);
                          setProfileDraft({
                            ...prof,
                            companionHudEnabled: prof.companionHudEnabled ?? Boolean(prof.companionHudCorner),
                          });
                          setProfileOverridesDraft(JSON.stringify(prof.fastFlagOverrides || {}, null, 2));
                          setProfileDrawerOpen(true);
                        }}
                        className="ui-btn !px-3 !py-1 !text-xs"
                      >
                        {isZh ? '編輯' : 'Edit'}
                      </button>
                      <button
                        type="button"
                        onClick={() => void onInvoke('studio.profiles.delete', { profileId: prof.id })}
                        className="ui-btn !p-1.5 hover:!text-rose-400"
                      >
                        <Trash2 className="h-3.5 w-3.5" />
                      </button>
                    </div>
                  </div>
                </div>
              );
            })}
            {state.studio.experienceProfiles.length === 0 && (
              <div
                className="col-span-full border border-dashed py-8 text-center text-xs text-[var(--ui-text-muted)]"
                style={{ borderColor: 'var(--ui-border)', borderRadius: 'var(--ui-radius-control)' }}
              >
                {isZh ? '尚未建立遊戲設定檔。點右上角可依不同遊戲 PlaceId 自動切換畫質與幀率。' : 'No experience profiles yet. Click New Profile to configure per-game overrides.'}
              </div>
            )}
          </div>
        </SpotlightCard>
      )}

      {/* TAB 3: MODULAR MOD PACKS */}
      {tab === 'Mods' && (
        <SpotlightCard skin={skin} intensity={intensity} className="p-5">
          <div className="mb-4 flex flex-wrap items-center justify-between gap-2">
            <div>
              <h3 className="font-display text-base font-bold text-[var(--ui-text)]">
                {isZh ? '外觀模組包管理 (Mod Packs)' : 'Modular Mod Packs & Conflict Resolver'}
              </h3>
              <p className="text-xs text-[var(--ui-text-muted)]">
                {isZh
                  ? '將模組資料夾放入 ModPacks 資料夾後點「重新掃描」；越上方的模組優先權越高，相同檔案會自動比對 MD5'
                  : 'Place pack folders inside ModPacks and click Refresh. Higher packs win file conflicts.'}
              </p>
            </div>
            <div className="flex flex-wrap items-center gap-2">
              <button
                type="button"
                onClick={async () => {
                  await onInvoke('studio.mods.refresh');
                  onNotify(isZh ? '已重新掃描模組資料夾' : 'Mod packs rescanned');
                }}
                className="ui-btn"
              >
                <RefreshCw className="h-4 w-4" />
                {isZh ? '重新掃描' : 'Refresh'}
              </button>
              <button type="button" onClick={() => void onInvoke('studio.mods.openFolder')} className="ui-btn">
                <FolderOpen className="h-4 w-4" />
                {isZh ? '開啟資料夾' : 'Open Folder'}
              </button>
              <button
                type="button"
                onClick={async () => {
                  await onInvoke('studio.mods.apply');
                  onNotify(isZh ? '已套用模組疊層至遊戲目錄' : 'Mod overlay applied');
                }}
                className="ui-btn ui-btn-primary"
              >
                <CheckCircle2 className="h-4 w-4" />
                {isZh ? '立即套用模組' : 'Apply Overlay'}
              </button>
            </div>
          </div>

          {state.studio.modConflicts.filter((c) => !c.isIdenticalHash).length > 0 && (
            <div
              className="mb-4 flex items-start gap-2.5 border p-3 text-xs"
              style={{
                borderRadius: 'var(--ui-radius-control)',
                background: 'rgba(245, 158, 11, 0.12)',
                borderColor: 'rgba(245, 158, 11, 0.4)',
                color: 'var(--ui-warning)',
              }}
            >
              <AlertTriangle className="mt-0.5 h-4 w-4 shrink-0" />
              <div className="whitespace-pre-line">{state.studio.modConflictsSummary}</div>
            </div>
          )}

          <div className="space-y-2.5">
            {state.studio.modPacks.map((pack, idx) => (
              <div
                key={pack.id}
                className="flex items-center justify-between gap-4 border px-4 py-3"
                style={{
                  borderRadius: 'var(--ui-radius-control)',
                  background: 'var(--ui-surface-elevated)',
                  borderColor: pack.enabled ? 'var(--ui-border-strong)' : 'var(--ui-border)',
                }}
              >
                <div className="flex min-w-0 items-center gap-3">
                  <Package className="h-4 w-4 shrink-0 text-[var(--ui-accent)]" />
                  <div className="min-w-0">
                    <div className="flex items-center gap-2">
                      <span className="font-mono-code text-xs text-[var(--ui-accent)]">#{idx + 1}</span>
                      <span className="truncate text-[13.5px] font-bold text-[var(--ui-text)]">{pack.name}</span>
                      <span className="text-[11px] text-[var(--ui-text-muted)]">
                        ({pack.fileCount} {isZh ? '個檔案' : 'files'})
                      </span>
                    </div>
                    {pack.description && <div className="truncate text-xs text-[var(--ui-text-muted)]">{pack.description}</div>}
                  </div>
                </div>

                <div className="flex items-center gap-2">
                  <button
                    type="button"
                    disabled={idx === 0}
                    onClick={() => void onInvoke('studio.mods.movePriority', { packId: pack.id, delta: -1 })}
                    className="ui-btn !p-1.5"
                  >
                    <ArrowUp className="h-3.5 w-3.5" />
                  </button>
                  <button
                    type="button"
                    disabled={idx === state.studio.modPacks.length - 1}
                    onClick={() => void onInvoke('studio.mods.movePriority', { packId: pack.id, delta: 1 })}
                    className="ui-btn !p-1.5"
                  >
                    <ArrowDown className="h-3.5 w-3.5" />
                  </button>
                  <div className="w-14">
                    <SpringSwitch
                      checked={pack.enabled}
                      onChange={(en) => void onInvoke('studio.mods.toggle', { packId: pack.id, enabled: en })}
                      skin={skin}
                      intensity={intensity}
                    />
                  </div>
                </div>
              </div>
            ))}
            {state.studio.modPacks.length === 0 && (
              <div
                className="border border-dashed py-8 text-center text-xs text-[var(--ui-text-muted)]"
                style={{ borderColor: 'var(--ui-border)', borderRadius: 'var(--ui-radius-control)' }}
              >
                {isZh ? '尚未偵測到 Mod Pack，請點上方「開啟資料夾」放入模組子資料夾後再按「重新掃描」。' : 'No ModPacks found yet. Open the ModPacks folder to add packs, then click Refresh.'}
              </div>
            )}
          </div>
        </SpotlightCard>
      )}

      {/* TAB 4: SOUNDS & LEGACY ASSETS */}
      {tab === 'Sounds' && (
        <div className="space-y-4">
          <SpotlightCard skin={skin} intensity={intensity} className="p-5">
            <h3 className="mb-3 font-display text-base font-bold text-[var(--ui-text)]">
              {isZh ? '內建經典音效包 (可點擊試聽)' : 'Built-In Sound Packs (Live Preview)'}
            </h3>
            <div className="grid gap-3 sm:grid-cols-2 lg:grid-cols-3">
              {state.studio.soundPacks.map((sp) => {
                const active = state.studio.selectedSoundPack === sp.preset;
                const isPlaying = playingSound === sp.preset;
                return (
                  <div
                    key={sp.preset}
                    onClick={() => void onPatch({ selectedSoundPack: sp.preset })}
                    className="flex cursor-pointer flex-col justify-between gap-3 border p-4 transition-[border-color,transform]"
                    style={{
                      borderRadius: 'var(--ui-radius-control)',
                      background: active ? 'var(--ui-accent-soft)' : 'var(--ui-surface-elevated)',
                      borderColor: active ? 'var(--ui-accent)' : 'var(--ui-border)',
                    }}
                  >
                    <div>
                      <div className="flex items-center justify-between">
                        <span className="text-[14px] font-bold text-[var(--ui-text)]">{sp.displayName}</span>
                        <Music2 className="h-4 w-4 text-[var(--ui-accent)]" />
                      </div>
                      <p className="mt-1 text-xs text-[var(--ui-text-muted)]">{sp.description}</p>
                    </div>
                    {sp.hasPreview && (
                      <button
                        type="button"
                        onClick={(e) => {
                          e.stopPropagation();
                          void handlePreviewSound(sp.preset);
                        }}
                        className="ui-btn !px-3 !py-1.5 !text-xs self-start"
                      >
                        {isPlaying ? (
                          <Square className="h-3 w-3 text-[var(--ui-accent)]" />
                        ) : (
                          <Play className="h-3 w-3" />
                        )}
                        {isPlaying ? (isZh ? '停止試聽' : 'Stop') : (isZh ? '試聽音效' : 'Preview')}
                      </button>
                    )}
                  </div>
                );
              })}
            </div>
          </SpotlightCard>

          <SpotlightCard skin={skin} intensity={intensity} delay={0.06} className="space-y-4 p-5">
            <h3 className="font-display text-base font-bold text-[var(--ui-text)]">
              {isZh ? '字型、經典游標、死亡音效與角色背景' : 'Font, Cursor, Death Sound & Legacy Assets'}
            </h3>
            <div className="grid gap-3 md:grid-cols-3">
              <div className="space-y-2 border p-3.5" style={{ borderRadius: 'var(--ui-radius-control)', borderColor: 'var(--ui-border)', background: 'var(--ui-surface-elevated)' }}>
                <div className="text-xs font-bold text-[var(--ui-text)]">{isZh ? '自訂字型' : 'Custom Font'}</div>
                <div className="truncate text-[11px] text-[var(--ui-text-muted)]">{state.studio.currentFontStatus}</div>
                <div className="flex gap-2">
                  <button type="button" onClick={() => void onInvoke('studio.mods.applyFont')} className="ui-btn !px-2.5 !py-1 !text-xs">
                    {isZh ? '選擇字型' : 'Choose'}
                  </button>
                  <button type="button" onClick={() => void onInvoke('studio.mods.resetFont')} className="ui-btn !px-2.5 !py-1 !text-xs">
                    {isZh ? '重設' : 'Reset'}
                  </button>
                </div>
              </div>

              <div className="space-y-2 border p-3.5" style={{ borderRadius: 'var(--ui-radius-control)', borderColor: 'var(--ui-border)', background: 'var(--ui-surface-elevated)' }}>
                <div className="text-xs font-bold text-[var(--ui-text)]">{isZh ? '經典游標' : 'Cursor Preset'}</div>
                <div className="flex flex-wrap gap-1.5">
                  {cursorOptions.map((c) => (
                    <button
                      key={c.id}
                      type="button"
                      onClick={() => void onInvoke('studio.mods.setCursor', { preset: c.id })}
                      className={`ui-btn !px-2.5 !py-1 !text-xs ${state.studio.selectedCursorPreset === c.id ? 'ui-btn-primary' : ''}`}
                    >
                      {c.label}
                    </button>
                  ))}
                </div>
              </div>

              <div className="space-y-2 border p-3.5" style={{ borderRadius: 'var(--ui-radius-control)', borderColor: 'var(--ui-border)', background: 'var(--ui-surface-elevated)' }}>
                <div className="text-xs font-bold text-[var(--ui-text)]">{isZh ? '死亡 OOF 音效' : 'Death Sound'}</div>
                <div className="text-[11px] text-[var(--ui-text-muted)]">
                  {state.studio.hasCustomDeathSound ? (isZh ? '已自訂覆寫' : 'Custom active') : (isZh ? '預設' : 'Default')}
                </div>
                <div className="flex gap-2">
                  <button type="button" onClick={() => void onInvoke('studio.mods.applyDeathSound')} className="ui-btn !px-2.5 !py-1 !text-xs">
                    {isZh ? '選擇音檔' : 'Choose'}
                  </button>
                  <button type="button" onClick={() => void onInvoke('studio.mods.resetDeathSound')} className="ui-btn !px-2.5 !py-1 !text-xs">
                    {isZh ? '重設' : 'Reset'}
                  </button>
                </div>
              </div>
            </div>

            <div className="border-t pt-3" style={{ borderColor: 'var(--ui-border)' }}>
              <SpringSwitch
                checked={state.studio.oldAvatarBackgroundEnabled}
                onChange={(v) => void onInvoke('studio.mods.setOldAvatarBg', { enabled: v })}
                skin={skin}
                intensity={intensity}
                label={isZh ? '還原經典 2016 角色編輯器背景' : 'Restore Classic Avatar Editor Background'}
                description={isZh ? '將 Roblox 主畫面角色背景還原為經典風格（需重新啟動 Roblox 生效）' : 'Restores the classic avatar background texture in Roblox'}
              />
            </div>
          </SpotlightCard>
        </div>
      )}

      {/* Floating Commit Capsule for Staged FastFlag Changes */}
      <FastFlagCommitPill
        stagedCount={stagedChangeCount}
        skin={skin}
        intensity={intensity}
        isZh={isZh}
        onDiscard={() => {
          setStagedFlags(baselineMap);
          syncJsonFromMap(baselineMap);
        }}
        onPreviewDiff={() => void computeDiffPreview()}
        onCommit={() => void commitStagedFlags()}
      />

      {/* Slide-Over Advanced FastFlag Studio Drawer */}
      <SlideOverDrawer
        open={drawerOpen}
        onClose={() => setDrawerOpen(false)}
        title={isZh ? '進階 FastFlag 原始編輯器' : 'Advanced FastFlag Editor'}
        subtitle={isZh ? '完整預設目錄、原始旗標編輯、差異比對、JSON 匯入與快照還原' : 'Full preset catalog, raw key/value editor, diff, JSON & snapshots'}
        skin={skin}
        intensity={intensity}
      >
        <div className="space-y-4">
          <SegmentedPills
            layoutId="ff-drawer-tabs"
            skin={skin}
            value={drawerTab}
            onChange={(nextTab) => {
              if (nextTab === 'json') syncJsonFromMap(stagedFlags);
              setDrawerTab(nextTab);
            }}
            items={[
              { value: 'editor', label: isZh ? '旗標清單' : 'Flags' },
              { value: 'catalog', label: isZh ? '預設目錄' : 'Catalog' },
              { value: 'diff', label: isZh ? '差異' : 'Diff' },
              { value: 'json', label: 'JSON' },
              { value: 'snapshots', label: isZh ? '快照' : 'Snapshots' },
            ]}
          />

          {drawerTab === 'catalog' && (
            <div className="space-y-3">
              <input
                value={catalogSearch}
                onChange={(e) => setCatalogSearch(e.target.value)}
                placeholder={isZh ? '搜尋功能名稱、說明或 FFlag…' : 'Search preset title, description or flag…'}
                className="ui-input text-xs"
              />
              <div className="flex flex-wrap gap-1.5">
                <button
                  type="button"
                  onClick={() => setCatalogCategory('ALL')}
                  className={`ui-btn !px-2.5 !py-1 !text-[11px] ${catalogCategory === 'ALL' ? 'ui-btn-primary' : ''}`}
                >
                  {isZh ? '全部分類' : 'All'}
                </button>
                {catalogCategories.map(([catKey, catLabel]) => (
                  <button
                    key={catKey}
                    type="button"
                    onClick={() => setCatalogCategory(catKey)}
                    className={`ui-btn !px-2.5 !py-1 !text-[11px] ${catalogCategory === catKey ? 'ui-btn-primary' : ''}`}
                  >
                    {catLabel}
                  </button>
                ))}
              </div>
              <div className="space-y-2">
                {filteredCatalog.map((preset) => {
                  const active = isPresetActive(preset);
                  return (
                    <div
                      key={preset.id}
                      onClick={() => togglePresetInStaged(preset)}
                      className="cursor-pointer border p-3 transition-colors"
                      style={{
                        borderRadius: 'var(--ui-radius-control)',
                        background: active ? 'var(--ui-accent-soft)' : 'var(--ui-surface)',
                        borderColor: active ? 'var(--ui-accent)' : 'var(--ui-border)',
                      }}
                    >
                      <div className="flex items-center justify-between gap-2">
                        <span className="text-[13px] font-bold text-[var(--ui-text)]">{preset.title}</span>
                        <span className="text-[10.5px] font-semibold" style={{ color: safetyColor(preset.safetyLevel) }}>
                          {preset.safetyLevelLabel || preset.safetyLevel}
                        </span>
                      </div>
                      <div className="mt-0.5 text-xs text-[var(--ui-text-muted)]">{preset.description}</div>
                      <div className="mt-2 flex items-center justify-between font-mono-code text-[10.5px]">
                        <span className="truncate text-[var(--ui-text-secondary)]">{preset.flagName}</span>
                        <span style={{ color: active ? 'var(--ui-success)' : 'var(--ui-text-muted)' }}>
                          {active ? (isZh ? '已啟用（點此關閉）' : 'ACTIVE (click to disable)') : `${isZh ? '預設值' : 'Value'}: ${preset.defaultValue}`}
                        </span>
                      </div>
                    </div>
                  );
                })}
              </div>
            </div>
          )}

          {drawerTab === 'editor' && (
            <div className="space-y-3">
              <div className="grid grid-cols-12 gap-2">
                <input
                  value={newFlagName}
                  onChange={(e) => setNewFlagName(e.target.value)}
                  placeholder="FFlagName..."
                  className="ui-input col-span-6 font-mono-code text-xs"
                />
                <input
                  value={newFlagValue}
                  onChange={(e) => setNewFlagValue(e.target.value)}
                  placeholder="True / 144"
                  className="ui-input col-span-4 font-mono-code text-xs"
                />
                <button
                  type="button"
                  onClick={() => {
                    if (!newFlagName.trim()) return;
                    setFlag(newFlagName.trim(), newFlagValue.trim() || 'True');
                    setNewFlagName('');
                    setNewFlagValue('');
                  }}
                  className="ui-btn ui-btn-primary col-span-2 !px-2"
                >
                  <Plus className="h-4 w-4" />
                </button>
              </div>

              <input
                value={flagSearch}
                onChange={(e) => setFlagSearch(e.target.value)}
                placeholder={isZh ? '搜尋 FastFlag 名稱或數值…' : 'Search flag key or value…'}
                className="ui-input text-xs"
              />

              <div className="space-y-2">
                {filteredFlagKeys.map((key) => {
                  const meta = ffPayload?.entries.find((e) => e.name === key);
                  const modified = baselineMap[key] !== stagedFlags[key];
                  return (
                    <div
                      key={key}
                      className="flex items-center justify-between gap-2 border px-3 py-2"
                      style={{
                        borderRadius: 'var(--ui-radius-control)',
                        background: 'var(--ui-surface)',
                        borderColor: modified ? 'var(--ui-accent)' : 'var(--ui-border)',
                      }}
                    >
                      <div className="min-w-0 flex-1">
                        <div className="truncate font-mono-code text-xs font-semibold text-[var(--ui-text)]">{key}</div>
                        {meta && (
                          <div className="text-[10.5px]" style={{ color: safetyColor(meta.safetyLevel) }}>
                            {meta.safetyLevel} · {meta.expectedType}
                          </div>
                        )}
                      </div>
                      <input
                        value={stagedFlags[key] ?? ''}
                        onChange={(e) => setFlag(key, e.target.value)}
                        className="ui-input !w-28 !py-1 font-mono-code !text-xs"
                      />
                      <button
                        type="button"
                        onClick={() => setFlag(key, null)}
                        className="ui-btn !p-1.5 hover:!text-rose-400"
                      >
                        <Trash2 className="h-3.5 w-3.5" />
                      </button>
                    </div>
                  );
                })}
                {filteredFlagKeys.length === 0 && (
                  <div className="py-6 text-center text-xs text-[var(--ui-text-muted)]">
                    {isZh ? '目前沒有已設定的原始 FastFlag。' : 'No FastFlags staged yet.'}
                  </div>
                )}
              </div>
            </div>
          )}

          {drawerTab === 'diff' && (
            <div className="space-y-2">
              <button type="button" onClick={() => void computeDiffPreview()} className="ui-btn !text-xs">
                <Sparkles className="h-3.5 w-3.5 text-[var(--ui-accent)]" />
                {isZh ? '重新整理差異' : 'Refresh Diff'}
              </button>
              {diffEntries.length === 0 ? (
                <div className="py-8 text-center text-xs text-[var(--ui-text-muted)]">
                  {isZh ? '目前沒有尚未套用的 FastFlags 變更。' : 'No pending FastFlag differences.'}
                </div>
              ) : (
                diffEntries.map((d) => (
                  <div
                    key={d.key}
                    className="border p-3 font-mono-code text-xs"
                    style={{ borderRadius: 'var(--ui-radius-control)', borderColor: 'var(--ui-border)', background: 'var(--ui-surface)' }}
                  >
                    <div className="flex justify-between">
                      <span className="font-bold text-[var(--ui-text)]">{d.key}</span>
                      <span className="text-[var(--ui-accent)]">{d.kind}</span>
                    </div>
                    <div className="mt-1 text-[11px] text-[var(--ui-text-muted)]">
                      {d.oldValue ?? '∅'} → <span className="text-[var(--ui-success)]">{d.newValue ?? '∅'}</span>
                    </div>
                  </div>
                ))
              )}
            </div>
          )}

          {drawerTab === 'json' && (
            <div className="space-y-3">
              <textarea
                value={rawJsonDraft}
                onChange={(e) => {
                  setRawJsonDraft(e.target.value);
                  setJsonError(null);
                }}
                rows={14}
                className="ui-input font-mono-code text-xs"
              />
              {jsonError && (
                <div className="border px-3 py-2 text-xs text-[var(--ui-danger)]" style={{ borderRadius: 'var(--ui-radius-control)', borderColor: 'var(--ui-danger)' }}>
                  {jsonError}
                </div>
              )}
              <button
                type="button"
                onClick={() => {
                  try {
                    const parsed = JSON.parse(rawJsonDraft) as unknown;
                    if (!parsed || typeof parsed !== 'object' || Array.isArray(parsed)) {
                      setJsonError(isZh ? 'JSON 必須是鍵值物件格式 { "FFlag...": true }' : 'JSON must be a key-value object.');
                      return;
                    }
                    const next: Record<string, string> = {};
                    for (const [k, v] of Object.entries(parsed as Record<string, unknown>)) {
                      if (k.trim()) next[k.trim()] = String(v);
                    }
                    setStagedFlags(next);
                    setJsonError(null);
                    setDrawerTab('editor');
                    onNotify(isZh ? '已載入 JSON 至暫存區' : 'Loaded JSON into staging');
                  } catch (err) {
                    setJsonError(err instanceof Error ? err.message : (isZh ? 'JSON 語法無效' : 'Invalid JSON syntax'));
                  }
                }}
                className="ui-btn ui-btn-primary"
              >
                <Cpu className="h-4 w-4" />
                {isZh ? '解析並載入暫存區' : 'Load JSON into Staging'}
              </button>
            </div>
          )}

          {drawerTab === 'snapshots' && (
            <div className="space-y-3">
              <button
                type="button"
                onClick={async () => {
                  const res = await onInvoke<{ payload: FastFlagWorkspacePayload }>('studio.fastflags.createSnapshot', {
                    label: `Manual ${new Date().toLocaleTimeString()}`,
                  });
                  if (res?.payload) setFfPayload(res.payload);
                  onNotify(isZh ? '已建立 FastFlag 快照' : 'Snapshot created');
                }}
                className="ui-btn ui-btn-primary"
              >
                <ShieldCheck className="h-4 w-4" />
                {isZh ? '立即建立目前快照' : 'Create Snapshot Now'}
              </button>
              <div className="space-y-2">
                {(ffPayload?.snapshots ?? []).map((snap) => (
                  <div
                    key={snap.snapshotId}
                    className="flex items-center justify-between border p-3"
                    style={{ borderRadius: 'var(--ui-radius-control)', borderColor: 'var(--ui-border)', background: 'var(--ui-surface)' }}
                  >
                    <div>
                      <div className="text-xs font-bold text-[var(--ui-text)]">{snap.label}</div>
                      <div className="font-mono-code text-[10.5px] text-[var(--ui-text-muted)]">
                        {snap.createdAtUtc} · {snap.flagCount} {isZh ? '項旗標' : 'flags'}
                      </div>
                    </div>
                    <div className="flex gap-1.5">
                      <button
                        type="button"
                        onClick={async () => {
                          const p = await onInvoke<FastFlagWorkspacePayload>('studio.fastflags.restoreSnapshot', {
                            snapshotId: snap.snapshotId,
                          });
                          setFfPayload(p);
                          const map: Record<string, string> = {};
                          for (const e of p.entries) map[e.name] = e.value;
                          setStagedFlags(map);
                          syncJsonFromMap(map);
                          await onInvoke('app.getState');
                          onNotify(isZh ? `已還原快照：${snap.label}` : `Restored snapshot: ${snap.label}`);
                        }}
                        className="ui-btn !px-2.5 !py-1 !text-xs"
                      >
                        <RotateCcw className="h-3 w-3" />
                        {isZh ? '還原' : 'Restore'}
                      </button>
                      <button
                        type="button"
                        onClick={async () => {
                          const p = await onInvoke<FastFlagWorkspacePayload>('studio.fastflags.deleteSnapshot', {
                            snapshotId: snap.snapshotId,
                          });
                          setFfPayload(p);
                        }}
                        className="ui-btn !p-1.5 hover:!text-rose-400"
                      >
                        <Trash2 className="h-3.5 w-3.5" />
                      </button>
                    </div>
                  </div>
                ))}
              </div>
            </div>
          )}
        </div>
      </SlideOverDrawer>

      {/* Complete Experience Profile Editor Drawer */}
      <SlideOverDrawer
        open={profileDrawerOpen}
        onClose={() => setProfileDrawerOpen(false)}
        title={isZh ? '編輯遊戲體驗設定檔' : 'Edit Experience Profile'}
        skin={skin}
        intensity={intensity}
        widthClass="max-w-[500px]"
        footer={
          <div className="flex justify-end gap-2">
            <button type="button" onClick={() => setProfileDrawerOpen(false)} className="ui-btn">
              {isZh ? '取消' : 'Cancel'}
            </button>
            <button
              type="button"
              onClick={async () => {
                setProfileError(null);
                let parsedOverrides: Record<string, unknown> = {};
                if (profileOverridesDraft.trim()) {
                  try {
                    const obj = JSON.parse(profileOverridesDraft) as unknown;
                    if (!obj || typeof obj !== 'object' || Array.isArray(obj)) {
                      setProfileError(isZh ? 'FastFlag 覆寫必須是 JSON 物件' : 'FastFlag overrides must be a JSON object.');
                      return;
                    }
                    parsedOverrides = obj as Record<string, unknown>;
                  } catch {
                    setProfileError(isZh ? 'FastFlag 覆寫 JSON 格式無效' : 'Invalid FastFlag overrides JSON.');
                    return;
                  }
                }
                const res = await onInvoke<{ saved: boolean; error?: string }>('studio.profiles.save', {
                  ...profileDraft,
                  fastFlagOverrides: parsedOverrides,
                });
                if (res?.saved) {
                  setProfileDrawerOpen(false);
                  onNotify(isZh ? `已儲存設定檔：${profileDraft.name}` : `Saved profile: ${profileDraft.name}`);
                } else {
                  setProfileError(res?.error || (isZh ? '請確認名稱與有效的 PlaceId / UniverseId' : 'Please check name and valid PlaceId / UniverseId'));
                }
              }}
              className="ui-btn ui-btn-primary"
            >
              {isZh ? '儲存設定檔' : 'Save Profile'}
            </button>
          </div>
        }
      >
        <div className="space-y-4">
          {profileError && (
            <div className="border px-3 py-2 text-xs text-[var(--ui-danger)]" style={{ borderRadius: 'var(--ui-radius-control)', borderColor: 'var(--ui-danger)' }}>
              {profileError}
            </div>
          )}
          <div>
            <label className="mb-1 block text-xs font-semibold text-[var(--ui-text-secondary)]">{isZh ? '設定檔名稱' : 'Profile Name'}</label>
            <input
              value={profileDraft.name}
              onChange={(e) => setProfileDraft({ ...profileDraft, name: e.target.value })}
              className="ui-input"
              placeholder={isZh ? '例如：競技高幀率模式' : 'Competitive FPS'}
            />
          </div>
          <div className="grid grid-cols-2 gap-3">
            <div>
              <label className="mb-1 block text-xs font-semibold text-[var(--ui-text-secondary)]">Place ID</label>
              <input
                type="number"
                value={profileDraft.placeId ?? ''}
                onChange={(e) => setProfileDraft({ ...profileDraft, placeId: e.target.value ? Number(e.target.value) : null })}
                className="ui-input font-mono-code"
                placeholder="4111023553"
              />
            </div>
            <div>
              <label className="mb-1 block text-xs font-semibold text-[var(--ui-text-secondary)]">{isZh ? 'FPS 上限' : 'FPS Cap'}</label>
              <input
                type="number"
                value={profileDraft.framerateCap ?? ''}
                onChange={(e) => setProfileDraft({ ...profileDraft, framerateCap: e.target.value ? Number(e.target.value) : null })}
                className="ui-input font-mono-code"
                placeholder="144"
              />
            </div>
          </div>
          <div className="grid grid-cols-2 gap-3">
            <div>
              <label className="mb-1 block text-xs font-semibold text-[var(--ui-text-secondary)]">{isZh ? '畫質等級 (0=自動, 1–10)' : 'Graphics Quality (0=Auto, 1–10)'}</label>
              <input
                type="number"
                min={0}
                max={10}
                value={profileDraft.graphicsQualityLevel ?? ''}
                onChange={(e) => setProfileDraft({ ...profileDraft, graphicsQualityLevel: e.target.value !== '' ? Number(e.target.value) : null })}
                className="ui-input font-mono-code"
                placeholder={isZh ? '跟隨系統' : 'Inherit'}
              />
            </div>
            <div>
              <label className="mb-1 block text-xs font-semibold text-[var(--ui-text-secondary)]">{isZh ? '視窗排版預設' : 'Window Layout'}</label>
              <select
                value={profileDraft.windowTilingMode ?? ''}
                onChange={(e) => setProfileDraft({ ...profileDraft, windowTilingMode: e.target.value || null })}
                className="ui-input text-xs"
              >
                <option value="">{isZh ? '預設排版' : 'Default'}</option>
                <option value="SingleMonitorGrid">{isZh ? '單螢幕網格' : 'Single Grid'}</option>
                <option value="MainAndSide">{isZh ? '主副焦點分割' : 'Main + Side'}</option>
                <option value="SpreadAcrossMonitors">{isZh ? '跨螢幕延伸' : 'Span Monitors'}</option>
              </select>
            </div>
          </div>
          <SpringSwitch
            checked={Boolean(profileDraft.companionHudEnabled)}
            onChange={(v) => setProfileDraft({ ...profileDraft, companionHudEnabled: v })}
            skin={skin}
            intensity={intensity}
            label={isZh ? '進入此遊戲時自動啟用伴隨 HUD 浮層' : 'Enable Companion HUD for this Experience'}
          />
          <div>
            <label className="mb-1 block text-xs font-semibold text-[var(--ui-text-secondary)]">{isZh ? '備註' : 'Notes'}</label>
            <input
              value={profileDraft.notes}
              onChange={(e) => setProfileDraft({ ...profileDraft, notes: e.target.value })}
              className="ui-input"
              placeholder={isZh ? '記錄此設定檔用途…' : 'Notes…'}
            />
          </div>
          <div>
            <label className="mb-1 block text-xs font-semibold text-[var(--ui-text-secondary)]">
              {isZh ? '專屬 FastFlag 覆寫 (JSON，選填)' : 'Per-Profile FastFlag Overrides (JSON)'}
            </label>
            <textarea
              rows={4}
              value={profileOverridesDraft}
              onChange={(e) => setProfileOverridesDraft(e.target.value)}
              className="ui-input font-mono-code text-xs"
            />
          </div>
        </div>
      </SlideOverDrawer>
    </div>
  );
}
