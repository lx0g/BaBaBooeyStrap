export type UiStyle = 'ObsidianFlow' | 'AtelierEditorial' | 'LiquidSpatial';
export type AnimationIntensity = 'Showcase' | 'MaxKinetic' | 'Reduced';
export type ThemeMode = 'System' | 'Dark' | 'Light';
export type ThemePalette = 'ObsidianIndigo' | 'ArcticSlate' | 'SakuraInk' | 'EmeraldTerminal' | 'DaylightPaper' | 'Monochrome';
export type WorkspaceId = 'Home' | 'Accounts' | 'Studio' | 'Companion' | 'Settings';
export type StudioTabId = 'Profiles' | 'FastFlags' | 'Mods' | 'Sounds';

export interface AccountDto {
  id: string;
  username: string;
  displayName: string;
  userId: number;
  isPrimary: boolean;
  isChecked: boolean;
  notes: string;
  avatarUrl: string | null;
  avatarInitial: string;
  settingsSummary: string;
  cookieHealth: string;
  runState: string;
  runningProcessId: number | null;
  runningSlotIndex: number | null;
  lastLaunchedAt: string | null;
}

export interface RunningInstanceDto {
  processId: number;
  windowHandleHex: string;
  title: string;
  accountUsername: string | null;
  slotIndex: number | null;
  monitorIndex: number;
  isMinimized: boolean;
  isFocused: boolean;
  isMuted: boolean;
}

export interface SavedTargetDto {
  id: string;
  name: string;
  targetInput: string;
  jobId: string | null;
  placeId: number | null;
  userId: number | null;
  gameName: string | null;
  thumbnailUrl: string | null;
}

export interface ExperienceProfileDto {
  id: string;
  name: string;
  placeId: number | null;
  universeId: number | null;
  enabled: boolean;
  framerateCap: number | null;
  graphicsQualityLevel: number | null;
  windowTilingMode: string | null;
  companionHudCorner: string | null;
  companionHudEnabled?: boolean | null;
  autoMuteBackground: boolean | null;
  fastFlagOverrides: Record<string, string>;
  notes: string;
}

export interface CustomSettingOverrideDto {
  key: string;
  value: string;
}

export interface AccountSettingsProfileDto {
  masterVolumePercent: number | null;
  qualityLevel: number | null;
  framerateCap: number | null;
  fullscreen: boolean | null;
  customOverrides: CustomSettingOverrideDto[];
}

export interface ModPackDto {
  id: string;
  name: string;
  priority: number;
  enabled: boolean;
  description: string | null;
  fileCount: number;
}

export interface ModConflictDto {
  relativePath: string;
  winningPackName: string;
  overriddenPackNames: string[];
  isIdenticalHash: boolean;
}

export interface SoundPackDto {
  preset: string;
  displayName: string;
  description: string;
  hasPreview: boolean;
}

export interface FastFlagPresetDto {
  id: string;
  category: string;
  categoryLabel?: string;
  title: string;
  description: string;
  flagName: string;
  valueType: string;
  defaultValue: string;
  mutualExclusionGroup: string | null;
  safetyLevel: string;
  safetyLevelLabel?: string;
}

export interface FastFlagEntryDto {
  name: string;
  value: string;
  rawType: 'bool' | 'number' | 'string';
  safetyLevel: string;
  expectedType: string;
  advisoryNote: string;
}

export interface FastFlagDiffDto {
  kind: string;
  key: string;
  oldValue: string | null;
  newValue: string | null;
}

export interface FastFlagSnapshotDto {
  snapshotId: string;
  label: string;
  createdAtUtc: string;
  flagCount: number;
}

export interface FastFlagWorkspacePayload {
  useFastFlagManager: boolean;
  entries: FastFlagEntryDto[];
  presets: FastFlagPresetDto[];
  snapshots: FastFlagSnapshotDto[];
  rawJson: string;
}

export interface SessionTimerDto {
  id: string;
  label: string;
  kind: string;
  isPaused: boolean;
  remaining: string;
  elapsed: string;
}

