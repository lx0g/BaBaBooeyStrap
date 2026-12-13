import type { ThemeMode, ThemePalette, UiStyle } from '../bridge/types';

export interface SkinPaletteTokens {
  canvas: string;
  canvasAlt: string;
  surface: string;
  surfaceElevated: string;
  surfaceHover: string;
  border: string;
  borderStrong: string;
  accent: string;
  accentSecondary: string;
  accentSoft: string;
  accentInk: string;
  textPrimary: string;
  textSecondary: string;
  textMuted: string;
  success: string;
  warning: string;
  danger: string;
  blob1: string;
  blob2: string;
  blob3: string;
  radiusCard: string;
  radiusControl: string;
  radiusPill: string;
  blurSurface: string;
  shadowCard: string;
  fontDisplay: string;
  fontBody: string;
  fontMono: string;
}

const PALETTES: Record<ThemePalette, {
  darkAccent: string;
  darkAccent2: string;
  darkInk: string;
  lightAccent: string;
  lightAccent2: string;
  lightInk: string;
  darkCanvas: string;
  lightCanvas: string;
  blob1: string;
  blob2: string;
  blob3: string;
}> = {
  ObsidianIndigo: {
    darkAccent: '#8B5CF6',
    darkAccent2: '#38BDF8',
    darkInk: '#FFFFFF',
    lightAccent: '#5B21B6',
    lightAccent2: '#0284C7',
    lightInk: '#FFFFFF',
    darkCanvas: '#080910',
    lightCanvas: '#F3F2FA',
    blob1: '#7C3AED',
    blob2: '#0EA5E9',
    blob3: '#EC4899',
  },
  ArcticSlate: {
    darkAccent: '#38BDF8',
    darkAccent2: '#818CF8',
    darkInk: '#061923',
    lightAccent: '#0284C7',
    lightAccent2: '#4F46E5',
    lightInk: '#FFFFFF',
    darkCanvas: '#070E14',
    lightCanvas: '#EEF5F9',
    blob1: '#0EA5E9',
    blob2: '#6366F1',
    blob3: '#2DD4BF',
  },
  SakuraInk: {
    darkAccent: '#F472B6',
    darkAccent2: '#C084FC',
    darkInk: '#2B091B',
    lightAccent: '#DB2777',
    lightAccent2: '#9333EA',
    lightInk: '#FFFFFF',
    darkCanvas: '#110912',
    lightCanvas: '#FBF2F7',
    blob1: '#EC4899',
    blob2: '#A855F7',
    blob3: '#FB7185',
  },
  EmeraldTerminal: {
    darkAccent: '#34D399',
    darkAccent2: '#22D3EE',
    darkInk: '#042217',
    lightAccent: '#059669',
    lightAccent2: '#0891B2',
    lightInk: '#FFFFFF',
    darkCanvas: '#07110E',
    lightCanvas: '#EDF7F2',
    blob1: '#10B981',
    blob2: '#06B6D4',
    blob3: '#84CC16',
  },
  DaylightPaper: {
    darkAccent: '#F59E0B',
    darkAccent2: '#FB7185',
    darkInk: '#261805',
    lightAccent: '#B45309',
    lightAccent2: '#E11D48',
    lightInk: '#FFFFFF',
    darkCanvas: '#130F0A',
    lightCanvas: '#F7F2E9',
    blob1: '#F59E0B',
    blob2: '#F43F5E',
    blob3: '#8B5CF6',
  },
  Monochrome: {
    darkAccent: '#F4F4F5',
    darkAccent2: '#A1A1AA',
    darkInk: '#09090B',
    lightAccent: '#111113',
    lightAccent2: '#52525B',
    lightInk: '#FFFFFF',
    darkCanvas: '#09090B',
    lightCanvas: '#F5F5F6',
    blob1: '#D4D4D8',
    blob2: '#71717A',
    blob3: '#A1A1AA',
  },
};

