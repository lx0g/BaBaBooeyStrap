import type {
  AppBootstrapDto,
  AppStateSnapshotDto,
  FastFlagWorkspacePayload,
  PatchSettingsResult,
  UiStyle,
  AnimationIntensity,
  ThemeMode,
  ThemePalette,
} from './types';
import { FALLBACK_EN_US, FALLBACK_ZH_TW } from './i18n';

interface WebView2Host {
  postMessage(message: string): void;
  addEventListener(type: 'message', listener: (ev: { data: unknown }) => void): void;
  removeEventListener(type: 'message', listener: (ev: { data: unknown }) => void): void;
}

declare global {
  interface Window {
    chrome?: {
      webview?: WebView2Host;
    };
  }
}

type EventHandler = (payload: unknown) => void;

class UiBridgeClient {
  private readonly pending = new Map<string, { resolve: (v: unknown) => void; reject: (e: Error) => void; timer: number }>();
  private readonly listeners = new Map<string, Set<EventHandler>>();
  private seq = 0;
  private initialized = false;
  private mockState: AppBootstrapDto | null = null;
  private mockFlags: Record<string, string | number | boolean> = {
    FFlagDebugDisplayFPS: true,
    DFIntTaskSchedulerTargetFps: 144,
    FFlagDebugGraphicsPreferD3D11: true,
    FIntDebugForceMSAASamples: 2,
  };

  public readonly isHostedInWebView2 = Boolean(window.chrome?.webview);

  private ensureListening(): void {
    if (this.initialized || !window.chrome?.webview) return;
    this.initialized = true;
    window.chrome.webview.addEventListener('message', (ev) => {
      const msg = typeof ev.data === 'string' ? JSON.parse(ev.data) : (ev.data as Record<string, unknown>);
      if (!msg || typeof msg !== 'object') return;
      if (msg.type === 'response') {
        const id = String(msg.id ?? '');
        const entry = this.pending.get(id);
        if (!entry) return;
        window.clearTimeout(entry.timer);
        this.pending.delete(id);
        if (msg.ok) entry.resolve(msg.result);
        else entry.reject(new Error(String(msg.error ?? 'Unknown RPC error')));
      } else if (msg.type === 'event') {
        const name = String(msg.event ?? '');
        const set = this.listeners.get(name);
        if (set) {
          for (const fn of set) fn(msg.payload);
        }
      }
    });
  }

  public subscribe(eventName: string, handler: EventHandler): () => void {
    this.ensureListening();
    let set = this.listeners.get(eventName);
    if (!set) {
      set = new Set();
      this.listeners.set(eventName, set);
    }
    set.add(handler);
    return () => {
      set?.delete(handler);
    };
  }

  public emitLocal(eventName: string, payload?: unknown): void {
    const set = this.listeners.get(eventName);
    if (set) {
      for (const fn of set) fn(payload);
    }
  }

  public async invoke<T = unknown>(method: string, params?: Record<string, unknown>): Promise<T> {
    this.ensureListening();
    if (!window.chrome?.webview) {
      return this.handleMock<T>(method, params);
    }

    const id = `rpc_${++this.seq}`;
    const payload = JSON.stringify({ id, method, params: params ?? {} });
    return new Promise<T>((resolve, reject) => {
      const timeoutMs = method === 'app.getBootstrap' ? 15000 : 300000;
      const timer = window.setTimeout(() => {
        this.pending.delete(id);
        reject(new Error(`RPC timed out: ${method}`));
      }, timeoutMs);
      this.pending.set(id, {
        timer,
        resolve: (v) => resolve(v as T),
        reject,
      });
      try {
        window.chrome!.webview!.postMessage(payload);
      } catch (error) {
        window.clearTimeout(timer);
        this.pending.delete(id);
        reject(error);
      }
    });
  }

