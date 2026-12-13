import { useState } from 'react';
import { motion } from 'framer-motion';
import { ArrowRight, Check, Layers, Rocket, Sparkles } from 'lucide-react';
import type { ThemePalette, UiStyle } from '../bridge/types';
import { getSpringConfig } from '../skins/tokens';
import { SpringSwitch } from './Controls';

interface OnboardingOverlayProps {
  initialStyle: UiStyle;
  initialPalette: ThemePalette;
  initialLanguage: string;
  resolvedLanguageTag?: string;
  onPreviewPatch: (patch: Record<string, unknown>) => void;
  onComplete: (opts: {
    language: string;
    uiStyle: UiStyle;
    themePalette: ThemePalette;
    createDesktopShortcut: boolean;
    registerProtocols: boolean;
    multiInstanceEnabled: boolean;
    runOnStartup: boolean;
  }) => Promise<void>;
}

export function OnboardingOverlay({
  initialStyle,
  initialPalette,
  initialLanguage,
  resolvedLanguageTag,
  onPreviewPatch,
  onComplete,
}: OnboardingOverlayProps) {
  const [step, setStep] = useState(0);
  const [lang, setLang] = useState(() => {
    if (initialLanguage === 'TraditionalChinese') return 'TraditionalChinese';
    if (initialLanguage === 'English') return 'English';
    if (resolvedLanguageTag?.toLowerCase().startsWith('zh') || navigator.language?.toLowerCase().startsWith('zh')) {
      return 'TraditionalChinese';
    }
    return 'English';
  });
  const [skin, setSkin] = useState<UiStyle>(initialStyle);
  const [palette, setPalette] = useState<ThemePalette>(initialPalette);
  const [desktopShortcut, setDesktopShortcut] = useState(true);
  const [protocols, setProtocols] = useState(true);
  const [multiInstance, setMultiInstance] = useState(true);
  const [runOnStartup, setRunOnStartup] = useState(false);
  const [busy, setBusy] = useState(false);

  const isZh = lang === 'TraditionalChinese';
  const spring = getSpringConfig(skin);

  const skins: { id: UiStyle; title: string; sub: string; previewBg: string }[] = [
    {
      id: 'ObsidianFlow',
      title: isZh ? '流動黑曜石 (Obsidian Flow)' : 'Obsidian Flow',
      sub: isZh ? '燻黑玻璃左軌 · 極光流體 · 游標聚光燈' : 'Smoked glass rail · Kinetic aurora · Cursor spotlight',
      previewBg: 'linear-gradient(135deg, #131629, #312e81 60%, #0ea5e9)',
    },
    {
      id: 'AtelierEditorial',
      title: isZh ? '現代工業海報 (Atelier Editorial)' : 'Atelier Editorial',
      sub: isZh ? '建築索引欄 · 巨幅排印 · 精密座標格線' : 'Swiss index rail · Bold typography · Technical crosshair',
      previewBg: 'linear-gradient(135deg, #111318, #27272a 70%, #f59e0b)',
    },
    {
      id: 'LiquidSpatial',
      title: isZh ? '空間液態浮層 (Liquid Spatial)' : 'Liquid Spatial',
      sub: isZh ? '懸浮磁吸 Dock · 頂部靈動島 · 高通透散景' : 'Magnetic capsule dock · Dynamic Island · Bokeh glass',
      previewBg: 'linear-gradient(135deg, #0f172a, #7c3aed 50%, #ec4899)',
    },
  ];

  const palettes: { id: ThemePalette; label: string; color: string; color2?: string }[] = [
    { id: 'ObsidianIndigo', label: isZh ? '黑曜紫靛' : 'Obsidian Indigo', color: '#8B5CF6' },
    { id: 'ArcticSlate', label: isZh ? '極地冰藍' : 'Arctic Slate', color: '#38BDF8' },
    { id: 'SakuraInk', label: isZh ? '櫻墨緋紅' : 'Sakura Ink', color: '#F472B6' },
    { id: 'EmeraldTerminal', label: isZh ? '翡翠終端' : 'Emerald Terminal', color: '#34D399' },
    { id: 'DaylightPaper', label: isZh ? '暖紙琥珀' : 'Amber Paper', color: '#F59E0B' },
    { id: 'Monochrome', label: isZh ? '純粹黑白' : 'Monochrome', color: '#18181B', color2: '#F4F4F5' },
  ];

  return (
    <div className="fixed inset-0 z-[80] flex items-center justify-center bg-black/72 p-6 backdrop-blur-xl">
      <motion.div
        initial={{ opacity: 0, scale: 0.95, y: 16 }}
        animate={{ opacity: 1, scale: 1, y: 0 }}
        transition={spring}
        className="w-full max-w-[760px] overflow-hidden border p-7"
        style={{
          background: 'var(--ui-surface-elevated)',
          borderColor: 'var(--ui-border-strong)',
          borderRadius: skin === 'AtelierEditorial' ? '2px' : '24px',
          boxShadow: '0 32px 90px rgba(0,0,0,0.75)',
        }}
      >
        <div className="flex items-center justify-between gap-4">
          <div className="flex items-center gap-2.5">
            <span
              className="flex h-9 w-9 items-center justify-center"
              style={{
                background: 'linear-gradient(135deg, var(--ui-accent), var(--ui-accent-2))',
                color: 'var(--ui-accent-ink)',
                borderRadius: skin === 'AtelierEditorial' ? '2px' : '11px',
              }}
            >
              <Sparkles className="h-4 w-4" />
            </span>
            <div>
              <div className="font-display text-lg font-bold text-[var(--ui-text)]">
                BaBaBooeyStrap 2.0
              </div>
              <div className="text-xs text-[var(--ui-text-muted)]">
                {isZh ? '歡迎體驗全新世代 Roblox 啟動器與空間工作室' : 'Next-generation Roblox launcher & spatial studio'}
              </div>
            </div>
          </div>
          <div className="flex items-center gap-1.5">
            {[0, 1, 2].map((idx) => (
              <div
                key={idx}
                className="h-1.5 rounded-full transition-all"
                style={{
                  width: step === idx ? 28 : 10,
                  background: step >= idx ? 'var(--ui-accent)' : 'var(--ui-border-strong)',
                }}
              />
            ))}
          </div>
        </div>

        <div className="mt-6 min-h-[280px]">
          {step === 0 && (
            <div className="space-y-5">
              <div>
                <h3 className="font-display text-xl font-bold text-[var(--ui-text)]">
                  {isZh ? '選擇你的介面語言與藝術主題' : 'Choose your language & signature palette'}
                </h3>
                <p className="mt-1 text-xs text-[var(--ui-text-muted)]">
                  {isZh ? '可隨時於主介面即時切換，不必重啟。' : 'Switch anytime instantaneously without restarting.'}
                </p>
              </div>
              <div className="grid grid-cols-2 gap-3">
                {[
                  { id: 'TraditionalChinese', name: '繁體中文', sub: 'Taiwan / Hong Kong' },
                  { id: 'English', name: 'English', sub: 'United States' },
                ].map((item) => {
                  const active = lang === item.id;
                  return (
                    <button
                      key={item.id}
                      type="button"
                      onClick={() => {
                        setLang(item.id);
                        onPreviewPatch({ language: item.id });
                      }}
                      className="flex cursor-pointer items-center justify-between border p-4 text-left transition-all"
                      style={{
                        borderRadius: '14px',
                        borderColor: active ? 'var(--ui-accent)' : 'var(--ui-border)',
                        background: active ? 'var(--ui-accent-soft)' : 'var(--ui-surface)',
                      }}
                    >
                      <div>
                        <div className="font-semibold text-[var(--ui-text)]">{item.name}</div>
                        <div className="text-xs text-[var(--ui-text-muted)]">{item.sub}</div>
                      </div>
                      {active && <Check className="h-4 w-4 text-[var(--ui-accent)]" />}
                    </button>
                  );
                })}
              </div>

              <div className="grid grid-cols-3 gap-2.5 pt-2 sm:grid-cols-6">
                {palettes.map((pal) => {
                  const active = palette === pal.id;
                  return (
                    <button
                      key={pal.id}
                      type="button"
                      onClick={() => {
                        setPalette(pal.id);
                        onPreviewPatch({ themePalette: pal.id });
                      }}
                      className="flex cursor-pointer flex-col items-center gap-2 border p-3 text-center transition-all"
                      style={{
                        borderRadius: '12px',
                        borderColor: active ? pal.color : 'var(--ui-border)',
                        background: active ? 'var(--ui-surface-hover)' : 'var(--ui-surface)',
                      }}
                    >
                      <span
                        className="h-5 w-5 rounded-full border border-white/25"
                        style={{
                          background: pal.color2
                            ? `linear-gradient(135deg, ${pal.color} 50%, ${pal.color2} 50%)`
                            : pal.color,
                        }}
                      />
                      <span className="text-[11px] font-medium text-[var(--ui-text)]">{pal.label}</span>
                    </button>
                  );
                })}
              </div>
            </div>
          )}

          {step === 1 && (
            <div className="space-y-4">
              <div>
                <h3 className="font-display text-xl font-bold text-[var(--ui-text)]">
                  {isZh ? '挑選你專屬的 2.0 介面建築風格' : 'Select your 2.0 UI architecture'}
                </h3>
                <p className="mt-1 text-xs text-[var(--ui-text-muted)]">
                  {isZh ? '點擊卡片即可即時預覽整套版面格局、材質與 60fps 動態背景！' : 'Click any card to morph the live layout, canvas & physics right behind this dialog.'}
                </p>
              </div>
              <div className="grid grid-cols-3 gap-3.5">
                {skins.map((s) => {
                  const active = skin === s.id;
                  return (
                    <button
                      key={s.id}
                      type="button"
                      onClick={() => {
                        setSkin(s.id);
                        onPreviewPatch({ uiStyle: s.id });
                      }}
                      className="flex cursor-pointer flex-col overflow-hidden border text-left transition-all"
                      style={{
                        borderRadius: s.id === 'AtelierEditorial' ? '2px' : '16px',
                        borderColor: active ? 'var(--ui-accent)' : 'var(--ui-border)',
                        background: 'var(--ui-surface)',
                      }}
                    >
                      <div className="flex h-24 items-end p-3" style={{ background: s.previewBg }}>
                        <Layers className="h-5 w-5 text-white/90" />
                      </div>
                      <div className="p-3.5">
                        <div className="text-sm font-bold text-[var(--ui-text)]">{s.title}</div>
                        <div className="mt-1 text-[11.5px] leading-snug text-[var(--ui-text-muted)]">{s.sub}</div>
                      </div>
                    </button>
                  );
                })}
              </div>
            </div>
          )}

          {step === 2 && (
            <div className="space-y-4">
              <div>
                <h3 className="font-display text-xl font-bold text-[var(--ui-text)]">
                  {isZh ? '完成環境安裝與啟動偏好' : 'Installation & launch readiness'}
                </h3>
                <p className="mt-1 text-xs text-[var(--ui-text-muted)]">
                  {isZh ? '設定捷徑、roblox-player:// 協定接管與多開引擎。' : 'Configure desktop shortcuts, protocol registration, and multi-instance engine.'}
                </p>
              </div>
              <div className="space-y-3 rounded-2xl border p-4" style={{ borderColor: 'var(--ui-border)', background: 'var(--ui-surface)' }}>
                <SpringSwitch
                  checked={protocols}
                  onChange={setProtocols}
                  skin={skin}
                  intensity="Showcase"
                  label={isZh ? '註冊 roblox-player:// 與 Studio 協定' : 'Register roblox-player:// & Studio protocols'}
                  description={isZh ? '從網頁點擊 Play 時自動交由 BaBaBooeyStrap 啟動' : 'Handle browser Play launches via BaBaBooeyStrap'}
                />
                <SpringSwitch
                  checked={multiInstance}
                  onChange={setMultiInstance}
                  skin={skin}
                  intensity="Showcase"
                  label={isZh ? '啟用預先佔位式多開引擎' : 'Enable Preemptive Multi-Instance Engine'}
                  description={isZh ? '同時開啟多個隔離 Roblox 視窗與獨立帳號設定' : 'Run multiple isolated Roblox clients simultaneously'}
                />
                <SpringSwitch
                  checked={desktopShortcut}
                  onChange={setDesktopShortcut}
                  skin={skin}
                  intensity="Showcase"
                  label={isZh ? '建立桌面捷徑' : 'Create Desktop Shortcut'}
                />
                <SpringSwitch
                  checked={runOnStartup}
                  onChange={setRunOnStartup}
                  skin={skin}
                  intensity="Showcase"
                  label={isZh ? '開機自動常駐系統托盤' : 'Start minimized on Windows startup'}
                />
              </div>
            </div>
          )}
        </div>

        <div className="mt-6 flex items-center justify-between border-t pt-4" style={{ borderColor: 'var(--ui-border)' }}>
          <button
            type="button"
            disabled={step === 0 || busy}
            onClick={() => setStep((s) => Math.max(0, s - 1))}
            className="ui-btn"
          >
            {isZh ? '上一步' : 'Back'}
          </button>

          {step < 2 ? (
            <button
              type="button"
              onClick={() => setStep((s) => s + 1)}
              className="ui-btn ui-btn-primary"
            >
              {isZh ? '下一步' : 'Continue'}
              <ArrowRight className="h-4 w-4" />
            </button>
          ) : (
            <button
              type="button"
              disabled={busy}
              onClick={async () => {
                setBusy(true);
                try {
                  await onComplete({
                    language: lang,
                    uiStyle: skin,
                    themePalette: palette,
                    createDesktopShortcut: desktopShortcut,
                    registerProtocols: protocols,
                    multiInstanceEnabled: multiInstance,
                    runOnStartup,
                  });
                } finally {
                  setBusy(false);
                }
              }}
              className="ui-btn ui-btn-primary"
            >
              <Rocket className="h-4 w-4" />
              {busy ? (isZh ? '完成設定中…' : 'Completing…') : isZh ? '完成並進入 2.0 主介面' : 'Finish & Enter 2.0'}
            </button>
          )}
        </div>
      </motion.div>
    </div>
  );
}