export interface SessionHistoryDto {
  sessionId: string;
  placeId: number;
  gameName: string | null;
  jobId: string | null;
  serverRegion: string | null;
  estimatedPingMs: number | null;
  accountUsername: string | null;
  startedAtUtc: string;
  endedAtUtc: string | null;
  duration: string | null;
}

export interface SavedBrowserGameDto {
  placeId: number;
  name: string;
  thumbnailUrl: string | null;
}

export interface BrowserGameInfoDto {
  placeId: number;
  universeId: number;
  gameName: string;
  thumbnailUrl: string | null;
}

export interface PublicServerDto {
  countryCode?: string | null;
  jobId: string;
  playing: number;
  maxPlayers: number;
  pingMs: number | null;
  fps: number | null;
  region: string | null;
}

export interface CompanionHudSnapshotDto {
  placeId: number | null;
  gameName: string | null;
  jobId: string | null;
  serverRegion: string | null;
  estimatedPingMs: number | null;
  serverUptime: string | null;
  sessionDuration: string;
  accountSlot: string | null;
  isAutoMuted: boolean;
  isEcoQoS: boolean;
}

export interface CustomIntegrationDto {
  name: string;
  location: string;
  launchArgs: string;
  delay: number;
  preLaunch: boolean;
  autoClose: boolean;
}

