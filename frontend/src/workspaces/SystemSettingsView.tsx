import { useEffect, useState } from 'react';
import {
  Check,
  Download,
  ExternalLink,
  FolderOpen,
  Gamepad2,
  Link2,
  Palette,
  RefreshCw,
  Rocket,
  Shield,
  Sparkles,
  Terminal,
  Trash2,
  Upload,
} from 'lucide-react';
import type {
  AnimationIntensity,
  AppBootstrapDto,
  AppStateSnapshotDto,
  ThemeMode,
  ThemePalette,
  UiStyle,
} from '../bridge/types';
import { SpotlightCard } from '../components/SpotlightCard';
import { CollapsibleSection, SegmentedPills, SpringSwitch, TactileSlider } from '../components/Controls';

interface SystemSettingsViewProps {
  bootstrap: AppBootstrapDto;
  state: AppStateSnapshotDto;
  isZh: boolean;
  onPatch: (patch: Record<string, unknown>) => Promise<void>;
  onInvoke: <T = unknown>(method: string, params?: Record<string, unknown>) => Promise<T>;
  onNotify?: (message: string, variant?: 'success' | 'error' | 'warning') => void;
}

type SettingsSection = 'Appearance' | 'Channel' | 'GlobalRoblox' | 'Integrations' | 'Diagnostics';