  private getMockBootstrap(): AppBootstrapDto {
    if (this.mockState) return this.mockState;
    const isZh = navigator.language.toLowerCase().startsWith('zh');
    this.mockState = {
      needsOnboarding: false,
      appVersion: '2.1.10',
      runtimeInfo: '.NET 8.0 | win-x64 | WebView2 Showcase',
      paths: {
        base: 'C:\\Users\\Player\\AppData\\Local\\BaBaBooeyStrap',
        versions: 'C:\\Users\\Player\\AppData\\Local\\BaBaBooeyStrap\\Versions',
        logs: 'C:\\Users\\Player\\AppData\\Local\\BaBaBooeyStrap\\Logs',
        modifications: 'C:\\Users\\Player\\AppData\\Local\\BaBaBooeyStrap\\Modifications',
      },
      monitors: [
        { deviceName: '\\\\.\\DISPLAY1', displayName: 'Primary 2560x1440 (165Hz)', isPrimary: true, width: 2560, height: 1440 },
        { deviceName: '\\\\.\\DISPLAY2', displayName: 'Secondary 1920x1080', isPrimary: false, width: 1920, height: 1080 },
      ],
      globalMirrors: ['setup.rbxcdn.com', 's3.amazonaws.com/setup.roblox.com'],
      customThemes: ['DefaultFluent'],
      activeTheme: 'DefaultFluent',
      enStrings: FALLBACK_EN_US,
      zhStrings: FALLBACK_ZH_TW,
      strings: isZh ? FALLBACK_ZH_TW : FALLBACK_EN_US,
      state: {
        appearance: {
          uiStyle: 'ObsidianFlow',
          animationIntensity: 'Showcase',
          themeMode: 'Dark',
          resolvedTheme: 'Dark',
          themePalette: 'ObsidianIndigo',
          language: isZh ? 'TraditionalChinese' : 'English',
          resolvedLanguageTag: isZh ? 'zh-TW' : 'en-US',
          useAcrylicBackground: true,
          acrylicBackgroundOpacity: 190,
          reducedMotion: false,
          bootstrapperStyle: 'FluentAeroDialog',
          bootstrapperTitle: 'BaBaBooeyStrap',
          bootstrapperIcon: 'IconBloxstrap',
          bootstrapperIconCustomLocation: '',
          robloxIcon: 'IconDefault',
          robloxTitle: 'Roblox',
          robloxIconCustomLocation: '',
          customThemeName: 'DefaultFluent',
          showLauncherTrayIcon: true,
          minimizeToTray: true,
        },
        behaviour: {
          checkForUpdates: true,
          checkForAppUpdates: true,
          runOnStartup: false,
          backgroundUpdatesEnabled: true,
          confirmLaunches: false,
          forceReinstall: false,
          wpfSoftwareRender: false,
          developerMode: true,
          debugDisableVersionPackageCleanup: false,
          cleanerOptions: 'TwoWeeks',
          cleanRobloxCache: true,
          cleanRobloxStudioCache: true,
          cleanRobloxLogs: true,
          cleanBaBaBooeyStrapLogs: true,
          cleanRobloxCrashDumps: false,
          cleanerStatusText: '142 MB ready to reclaim',
          isCleaning: false,
          appUpdateStatusText: 'Up to date (2.1.10)',
          isCheckingAppUpdate: false,
          liveLogs: [
            '[17:04:11] [INFO] Core.Bootstrapper: CDN mirror setup.rbxcdn.com selected (14ms)',
            '[17:04:12] [INFO] MultiInstance: Mutex holder active · 2 active Roblox slots',
            '[17:04:14] [INFO] Companion: WASAPI focus auto-mute ready',
          ],
        },
        channel: {
          channel: 'production',
          channelChangeMode: 'ForceSwitch',
          robloxDomain: 'roblox.com',
          locale: 'nil',
          forceRobloxLanguage: false,
          effectiveLocalePreview: 'auto',
          installedPlayerVersion: 'version-9b48d0f214c74a1c (2.654.0)',
          cdnTestResult: 'setup.rbxcdn.com · 14 ms',
          isTestingCdn: false,
        },
        globalRoblox: {
          framerateCap: 144,
          readOnlyLocked: true,
          mouseSensitivity: 1.0,
          savedQualityLevel: 7,
          vrEnabled: false,
          preferredTransparency: 0.9,
          reducedMotion: false,
          preferredTextSize: 1,
        },
        integrations: {
          enableWindowManipulation: true,
          fakeBorderlessFullscreen: true,
          enableActivityTracking: true,
          useDiscordRichPresence: true,
          discordClientId: '1005469189907173486',
          richPresenceStatusDisplayType: 'Name',
          hideRpcButtons: true,
          showAccountOnRichPresence: false,
          showServerDetails: true,
          enableBetterMatchmaking: true,
          enableBetterMatchmakingRandomization: false,
          customIntegrations: [],
        },
        multiInstance: {
          multiInstanceEnabled: true,
          multiInstanceLaunchDelayMs: 1200,
          ownsMutex: true,
          waitingForMutex: false,
          mutexBadgeText: 'MUTEX OWNER',
          isProtocolRegistered: true,
          protocolStatusText: 'roblox-player:// Registered',
          runningPidsText: '24810, 31904',
          restoreAccountWindowBounds: true,
          autoTagMultiInstanceWindowTitle: true,
          multiInstanceWindowTitleTemplate: '[#{Index}] [{Server}] {Account} - {OriginalTitle}',
          enableQuickSwitcherHotkey: true,
          quickSwitcherHotkey: 'Ctrl+Alt+Space',
          enableCycleWindowHotkey: true,
          cycleWindowHotkey: 'Ctrl+Alt+Right',
          enableCyclePreviousWindowHotkey: true,
          cyclePreviousWindowHotkey: 'Ctrl+Alt+Left',
          enableDirectSlotHotkeys: true,
          directSlotHotkeyModifier: 'Ctrl+Alt',
          enableWindowSwitchHighlight: true,
          floatingSwitcherBarEnabled: true,
          floatingSwitcherBarAutoShow: true,
          defaultWindowTilingMode: 'SingleMonitorGrid',
          preferredTilingMonitorDevice: null,
          mainSidePrimaryMonitorDevice: null,
          mainSideSecondaryMonitorDevice: null,
          runningInstances: [
            {
              processId: 24810,
              windowHandleHex: '0x001A0842',
              title: '[#1] [Tokyo] MainBuilder - Roblox',
              accountUsername: 'MainBuilder',
              slotIndex: 1,
              monitorIndex: 1,
              isMinimized: false,
              isFocused: true,
              isMuted: false,
            },
            {
              processId: 31904,
              windowHandleHex: '0x002B1104',
              title: '[#2] [Tokyo] FarmAlt_02 - Roblox',
              accountUsername: 'FarmAlt_02',
              slotIndex: 2,
              monitorIndex: 1,
              isMinimized: false,
              isFocused: false,
              isMuted: true,
            },
          ],
        },
        accounts: {
          isLaunching: false,
          isVerifyingCookies: false,
          primaryAccountId: '11111111-1111-1111-1111-111111111111',
          selectedAccountId: '11111111-1111-1111-1111-111111111111',
          isFollowUserTargetMode: false,
          targetName: 'Deepwoken',
          launchTargetInput: '4111023553',
          launchJobId: '',
          resolvedGameName: 'Deepwoken',
          resolvedGamePlaceIdText: '4111023553',
          resolvedGameThumbnailUrl: null,
          resolvedOwnerAvatarUrl: null,
          resolvedOwnerName: 'Monad Studios',
          activityLogText: '[17:02:10] Launched MainBuilder -> 4111023553',
          items: [
            {
              id: '11111111-1111-1111-1111-111111111111',
              username: 'MainBuilder',
              displayName: 'Main Builder',
              userId: 10293847,
              isPrimary: true,
              isChecked: true,
              notes: 'Main PVP & Studio',
              avatarUrl: null,
              avatarInitial: 'M',
              settingsSummary: 'Native Global Settings',
              cookieHealth: 'Valid',
              runState: 'Running',
              runningProcessId: 24810,
              runningSlotIndex: 1,
              lastLaunchedAt: '2026/12/13 17:02',
            },
            {
              id: '22222222-2222-2222-2222-222222222222',
              username: 'FarmAlt_02',
              displayName: 'Alt Two',
              userId: 99887766,
              isPrimary: false,
              isChecked: true,
              notes: 'Low EcoQoS + Auto-Mute',
              avatarUrl: null,
              avatarInitial: 'F',
              settingsSummary: '60 FPS · Quality 1',
              cookieHealth: 'Valid',
              runState: 'Running',
              runningProcessId: 31904,
              runningSlotIndex: 2,
              lastLaunchedAt: '2026/12/13 17:03',
            },
          ],
          savedTargets: [
            {
              id: 'aaaa1111-1111-1111-1111-111111111111',
              name: 'Deepwoken',
              targetInput: '4111023553',
              jobId: null,
              placeId: 4111023553,
              userId: null,
              gameName: 'Deepwoken',
              thumbnailUrl: null,
            },
            {
              id: 'bbbb2222-2222-2222-2222-222222222222',
              name: 'Classic Crossroads',
              targetInput: '1818',
              jobId: null,
              placeId: 1818,
              userId: null,
              gameName: 'Classic Crossroads',
              thumbnailUrl: null,
            },
          ],
        },
        studio: {
          useFastFlagManager: true,
          fastFlagCount: 4,
          activeModFileCount: 12,
          currentFontStatus: 'Custom Font: Inter-SemiBold.ttf',
          selectedCursorPreset: 'Classic2013',
          hasCustomDeathSound: true,
          oldAvatarBackgroundEnabled: false,
          activeDefaultProfileId: 'prof-comp',
          selectedSoundPack: 'OldWalk',
          modConflictsSummary: '',
          experienceProfiles: [
            {
              id: 'prof-comp',
              name: 'Competitive Low Latency',
              placeId: 4111023553,
              universeId: null,
              enabled: true,
              framerateCap: 240,
              graphicsQualityLevel: 2,
              windowTilingMode: 'SingleMonitorGrid',
              companionHudCorner: 'TopRight',
              autoMuteBackground: true,
              fastFlagOverrides: { DFIntTaskSchedulerTargetFps: '240' },
              notes: '240 FPS + TopRight HUD',
            },
          ],
          modPacks: [
            { id: 'clean-sky', name: 'Atmospheric Night Sky', priority: 0, enabled: true, description: 'Crisp high-contrast night skybox', fileCount: 8 },
            { id: 'minimal-ui', name: 'Clean Cursor & Fonts', priority: 1, enabled: true, description: 'Minimal crosshair and sleek typography', fileCount: 4 },
          ],
          modConflicts: [],
          soundPacks: [
            { preset: 'Default', displayName: 'Default Roblox', description: 'Original modern Roblox audio', hasPreview: false },
            { preset: 'OldJump', displayName: 'Classic Jump', description: '2011 classic boing jump SFX', hasPreview: true },
            { preset: 'OldWalk', displayName: 'Classic Footsteps', description: 'Retro crunchy footsteps', hasPreview: true },
            { preset: 'OldGetUp', displayName: 'Classic Get Up', description: 'Vintage respawn & climb chime', hasPreview: true },
            { preset: 'Empty', displayName: 'Silent Pack', description: 'Mute stock movement SFX', hasPreview: true },
          ],
          fastFlagPresets: [
            { id: 'fps-144', category: 'Performance', title: 'Target 144 FPS', description: 'Cap task scheduler to 144Hz', flagName: 'DFIntTaskSchedulerTargetFps', valueType: 'Integer', defaultValue: '144', mutualExclusionGroup: null, safetyLevel: 'AllowlistSafe' },
            { id: 'd3d11', category: 'Rendering', title: 'Direct3D 11', description: 'Prefer stable DirectX 11 pipeline', flagName: 'FFlagDebugGraphicsPreferD3D11', valueType: 'Boolean', defaultValue: 'True', mutualExclusionGroup: 'RenderAPI', safetyLevel: 'AllowlistSafe' },
            { id: 'vulkan', category: 'Rendering', title: 'Vulkan Backend', description: 'Low-overhead Vulkan graphics API', flagName: 'FFlagDebugGraphicsPreferVulkan', valueType: 'Boolean', defaultValue: 'True', mutualExclusionGroup: 'RenderAPI', safetyLevel: 'VisualRisky' },
            { id: 'fps-hud', category: 'Telemetry', title: 'Display Built-in FPS', description: 'Overlay Roblox native frame counter', flagName: 'FFlagDebugDisplayFPS', valueType: 'Boolean', defaultValue: 'True', mutualExclusionGroup: null, safetyLevel: 'AllowlistSafe' },
          ],
          snapshots: [
            { snapshotId: 'snap-1', label: 'Baseline 2.0', createdAtUtc: '2026/12/13 16:40', flagCount: 4 },
          ],
        },
        companion: {
          complianceAcknowledged: true,
          hudEnabled: true,
          hudHotkey: 'Ctrl+Alt+H',
          commandBarHotkey: 'Ctrl+Alt+K',
          hudOpacity: 0.9,
          hudCorner: 'TopRight',
          autoMuteBackgroundInstances: true,
          activeInstancePriority: 'AboveNormal',
          backgroundInstanceEcoQoS: true,
          autoBorderlessOnLaunch: true,
          snapshot: {
            placeId: 4111023553,
            gameName: 'Deepwoken',
            jobId: 'f4a92c11-88b0-4210',
            serverRegion: 'Tokyo · JP',
            estimatedPingMs: 28,
            serverUptime: '03:14:22',
            sessionDuration: '00:42:18',
            accountSlot: 'Slot #1',
            isAutoMuted: false,
            isEcoQoS: false,
          },
          timers: [
            { id: 't1', label: 'Boss Respawn', kind: 'Countdown', isPaused: false, remaining: '00:12:45', elapsed: '00:02:15' },
          ],
          recentSessions: [
            { sessionId: 's1', placeId: 4111023553, gameName: 'Deepwoken', jobId: 'f4a92c11', serverRegion: 'Tokyo · JP', estimatedPingMs: 28, accountUsername: 'MainBuilder', startedAtUtc: '2026/12/13 16:18', endedAtUtc: null, duration: '00:42:18' },
          ],
          publicServers: [
            { jobId: 'jp-tyo-91a', playing: 18, maxPlayers: 24, pingMs: 24, fps: 59.8, region: 'Tokyo, JP', countryCode: 'JP' },
            { jobId: 'sg-sin-42b', playing: 11, maxPlayers: 24, pingMs: 56, fps: 59.5, region: 'Singapore, SG', countryCode: 'SG' },
            { jobId: 'us-lax-08c', playing: 22, maxPlayers: 24, pingMs: 138, fps: 58.2, region: 'Los Angeles, US', countryCode: 'US' },
          ],
          savedBrowserGames: [],
          isLoadingServers: false,
          statusMessage: 'Companion live telemetry synced',
        },
        status: {
          message: 'Ready · 2.0 Preview Mode',
          hasUnsavedChanges: false,
          selectedWorkspace: 'Home',
        },
      },
    };
    return this.mockState;
  }

