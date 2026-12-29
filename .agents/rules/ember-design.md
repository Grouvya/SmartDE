---
description: Follow the Smart DE Ember design system (Ember.zip / 730-frame concept) for all new features and UI work
---

# Ember Design System Standard

Whenever adding new features, windows, dialogs, flyouts, widgets, or module screens to Smart DE, follow the **Ember 730** concept (`Ember.zip` / `Themes/Tokens.xaml` / `Services/ThemeEngine.cs`) as the single design reference.

## 1. Color Palette & Semantic Tokens
Always bind to theme resources (`{DynamicResource ...}` in XAML or `ThemeEngine.*Brush` in C#) rather than hardcoding hex colors:

| Role | Dark (`Ember`) | Light | Resource Key |
|---|---|---|---|
| Window background | `#191B1E` | `#F7F6F3` | `ThemeBgBrush` |
| Input / base | `#101214` | `#FFFFFF` | `ThemeInputBrush` |
| Surface / card | `#25282B` | `#EBECEB` | `ThemeSurfaceBrush` |
| Border / outline | `#373B3F` | `#D6DADD` | `ThemeBorderBrush` |
| Primary text | `#FAF7EF` | `#1D2428` | `ThemeTextBrush` |
| Secondary text | `#B6B8B8` | `#525D64` | `ThemeTextSecondaryBrush` |
| Accent (amber) | `#FFAD75` | `#8F390B` | `ThemeAccentBrush` |
| Contrast on accent | `#101214` | `#FFFFFF` | `ThemeContrastOnAccentBrush` |
| Success (mint) | `#88DDC1` | `#086550` | `ThemeSuccessBrush` |
| Danger (coral) | `#FF938F` | `#AB2329` | `ThemeDangerBrush` |
| Warning | `#FFAD75` | `#8F390B` | `ThemeWarningBrush` |
| Info (cool blue) | `#89BBFC` | `#295B99` | `ThemeInfoBrush` |
| Info tint | `#405F66` | `#B8DCE2` | `ThemeInfoTintBrush` |
| Success tint | `#203B33` | `#CBEBE1` | `ThemeSuccessTintBrush` |
| Danger tint | `#3E2325` | `#F8DCDC` | `ThemeDangerTintBrush` |
| Sky / Purple accents | `#92C7E8` / `#C3AFF6` | `#31588B` / `#644896` | `ThemeSkyBrush` / `ThemePurpleBrush` |
| Selection wash | `#50392D` | `#FBDCC6` | `ThemeSelectionBrush` |
| Focus ring | `#88DDC1` | `#146859` | `ThemeFocusBrush` |

## 2. All 6 Themes
Every new UI surface must render cleanly across all 6 modes:
- `Ember` (dark), `Light`, `Compact` (~0.9 scale on floating cards/popups), `Classic Retro light`, `Classic Retro dark`, and `Transparency` (translucent glass surface).
- Always bind corner radii to dynamic tokens (`CardCornerRadius` = 14, `SectionCardCornerRadius` = 12, `PillCornerRadius` = 10, `ChipCornerRadius` / `ControlCornerRadius` = 7) or use `ThemeEngine.IsClassicRetroMode ? 0 : r` in C# so Classic Retro renders crisp `0px` corners.

## 3. Typography & Spacing
- UI font: `{StaticResource UiFont}` (`Inter, Segoe UI Variable Text, Segoe UI`)
- Display font: `{StaticResource DisplayFont}`
- Monospace (paths, stats, terminal, badges): `{StaticResource MonoFont}` (`IBM Plex Mono, Cascadia Code, Consolas`)
- Spacing scale: `4 / 8 / 12 / 16 / 24` (`Space4`–`Space24` in `Themes/Tokens.xaml`)
- Text sizes: Caption `11`, Body `13`, Title `16`

## 4. Component & State Patterns
- Reuse the 8 Ember component styles (`Button`, `Field`, `Menu item`, `Toggle`, `Checkbox`, `Tab`, `Tooltip`, `Scrollbar`) and support all 7 states (`Default`, `Hover`, `Pressed`, `Selected`, `Focus`, `Disabled`, `Error`).
- Use `EmberMessageDialog.Show(...)` instead of raw Win32 `MessageBox.Show`.
- Use `EmptyStateCard.Create(title, detail, glyph, margin, accentBrushKey, tintBrushKey)` for empty, unavailable, or error states.
- Use `ToastBannerWindow` (`NotificationService.AddToast`) for non-blocking action feedback.
- For Top Bar flyout headers, reuse `MakeFlyoutHeader(title)` so each header automatically gets a matching `16×16` transparent Ember icon.
- Keep standalone module XAMLs (`EmojiFolderIcon`, `AniviaKM180Light`, `FlipperLogin`, `HardwareInfo`) self-contained with custom Ember `ToolTip`, `ScrollBar`, `ProgressBar`, `Slider`, `TextBox`, `PasswordBox`, `ComboBox`, and `CheckBox` styles and inline `<Path>` vectors (`transparent-icons.md`).

## 5. Icons
- Follow `.agents/rules/transparent-icons.md` for all icons: native 32-bit RGBA transparent (`Format32bppArgb`, `Color.Transparent`), zero opaque card/squircle backdrops, crisp at `12–36px` on both dark and light themes.
- Reuse existing icons in `Assets/FileManager/fm-*.png` via `EmptyStateCard.GetIcon` / `EmptyStateCard.MakeIcon` / `GetFmIcon`, and always verify referenced filenames exist (`fm-*.png`).
