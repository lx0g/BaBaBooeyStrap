import { useEffect, useMemo, useRef, useState } from 'react';
import { AnimatePresence, motion } from 'framer-motion';
import {
  Command,
  CornerDownLeft,
  LayoutGrid,
  Palette,
  Play,
  Search,
  Sparkles,
  Trash2,
  User,
  Zap,
} from 'lucide-react';
import type { AnimationIntensity, AppStateSnapshotDto, UiStyle, WorkspaceId } from '../bridge/types';
import { getSpringConfig } from '../skins/tokens';

export interface PaletteCommand {
  id: string;
  group: string;
  label: string;
  subtitle?: string;
  icon: 'nav' | 'skin' | 'launch' | 'account' | 'action' | 'motion';
  run: () => void;
}

interface CommandPaletteProps {
  open: boolean;
  onClose: () => void;
  state: AppStateSnapshotDto;
  isZh: boolean;
  onNavigate: (ws: WorkspaceId) => void;
  onPatch: (patch: Record<string, unknown>) => void;
  onInvoke: (method: string, params?: Record<string, unknown>) => void;
  onIgniteLaunch: () => void;
}

export function CommandPalette({
  open,
  onClose,
  state,
  isZh,
  onNavigate,
  onPatch,
  onInvoke,
  onIgniteLaunch,
}: CommandPaletteProps) {
  const [query, setQuery] = useState('');
  const [activeIndex, setActiveIndex] = useState(0);
  const inputRef = useRef<HTMLInputElement | null>(null);
  const skin: UiStyle = state.appearance.uiStyle;
  const intensity: AnimationIntensity = state.appearance.animationIntensity;
  const spring = getSpringConfig(skin);

  useEffect(() => {
    if (open) {
      setQuery('');
      setActiveIndex(0);
      setTimeout(() => inputRef.current?.focus(), 20);
    }
  }, [open]);

  const commands = useMemo<PaletteCommand[]>(() => {
    const list: PaletteCommand[] = [
      {
        id: 'launch-roblox',
        group: isZh ? '快速啟動' : 'Launch',
        label: isZh ? '立即啟動 Roblox' : 'Launch Roblox Now',
        subtitle: state.accounts.resolvedGameName || 'Default Launch',
        icon: 'launch',
        run: () => {
          onIgniteLaunch();
          onInvoke('launch.roblox');
        },
      },
      {
        id: 'nav-home',
        group: isZh ? '工作區跳轉' : 'Workspaces',
        label: isZh ? '01 · 空間啟動樞紐 (Home Hub)' : '01 · Command Hub',
        icon: 'nav',
        run: () => onNavigate('Home'),
      },
      {
        id: 'nav-accounts',
        group: isZh ? '工作區跳轉' : 'Workspaces',
        label: isZh ? '02 · 多帳號與視窗管理 (Accounts)' : '02 · Accounts & Multi-Instance',
        icon: 'nav',
        run: () => onNavigate('Accounts'),
      },
      {
        id: 'nav-studio',
        group: isZh ? '工作區跳轉' : 'Workspaces',
        label: isZh ? '03 · 客製化工作室 (Studio · FastFlags · Mods)' : '03 · Studio (Profiles · FastFlags · Mods)',
        icon: 'nav',
        run: () => onNavigate('Studio'),
      },
      {
        id: 'nav-companion',
        group: isZh ? '工作區跳轉' : 'Workspaces',
        label: isZh ? '04 · 遊戲內輔助與伺服器雷達 (Companion)' : '04 · In-Game Companion & Server Hub',
        icon: 'nav',
        run: () => onNavigate('Companion'),
      },
      {
        id: 'nav-settings',
        group: isZh ? '工作區跳轉' : 'Workspaces',
        label: isZh ? '05 · 系統設定、風格畫廊與診斷 (Settings)' : '05 · Settings, Skins & Diagnostics',
        icon: 'nav',
        run: () => onNavigate('Settings'),
      },
      {
        id: 'skin-obsidian',
        group: isZh ? '介面風格 (3 套獨立設計)' : 'UI Style Architecture',
        label: isZh ? '切換風格：流動黑曜石 (Obsidian Flow)' : 'Switch UI Style: Obsidian Flow',
        icon: 'skin',
        run: () => onPatch({ uiStyle: 'ObsidianFlow' }),
      },
      {
        id: 'skin-editorial',
        group: isZh ? '介面風格 (3 套獨立設計)' : 'UI Style Architecture',
        label: isZh ? '切換風格：現代工業海報 (Atelier Editorial)' : 'Switch UI Style: Atelier Editorial',
        icon: 'skin',
        run: () => onPatch({ uiStyle: 'AtelierEditorial' }),
      },
      {
        id: 'skin-spatial',
        group: isZh ? '介面風格 (3 套獨立設計)' : 'UI Style Architecture',
        label: isZh ? '切換風格：空間液態浮層 (Liquid Spatial)' : 'Switch UI Style: Liquid Spatial',
        icon: 'skin',
        run: () => onPatch({ uiStyle: 'LiquidSpatial' }),
      },
      {
        id: 'motion-showcase',
        group: isZh ? '動畫張力' : 'Kinetic Motion',
        label: isZh ? '動畫張力：旗艦動感級 (Showcase)' : 'Motion: Showcase Craft',
        icon: 'motion',
        run: () => onPatch({ animationIntensity: 'Showcase' }),
      },
      {
        id: 'motion-max',
        group: isZh ? '動畫張力' : 'Kinetic Motion',
        label: isZh ? '動畫張力：極致華麗展示級 (Max Kinetic)' : 'Motion: Max Kinetic',
        icon: 'motion',
        run: () => onPatch({ animationIntensity: 'MaxKinetic' }),
      },
      {
        id: 'motion-reduced',
        group: isZh ? '動畫張力' : 'Kinetic Motion',
        label: isZh ? '動畫張力：精簡減少動態 (Reduced)' : 'Motion: Reduced Motion',
        icon: 'motion',
        run: () => onPatch({ animationIntensity: 'Reduced' }),
      },
      {
        id: 'act-tile',
        group: isZh ? '快捷動作' : 'Actions',
        label: isZh ? '自動平鋪所有運行中的 Roblox 視窗' : 'Tile All Running Roblox Windows',
        icon: 'action',
        run: () => onInvoke('instances.tile'),
      },
      {
        id: 'act-clean',
        group: isZh ? '快捷動作' : 'Actions',
        label: isZh ? '立即清理快取與舊日誌' : 'Run Cache & Log Cleaner Now',
        icon: 'action',
        run: () => onInvoke('system.cleaner.run'),
      },
      {
        id: 'act-lang',
        group: isZh ? '快捷動作' : 'Actions',
        label: isZh ? '切換顯示語言 (繁中 / English)' : 'Toggle Language (EN / 繁中)',
        icon: 'action',
        run: () => onPatch({ language: isZh ? 'English' : 'TraditionalChinese' }),
      },
    ];

    for (const acc of state.accounts.items) {
      list.push({
        id: `acc-${acc.id}`,
        group: isZh ? '啟動指定帳號' : 'Launch Account',
        label: `${acc.displayName || acc.username} (@${acc.username})`,
        subtitle: acc.notes || acc.settingsSummary,
        icon: 'account',
        run: () => {
          onIgniteLaunch();
          onInvoke('launch.account', { accountId: acc.id });
        },
      });
    }

    for (const tgt of state.accounts.savedTargets) {
      list.push({
        id: `tgt-${tgt.id}`,
        group: isZh ? '啟動已儲存目標' : 'Launch Target',
        label: tgt.name,
        subtitle: tgt.targetInput,
        icon: 'launch',
        run: () => {
          onIgniteLaunch();
          onInvoke('launch.target', { targetInput: tgt.targetInput, jobId: tgt.jobId ?? '' });
        },
      });
    }

    return list;
  }, [isZh, state.accounts, onIgniteLaunch, onInvoke, onNavigate, onPatch]);

  const filtered = useMemo(() => {
    const q = query.trim().toLowerCase();
    if (!q) return commands;
    return commands.filter(
      (c) =>
        c.label.toLowerCase().includes(q) ||
        c.group.toLowerCase().includes(q) ||
        (c.subtitle?.toLowerCase().includes(q) ?? false)
    );
  }, [commands, query]);

  useEffect(() => {
    setActiveIndex(0);
  }, [query]);

  const execute = (cmd?: PaletteCommand) => {
    if (!cmd) return;
    onClose();
    cmd.run();
  };

  const renderIcon = (icon: PaletteCommand['icon']) => {
    switch (icon) {
      case 'launch':
        return <Play className="h-4 w-4 text-[var(--ui-accent)]" />;
      case 'skin':
        return <Palette className="h-4 w-4 text-[var(--ui-accent-2)]" />;
      case 'motion':
        return <Sparkles className="h-4 w-4 text-[var(--ui-warning)]" />;
      case 'account':
        return <User className="h-4 w-4 text-[var(--ui-success)]" />;
      case 'action':
        return <Zap className="h-4 w-4 text-[var(--ui-accent)]" />;
      default:
        return <LayoutGrid className="h-4 w-4 text-[var(--ui-text-secondary)]" />;
    }
  };

  return (
    <AnimatePresence>
      {open && (
        <div className="fixed inset-0 z-[70] flex items-start justify-center pt-[12vh] px-4">
          <motion.div
            initial={{ opacity: 0 }}
            animate={{ opacity: 1 }}
            exit={{ opacity: 0 }}
            transition={{ duration: intensity === 'Reduced' ? 0.08 : 0.16 }}
            onClick={onClose}
            className="fixed inset-0 bg-black/60 backdrop-blur-md"
          />
          <motion.div
            initial={intensity === 'Reduced' ? { opacity: 0 } : { opacity: 0, y: -16, scale: 0.96 }}
            animate={{ opacity: 1, y: 0, scale: 1 }}
            exit={intensity === 'Reduced' ? { opacity: 0 } : { opacity: 0, y: -10, scale: 0.97 }}
            transition={intensity === 'Reduced' ? { duration: 0.08 } : spring}
            className="relative z-10 w-full max-w-[620px] overflow-hidden border"
            style={{
              background: 'var(--ui-surface-elevated)',
              borderColor: 'var(--ui-border-strong)',
              borderRadius: skin === 'AtelierEditorial' ? '2px' : '20px',
              boxShadow: '0 28px 80px rgba(0, 0, 0, 0.72)',
            }}
            onKeyDown={(e) => {
              if (e.key === 'Escape') {
                e.preventDefault();
                onClose();
              } else if (e.key === 'ArrowDown') {
                e.preventDefault();
                setActiveIndex((i) => Math.min(filtered.length - 1, i + 1));
              } else if (e.key === 'ArrowUp') {
                e.preventDefault();
                setActiveIndex((i) => Math.max(0, i - 1));
              } else if (e.key === 'Enter') {
                e.preventDefault();
                execute(filtered[activeIndex]);
              }
            }}
          >
            <div className="flex items-center gap-3 border-b px-4 py-3.5" style={{ borderColor: 'var(--ui-border)' }}>
              <Search className="h-4 w-4 shrink-0 text-[var(--ui-accent)]" />
              <input
                ref={inputRef}
                value={query}
                onChange={(e) => setQuery(e.target.value)}
                placeholder={isZh ? '搜尋頁面、切換風格、帳號或常用目標…' : 'Search workspaces, skins, accounts, targets…'}
                className="w-full bg-transparent text-[14px] text-[var(--ui-text)] placeholder-[var(--ui-text-muted)] outline-none"
              />
              <kbd
                className="rounded px-1.5 py-0.5 font-mono-code text-[10.5px] text-[var(--ui-text-muted)]"
                style={{ border: '1px solid var(--ui-border)' }}
              >
                ESC
              </kbd>
            </div>

            <div className="max-h-[380px] overflow-y-auto p-2">
              {filtered.length === 0 ? (
                <div className="flex flex-col items-center justify-center py-10 text-xs text-[var(--ui-text-muted)]">
                  <Trash2 className="mb-2 h-5 w-5 opacity-40" />
                  {isZh ? '找不到相符的指令或項目' : 'No matching commands found'}
                </div>
              ) : (
                filtered.map((cmd, idx) => {
                  const selected = idx === activeIndex;
                  return (
                    <button
                      key={cmd.id}
                      type="button"
                      ref={(el) => {
                        if (selected && el) {
                          el.scrollIntoView({ block: 'nearest' });
                        }
                      }}
                      onMouseEnter={() => setActiveIndex(idx)}
                      onClick={() => execute(cmd)}
                      className="flex w-full cursor-pointer items-center justify-between gap-3 px-3.5 py-2.5 text-left transition-colors"
                      style={{
                        borderRadius: skin === 'AtelierEditorial' ? '2px' : '11px',
                        background: selected ? 'var(--ui-accent-soft)' : 'transparent',
                      }}
                    >
                      <div className="flex min-w-0 items-center gap-3">
                        <div
                          className="flex h-8 w-8 shrink-0 items-center justify-center border"
                          style={{
                            borderRadius: skin === 'AtelierEditorial' ? '2px' : '9px',
                            background: 'var(--ui-surface)',
                            borderColor: selected ? 'var(--ui-accent)' : 'var(--ui-border)',
                          }}
                        >
                          {renderIcon(cmd.icon)}
                        </div>
                        <div className="min-w-0">
                          <div className="truncate text-[13.5px] font-medium text-[var(--ui-text)]">{cmd.label}</div>
                          <div className="truncate text-[11px] text-[var(--ui-text-muted)]">
                            {cmd.group}
                            {cmd.subtitle ? ` · ${cmd.subtitle}` : ''}
                          </div>
                        </div>
                      </div>
                      {selected && <CornerDownLeft className="h-3.5 w-3.5 shrink-0 text-[var(--ui-accent)]" />}
                    </button>
                  );
                })
              )}
            </div>

            <div
              className="flex items-center justify-between border-t px-4 py-2 text-[11px] text-[var(--ui-text-muted)]"
              style={{ borderColor: 'var(--ui-border)' }}
            >
              <span className="flex items-center gap-1.5">
                <Command className="h-3 w-3" /> Ctrl + K
              </span>
              <span>{isZh ? '↑↓ 選擇 · Enter 執行' : '↑↓ Navigate · Enter Execute'}</span>
            </div>
          </motion.div>
        </div>
      )}
    </AnimatePresence>
  );
}