  private async handleMock<T>(method: string, params?: Record<string, unknown>): Promise<T> {
    const boot = this.getMockBootstrap();
    const s: AppStateSnapshotDto = boot.state;

    if (method === 'app.getBootstrap') return boot as unknown as T;
    if (method === 'app.getState') return s as unknown as T;

    if (method === 'settings.patch' && params) {
      for (const [k, v] of Object.entries(params)) {
        if (k === 'uiStyle') s.appearance.uiStyle = v as UiStyle;
        if (k === 'animationIntensity') {
          s.appearance.animationIntensity = v as AnimationIntensity;
          s.appearance.reducedMotion = v === 'Reduced';
        }
        if (k === 'reducedMotion') {
          s.appearance.reducedMotion = Boolean(v);
          if (v) s.appearance.animationIntensity = 'Reduced';
          else if (s.appearance.animationIntensity === 'Reduced') s.appearance.animationIntensity = 'Showcase';
        }
        if (k === 'themeMode') s.appearance.themeMode = v as ThemeMode;
        if (k === 'themePalette') s.appearance.themePalette = v as ThemePalette;
        if (k === 'language') {
          s.appearance.language = String(v);
          const zh = v === 'TraditionalChinese';
          s.appearance.resolvedLanguageTag = zh ? 'zh-TW' : 'en-US';
          boot.strings = zh ? FALLBACK_ZH_TW : FALLBACK_EN_US;
        }
        if (k === 'useAcrylicBackground') s.appearance.useAcrylicBackground = Boolean(v);
        if (k === 'acrylicBackgroundOpacity') s.appearance.acrylicBackgroundOpacity = Number(v);
        if (k === 'multiInstanceEnabled') s.multiInstance.multiInstanceEnabled = Boolean(v);
        if (k === 'hudEnabled') s.companion.hudEnabled = Boolean(v);
        if (k === 'hudCorner') s.companion.hudCorner = String(v);
        if (k === 'hudOpacity') s.companion.hudOpacity = Number(v);
        if (k === 'complianceAcknowledged') s.companion.complianceAcknowledged = Boolean(v);
        if (k === 'selectedSoundPack') s.studio.selectedSoundPack = String(v);
        if (k === 'defaultWindowTilingMode') s.multiInstance.defaultWindowTilingMode = String(v);
      }
      const res: PatchSettingsResult = {
        undoId: `mock_${Date.now()}`,
        summaryKey: params.uiStyle ? 'Str_Ui_ToastSkinApplied' : 'Str_Ui_ToastSaved',
        state: structuredClone(s),
      };
      return res as unknown as T;
    }

    if (method === 'studio.fastflags.getAll') {
      const payload: FastFlagWorkspacePayload = {
        useFastFlagManager: s.studio.useFastFlagManager,
        entries: Object.entries(this.mockFlags).map(([name, val]) => ({
          name,
          value: String(val),
          rawType: typeof val === 'boolean' ? 'bool' : typeof val === 'number' ? 'number' : 'string',
          safetyLevel: name.includes('Vulkan') ? 'VisualRisky' : 'AllowlistSafe',
          expectedType: typeof val === 'boolean' ? 'Boolean' : typeof val === 'number' ? 'Integer' : 'String',
          advisoryNote: 'Verified preset',
        })),
        presets: s.studio.fastFlagPresets,
        snapshots: s.studio.snapshots,
        rawJson: JSON.stringify(this.mockFlags, null, 2),
      };
      return payload as unknown as T;
    }

    if (method === 'studio.fastflags.previewDiff' && params?.flags) {
      const incoming = params.flags as Record<string, unknown>;
      const diffs: { kind: string; key: string; oldValue: string | null; newValue: string | null }[] = [];
      for (const [key, val] of Object.entries(incoming)) {
        const oldRaw = this.mockFlags[key];
        const newStr = String(val);
        if (oldRaw === undefined) {
          diffs.push({ kind: 'Added', key, oldValue: null, newValue: newStr });
        } else {
          const oldStr = String(oldRaw);
          if (oldStr.toLowerCase() !== newStr.toLowerCase()) {
            diffs.push({ kind: 'Modified', key, oldValue: oldStr, newValue: newStr });
          }
        }
      }
      for (const key of Object.keys(this.mockFlags)) {
        if (!(key in incoming)) {
          diffs.push({ kind: 'Removed', key, oldValue: String(this.mockFlags[key]), newValue: null });
        }
      }
      return { diffs } as unknown as T;
    }

    if (method === 'studio.fastflags.applyBatch' && params?.flags) {
      this.mockFlags = { ...(params.flags as Record<string, string | number | boolean>) };
      s.studio.fastFlagCount = Object.keys(this.mockFlags).length;
      return {
        applied: true,
        payload: await this.handleMock<FastFlagWorkspacePayload>('studio.fastflags.getAll'),
        state: structuredClone(s),
      } as unknown as T;
    }

    if (method === 'accounts.move') {
      const accountId = String(params?.accountId ?? '');
      const delta = Number(params?.delta ?? 0);
      const items = s.accounts.items;
      const index = items.findIndex((item) => item.id === accountId);
      const targetIndex = index + delta;
      if (delta !== 0 && index >= 0 && targetIndex >= 0 && targetIndex < items.length) {
        const [moved] = items.splice(index, 1);
        items.splice(targetIndex, 0, moved);
      }
      return structuredClone(s) as unknown as T;
    }

    if (method === 'targets.setActive') {
      const target = s.accounts.savedTargets.find(item => item.id === params?.targetId);
      if (target) {
        s.accounts.launchTargetInput = target.targetInput;
        s.accounts.launchJobId = target.jobId ?? '';
        s.accounts.targetName = target.name;
        s.accounts.resolvedGameName = target.gameName || target.name;
        s.accounts.resolvedGamePlaceIdText = target.placeId?.toString() ?? '';
        s.accounts.resolvedGameThumbnailUrl = target.thumbnailUrl;
      }
      return structuredClone(s) as unknown as T;
    }

    if (method === 'companion.games.resolve' || method === 'companion.servers.browse') {
      const placeId = Number(params?.placeId);
      const saved = s.companion.savedBrowserGames.find(game => game.placeId === placeId);
      const target = s.accounts.savedTargets.find(item => item.placeId === placeId);
      const gameName = saved?.name || target?.gameName || target?.name || `Place ${placeId}`;
      const gameInfo = { placeId, universeId: placeId, gameName, thumbnailUrl: null };
      if (method === 'companion.games.resolve') return { gameInfo } as unknown as T;
      return {
        servers: s.companion.publicServers, nextCursor: null, gameInfo, flagIcons: {}, errorCode: null, state: structuredClone(s),
      } as unknown as T;
    }

    if (method === 'companion.games.save') {
      const placeId = Number(params?.placeId);
      const game = {
        placeId,
        name: String(params?.name ?? `Place ${placeId}`),
        thumbnailUrl: typeof params?.thumbnailUrl === 'string' ? params.thumbnailUrl : null,
      };
      const games = s.companion.savedBrowserGames;
      const index = games.findIndex(item => item.placeId === placeId);
      if (index < 0) games.push(game);
      else games[index] = game;
      return { saved: true, game, state: structuredClone(s) } as unknown as T;
    }

    if (method === 'companion.games.remove') {
      const placeId = Number(params?.placeId);
      const games = s.companion.savedBrowserGames;
      s.companion.savedBrowserGames = games.filter(game => game.placeId !== placeId);
      const removed = s.companion.savedBrowserGames.length !== games.length;
      return { removed, state: structuredClone(s) } as unknown as T;
    }

    return structuredClone(s) as unknown as T;
  }
}

export const rpc = new UiBridgeClient();