export function resolveIsLight(themeMode: ThemeMode, resolvedTheme: 'Dark' | 'Light'): boolean {
  if (themeMode === 'Light') return true;
  if (themeMode === 'Dark') return false;
  return resolvedTheme === 'Light';
}

export function buildSkinTokens(
  skin: UiStyle,
  palette: ThemePalette,
  isLight: boolean,
  acrylicOpacity: number
): SkinPaletteTokens {
  const p = PALETTES[palette] ?? PALETTES.ObsidianIndigo;
  const accent = isLight ? p.lightAccent : p.darkAccent;
  const accent2 = isLight ? p.lightAccent2 : p.darkAccent2;
  const accentInk = isLight ? p.lightInk : p.darkInk;
  const alphaFactor = Math.max(0.55, Math.min(0.96, acrylicOpacity / 255));
  const isMono = palette === 'Monochrome';

  if (skin === 'AtelierEditorial') {
    return {
      canvas: isMono ? (isLight ? '#F5F5F6' : '#09090B') : (isLight ? '#F4F1EA' : '#0D0E12'),
      canvasAlt: isMono ? (isLight ? '#E4E4E7' : '#141417') : (isLight ? '#EAE5DA' : '#14161D'),
      surface: isMono
        ? (isLight ? 'rgba(255, 255, 255, 0.94)' : 'rgba(18, 18, 20, 0.92)')
        : (isLight ? 'rgba(253, 251, 247, 0.94)' : 'rgba(17, 19, 25, 0.92)'),
      surfaceElevated: isMono ? (isLight ? '#FFFFFF' : '#1C1C20') : (isLight ? '#FFFFFF' : '#191C26'),
      surfaceHover: isLight ? 'rgba(17, 17, 19, 0.05)' : 'rgba(255, 255, 255, 0.06)',
      border: isLight ? 'rgba(17, 17, 19, 0.16)' : 'rgba(255, 255, 255, 0.16)',
      borderStrong: isLight ? 'rgba(17, 17, 19, 0.42)' : 'rgba(255, 255, 255, 0.42)',
      accent,
      accentSecondary: accent2,
      accentSoft: isLight ? `${accent}18` : `${accent}26`,
      accentInk,
      textPrimary: isMono ? (isLight ? '#111113' : '#F4F4F5') : (isLight ? '#111318' : '#F6F7FB'),
      textSecondary: isMono ? (isLight ? '#3F3F46' : '#D4D4D8') : (isLight ? '#374151' : '#C6CBD9'),
      textMuted: isMono ? (isLight ? '#71717A' : '#A1A1AA') : (isLight ? '#6B7280' : '#858DA4'),
      success: isLight ? '#059669' : '#34D399',
      warning: isLight ? '#D97706' : '#FBBF24',
      danger: isLight ? '#DC2626' : '#F87171',
      blob1: p.blob1,
      blob2: p.blob2,
      blob3: p.blob3,
      radiusCard: '2px',
      radiusControl: '2px',
      radiusPill: '2px',
      blurSurface: 'blur(8px)',
      shadowCard: isLight
        ? '4px 4px 0px rgba(17, 24, 39, 0.08)'
        : '4px 4px 0px rgba(0, 0, 0, 0.45)',
      fontDisplay: "'Segoe UI Variable Display', 'Bahnschrift', 'Segoe UI', 'Microsoft JhengHei UI', sans-serif",
      fontBody: "'Segoe UI Variable Text', 'Segoe UI', 'Microsoft JhengHei UI', sans-serif",
      fontMono: "'Cascadia Code', 'Consolas', monospace",
    };
  }

  if (skin === 'LiquidSpatial') {
    return {
      canvas: isMono ? (isLight ? '#F5F5F6' : '#09090B') : (isLight ? '#ECF1FA' : '#090C18'),
      canvasAlt: isMono ? (isLight ? '#E4E4E7' : '#141417') : (isLight ? '#E0E8F6' : '#12182D'),
      surface: isMono
        ? (isLight
          ? `rgba(255, 255, 255, ${(0.84 + alphaFactor * 0.14).toFixed(2)})`
          : `rgba(20, 20, 23, ${(0.62 + alphaFactor * 0.28).toFixed(2)})`)
        : (isLight
          ? `rgba(255, 255, 255, ${(0.80 + alphaFactor * 0.16).toFixed(2)})`
          : `rgba(22, 27, 46, ${(0.52 + alphaFactor * 0.28).toFixed(2)})`),
      surfaceElevated: isMono
        ? (isLight ? 'rgba(255, 255, 255, 0.96)' : 'rgba(30, 30, 34, 0.88)')
        : (isLight ? 'rgba(255, 255, 255, 0.96)' : 'rgba(33, 40, 66, 0.82)'),
      surfaceHover: isMono
        ? (isLight ? 'rgba(17, 17, 19, 0.05)' : 'rgba(255, 255, 255, 0.08)')
        : (isLight ? 'rgba(15, 23, 42, 0.05)' : 'rgba(46, 55, 90, 0.78)'),
      border: isLight ? 'rgba(17, 17, 19, 0.12)' : 'rgba(255, 255, 255, 0.16)',
      borderStrong: isLight ? `${accent}55` : `${accent}70`,
      accent,
      accentSecondary: accent2,
      accentSoft: isLight ? `${accent}1A` : `${accent}2B`,
      accentInk,
      textPrimary: isMono ? (isLight ? '#111113' : '#F4F4F5') : (isLight ? '#0F172A' : '#F8FAFC'),
      textSecondary: isMono ? (isLight ? '#3F3F46' : '#D4D4D8') : (isLight ? '#334155' : '#CBD5E1'),
      textMuted: isMono ? (isLight ? '#71717A' : '#A1A1AA') : (isLight ? '#64748B' : '#94A3B8'),
      success: isLight ? '#059669' : '#34D399',
      warning: isLight ? '#D97706' : '#FBBF24',
      danger: isLight ? '#E11D48' : '#FB7185',
      blob1: p.blob1,
      blob2: p.blob2,
      blob3: p.blob3,
      radiusCard: '24px',
      radiusControl: '16px',
      radiusPill: '9999px',
      blurSurface: 'blur(32px) saturate(180%)',
      shadowCard: isLight
        ? '0 20px 50px -15px rgba(15, 23, 42, 0.14), inset 0 1px 0 rgba(255,255,255,0.9)'
        : '0 24px 60px -16px rgba(0, 0, 0, 0.65), inset 0 1px 0 rgba(255,255,255,0.16)',
      fontDisplay: "'Segoe UI Variable Display', 'Segoe UI', 'Microsoft JhengHei UI', sans-serif",
      fontBody: "'Segoe UI Variable Text', 'Segoe UI', 'Microsoft JhengHei UI', sans-serif",
      fontMono: "'Cascadia Code', 'Consolas', monospace",
    };
  }

  // ObsidianFlow (default)
  return {
    canvas: isLight ? p.lightCanvas : p.darkCanvas,
    canvasAlt: isMono ? (isLight ? '#E4E4E7' : '#141417') : (isLight ? '#E8E6F4' : '#11131F'),
    surface: isMono
      ? (isLight
        ? `rgba(255, 255, 255, ${(0.84 + alphaFactor * 0.12).toFixed(2)})`
        : `rgba(18, 18, 20, ${(0.68 + alphaFactor * 0.26).toFixed(2)})`)
      : (isLight
        ? `rgba(255, 255, 255, ${(0.84 + alphaFactor * 0.12).toFixed(2)})`
        : `rgba(17, 19, 31, ${(0.64 + alphaFactor * 0.26).toFixed(2)})`),
    surfaceElevated: isMono ? (isLight ? '#FFFFFF' : 'rgba(28, 28, 31, 0.92)') : (isLight ? '#FFFFFF' : 'rgba(26, 29, 46, 0.88)'),
    surfaceHover: isLight ? 'rgba(15, 23, 42, 0.045)' : 'rgba(255, 255, 255, 0.065)',
    border: isLight ? 'rgba(15, 23, 42, 0.12)' : 'rgba(255, 255, 255, 0.11)',
    borderStrong: isLight ? `${accent}55` : `${accent}66`,
    accent,
    accentSecondary: accent2,
    accentSoft: isLight ? `${accent}18` : `${accent}24`,
    accentInk,
    textPrimary: isMono ? (isLight ? '#111113' : '#F4F4F5') : (isLight ? '#0F111A' : '#F4F6FD'),
    textSecondary: isMono ? (isLight ? '#3F3F46' : '#D4D4D8') : (isLight ? '#374151' : '#C2C9DE'),
    textMuted: isMono ? (isLight ? '#71717A' : '#A1A1AA') : (isLight ? '#6B7280' : '#7E87A3'),
    success: isLight ? '#059669' : '#34D399',
    warning: isLight ? '#D97706' : '#FBBF24',
    danger: isLight ? '#DC2626' : '#FB7185',
    blob1: p.blob1,
    blob2: p.blob2,
    blob3: p.blob3,
    radiusCard: '16px',
    radiusControl: '11px',
    radiusPill: '9999px',
    blurSurface: 'blur(24px) saturate(145%)',
    shadowCard: isLight
      ? '0 14px 36px -12px rgba(15, 23, 42, 0.12), inset 0 1px 0 rgba(255,255,255,0.8)'
      : '0 18px 44px -12px rgba(0, 0, 0, 0.65), inset 0 1px 0 rgba(255,255,255,0.08)',
    fontDisplay: "'Segoe UI Variable Display', 'Segoe UI', 'Microsoft JhengHei UI', sans-serif",
    fontBody: "'Segoe UI Variable Text', 'Segoe UI', 'Microsoft JhengHei UI', sans-serif",
    fontMono: "'Cascadia Code', 'Consolas', monospace",
  };
}