export interface AppStateSnapshotDto {
  appearance: {
    uiStyle: UiStyle;
    animationIntensity: AnimationIntensity;
    themeMode: ThemeMode;
    resolvedTheme: 'Dark' | 'Light';
    themePalette: ThemePalette;
    language: string;
    resolvedLanguageTag: string;
    useAcrylicBackground: boolean;
    acrylicBackgroundOpacity: number;
    reducedMotion: boolean;
    bootstrapperStyle: string;
    bootstrapperTitle: string;
    bootstrapperIcon: string;
    bootstrapperIconCustomLocation: string;
    robloxIcon: string;
    robloxTitle: string;
    robloxIconCustomLocation: string;
    customThemeName: string | null;
    showLauncherTrayIcon: boolean;
    minimizeToTray: boolean;
  };
  behaviour: {
    checkForUpdates: boolean;
    checkForAppUpdates: boolean;
    runOnStartup: boolean;
    backgroundUpdatesEnabled: boolean;
    confirmLaunches: boolean;
    forceReinstall: boolean;
    wpfSoftwareRender: boolean;
    developerMode: boolean;
    debugDisableVersionPackageCleanup: boolean;
    cleanerOptions: string;
    cleanRobloxCache: boolean;
    cleanRobloxStudioCache: boolean;
    cleanRobloxLogs: boolean;
    cleanBaBaBooeyStrapLogs: boolean;
    cleanRobloxCrashDumps: boolean;
    cleanerStatusText: string;
    isCleaning: boolean;
    appUpdateStatusText: string;
    isCheckingAppUpdate: boolean;
    liveLogs: string[];
  };
  channel: {
    channel: string;
    channelChangeMode: string;
    robloxDomain: string;
    locale: string;
    forceRobloxLanguage: boolean;
    effectiveLocalePreview: string;
    installedPlayerVersion: string;
    cdnTestResult: string;
    isTestingCdn: boolean;
  };
  globalRoblox: {
    framerateCap: number;
    readOnlyLocked: boolean;
    mouseSensitivity: number;
    savedQualityLevel: number;
    vrEnabled: boolean;
    preferredTransparency: number;
    reducedMotion: boolean;
    preferredTextSize: number;
  };
  integrations: {
    enableWindowManipulation: boolean;
    fakeBorderlessFullscreen: boolean;
    enableActivityTracking: boolean;
    useDiscordRichPresence: boolean;
    discordClientId: string;
    richPresenceStatusDisplayType: string;
    hideRpcButtons: boolean;
    showAccountOnRichPresence: boolean;
    showServerDetails: boolean;
    enableBetterMatchmaking: boolean;
    enableBetterMatchmakingRandomization: boolean;
    customIntegrations: CustomIntegrationDto[];
  };
  multiInstance: {
    multiInstanceEnabled: boolean;
    multiInstanceLaunchDelayMs: number;
    ownsMutex: boolean;
    waitingForMutex: boolean;
    mutexBadgeText: string;
    isProtocolRegistered: boolean;
    protocolStatusText: string;
    runningPidsText: string;
    restoreAccountWindowBounds: boolean;
    autoTagMultiInstanceWindowTitle: boolean;
    multiInstanceWindowTitleTemplate: string;
    enableQuickSwitcherHotkey: boolean;
    quickSwitcherHotkey: string;
    enableCycleWindowHotkey: boolean;
    cycleWindowHotkey: string;
    enableCyclePreviousWindowHotkey: boolean;
    cyclePreviousWindowHotkey: string;
    enableDirectSlotHotkeys: boolean;
    directSlotHotkeyModifier: string;
    enableWindowSwitchHighlight: boolean;
    floatingSwitcherBarEnabled: boolean;
    floatingSwitcherBarAutoShow: boolean;
    defaultWindowTilingMode: string;
    preferredTilingMonitorDevice: string | null;
    mainSidePrimaryMonitorDevice: string | null;
    mainSideSecondaryMonitorDevice: string | null;
    runningInstances: RunningInstanceDto[];
  };
  accounts: {
    isLaunching: boolean;
    isVerifyingCookies: boolean;
    primaryAccountId: string | null;
    selectedAccountId: string | null;
    isFollowUserTargetMode: boolean;
    targetName: string;
    launchTargetInput: string;
    launchJobId: string;
    resolvedGameName: string;
    resolvedGamePlaceIdText: string;
    resolvedGameThumbnailUrl: string | null;
    resolvedOwnerAvatarUrl: string | null;
    resolvedOwnerName: string;
    activityLogText: string;
    items: AccountDto[];
    savedTargets: SavedTargetDto[];
  };
  studio: {
    useFastFlagManager: boolean;
    fastFlagCount: number;
    activeModFileCount: number;
    currentFontStatus: string;
    selectedCursorPreset: string;
    hasCustomDeathSound: boolean;
    oldAvatarBackgroundEnabled: boolean;
    activeDefaultProfileId: string | null;
    selectedSoundPack: string;
    modConflictsSummary: string;
    experienceProfiles: ExperienceProfileDto[];
    modPacks: ModPackDto[];
    modConflicts: ModConflictDto[];
    soundPacks: SoundPackDto[];
    fastFlagPresets: FastFlagPresetDto[];
    snapshots: FastFlagSnapshotDto[];
  };
  companion: {
    complianceAcknowledged: boolean;
    hudEnabled: boolean;
    hudHotkey: string;
    commandBarHotkey: string;
    hudOpacity: number;
    hudCorner: string;
    autoMuteBackgroundInstances: boolean;
    activeInstancePriority: string;
    backgroundInstanceEcoQoS: boolean;
    autoBorderlessOnLaunch: boolean;
    snapshot: CompanionHudSnapshotDto;
    timers: SessionTimerDto[];
    recentSessions: SessionHistoryDto[];
    publicServers: PublicServerDto[];
    savedBrowserGames: SavedBrowserGameDto[];
    isLoadingServers: boolean;
    statusMessage: string;
  };
  status: {
    message: string;
    hasUnsavedChanges: boolean;
    selectedWorkspace: string;
  };
}

export interface MonitorDto {
  deviceName: string;
  displayName: string;
  isPrimary: boolean;
  width: number;
  height: number;
}

export interface AppBootstrapDto {
  state: AppStateSnapshotDto;
  strings: Record<string, string>;
  enStrings: Record<string, string>;
  zhStrings: Record<string, string>;
  needsOnboarding: boolean;
  appVersion: string;
  runtimeInfo: string;
  paths: {
    base: string;
    versions: string;
    logs: string;
    modifications: string;
  };
  monitors: MonitorDto[];
  globalMirrors: string[];
  customThemes: string[];
  activeTheme: string | null;
}

export interface PatchSettingsResult {
  undoId: string | null;
  summaryKey: string;
  state: AppStateSnapshotDto;
}

export interface UndoToastItem {
  id: string;
  undoId: string | null;
  message: string;
  variant?: 'success' | 'error' | 'warning';
}