export function SystemSettingsView({
  bootstrap,
  state,
  isZh,
  onPatch,
  onInvoke,
  onNotify,
}: SystemSettingsViewProps) {
  const skin = state.appearance.uiStyle;
  const intensity = state.appearance.animationIntensity;

  const [section, setSection] = useState<SettingsSection>('Appearance');
  const [integName, setIntegName] = useState('');
  const [integLoc, setIntegLoc] = useState('');
  const [integArgs, setIntegArgs] = useState('');
  const [integDelay, setIntegDelay] = useState(0);
  const [integPreLaunch, setIntegPreLaunch] = useState(false);
  const [integAutoClose, setIntegAutoClose] = useState(true);

  const [channelDraft, setChannelDraft] = useState(state.channel.channel);
  const [domainDraft, setDomainDraft] = useState(state.channel.robloxDomain);
  const [discordClientIdDraft, setDiscordClientIdDraft] = useState(state.integrations.discordClientId);
  const [bootstrapperTitleDraft, setBootstrapperTitleDraft] = useState(state.appearance.bootstrapperTitle);
  const [robloxTitleDraft, setRobloxTitleDraft] = useState(state.appearance.robloxTitle);
  const [updateAvailable, setUpdateAvailable] = useState(false);

  useEffect(() => {
    setChannelDraft(state.channel.channel);
  }, [state.channel.channel]);

  useEffect(() => {
    setDomainDraft(state.channel.robloxDomain);
  }, [state.channel.robloxDomain]);

  useEffect(() => {
    setDiscordClientIdDraft(state.integrations.discordClientId);
  }, [state.integrations.discordClientId]);

  useEffect(() => {
    setBootstrapperTitleDraft(state.appearance.bootstrapperTitle);
  }, [state.appearance.bootstrapperTitle]);

  useEffect(() => {
    setRobloxTitleDraft(state.appearance.robloxTitle);
  }, [state.appearance.robloxTitle]);

  const skins: {
    id: UiStyle;
    name: string;
    desc: string;
    badge: string;
    layoutPreview: 'obsidian' | 'editorial' | 'spatial';
  }[] = [
    {
      id: 'ObsidianFlow',
      name: isZh ? '流動黑曜石 (Obsidian Flow)' : 'Obsidian Flow',
      desc: isZh ? '懸浮燻黑玻璃左軌 · 流動極光 · 游標邊框聚光燈' : 'Floating smoked rail · Kinetic aurora · Cursor border spotlight',
      badge: 'GLASS RAIL',
      layoutPreview: 'obsidian',
    },
    {
      id: 'AtelierEditorial',
      name: isZh ? '現代工業海報 (Atelier Editorial)' : 'Atelier Editorial',
      desc: isZh ? 'Swiss 不對稱索引欄 · 巨幅排印 · 精密幾何座標網格' : 'Swiss index rail · Bold editorial type · Technical crosshair',
      badge: 'SWISS GRID',
      layoutPreview: 'editorial',
    },
    {
      id: 'LiquidSpatial',
      name: isZh ? '空間液態浮層 (Liquid Spatial)' : 'Liquid Spatial',
      desc: isZh ? '無側欄全畫布 · 懸浮磁吸膠囊 Dock · 頂部靈動島' : 'Full-bleed stage · Magnetic bottom Dock · Dynamic Island',
      badge: 'SPATIAL DOCK',
      layoutPreview: 'spatial',
    },
  ];

  const palettes: { id: ThemePalette; label: string; c1: string; c2: string }[] = [
    { id: 'ObsidianIndigo', label: isZh ? '黑曜紫靛' : 'Obsidian Indigo', c1: '#8B5CF6', c2: '#38BDF8' },
    { id: 'ArcticSlate', label: isZh ? '極地冰藍' : 'Arctic Slate', c1: '#38BDF8', c2: '#818CF8' },
    { id: 'SakuraInk', label: isZh ? '櫻墨緋紅' : 'Sakura Ink', c1: '#F472B6', c2: '#C084FC' },
    { id: 'EmeraldTerminal', label: isZh ? '翡翠終端' : 'Emerald Terminal', c1: '#34D399', c2: '#22D3EE' },
    { id: 'DaylightPaper', label: isZh ? '暖紙琥珀' : 'Amber Paper', c1: '#F59E0B', c2: '#FB7185' },
    { id: 'Monochrome', label: isZh ? '純粹黑白' : 'Monochrome', c1: '#18181B', c2: '#F4F4F5' },
  ];

  const bootstrapperStyles = [
    { id: 'FluentAeroDialog', label: '2.0 Skin Aero' },
    { id: 'FluentDialog', label: '2.0 Skin Solid' },
    { id: 'ByfronDialog', label: 'Hyperion Dark' },
    { id: 'TerminalDialog', label: 'Terminal HUD' },
    { id: 'TwentyFiveDialog', label: 'Modern Minimal' },
    { id: 'ClassicFluentDialog', label: 'Classic Fluent' },
  ];

  return (
    <div className="space-y-4 pb-6">
      {/* Header + Category Switcher */}
      <SpotlightCard skin={skin} intensity={intensity} className="flex flex-wrap items-center justify-between gap-3 p-4">
        <div>
          <h2 className="font-display text-xl font-black text-[var(--ui-text)]">
            {isZh ? '外觀風格畫廊與系統設定' : 'UI Architecture & System Settings'}
          </h2>
          <p className="text-xs text-[var(--ui-text-muted)]">
            {isZh ? '所有變更即時套用並自動儲存，支援右上／右下角微提示一鍵復原' : 'Instant live-apply with one-click Undo toast'}
          </p>
        </div>

        <SegmentedPills
          layoutId="settings-section-pills"
          skin={skin}
          value={section}
          onChange={setSection}
          items={[
            { value: 'Appearance', label: isZh ? '風格與動效' : 'Skins & Motion' },
            { value: 'Channel', label: isZh ? '頻道與更新' : 'Channel & Updates' },
            { value: 'GlobalRoblox', label: isZh ? 'Roblox 全域' : 'Roblox Global' },
            { value: 'Integrations', label: isZh ? '整合與清理' : 'RPC & Cleaner' },
            { value: 'Diagnostics', label: isZh ? '日誌與關於' : 'Logs & About' },
          ]}
        />
      </SpotlightCard>

      {/* SECTION 1: 3-SKIN GALLERY + MOTION + PALETTES */}
      {section === 'Appearance' && (
        <div className="space-y-4">
          <SpotlightCard skin={skin} intensity={intensity} className="p-5">
            <div className="mb-3.5 flex items-center justify-between">
              <div className="flex items-center gap-2">
                <Palette className="h-4 w-4 text-[var(--ui-accent)]" />
                <h3 className="font-display text-base font-bold text-[var(--ui-text)]">
                  {isZh ? '三套獨立設計介面風格 (點擊立即整套變形)' : 'Three Independent UI Architectures'}
                </h3>
              </div>
              <span className="font-mono-code text-[11px] text-[var(--ui-accent)]">{skin}</span>
            </div>

            <div className="grid gap-3.5 md:grid-cols-3">
              {skins.map((item) => {
                const active = skin === item.id;
                return (
                  <button
                    key={item.id}
                    type="button"
                    onClick={() => void onPatch({ uiStyle: item.id })}
                    className="group flex cursor-pointer flex-col overflow-hidden border text-left transition-[border-color,transform]"
                    style={{
                      borderRadius: item.id === 'AtelierEditorial' ? '2px' : '16px',
                      background: active ? 'var(--ui-accent-soft)' : 'var(--ui-surface-elevated)',
                      borderColor: active ? 'var(--ui-accent)' : 'var(--ui-border)',
                    }}
                  >
                    {/* Mini Architectural Wireframe Preview */}
                    <div className="relative h-28 w-full overflow-hidden border-b bg-[#0b0d16] p-2.5" style={{ borderColor: 'var(--ui-border)' }}>
                      {item.layoutPreview === 'obsidian' && (
                        <div className="flex h-full gap-2">
                          <div className="flex w-5 flex-col items-center justify-between rounded-md border border-white/15 bg-white/5 py-1.5">
                            <span className="h-2 w-2 rounded-full bg-violet-400" />
                            <span className="h-4 w-1 rounded-full bg-violet-400" />
                            <span className="h-1.5 w-1.5 rounded-full bg-white/30" />
                          </div>
                          <div className="flex flex-1 flex-col gap-1.5">
                            <div className="h-3 rounded-md border border-white/10 bg-white/5" />
                            <div className="flex-1 rounded-lg bg-gradient-to-br from-violet-600/35 to-sky-500/20 border border-white/15 p-2">
                              <div className="h-2 w-12 rounded bg-white/60" />
                              <div className="mt-1.5 h-3 w-8 rounded-full bg-violet-400" />
                            </div>
                          </div>
                        </div>
                      )}
                      {item.layoutPreview === 'editorial' && (
                        <div className="flex h-full border border-white/20">
                          <div className="w-12 border-r border-white/20 p-1.5 font-mono-code text-[7px] text-white/80">
                            <div className="bg-amber-400 px-1 font-bold text-black">01 HUB</div>
                            <div className="mt-1 opacity-55">02 ACC</div>
                            <div className="mt-0.5 opacity-55">03 STD</div>
                          </div>
                          <div className="flex flex-1 flex-col justify-between p-2">
                            <div className="h-1.5 w-16 bg-white/80" />
                            <div className="grid grid-cols-2 gap-1">
                              <div className="h-8 border border-white/20 bg-white/5" />
                              <div className="h-8 border border-amber-400/60 bg-amber-400/15" />
                            </div>
                          </div>
                        </div>
                      )}
                      {item.layoutPreview === 'spatial' && (
                        <div className="relative flex h-full flex-col items-center justify-between py-1">
                          <div className="h-3 w-28 rounded-full border border-white/25 bg-white/10" />
                          <div className="h-10 w-36 rounded-2xl border border-white/25 bg-gradient-to-br from-fuchsia-500/30 to-indigo-500/25" />
                          <div className="flex gap-1 rounded-full border border-white/30 bg-white/15 px-2.5 py-1">
                            <span className="h-2 w-4 rounded-full bg-white" />
                            <span className="h-2 w-2 rounded-full bg-white/40" />
                            <span className="h-2 w-2 rounded-full bg-white/40" />
                          </div>
                        </div>
                      )}
                      <span
                        className="absolute top-2 right-2 px-1.5 py-0.5 font-mono-code text-[9px] font-bold"
                        style={{
                          borderRadius: item.id === 'AtelierEditorial' ? '1px' : '9999px',
                          background: active ? 'var(--ui-accent)' : 'rgba(0,0,0,0.55)',
                          color: active ? 'var(--ui-accent-ink)' : '#e2e8f0',
                        }}
                      >
                        {item.badge}
                      </span>
                    </div>

                    <div className="p-3.5">
                      <div className="flex items-center justify-between text-[13.5px] font-bold text-[var(--ui-text)]">
                        <span>{item.name}</span>
                        {active && <Check className="h-4 w-4 text-[var(--ui-accent)]" />}
                      </div>
                      <div className="mt-1 text-[11.5px] leading-snug text-[var(--ui-text-muted)]">{item.desc}</div>
                    </div>
                  </button>
                );
              })}
            </div>
          </SpotlightCard>

          {/* Kinetic Motion + Palettes + Mode + Language */}
          <div className="grid gap-4 lg:grid-cols-12">
            <SpotlightCard skin={skin} intensity={intensity} delay={0.05} className="space-y-4 p-5 lg:col-span-6">
              <div className="flex items-center gap-2">
                <Sparkles className="h-4 w-4 text-[var(--ui-accent)]" />
                <h3 className="font-display text-base font-bold text-[var(--ui-text)]">
                  {isZh ? '動畫張力與回饋控制' : 'Kinetic Motion Intensity'}
                </h3>
              </div>

              <SegmentedPills<AnimationIntensity>
                layoutId="motion-intensity-pills"
                skin={skin}
                value={intensity}
                onChange={(v) => void onPatch({ animationIntensity: v })}
                items={[
                  { value: 'Showcase', label: isZh ? '旗艦動感 (預設)' : 'Showcase (Default)' },
                  { value: 'MaxKinetic', label: isZh ? '極致華麗展示' : 'Max Kinetic' },
                  { value: 'Reduced', label: isZh ? '精簡減少動態' : 'Reduced' },
                ]}
              />

              <div className="space-y-3 pt-1">
                <div className="flex flex-wrap items-center justify-between gap-2">
                  <span className="text-xs font-semibold text-[var(--ui-text-secondary)]">
                    {isZh ? '明暗模式' : 'Theme Mode'}
                  </span>
                  <SegmentedPills<ThemeMode>
                    layoutId="theme-mode-pills"
                    skin={skin}
                    value={state.appearance.themeMode}
                    onChange={(v) => void onPatch({ themeMode: v })}
                    items={[
                      { value: 'Dark', label: isZh ? '深色' : 'Dark' },
                      { value: 'Light', label: isZh ? '淺色' : 'Light' },
                      { value: 'System', label: isZh ? '跟隨系統' : 'System' },
                    ]}
                  />
                </div>

                <div className="flex flex-wrap items-center justify-between gap-2">
                  <span className="text-xs font-semibold text-[var(--ui-text-secondary)]">
                    {isZh ? '顯示語言' : 'Language'}
                  </span>
                  <SegmentedPills
                    layoutId="language-pills"
                    skin={skin}
                    value={state.appearance.language}
                    onChange={(v) => void onPatch({ language: v })}
                    items={[
                      { value: 'TraditionalChinese', label: '繁體中文' },
                      { value: 'English', label: 'English' },
                      { value: 'Auto', label: isZh ? '自動' : 'Auto' },
                    ]}
                  />
                </div>

                <TactileSlider
                  label={isZh ? '玻璃表面透明度' : 'Glass Surface Opacity'}
                  value={state.appearance.acrylicBackgroundOpacity}
                  min={120}
                  max={255}
                  step={5}
                  formatValue={(v) => `${Math.round((v / 255) * 100)}%`}
                  onChange={() => {}}
                  onCommit={(v) => void onPatch({ acrylicBackgroundOpacity: v, useAcrylicBackground: true })}
                  skin={skin}
                />
              </div>
            </SpotlightCard>

            <SpotlightCard skin={skin} intensity={intensity} delay={0.08} className="space-y-4 p-5 lg:col-span-6">
              <h3 className="font-display text-base font-bold text-[var(--ui-text)]">
                {isZh ? '六組藝術調色盤與啟動視窗風格' : 'Color Palettes & Launch Splash Style'}
              </h3>

              <div className="grid grid-cols-3 gap-2 sm:grid-cols-6">
                {palettes.map((p) => {
                  const active = state.appearance.themePalette === p.id;
                  return (
                    <button
                      key={p.id}
                      type="button"
                      onClick={() => void onPatch({ themePalette: p.id })}
                      className="flex cursor-pointer flex-col items-center gap-1.5 border p-2.5 text-center transition-[border-color,transform]"
                      style={{
                        borderRadius: 'var(--ui-radius-control)',
                        borderColor: active ? p.c1 : 'var(--ui-border)',
                        background: active ? 'var(--ui-surface-hover)' : 'var(--ui-surface-elevated)',
                      }}
                    >
                      <span
                        className="h-6 w-6 rounded-full border border-white/25"
                        style={{ background: `linear-gradient(135deg, ${p.c1}, ${p.c2})` }}
                      />
                      <span className="text-[10.5px] font-semibold text-[var(--ui-text)]">{p.label}</span>
                    </button>
                  );
                })}
              </div>

              <div className="border-t pt-3" style={{ borderColor: 'var(--ui-border)' }}>
                <div className="mb-2 text-xs font-semibold text-[var(--ui-text-secondary)]">
                  {isZh ? '啟動進度視窗樣式 (已同步 2.0 新風格)' : 'Launch Splash Dialog Style'}
                </div>
                <div className="grid grid-cols-3 gap-2">
                  {bootstrapperStyles.map((bs) => (
                    <button
                      key={bs.id}
                      type="button"
                      onClick={() => void onPatch({ bootstrapperStyle: bs.id })}
                      className={`ui-btn !py-2 !text-xs ${state.appearance.bootstrapperStyle === bs.id ? 'ui-btn-primary' : ''}`}
                    >
                      {bs.label}
                    </button>
                  ))}
                </div>
              </div>

              <div className="grid grid-cols-2 gap-3 pt-1">
                <SpringSwitch
                  checked={state.appearance.minimizeToTray}
                  onChange={(v) => void onPatch({ minimizeToTray: v })}
                  skin={skin}
                  intensity={intensity}
                  label={isZh ? '關閉時縮小至系統托盤' : 'Minimize to Tray'}
                />
                <SpringSwitch
                  checked={state.appearance.showLauncherTrayIcon}
                  onChange={(v) => void onPatch({ showLauncherTrayIcon: v })}
                  skin={skin}
                  intensity={intensity}
                  label={isZh ? '顯示系統托盤圖示' : 'Show Tray Icon'}
                />
              </div>

              <CollapsibleSection
                title={isZh ? '啟動器與視窗標題自訂' : 'Bootstrapper & Roblox Window Titles'}
                skin={skin}
              >
                <div className="grid gap-3 sm:grid-cols-2">
                  <div>
                    <label className="mb-1 block text-xs font-semibold text-[var(--ui-text-secondary)]">
                      {isZh ? '啟動視窗標題' : 'Bootstrapper Title'}
                    </label>
                    <input
                      value={bootstrapperTitleDraft}
                      onChange={(e) => setBootstrapperTitleDraft(e.target.value)}
                      onBlur={() => {
                        if (bootstrapperTitleDraft !== state.appearance.bootstrapperTitle) {
                          void onPatch({ bootstrapperTitle: bootstrapperTitleDraft });
                        }
                      }}
                      onKeyDown={(e) => {
                        if (e.key === 'Enter' && bootstrapperTitleDraft !== state.appearance.bootstrapperTitle) {
                          void onPatch({ bootstrapperTitle: bootstrapperTitleDraft });
                        }
                      }}
                      className="ui-input text-xs"
                    />
                  </div>
                  <div>
                    <label className="mb-1 block text-xs font-semibold text-[var(--ui-text-secondary)]">
                      {isZh ? 'Roblox 視窗自訂標題' : 'Custom Roblox Title'}
                    </label>
                    <input
                      value={robloxTitleDraft}
                      onChange={(e) => setRobloxTitleDraft(e.target.value)}
                      onBlur={() => {
                        if (robloxTitleDraft !== state.appearance.robloxTitle) {
                          void onPatch({ robloxTitle: robloxTitleDraft });
                        }
                      }}
                      onKeyDown={(e) => {
                        if (e.key === 'Enter' && robloxTitleDraft !== state.appearance.robloxTitle) {
                          void onPatch({ robloxTitle: robloxTitleDraft });
                        }
                      }}
                      className="ui-input text-xs"
                    />
                  </div>
                </div>
              </CollapsibleSection>
            </SpotlightCard>
          </div>
        </div>
      )}

      {/* SECTION 2: CHANNEL & BEHAVIOUR */}
      {section === 'Channel' && (
        <div className="grid gap-4 lg:grid-cols-2">
          <SpotlightCard skin={skin} intensity={intensity} className="space-y-3.5 p-5">
            <div className="flex items-center gap-2">
              <Rocket className="h-4 w-4 text-[var(--ui-accent)]" />
              <h3 className="font-display text-base font-bold text-[var(--ui-text)]">
                {isZh ? 'Roblox 部署頻道與語言覆寫' : 'Deployment Channel & Locale'}
              </h3>
            </div>
            <div>
              <label className="mb-1 block text-xs font-semibold text-[var(--ui-text-secondary)]">
                {isZh ? '部署頻道 (Channel)' : 'Deployment Channel'}
              </label>
              <input
                value={channelDraft}
                onChange={(e) => setChannelDraft(e.target.value)}
                onBlur={() => {
                  const trimmed = channelDraft.trim();
                  if (trimmed && trimmed !== state.channel.channel) {
                    void onPatch({ channel: trimmed });
                  }
                }}
                onKeyDown={(e) => {
                  if (e.key === 'Enter') {
                    const trimmed = channelDraft.trim();
                    if (trimmed && trimmed !== state.channel.channel) {
                      void onPatch({ channel: trimmed });
                    }
                  }
                }}
                className="ui-input font-mono-code"
              />
            </div>
            <div>
              <label className="mb-1 block text-xs font-semibold text-[var(--ui-text-secondary)]">
                {isZh ? 'Roblox 網域 (Domain)' : 'Roblox Domain'}
              </label>
              <input
                value={domainDraft}
                onChange={(e) => setDomainDraft(e.target.value)}
                onBlur={() => {
                  const trimmed = domainDraft.trim();
                  if (trimmed && trimmed !== state.channel.robloxDomain) {
                    void onPatch({ robloxDomain: trimmed });
                  }
                }}
                onKeyDown={(e) => {
                  if (e.key === 'Enter') {
                    const trimmed = domainDraft.trim();
                    if (trimmed && trimmed !== state.channel.robloxDomain) {
                      void onPatch({ robloxDomain: trimmed });
                    }
                  }
                }}
                className="ui-input font-mono-code"
              />
            </div>
            <SpringSwitch
              checked={state.channel.forceRobloxLanguage}
              onChange={(v) => void onPatch({ forceRobloxLanguage: v })}
              skin={skin}
              intensity={intensity}
              label={isZh ? '強制指定 Roblox 遊戲內語系' : 'Force Roblox Language'}
              description={`${isZh ? '目前預覽' : 'Effective'}: ${state.channel.effectiveLocalePreview}`}
            />
            <div className="flex items-center justify-between gap-2 border-t pt-3" style={{ borderColor: 'var(--ui-border)' }}>
              <span className="truncate font-mono-code text-xs text-[var(--ui-text-muted)]">
                {state.channel.cdnTestResult}
              </span>
              <button type="button" onClick={() => void onInvoke('system.cdn.testFastest')} className="ui-btn !px-3 !py-1.5 !text-xs">
                <RefreshCw className={`h-3.5 w-3.5 ${state.channel.isTestingCdn ? 'animate-spin' : ''}`} />
                {isZh ? '測速最快 CDN' : 'Test Fastest CDN'}
              </button>
            </div>
            <CollapsibleSection
              title={isZh ? '進階頻道與語系設定' : 'Advanced Channel & Locale Options'}
              skin={skin}
            >
              <div className="grid gap-3 sm:grid-cols-2">
                <div>
                  <label className="mb-1 block text-xs font-semibold text-[var(--ui-text-secondary)]">
                    {isZh ? '頻道變更策略' : 'Channel Change Mode'}
                  </label>
                  <select
                    value={state.channel.channelChangeMode}
                    onChange={(e) => void onPatch({ channelChangeMode: e.target.value })}
                    className="ui-input text-xs"
                  >
                    <option value="Automatic">{isZh ? '自動同步 (Automatic)' : 'Automatic'}</option>
                    <option value="Prompt">{isZh ? '變更前詢問 (Prompt)' : 'Prompt'}</option>
                    <option value="Ignore">{isZh ? '忽略頻道切換 (Ignore)' : 'Ignore'}</option>
                  </select>
                </div>
                <div>
                  <label className="mb-1 block text-xs font-semibold text-[var(--ui-text-secondary)]">
                    {isZh ? '指定遊戲內語系' : 'Roblox Locale Override'}
                  </label>
                  <select
                    value={state.channel.locale}
                    onChange={(e) => void onPatch({ locale: e.target.value })}
                    className="ui-input text-xs"
                  >
                    <option value="nil">{isZh ? '跟隨系統 (Default)' : 'System Default'}</option>
                    <option value="zh-hant">繁體中文 (zh-hant)</option>
                    <option value="zh-hans">简体中文 (zh-hans)</option>
                    <option value="en-us">English (en-us)</option>
                    <option value="ja-jp">日本語 (ja-jp)</option>
                    <option value="ko-kr">한국어 (ko-kr)</option>
                  </select>
                </div>
              </div>
              <SpringSwitch
                checked={state.behaviour.forceReinstall}
                onChange={(v) => void onPatch({ forceReinstall: v })}
                skin={skin}
                intensity={intensity}
                label={isZh ? '下次啟動時強制重新安裝 Roblox' : 'Force Reinstall Roblox on Next Launch'}
              />
            </CollapsibleSection>
          </SpotlightCard>

          <SpotlightCard skin={skin} intensity={intensity} delay={0.05} className="space-y-3.5 p-5">
            <h3 className="font-display text-base font-bold text-[var(--ui-text)]">
              {isZh ? '啟動器行為與預抓更新' : 'Launcher Behaviour & Prefetch'}
            </h3>
            <SpringSwitch
              checked={state.behaviour.checkForUpdates}
              onChange={(v) => void onPatch({ checkForUpdates: v })}
              skin={skin}
              intensity={intensity}
              label={isZh ? '自動檢查 Roblox 用戶端更新' : 'Check for Roblox Updates'}
            />
            <SpringSwitch
              checked={state.behaviour.backgroundUpdatesEnabled}
              onChange={(v) => void onPatch({ backgroundUpdatesEnabled: v })}
              skin={skin}
              intensity={intensity}
              label={isZh ? '閒置背景靜默預抓更新檔' : 'Background Idle Package Prefetch'}
            />
            <SpringSwitch
              checked={state.behaviour.checkForAppUpdates}
              onChange={(v) => void onPatch({ checkForAppUpdates: v })}
              skin={skin}
              intensity={intensity}
              label={isZh ? '自動檢查 BaBaBooeyStrap 2.0 更新' : 'Check for App Updates'}
            />
            <SpringSwitch
              checked={state.behaviour.confirmLaunches}
              onChange={(v) => void onPatch({ confirmLaunches: v })}
              skin={skin}
              intensity={intensity}
              label={isZh ? '啟動前詢問確認' : 'Confirm Launches'}
            />
            <SpringSwitch
              checked={state.behaviour.runOnStartup}
              onChange={(v) => void onPatch({ runOnStartup: v })}
              skin={skin}
              intensity={intensity}
              label={isZh ? '開機自動啟動並常駐' : 'Run on Windows Startup'}
            />
          </SpotlightCard>
        </div>
      )}

      {/* SECTION 3: ROBLOX GLOBAL SETTINGS */}
      {section === 'GlobalRoblox' && (
        <SpotlightCard skin={skin} intensity={intensity} className="space-y-4 p-5">
          <div className="flex items-center gap-2">
            <Gamepad2 className="h-4 w-4 text-[var(--ui-accent)]" />
            <h3 className="font-display text-base font-bold text-[var(--ui-text)]">
              {isZh ? 'Roblox 全域遊戲設定 (GlobalBasicSettings_13.xml)' : 'Roblox Global Settings'}
            </h3>
          </div>
          <div className="grid gap-5 md:grid-cols-2">
            <div className="space-y-2">
              <div className="flex items-center justify-between gap-2">
                <span className="text-xs font-semibold text-[var(--ui-text-secondary)]">
                  {isZh ? '幀率上限模式' : 'Framerate Cap Mode'}
                </span>
                <button
                  type="button"
                  onClick={() =>
                    void onPatch({ framerateCap: state.globalRoblox.framerateCap === 0 ? 240 : 0 })
                  }
                  className={`ui-btn !px-2.5 !py-1 !text-[11px] ${
                    state.globalRoblox.framerateCap === 0 ? 'ui-btn-primary' : ''
                  }`}
                >
                  {state.globalRoblox.framerateCap === 0
                    ? isZh
                      ? '目前：無上限 (0)'
                      : 'Active: Uncapped (0)'
                    : isZh
                    ? '設為無上限 (0)'
                    : 'Set Uncapped (0)'}
                </button>
              </div>
              <TactileSlider
                label={isZh ? '幀率上限 (Framerate Cap)' : 'Framerate Cap'}
                value={state.globalRoblox.framerateCap === 0 ? 240 : state.globalRoblox.framerateCap}
                min={30}
                max={360}
                step={15}
                formatValue={(v) =>
                  state.globalRoblox.framerateCap === 0
                    ? isZh
                      ? '無上限 (預設)'
                      : 'Uncapped (Default)'
                    : `${v} FPS`
                }
                onChange={() => {}}
                onCommit={(v) => void onPatch({ framerateCap: v })}
                skin={skin}
              />
            </div>
            <TactileSlider
              label={isZh ? '畫質等級 (Graphics Quality)' : 'Graphics Quality Level'}
              value={state.globalRoblox.savedQualityLevel}
              min={0}
              max={10}
              step={1}
              formatValue={(v) => (v === 0 ? (isZh ? '自動' : 'Auto') : `Lv ${v}`)}
              onChange={() => {}}
              onCommit={(v) => void onPatch({ savedQualityLevel: v })}
              skin={skin}
            />
          </div>
          <div className="grid gap-3 md:grid-cols-2">
            <SpringSwitch
              checked={state.globalRoblox.readOnlyLocked}
              onChange={(v) => void onPatch({ readOnlyLocked: v })}
              skin={skin}
              intensity={intensity}
              label={isZh ? '唯讀鎖定保護 (避免多開覆寫設定)' : 'Read-Only Lock Protection'}
            />
            <SpringSwitch
              checked={state.globalRoblox.vrEnabled}
              onChange={(v) => void onPatch({ vrEnabled: v })}
              skin={skin}
              intensity={intensity}
              label={isZh ? '啟用 VR 模式' : 'Enable VR Mode'}
            />
          </div>
          <CollapsibleSection
            title={isZh ? '進階滑鼠靈敏度與遊戲內無障礙設定' : 'Advanced Sensitivity & Accessibility'}
            skin={skin}
          >
            <div className="grid gap-4 md:grid-cols-2">
              <TactileSlider
                label={isZh ? '滑鼠靈敏度 (Mouse Sensitivity)' : 'Mouse Sensitivity'}
                value={Math.round(state.globalRoblox.mouseSensitivity * 100)}
                min={5}
                max={400}
                step={5}
                formatValue={(v) => `${(v / 100).toFixed(2)}x`}
                onChange={() => {}}
                onCommit={(v) => void onPatch({ mouseSensitivity: Number((v / 100).toFixed(2)) })}
                skin={skin}
              />
              <TactileSlider
                label={isZh ? '介面背景透明度 (Preferred Transparency)' : 'Preferred Transparency'}
                value={Math.round(state.globalRoblox.preferredTransparency * 100)}
                min={0}
                max={100}
                step={5}
                formatValue={(v) => `${v}%`}
                onChange={() => {}}
                onCommit={(v) => void onPatch({ preferredTransparency: Number((v / 100).toFixed(2)) })}
                skin={skin}
              />
              <TactileSlider
                label={isZh ? '字體大小等級 (Preferred Text Size)' : 'Preferred Text Size'}
                value={state.globalRoblox.preferredTextSize}
                min={1}
                max={4}
                step={1}
                formatValue={(v) => `${v}`}
                onChange={() => {}}
                onCommit={(v) => void onPatch({ preferredTextSize: v })}
                skin={skin}
              />
              <div className="flex items-center">
                <SpringSwitch
                  checked={state.globalRoblox.reducedMotion}
                  onChange={(v) => void onPatch({ globalReducedMotion: v })}
                  skin={skin}
                  intensity={intensity}
                  label={isZh ? '遊戲內減少動態效果' : 'In-Game Reduced Motion'}
                />
              </div>
            </div>
          </CollapsibleSection>
        </SpotlightCard>
      )}

      {/* SECTION 4: DISCORD RPC, INTEGRATIONS & CLEANER */}
      {section === 'Integrations' && (
        <div className="grid gap-4 lg:grid-cols-2">
          <SpotlightCard skin={skin} intensity={intensity} className="space-y-3.5 p-5">
            <h3 className="font-display text-base font-bold text-[var(--ui-text)]">
              {isZh ? 'Discord Rich Presence 與外部程式整合' : 'Discord RPC & Integrations'}
            </h3>
            <SpringSwitch
              checked={state.integrations.useDiscordRichPresence}
              onChange={(v) => void onPatch({ useDiscordRichPresence: v })}
              skin={skin}
              intensity={intensity}
              label={isZh ? '啟用 Discord 即時動態顯示' : 'Enable Discord Rich Presence'}
            />
            <SpringSwitch
              checked={state.integrations.showServerDetails}
              onChange={(v) => void onPatch({ showServerDetails: v })}
              skin={skin}
              intensity={intensity}
              label={isZh ? '顯示伺服器地區與詳情' : 'Show Server Details'}
            />
            <div>
              <label className="mb-1 block text-xs font-semibold text-[var(--ui-text-secondary)]">Discord Client ID</label>
              <input
                value={discordClientIdDraft}
                onChange={(e) => setDiscordClientIdDraft(e.target.value)}
                onBlur={() => {
                  if (discordClientIdDraft !== state.integrations.discordClientId) {
                    void onPatch({ discordClientId: discordClientIdDraft.trim() });
                  }
                }}
                onKeyDown={(e) => {
                  if (e.key === 'Enter' && discordClientIdDraft !== state.integrations.discordClientId) {
                    void onPatch({ discordClientId: discordClientIdDraft.trim() });
                  }
                }}
                className="ui-input font-mono-code text-xs"
              />
            </div>

            <CollapsibleSection
              title={isZh ? '進階 RPC、視窗控制與伺服器匹配' : 'Advanced RPC, Window Control & Matchmaking'}
              skin={skin}
            >
              <div className="space-y-2.5">
                <SpringSwitch
                  checked={state.integrations.enableActivityTracking}
                  onChange={(v) => void onPatch({ enableActivityTracking: v })}
                  skin={skin}
                  intensity={intensity}
                  label={isZh ? '啟用遊戲活動追蹤 (Activity Tracker)' : 'Enable Activity Tracking'}
                />
                <SpringSwitch
                  checked={state.integrations.hideRpcButtons}
                  onChange={(v) => void onPatch({ hideRpcButtons: v })}
                  skin={skin}
                  intensity={intensity}
                  label={isZh ? '隱藏 Discord 狀態按鈕' : 'Hide Discord RPC Buttons'}
                />
                <SpringSwitch
                  checked={state.integrations.showAccountOnRichPresence}
                  onChange={(v) => void onPatch({ showAccountOnRichPresence: v })}
                  skin={skin}
                  intensity={intensity}
                  label={isZh ? '在 Discord 動態顯示 Roblox 帳號' : 'Show Account on Rich Presence'}
                />
                <SpringSwitch
                  checked={state.integrations.enableWindowManipulation}
                  onChange={(v) => void onPatch({ enableWindowManipulation: v })}
                  skin={skin}
                  intensity={intensity}
                  label={isZh ? '啟用視窗自動化調整' : 'Enable Window Manipulation'}
                />
                <SpringSwitch
                  checked={state.integrations.fakeBorderlessFullscreen}
                  onChange={(v) => void onPatch({ fakeBorderlessFullscreen: v })}
                  skin={skin}
                  intensity={intensity}
                  label={isZh ? '偽無邊框全螢幕模式' : 'Fake Borderless Fullscreen'}
                />
                <SpringSwitch
                  checked={state.integrations.enableBetterMatchmaking}
                  onChange={(v) => void onPatch({ enableBetterMatchmaking: v })}
                  skin={skin}
                  intensity={intensity}
                  label={isZh ? '啟用進階地區伺服器匹配' : 'Enable Better Matchmaking'}
                />
                <div>
                  <label className="mb-1 block text-xs font-semibold text-[var(--ui-text-secondary)]">
                    {isZh ? 'Discord 狀態顯示類型' : 'RPC Status Display Type'}
                  </label>
                  <select
                    value={state.integrations.richPresenceStatusDisplayType}
                    onChange={(e) => void onPatch({ richPresenceStatusDisplayType: e.target.value })}
                    className="ui-input text-xs"
                  >
                    <option value="Name">{isZh ? '顯示應用程式名稱 (Name)' : 'Application Name'}</option>
                    <option value="State">{isZh ? '顯示伺服器狀態 (State)' : 'Activity State'}</option>
                    <option value="Details">{isZh ? '顯示遊戲名稱 (Details)' : 'Game Details'}</option>
                  </select>
                </div>
              </div>
            </CollapsibleSection>

            <div className="border-t pt-3 space-y-2" style={{ borderColor: 'var(--ui-border)' }}>
              <div className="text-xs font-bold text-[var(--ui-text)]">
                {isZh ? '自訂啟動連動程式' : 'Custom Integrations'}
              </div>
              <div className="flex gap-2">
                <input
                  value={integName}
                  onChange={(e) => setIntegName(e.target.value)}
                  placeholder={isZh ? '名稱' : 'Name'}
                  className="ui-input !w-28 !text-xs"
                />
                <input
                  value={integLoc}
                  onChange={(e) => setIntegLoc(e.target.value)}
                  placeholder="C:\Path\App.exe"
                  className="ui-input flex-1 font-mono-code !text-xs"
                />
                <button
                  type="button"
                  onClick={async () => {
                    const res = await onInvoke<{ filePath: string | null }>('system.pickFile', {
                      filter: 'Executable (*.exe;*.bat;*.cmd)|*.exe;*.bat;*.cmd|All files (*.*)|*.*',
                      mode: 'open',
                    });
                    if (res?.filePath) {
                      setIntegLoc(res.filePath);
                      if (!integName.trim()) {
                        const base = res.filePath.split(/[\\/]/).pop()?.replace(/\.[^.]+$/, '') ?? '';
                        setIntegName(base);
                      }
                    }
                  }}
                  className="ui-btn !px-2.5 !text-xs"
                  title={isZh ? '瀏覽執行檔' : 'Browse executable'}
                >
                  <FolderOpen className="h-3.5 w-3.5" />
                </button>
                <button
                  type="button"
                  onClick={async () => {
                    if (!integName.trim() || !integLoc.trim()) {
                      onNotify?.(isZh ? '請填寫名稱與程式路徑' : 'Enter a name and executable path.', 'warning');
                      return;
                    }
                    await onInvoke('system.integrations.add', {
                      name: integName.trim(),
                      location: integLoc.trim(),
                      launchArgs: integArgs.trim(),
                      delay: integDelay,
                      preLaunch: integPreLaunch,
                      autoClose: integAutoClose,
                    });
                    setIntegName('');
                    setIntegLoc('');
                    setIntegArgs('');
                    setIntegDelay(0);
                  }}
                  className="ui-btn ui-btn-primary !px-3 !text-xs"
                >
                  +
                </button>
              </div>
              <div className="grid gap-2 sm:grid-cols-2">
                <input
                  value={integArgs}
                  onChange={(e) => setIntegArgs(e.target.value)}
                  placeholder={isZh ? '啟動參數 (選填)' : 'Launch args (optional)'}
                  className="ui-input font-mono-code !text-xs"
                />
                <div className="flex items-center gap-2 text-xs text-[var(--ui-text-secondary)]">
                  <span className="shrink-0">{isZh ? '延遲(秒)' : 'Delay(s)'}</span>
                  <input
                    type="number"
                    min={0}
                    max={60}
                    value={integDelay}
                    onChange={(e) => setIntegDelay(Math.max(0, Number(e.target.value) || 0))}
                    className="ui-input !w-20 font-mono-code !text-xs"
                  />
                  <label className="flex items-center gap-1 cursor-pointer">
                    <input type="checkbox" checked={integPreLaunch} onChange={(e) => setIntegPreLaunch(e.target.checked)} />
                    <span>{isZh ? '前置' : 'Pre'}</span>
                  </label>
                  <label className="flex items-center gap-1 cursor-pointer">
                    <input type="checkbox" checked={integAutoClose} onChange={(e) => setIntegAutoClose(e.target.checked)} />
                    <span>{isZh ? '自動關閉' : 'AutoClose'}</span>
                  </label>
                </div>
              </div>
              {state.integrations.customIntegrations.map((ci, idx) => (
                <div
                  key={`${ci.name}-${idx}`}
                  className="flex items-center justify-between gap-2 border px-3 py-1.5 text-xs"
                  style={{ borderRadius: 'var(--ui-radius-control)', borderColor: 'var(--ui-border)' }}
                >
                  <div className="min-w-0 truncate">
                    <span className="font-semibold text-[var(--ui-text)]">{ci.name}</span>
                    <span className="ml-1.5 font-mono-code text-[11px] text-[var(--ui-text-muted)]">
                      {ci.location} {ci.launchArgs ? `(${ci.launchArgs})` : ''}
                    </span>
                  </div>
                  <button
                    type="button"
                    onClick={() => void onInvoke('system.integrations.remove', { index: idx })}
                    className="shrink-0 text-rose-400 cursor-pointer"
                  >
                    <Trash2 className="h-3.5 w-3.5" />
                  </button>
                </div>
              ))}
            </div>
          </SpotlightCard>

          <SpotlightCard skin={skin} intensity={intensity} delay={0.05} className="space-y-3.5 p-5">
            <h3 className="font-display text-base font-bold text-[var(--ui-text)]">
              {isZh ? '智慧快取與日誌清理器' : 'Cache & Log Cleaner'}
            </h3>
            <SpringSwitch
              checked={state.behaviour.cleanRobloxCache}
              onChange={(v) => void onPatch({ cleanRobloxCache: v })}
              skin={skin}
              intensity={intensity}
              label={isZh ? '清理 Roblox 暫存快取' : 'Clean Roblox Cache'}
            />
            <SpringSwitch
              checked={state.behaviour.cleanRobloxLogs}
              onChange={(v) => void onPatch({ cleanRobloxLogs: v })}
              skin={skin}
              intensity={intensity}
              label={isZh ? '清理過期 Roblox 日誌' : 'Clean Roblox Logs'}
            />
            <SpringSwitch
              checked={state.behaviour.cleanBaBaBooeyStrapLogs}
              onChange={(v) => void onPatch({ cleanBaBaBooeyStrapLogs: v })}
              skin={skin}
              intensity={intensity}
              label={isZh ? '清理 BaBaBooeyStrap 紀錄檔' : 'Clean BaBaBooeyStrap Logs'}
            />
            <CollapsibleSection
              title={isZh ? '自動清理頻率與額外目標' : 'Auto-Clean Schedule & Extra Targets'}
              skin={skin}
            >
              <div className="space-y-2.5">
                <div>
                  <label className="mb-1 block text-xs font-semibold text-[var(--ui-text-secondary)]">
                    {isZh ? '自動清理週期' : 'Auto-Clean Frequency'}
                  </label>
                  <select
                    value={state.behaviour.cleanerOptions}
                    onChange={(e) => void onPatch({ cleanerOptions: e.target.value })}
                    className="ui-input text-xs"
                  >
                    <option value="Never">{isZh ? '僅手動清理 (Never)' : 'Manual Only (Never)'}</option>
                    <option value="OneDay">{isZh ? '每日一次 (1 Day)' : 'Every Day'}</option>
                    <option value="OneWeek">{isZh ? '每週一次 (1 Week)' : 'Every Week'}</option>
                    <option value="OneMonth">{isZh ? '每月一次 (1 Month)' : 'Every Month'}</option>
                  </select>
                </div>
                <SpringSwitch
                  checked={state.behaviour.cleanRobloxStudioCache}
                  onChange={(v) => void onPatch({ cleanRobloxStudioCache: v })}
                  skin={skin}
                  intensity={intensity}
                  label={isZh ? '同時清理 Roblox Studio 快取' : 'Clean Roblox Studio Cache'}
                />
                <SpringSwitch
                  checked={state.behaviour.cleanRobloxCrashDumps}
                  onChange={(v) => void onPatch({ cleanRobloxCrashDumps: v })}
                  skin={skin}
                  intensity={intensity}
                  label={isZh ? '清理 Roblox 當機傾印檔 (Crash Dumps)' : 'Clean Roblox Crash Dumps'}
                />
              </div>
            </CollapsibleSection>
            <div className="flex items-center justify-between gap-2 border-t pt-3" style={{ borderColor: 'var(--ui-border)' }}>
              <span className="text-xs text-[var(--ui-text-muted)]">{state.behaviour.cleanerStatusText}</span>
              <button type="button" onClick={() => void onInvoke('system.cleaner.run')} className="ui-btn ui-btn-primary">
                <Trash2 className="h-3.5 w-3.5" />
                {isZh ? '立即清理' : 'Clean Now'}
              </button>
            </div>
          </SpotlightCard>
        </div>
      )}

      {/* SECTION 5: DIAGNOSTICS, PROFILE TRANSFER & ABOUT */}
      {section === 'Diagnostics' && (
        <div className="space-y-4">
          <div className="grid gap-4 lg:grid-cols-2">
            <SpotlightCard skin={skin} intensity={intensity} className="space-y-3 p-5">
              <div className="flex items-center gap-2">
                <Link2 className="h-4 w-4 text-[var(--ui-accent)]" />
                <h3 className="font-display text-base font-bold text-[var(--ui-text)]">
                  {isZh ? '設定檔移轉與捷徑管理' : 'Profile Transfer & Shortcuts'}
                </h3>
              </div>
              <div className="flex flex-wrap gap-2">
                <button type="button" onClick={() => void onInvoke('system.profile.export')} className="ui-btn">
                  <Download className="h-3.5 w-3.5" />
                  {isZh ? '匯出設定檔 (.json)' : 'Export Profile'}
                </button>
                <button type="button" onClick={() => void onInvoke('system.profile.import')} className="ui-btn">
                  <Upload className="h-3.5 w-3.5" />
                  {isZh ? '匯入設定檔' : 'Import Profile'}
                </button>
                <button type="button" onClick={() => void onInvoke('system.shortcuts.desktop')} className="ui-btn">
                  {isZh ? '建立桌面捷徑' : 'Desktop Shortcut'}
                </button>
                <button type="button" onClick={() => void onInvoke('system.shortcuts.startMenu')} className="ui-btn">
                  {isZh ? '建立開始選單捷徑' : 'Start Menu Shortcut'}
                </button>
                <button type="button" onClick={() => void onInvoke('system.shortcuts.removeStartup')} className="ui-btn">
                  {isZh ? '移除開機自動啟動' : 'Remove Startup Entry'}
                </button>
                <button type="button" onClick={() => void onInvoke('system.base.openFolder')} className="ui-btn">
                  <FolderOpen className="h-3.5 w-3.5" />
                  {isZh ? '開啟資料夾' : 'Open Data Folder'}
                </button>
              </div>
            </SpotlightCard>

            <SpotlightCard skin={skin} intensity={intensity} delay={0.05} className="space-y-3 p-5">
              <div className="flex items-center justify-between">
                <div className="flex items-center gap-2">
                  <Shield className="h-4 w-4 text-[var(--ui-success)]" />
                  <h3 className="font-display text-base font-bold text-[var(--ui-text)]">
                    BaBaBooeyStrap {bootstrap.appVersion}
                  </h3>
                </div>
                <button
                  type="button"
                  onClick={async () => {
                    const res = await onInvoke<{
                      update?: { available: boolean; latestVersion?: string };
                    }>('system.updates.check');
                    const avail = Boolean(res?.update?.available);
                    setUpdateAvailable(avail);
                    if (avail) {
                      onNotify?.(
                        isZh
                          ? `發現新版本 ${res?.update?.latestVersion ?? ''}，可開啟更新安裝視窗`
                          : `Update ${res?.update?.latestVersion ?? ''} is available.`,
                        'success'
                      );
                    }
                  }}
                  className="ui-btn !px-3 !py-1.5 !text-xs"
                >
                  <RefreshCw className={`h-3.5 w-3.5 ${state.behaviour.isCheckingAppUpdate ? 'animate-spin' : ''}`} />
                  {isZh ? '檢查更新' : 'Check Updates'}
                </button>
              </div>
              <div className="font-mono-code text-[11.5px] text-[var(--ui-text-muted)]">{bootstrap.runtimeInfo}</div>
              <div className="text-xs text-[var(--ui-text-secondary)]">{state.behaviour.appUpdateStatusText}</div>
              <div className="flex flex-wrap gap-2">
                {updateAvailable && (
                  <button
                    type="button"
                    onClick={() => void onInvoke('system.updates.openDialog')}
                    className="ui-btn ui-btn-primary !px-3 !py-1.5 !text-xs"
                  >
                    <Download className="h-3.5 w-3.5" />
                    {isZh ? '開啟更新安裝視窗' : 'Open Update Installer'}
                  </button>
                )}
                <button
                  type="button"
                  onClick={() =>
                    void onInvoke('system.openExternalUrl', {
                      url: 'https://github.com/MeowHappyHappyHappy/BaBaBooeyStrap',
                    })
                  }
                  className="ui-btn !px-3 !py-1.5 !text-xs"
                >
                  <ExternalLink className="h-3.5 w-3.5" />
                  {isZh ? '專案與安全合規說明' : 'Project & Compliance Info'}
                </button>
              </div>
            </SpotlightCard>
          </div>

          <SpotlightCard skin={skin} intensity={intensity} delay={0.08} className="space-y-3 p-5">
            <div className="flex flex-wrap items-center justify-between gap-2">
              <div className="flex items-center gap-2">
                <Terminal className="h-4 w-4 text-[var(--ui-accent)]" />
                <h3 className="font-display text-base font-bold text-[var(--ui-text)]">
                  {isZh ? '開發者即時診斷日誌' : 'Developer Live Log Inspector'}
                </h3>
              </div>
              <div className="flex flex-wrap items-center gap-3">
                <SpringSwitch
                  checked={state.behaviour.developerMode}
                  onChange={(v) => void onPatch({ developerMode: v })}
                  skin={skin}
                  intensity={intensity}
                  label={isZh ? '開發者模式' : 'Developer Mode'}
                  className="!w-auto"
                />
                <button type="button" onClick={() => void onInvoke('system.logs.refresh')} className="ui-btn !px-2.5 !py-1 !text-xs">
                  {isZh ? '重新整理' : 'Refresh'}
                </button>
                <button type="button" onClick={() => void onInvoke('system.logs.clear')} className="ui-btn !px-2.5 !py-1 !text-xs">
                  {isZh ? '清空顯示' : 'Clear'}
                </button>
                <button type="button" onClick={() => void onInvoke('system.logs.openFolder')} className="ui-btn !px-2.5 !py-1 !text-xs">
                  {isZh ? '開啟日誌資料夾' : 'Open Logs'}
                </button>
              </div>
            </div>
            <pre
              className="selectable max-h-48 overflow-y-auto border p-3 font-mono-code text-[11px] leading-relaxed text-[var(--ui-text-secondary)]"
              style={{ borderRadius: 'var(--ui-radius-control)', borderColor: 'var(--ui-border)', background: 'rgba(0,0,0,0.3)' }}
            >
              {(state.behaviour.liveLogs.length > 0
                ? state.behaviour.liveLogs
                : [isZh ? '[就緒] 尚未擷取到診斷日誌。' : '[Ready] No diagnostic log lines captured yet.']
              ).join('\n')}
            </pre>
          </SpotlightCard>
        </div>
      )}
    </div>
  );
}