export function applyTokensToCssVars(tokens: SkinPaletteTokens): void {
  const root = document.documentElement.style;
  root.setProperty('--ui-canvas', tokens.canvas);
  root.setProperty('--ui-canvas-alt', tokens.canvasAlt);
  root.setProperty('--ui-surface', tokens.surface);
  root.setProperty('--ui-surface-elevated', tokens.surfaceElevated);
  root.setProperty('--ui-surface-hover', tokens.surfaceHover);
  root.setProperty('--ui-border', tokens.border);
  root.setProperty('--ui-border-strong', tokens.borderStrong);
  root.setProperty('--ui-accent', tokens.accent);
  root.setProperty('--ui-accent-2', tokens.accentSecondary);
  root.setProperty('--ui-accent-soft', tokens.accentSoft);
  root.setProperty('--ui-accent-ink', tokens.accentInk);
  root.setProperty('--ui-text', tokens.textPrimary);
  root.setProperty('--ui-text-secondary', tokens.textSecondary);
  root.setProperty('--ui-text-muted', tokens.textMuted);
  root.setProperty('--ui-success', tokens.success);
  root.setProperty('--ui-warning', tokens.warning);
  root.setProperty('--ui-danger', tokens.danger);
  root.setProperty('--ui-radius-card', tokens.radiusCard);
  root.setProperty('--ui-radius-control', tokens.radiusControl);
  root.setProperty('--ui-radius-pill', tokens.radiusPill);
  root.setProperty('--ui-blur', tokens.blurSurface);
  root.setProperty('--ui-shadow-card', tokens.shadowCard);
  root.setProperty('--ui-font-display', tokens.fontDisplay);
  root.setProperty('--ui-font-body', tokens.fontBody);
  root.setProperty('--ui-font-mono', tokens.fontMono);
}

export function getSpringConfig(skin: UiStyle) {
  if (skin === 'AtelierEditorial') {
    return { type: 'spring' as const, stiffness: 520, damping: 34, mass: 0.7 };
  }
  if (skin === 'LiquidSpatial') {
    return { type: 'spring' as const, stiffness: 260, damping: 22, mass: 0.9 };
  }
  return { type: 'spring' as const, stiffness: 360, damping: 28, mass: 0.8 };
}
