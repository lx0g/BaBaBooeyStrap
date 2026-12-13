export function t(
  strings: Record<string, string>,
  key: string,
  fallback?: string,
  ...args: (string | number)[]
): string {
  let template = strings[key] ?? fallback ?? key;
  for (let i = 0; i < args.length; i++) {
    template = template.replace(new RegExp(`\\{${i}\\}`, 'g'), String(args[i]));
  }
  return template;
}

export const FALLBACK_ZH_TW: Record<string, string> = {
  Str_Ui_Skin_ObsidianFlow: '流動黑曜石',
  Str_Ui_Skin_ObsidianFlowDesc: '深邃燻黑玻璃、流動極光與游標聚光燈',
  Str_Ui_Skin_AtelierEditorial: '現代工業海報',
  Str_Ui_Skin_AtelierEditorialDesc: '不對稱建築索引、巨幅排印與精密格線',
  Str_Ui_Skin_LiquidSpatial: '空間液態浮層',
  Str_Ui_Skin_LiquidSpatialDesc: '懸浮磁吸膠囊 Dock、靈動島與高通透散景',
  Str_Ui_Motion_Showcase: '旗艦動感級',
  Str_Ui_Motion_MaxKinetic: '極致華麗展示',
  Str_Ui_Motion_Reduced: '精簡減少動態',
  Str_Ui_CmdPalettePlaceholder: '搜尋頁面、切換風格、帳號、FastFlags 或指令…',
  Str_Ui_CmdPaletteHint: 'Ctrl+K 瞬移指令',
  Str_Ui_ToastSaved: '設定已即時套用並儲存',
  Str_Ui_ToastSkinApplied: '介面風格已切換',
  Str_Ui_ToastLanguageApplied: '語系已即時切換',
  Str_Ui_Undo: '復原',
  Str_Ui_FastFlagStaged: '已暫存 {0} 項 FastFlags 變更',
  Str_Ui_CommitWithSnapshot: '建立快照並套用',
  Str_Ui_DiscardStaged: '放棄',
};

export const FALLBACK_EN_US: Record<string, string> = {
  Str_Ui_Skin_ObsidianFlow: 'Obsidian Flow',
  Str_Ui_Skin_ObsidianFlowDesc: 'Smoked glass rail, kinetic aurora & cursor spotlight',
  Str_Ui_Skin_AtelierEditorial: 'Atelier Editorial',
  Str_Ui_Skin_AtelierEditorialDesc: 'Swiss index rail, bold typography & technical crosshair',
  Str_Ui_Skin_LiquidSpatial: 'Liquid Spatial',
  Str_Ui_Skin_LiquidSpatialDesc: 'Floating magnetic dock, Dynamic Island & bokeh glass',
  Str_Ui_Motion_Showcase: 'Showcase Craft',
  Str_Ui_Motion_MaxKinetic: 'Max Kinetic',
  Str_Ui_Motion_Reduced: 'Reduced Motion',
  Str_Ui_CmdPalettePlaceholder: 'Search workspaces, skins, accounts, FastFlags, actions…',
  Str_Ui_CmdPaletteHint: 'Ctrl+K Quick Jump',
  Str_Ui_ToastSaved: 'Applied and saved immediately',
  Str_Ui_ToastSkinApplied: 'UI style switched',
  Str_Ui_ToastLanguageApplied: 'Language switched',
  Str_Ui_Undo: 'Undo',
  Str_Ui_FastFlagStaged: '{0} staged FastFlag changes',
  Str_Ui_CommitWithSnapshot: 'Snapshot & Apply',
  Str_Ui_DiscardStaged: 'Discard',
};
